using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using WebView2Control = Microsoft.Web.WebView2.WinForms.WebView2;

namespace CockpitShell;

/// <summary>
/// 无边框全屏外壳：把副屏铺满，承载 cockpit-ui。
///
/// 关键点（详见 docs/04-focusless-shell.md）：
///  - WS_EX_NOACTIVATE + WM_MOUSEACTIVATE → MA_NOACTIVATE：点击不激活窗口，游戏不失焦；
///  - Chromium 子窗口不继承父窗口的扩展样式，必须逐个补 WS_EX_NOACTIVATE（定时重扫）；
///  - 托盘菜单负责"重新加载 / 退出"，因为窗口本身拿不到键盘焦点。
/// </summary>
public sealed class MainForm : Form
{
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int GwlExStyle = -20;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    private readonly string[] args;
    private readonly System.Windows.Forms.Timer housekeeping = new() { Interval = 500 };
    private readonly System.Windows.Forms.Timer cursorTracker = new() { Interval = 30 };
    private readonly NotifyIcon tray;

    private WebView2Control? web;
    private bool lastNavigationOk;
    private DateTime lastNavigationAt = DateTime.MinValue;

    /// <summary>最近一次「光标停在主屏」的位置；副屏上的坐标一律不记录。</summary>
    private Point? lastPrimaryCursor;
    private bool anchorCursor;

    /// <summary>把系统光标锁在主屏内，副屏触摸时就不再有"光标被拽下去"的动作。</summary>
    private bool clipCursor;

    private bool clipWarned;
    private ToolStripMenuItem? clipMenuItem;

    public MainForm(string[] args)
    {
        this.args = args;

        this.Text = "MS-HUD Cockpit";
        this.FormBorderStyle = FormBorderStyle.None;
        this.ShowInTaskbar = false;
        this.StartPosition = FormStartPosition.Manual;
        this.BackColor = Color.FromArgb(5, 8, 10);
        this.TopMost = true;
        this.KeyPreview = false;

        this.tray = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "MS-HUD Cockpit",
            Visible = true,
            ContextMenuStrip = this.BuildTrayMenu(),
        };

        this.housekeeping.Tick += (_, _) => this.Housekeeping();
        this.cursorTracker.Tick += (_, _) => this.TrackCursor();
        this.Load += (_, _) => this.OnLoaded();

