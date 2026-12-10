using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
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
///  - 光标守门：只挡住 cockpit 这一块屏，其他显示器照常可用（不能用 ClipCursor，
///    它只能锁一个矩形，多屏环境下会把别的屏也一起锁死）；
///  - 托盘菜单负责"重新加载 / 退出"，因为窗口本身拿不到键盘焦点。
/// </summary>
public sealed class MainForm : Form
{
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int GwlExStyle = -20;
    private const int WmMouseActivate = 0x0021;
    private const int WmDisplayChange = 0x007E;
    private const int MaNoActivate = 3;

    private readonly string[] args;
    private readonly ShellSettings settings;
    private readonly System.Windows.Forms.Timer housekeeping = new() { Interval = 500 };
    private readonly System.Windows.Forms.Timer cursorTracker = new() { Interval = 30 };
    private readonly NotifyIcon tray;

    private WebView2Control? web;
    private bool lastNavigationOk;
    private DateTime lastNavigationAt = DateTime.MinValue;
    private bool navigationRetrying;

    /// <summary>最近一次「光标不在 cockpit 屏上」的位置。</summary>
    private Point? lastSafeCursor;

    /// <summary>cockpit 覆盖的屏幕矩形（物理像素）。</summary>
    private Rectangle cockpitBounds;

    private readonly object boundsLock = new();

    private bool anchorCursor;
    private bool guardCursor;
    private volatile bool guardSuppress;
    private volatile bool stopping;
    private int port;
    private Thread? guardThread;
    private ToolStripMenuItem? guardMenuItem;

    public MainForm(string[] args)
    {
        this.args = args;
        this.settings = ShellSettings.Load();
        this.port = this.ResolvePort();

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

        if (m.Msg == WmDisplayChange)
        {
            // 显示器排列 / 分辨率变化：窗口的物理坐标会失效，重新定位一次
            Log("WM_DISPLAYCHANGE -> re-place");
            try
            {
                this.BeginInvoke(new Action(() =>
                {
                    this.PlaceOnScreen();
                    this.HardenChildren();
                }));
            }
            catch
            {
                // 正在销毁时忽略
            }
        }
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("重新加载页面", null, (_, _) => this.Navigate());
        menu.Items.Add("重新定位到副屏", null, (_, _) =>
        {
            this.PlaceOnScreen();
            Log("manual re-place");
        });
        menu.Items.Add("切换置顶", null, (_, _) => this.TopMost = !this.TopMost);

        this.guardMenuItem = new ToolStripMenuItem("阻止光标进入副屏") { CheckOnClick = true };
        this.guardMenuItem.CheckedChanged += (_, _) =>
        {
            this.guardCursor = this.guardMenuItem.Checked;
            this.settings.GuardCursor = this.guardCursor;
            this.settings.Save();
            this.PostGuardState();
            Log($"guardCursor -> {this.guardCursor}");
        };
        menu.Items.Add(this.guardMenuItem);

        var screenItem = new ToolStripMenuItem("选择显示器");
        screenItem.DropDownOpening += (_, _) => this.BuildScreenMenu(screenItem);
        menu.Items.Add(screenItem);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => this.Close());
        return menu;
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

    private void OnLoaded()
    {
        this.PlaceOnScreen();
        this.InitializeWebViewAsync();
        this.housekeeping.Start();
        this.cursorTracker.Start();
        this.StartGuardThread();
    }

    private void BuildScreenMenu(ToolStripMenuItem parent)
    {
        parent.DropDownItems.Clear();
        foreach (var screen in Screen.AllScreens)
        {
            var label = $"{screen.DeviceName}   {screen.Bounds.Width}×{screen.Bounds.Height}"
                        + (screen.Primary ? "  (主屏)" : string.Empty);
            var item = new ToolStripMenuItem(label)
            {
                Checked = string.Equals(screen.DeviceName, this.settings.ScreenDevice, StringComparison.OrdinalIgnoreCase),
            };
            var captured = screen;
            item.Click += (_, _) =>
            {
                this.settings.ScreenDevice = captured.DeviceName;
                this.settings.Save();
                this.PlaceOnScreen();
                Log($"screen picked: {captured.DeviceName}");
            };
            parent.DropDownItems.Add(item);
        }
    }