        // 上次异常退出可能留下裁剪区，进程结束/启动时都清一次
        AppDomain.CurrentDomain.ProcessExit += (_, _) => this.ReleaseCursorClip();
        this.ReleaseCursorClip();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExNoActivate;
            cp.ExStyle |= WsExToolWindow;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseActivate)
        {
            // 不吞点击，只拒绝激活
            m.Result = MaNoActivate;
            return;
        }

        base.WndProc(ref m);
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("重新加载页面", null, (_, _) => this.Navigate());
        menu.Items.Add("切换置顶", null, (_, _) => this.TopMost = !this.TopMost);

        this.clipMenuItem = new ToolStripMenuItem("锁定鼠标在主屏") { CheckOnClick = true };
        this.clipMenuItem.CheckedChanged += (_, _) =>
        {
            this.clipCursor = this.clipMenuItem.Checked;
            if (this.clipCursor)
            {
                this.ApplyCursorClip();
            }
            else
            {
                this.ReleaseCursorClip();
            }

            Log($"clipCursor toggled -> {this.clipCursor}");
        };
        menu.Items.Add(this.clipMenuItem);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => this.Close());
        return menu;
    }

    private void OnLoaded()
    {
        this.PlaceOnScreen();
        this.InitializeWebViewAsync();
        this.housekeeping.Start();
        this.cursorTracker.Start();
    }

    /// <summary>
    /// 只缓存「主屏上」的光标位置。触摸时系统会先把光标移到触点（副屏），
    /// 之后才投递 pointerdown，所以不能等到 touch_start 再读位置。
    /// </summary>
    private void TrackCursor()
    {
        if (!this.anchorCursor)
        {
            return;
        }

        if (!GetCursorPos(out var p))
        {
            return;
        }

        var point = new Point(p.X, p.Y);
        var primary = Screen.PrimaryScreen;
        if (primary is not null && primary.Bounds.Contains(point))
        {
            this.lastPrimaryCursor = point;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // 某些情况下 Load 里设置 Bounds 会被后续的窗口初始化覆盖，这里再兜一次
        this.PlaceOnScreen();
    }

    private static void Log(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(Path.GetTempPath(), "cockpitshell.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }

    private void PlaceOnScreen()
    {
        var screens = Screen.AllScreens;
        Screen target = screens[0];

        var screenArg = this.args.FirstOrDefault(a => a.StartsWith("--screen=", StringComparison.OrdinalIgnoreCase));
        if (screenArg is not null && int.TryParse(screenArg.Substring("--screen=".Length), out var index))
        {
            if (index >= 1 && index <= screens.Length)
            {
                target = screens[index - 1];
            }
        }
        else
        {
            target = screens.FirstOrDefault(s => !s.Primary) ?? screens[0];
        }

        Log("screens: " + string.Join(" | ", screens.Select(s => $"{s.DeviceName} primary={s.Primary} {s.Bounds}")));
        Log($"chosen: {target.DeviceName} {target.Bounds}, windowed={this.args.Contains("--windowed", StringComparer.OrdinalIgnoreCase)}");

        if (this.args.Contains("--windowed", StringComparer.OrdinalIgnoreCase))
        {
            this.WindowState = FormWindowState.Normal;
            this.Bounds = new Rectangle(80, 80, 1280, 640);
            this.TopMost = false;
            this.anchorCursor = false;
            Log($"applied (windowed): {this.Bounds}");
            return;
        }

        this.WindowState = FormWindowState.Normal;
        this.FormBorderStyle = FormBorderStyle.None;
        this.Bounds = target.Bounds;
        // 只有铺在非主屏上才做光标处理，否则会和用户正常用鼠标打架
        this.anchorCursor = !target.Primary;
        this.clipCursor = !target.Primary && !this.args.Contains("--no-clip", StringComparer.OrdinalIgnoreCase);
        if (this.clipMenuItem is not null)
        {
            this.clipMenuItem.Checked = this.clipCursor;
        }

        Log($"applied (fullscreen): {this.Bounds} anchorCursor={this.anchorCursor} clipCursor={this.clipCursor}");
    }

    private async void InitializeWebViewAsync()
    {
        try
        {
            this.web = new WebView2Control
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(255, 5, 8, 10),
            };
            this.Controls.Add(this.web);

            await this.web.EnsureCoreWebView2Async(null);

            var settings = this.web.CoreWebView2.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = this.args.Contains("--debug", StringComparer.OrdinalIgnoreCase);
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsSwipeNavigationEnabled = false;
            settings.IsBuiltInErrorPageEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;

            this.web.CoreWebView2.NavigationCompleted += (_, e) =>
            {
                this.lastNavigationOk = e.IsSuccess;
                if (e.IsSuccess)
                {
                    this.HardenChildren();
                }
            };

            // 触摸会把系统光标拽到副屏，页面报告 touch_start/touch_end 时把光标弹回原位
            this.web.CoreWebView2.WebMessageReceived += this.OnWebMessage;

            this.Navigate();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"WebView2 初始化失败：{ex.Message}\n\n请确认已安装 Microsoft Edge WebView2 Runtime。",
                "MS-HUD Cockpit",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            this.Close();
        }
    }

    /// <summary>
    /// 页面通过 window.chrome.webview.postMessage 通知触摸开始/结束。
    /// 系统的触摸输入会把光标移到触点，这里在抬手后把它弹回原处。
    /// </summary>
    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string text;
        try
        {
            text = e.TryGetWebMessageAsString();
        }
        catch
        {
            return;
        }

        switch (text)
        {
            case "touch_start":
                Log("touch_start");
                break;

            case "touch_end":
                if (this.anchorCursor && this.lastPrimaryCursor is { } saved)
                {
                    var ok = SetCursorPos(saved.X, saved.Y);
                    Log($"touch_end -> SetCursorPos({saved.X},{saved.Y}) ok={ok}");
                }
                else
                {
                    Log($"touch_end -> nothing to restore (anchor={this.anchorCursor}, cached={this.lastPrimaryCursor})");
                }

                break;
        }
    }

    private void Navigate()
    {
        if (this.web?.CoreWebView2 is null)
        {
            return;
        }

        this.lastNavigationAt = DateTime.UtcNow;
        try
        {
            this.web.CoreWebView2.Navigate(this.BuildUiUrl());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[cockpit] navigate failed: {ex.Message}");
        }
    }

    private string BuildUiUrl()
    {
        var urlArg = this.args.FirstOrDefault(a => a.StartsWith("--url=", StringComparison.OrdinalIgnoreCase));
        if (urlArg is not null)
        {
            return urlArg.Substring("--url=".Length);
        }

        return "http://127.0.0.1:37990/ui/debug.html";
    }

    /// <summary>
    /// Chromium 会创建多个子 HWND（Chrome_WidgetWin_*、Chrome_RenderWidgetHostHWND 等），
    /// 它们不继承父窗口的 WS_EX_NOACTIVATE，必须逐个补上；且会延迟创建，所以要定时重扫。
    /// </summary>
    private void HardenChildren()
    {
        if (!this.IsHandleCreated)
        {
            return;
        }

        try
        {
            EnumChildWindows(this.Handle, (handle, _) =>
            {
                var style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
                if ((style & WsExNoActivate) == 0)
                {
                    SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style | WsExNoActivate));
                }

                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[cockpit] harden failed: {ex.Message}");
        }
    }

    private void Housekeeping()
    {
        this.HardenChildren();

        // 其他程序（含游戏切鼠标模式时）可能改掉裁剪区，这里周期性重申
        if (this.clipCursor)
        {
            this.ApplyCursorClip();
        }

        // 桥接层还没起来时，页面会 404；每 2 秒重试一次
        if (!this.lastNavigationOk &&
            DateTime.UtcNow - this.lastNavigationAt > TimeSpan.FromSeconds(2))
        {
            this.Navigate();
        }
    }

    private void ApplyCursorClip()
    {
        var primary = Screen.PrimaryScreen;
        if (primary is null)
        {
            return;
        }

        var bounds = primary.Bounds;
        var rect = new RECT
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Right = bounds.Right,
            Bottom = bounds.Bottom,
        };

        if (!ClipCursor(ref rect) && !this.clipWarned)
        {
            this.clipWarned = true;
            Log("ClipCursor failed");
        }
    }

    private void ReleaseCursorClip()
    {
        try
        {
            ClipCursorReset(IntPtr.Zero);
        }
        catch
        {
            // ignore
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.ReleaseCursorClip();
            this.housekeeping.Dispose();
            this.cursorTracker.Dispose();
            this.tray.Visible = false;
            this.tray.Dispose();
            this.web?.Dispose();
        }

        base.Dispose(disposing);
    }

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr param);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool ClipCursor(ref RECT rect);

    [DllImport("user32.dll", EntryPoint = "ClipCursor")]
    private static extern bool ClipCursorReset(IntPtr rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr param);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr newValue);
}