    /// <summary>
    /// 选屏顺序：--screen= 显式指定 → 上次记住的屏 → 第一块非主屏 → 主屏。
    /// 这样换机器不用改代码，选一次就记住了。
    /// </summary>
    private Screen ResolveScreen()
    {
        var screens = Screen.AllScreens;

        var screenArg = this.args.FirstOrDefault(a => a.StartsWith("--screen=", StringComparison.OrdinalIgnoreCase));
        if (screenArg is not null)
        {
            var value = screenArg.Substring("--screen=".Length);
            if (int.TryParse(value, out var index) && index >= 1 && index <= screens.Length)
            {
                return screens[index - 1];
            }

            var byName = screens.FirstOrDefault(s => string.Equals(s.DeviceName, value, StringComparison.OrdinalIgnoreCase));
            if (byName is not null)
            {
                return byName;
            }
        }

        if (!string.IsNullOrEmpty(this.settings.ScreenDevice))
        {
            var remembered = screens.FirstOrDefault(
                s => string.Equals(s.DeviceName, this.settings.ScreenDevice, StringComparison.OrdinalIgnoreCase));
            if (remembered is not null)
            {
                return remembered;
            }
        }

        return screens.FirstOrDefault(s => !s.Primary) ?? screens[0];
    }

    private int ResolvePort()
    {
        var portArg = this.args.FirstOrDefault(a => a.StartsWith("--port=", StringComparison.OrdinalIgnoreCase));
        if (portArg is not null && int.TryParse(portArg.Substring("--port=".Length), out var explicitPort) && explicitPort > 0)
        {
            return explicitPort;
        }

        if (this.settings.Port > 0 && ProbePort(this.settings.Port))
        {
            return this.settings.Port;
        }

        for (var candidate = 37990; candidate <= 37999; candidate++)
        {
            if (ProbePort(candidate))
            {
                this.settings.Port = candidate;
                this.settings.Save();
                return candidate;
            }
        }

        return this.settings.Port > 0 ? this.settings.Port : 37990;
    }

    private static bool ProbePort(int port)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            var task = client.ConnectAsync(System.Net.IPAddress.Loopback, port);
            if (!task.Wait(250))
            {
                return false;
            }

            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Bounds 必须在 Show 之后设一次，否则尺寸会被窗体默认值覆盖
        this.PlaceOnScreen();
    }

    private void PlaceOnScreen()
    {
        var screens = Screen.AllScreens;
        var target = this.ResolveScreen();

        // 自动选中的屏也记住，下次直接命中
        if (!string.Equals(this.settings.ScreenDevice, target.DeviceName, StringComparison.OrdinalIgnoreCase))
        {
            this.settings.ScreenDevice = target.DeviceName;
            this.settings.Save();
        }

        Log("screens: " + string.Join(" | ", screens.Select(s => $"{s.DeviceName} primary={s.Primary} {s.Bounds}")));
        Log($"chosen: {target.DeviceName} {target.Bounds}, windowed={this.args.Contains("--windowed", StringComparer.OrdinalIgnoreCase)}");

        var windowed = this.args.Contains("--windowed", StringComparer.OrdinalIgnoreCase);

        if (windowed)
        {
            this.WindowState = FormWindowState.Normal;
            this.Bounds = new Rectangle(80, 80, 1280, 640);
            this.TopMost = false;
            this.anchorCursor = false;
            this.guardCursor = false;
            Log($"applied (windowed): {this.Bounds}");
            return;
        }

        this.WindowState = FormWindowState.Normal;
        this.FormBorderStyle = FormBorderStyle.None;
        this.Bounds = target.Bounds;

        lock (this.boundsLock)
        {
            this.cockpitBounds = target.Bounds;
        }

        this.anchorCursor = !target.Primary;
        this.guardCursor = !target.Primary
                           && !this.args.Contains("--no-guard", StringComparer.OrdinalIgnoreCase)
                           && this.settings.GuardCursor;

        if (this.guardMenuItem is not null)
        {
            this.guardMenuItem.Checked = this.guardCursor;
        }

        Log($"applied (fullscreen): {this.Bounds} anchor={this.anchorCursor} guard={this.guardCursor}");
    }

    // ---------------- 光标守门 ----------------

    private void StartGuardThread()
    {
        this.guardThread = new Thread(this.GuardLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "cursor-guard",
        };
        this.guardThread.Start();
    }

    /// <summary>
    /// 每 8ms 检查一次：光标一旦进入 cockpit 那块屏，就把它顶到最近的边界外。
    /// 只针对这一块矩形，其他显示器完全不受影响。
    /// </summary>
    private void GuardLoop()
    {
        while (!this.stopping)
        {
            try
            {
                if (this.guardCursor && !this.guardSuppress && GetCursorPos(out var p))
                {
                    var point = new Point(p.X, p.Y);
                    Rectangle rect;
                    lock (this.boundsLock)
                    {
                        rect = this.cockpitBounds;
                    }

                    if (rect.Width > 0 && rect.Height > 0 && rect.Contains(point))
                    {
                        var clamped = ClampOutside(rect, point);
                        SetCursorPos(clamped.X, clamped.Y);
                    }
                }
            }
            catch
            {
                // 守门线程不能因为异常退出
            }

            Thread.Sleep(8);
        }
    }

    /// <summary>取矩形四边里最近的合法位置。</summary>
    private static Point ClampOutside(Rectangle r, Point p)
    {
        var toLeft = p.X - r.Left;
        var toRight = r.Right - p.X;
        var toTop = p.Y - r.Top;
        var toBottom = r.Bottom - p.Y;

        var min = Math.Min(Math.Min(toLeft, toRight), Math.Min(toTop, toBottom));

        if (min == toTop)
        {
            return new Point(p.X, r.Top - 1);
        }

        if (min == toBottom)
        {
            return new Point(p.X, r.Bottom);
        }

        return min == toLeft ? new Point(r.Left - 1, p.Y) : new Point(r.Right, p.Y);
    }

    /// <summary>
    /// 只缓存「不在 cockpit 屏上」的光标位置。触摸时系统会先把光标移到触点，
    /// 之后才投递 pointerdown，所以不能等到 touch_start 再读位置。
    /// </summary>
    private void TrackCursor()
    {
        if (!this.anchorCursor || this.guardSuppress)
        {
            return;
        }

        if (!GetCursorPos(out var p))
        {
            return;
        }

        var point = new Point(p.X, p.Y);
        Rectangle rect;
        lock (this.boundsLock)
        {
            rect = this.cockpitBounds;
        }

        if (rect.Width <= 0 || !rect.Contains(point))
        {
            this.lastSafeCursor = point;
        }
    }

    // ---------------- 页面初始化 ----------------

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

            // 用户数据放 %APPDATA%，别在 exe 旁边生成 EBWebView（发布目录会被污染，
            // 放在 Program Files 里还会因为没权限起不来）。
            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "CockpitShell",
                "WebView2");
            Directory.CreateDirectory(userDataFolder);

            var environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            await this.web.EnsureCoreWebView2Async(environment);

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
                    this.PostGuardState();   // 页面就绪后同步当前开关状态
                }
                else if (!this.navigationRetrying)
                {
                    // 游戏重启后插件可能换端口，这里自动重新探测一次，避免直接黑屏
                    this.navigationRetrying = true;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.Delay(1200);
                            var resolved = this.ResolvePort();
                            if (resolved > 0)
                            {
                                this.port = resolved;
                            }

                            this.BeginInvoke(new Action(this.Navigate));
                        }
                        catch
                        {
                            // 忽略：用户仍可用托盘菜单手动重载
                        }
                        finally
                        {
                            this.navigationRetrying = false;
                        }
                    });
                }
            };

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
    /// 触摸期间暂停守门（否则光标会被顶到边界），抬手后回到触摸前的位置。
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
                this.guardSuppress = true;
                Log("touch_start");
                break;

            case "touch_end":
                // 关闭锁定时不做事：光标就留在副屏，点哪儿是哪儿
                if (this.guardCursor && this.anchorCursor && this.lastSafeCursor is { } saved)
                {
                    SetCursorPos(saved.X, saved.Y);
                    Log($"touch_end -> SetCursorPos({saved.X},{saved.Y})");
                }

                this.guardSuppress = false;
                break;

            case "cursor_guard_toggle":
                this.SetCursorGuard(!this.guardCursor);
                break;
        }
    }

    /// <summary>页面按钮 / 托盘共用：切换是否拦截光标。</summary>
    private void SetCursorGuard(bool on)
    {
        this.guardCursor = on;

        if (this.guardMenuItem is not null && this.guardMenuItem.Checked != on)
        {
            // 让托盘勾选状态跟着变（会触发 CheckedChanged，里面会再 Post 一次，无副作用）
            this.guardMenuItem.Checked = on;
        }
        else
        {
            this.PostGuardState();
        }

        Log($"SetCursorGuard -> {on}");
    }

    private void PostGuardState()
    {
        try
        {
            this.web?.CoreWebView2?.PostWebMessageAsString(this.guardCursor ? "cursor_guard:on" : "cursor_guard:off");
        }
        catch
        {
            // 页面还没准备好就算了
        }
    }

    private void Navigate()
    {
        if (this.web?.CoreWebView2 is null)
        {
            return;
        }

        // 端口可能因为游戏重启 / 上一个会话的 socket 残留而漂移，
        // 每次导航前先确认当前端口还活着，不活就重新探测。
        if (!ProbePort(this.port))
        {
            var resolved = this.ResolvePort();
            if (resolved > 0)
            {
                this.port = resolved;
            }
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

        return $"http://127.0.0.1:{this.port}/ui/debug.html";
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

        // 桥接层还没起来时，页面会 404；每 2 秒重试一次
        if (!this.lastNavigationOk &&
            DateTime.UtcNow - this.lastNavigationAt > TimeSpan.FromSeconds(2))
        {
            this.Navigate();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.stopping = true;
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
