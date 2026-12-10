# 04 · 无焦点外壳专项（Focus-less Shell）

**这份文档对应整个工程最容易失败的部分。** 目标：在副屏上用触摸操作一个独立进程的 UI，而主屏 FF14 的前台窗口身份、键盘输入、鼠标位置都不受影响。

验收标准只有一条，但它是硬性的：

> 在 FF14 中**按住 `W` 奔跑**的同时，手指在副屏上连续点击队友行与技能格 20 次 —— 角色**不停止移动**、主屏**不闪失焦**、系统光标**不留在副屏**，20 次点击全部生效且各只执行一次。

---

## 1. 威胁模型：焦点是怎么被抢走的

Windows 的焦点/激活链条上有四个环节，任何一个漏掉都会失败：

| # | 环节 | 表现 | 属于谁的问题 |
| :-- | :--- | :--- | :--- |
| T1 | 宿主窗体被点击激活 | 任务栏图标高亮，游戏收到 `WM_KILLFOCUS`，按键状态终止 | WinForms 窗口样式 |
| T2 | WebView2 的 **Chromium 子窗口**被点击激活 | 同上，但更隐蔽：子窗口是独立 HWND，样式不受宿主继承 | WebView2 内部 |
| T3 | 触摸把**系统光标**瞬移到副屏触点 | 游戏内鼠标视角/指向技能被拉走；关闭窗口后光标留在副屏 | 系统触摸行为 |
| T4 | 交互元素获得**键盘焦点** | Chromium 请求激活，触发 T1/T2；`Tab` 顺序被污染 | 前端 DOM |

结论：**T1+T2 必须由 Win32 层在窗口创建后立即压制；T4 由前端保证不存在可获焦元素；T3 需要光标锚定。**

---

## 2. 方案 A（主方案）：样式压制 + 前台守护

### 2.1 宿主窗体样式

```csharp
protected override CreateParams CreateParams
{
    get
    {
        var cp = base.CreateParams;
        cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE：点击不激活
        cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW：不进 Alt+Tab、无任务栏按钮
        cp.ExStyle |= 0x00000008; // WS_EX_TOPMOST
        return cp;
    }
}
```

再在 `WndProc` 里拦截激活请求（**必须返回 `MA_NOACTIVATE` 而不是 `MA_ACTIVATEANDEAT`**，后者会吞掉点击）：

```csharp
private const int WM_MOUSEACTIVATE = 0x0021;
private const int MA_NOACTIVATE   = 3;

protected override void WndProc(ref Message m)
{
    if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
    base.WndProc(ref m);
}
```

`WS_EX_NOACTIVATE` 的语义要点：**窗口仍会收到鼠标/触摸消息**，只是不成为前台窗口。这正是我们要的。

### 2.2 压制 WebView2 的 Chromium 子窗口

WebView2 会创建多个子 HWND，类名随版本变化，常见为 `Chrome_WidgetWin_0`、`Chrome_WidgetWin_1`、`Chrome_RenderWidgetHostHWND`、`Intermediate D3D Window`。它们**不继承**宿主的 `WS_EX_NOACTIVATE`，必须逐个补上。

三个必做动作：

1. **初始化完成后立即压制一次**：`EnsureCoreWebView2Async()` 之后 `EnumChildWindows` 全树，对每个 HWND `SetWindowLongPtr(GWL_EXSTYLE, cur | WS_EX_NOACTIVATE)`。
2. **持续压制新出现的子窗口**：Chromium 会延迟/动态创建窗口。用 `SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_SHOW, …, WINEVENT_OUTOFCONTEXT)` 监听 `OBJID_WINDOW` 创建事件，若其根祖先是我们宿主，则补样式。
3. **兜底重扫**：`System.Windows.Forms.Timer` 每 500ms 重扫一次（成本 <0.05ms），发现缺失即补。

```csharp
private void HardenChildren()
{
    EnumChildWindows(_hostHandle, (h, _) =>
    {
        var ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_NOACTIVATE) == 0)
            SetWindowLongPtr(h, GWL_EXSTYLE, (IntPtr)(ex | WS_EX_NOACTIVATE));
        return true;
    }, IntPtr.Zero);
}
```

> 注意：只加 `WS_EX_NOACTIVATE`，**不要**同时设 `WS_EX_TRANSPARENT`，否则 WebView2 收不到输入（方案 B 才需要透明化）。

### 2.3 前台窗口守护（防火墙，最后一道）

即使上面全部正确，某些 WebView2 版本在触摸路径上仍可能短暂激活。守护线程负责把它按回去：

```
每 16ms（或 SetWinEventHook(EVENT_SYSTEM_FOREGROUND) 回调）：
   fg = GetForegroundWindow()
   if fg 的根祖先 == _hostHandle 或 fg 属于 msedgewebview2.exe 且与宿主同屏
       且 记录的游戏句柄 _gameHwnd 仍有效：
   → RestoreGameForeground()
```

`RestoreGameForeground` 必须绕过 `SetForegroundWindow` 的前台锁限制：

```csharp
uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
uint myThread = GetCurrentThreadId();
AttachThreadInput(fgThread, myThread, true);
try { SetForegroundWindow(_gameHwnd); }
finally { AttachThreadInput(fgThread, myThread, false); }
```

补充约束：

- `_gameHwnd` 通过 `FindWindow("FFXIVGAME", null)` 获取；**FF14 窗口类名是 `FFXIVGAME`**。找不到就说明游戏没开，守护自动挂起。
- 守护只在"前台漂移到副屏相关进程"时动作，不做无条件前台抢占（否则会干扰用户切窗口）。
- 每次动作都打日志（`--debug`），日志里同时记录类名与 PID，便于定位是哪一层漏了。
- `SwitchToThisWindow` 可作为二次兜底，但行为受系统策略影响，不单独依赖。

### 2.4 前端配合（消除 T4）

- 全部交互元素为 `<div role="button" data-slot="…">`，**零** `<button>` / `<input>` / `contenteditable` / `[tabindex]`；
- 全局 `user-select: none; -webkit-touch-callout: none; -webkit-tap-highlight-color: transparent;`；
- `touch-action: manipulation`（禁用双击缩放与 300ms 延迟）；
- 监听 `pointerdown` 而非 `click`；事件处理里**不**调用 `focus()`；
- 不引入任何会弹出系统 UI 的 API（`alert` / `input` / 文件选择）。

---

## 3. 方案 B（兜底）：宿主层命中测试

**当方案 A 在你实际机器上仍出现失焦时**（这取决于 WebView2 版本与触摸驱动），切换到 B。B 的哲学是：**WebView2 只负责画，永远不接收输入。**

### 3.1 机制

1. 前端在每次布局变化后，把可点击区域的矩形表通过 `postMessage` 上报：

```json
{ "type": "hitmap", "rects": [
  { "cmd": { "type": "target_member", "entityId": 268435457 }, "x": 12, "y": 220, "w": 620, "h": 96 },
  { "cmd": { "type": "trigger_hotbar_slot", "hotbarId": 3, "slotIndex": 0 }, "x": 900, "y": 130, "w": 96, "h": 96 }
]}
```

2. 外壳把 WebView2 子窗口设为**命中穿透**（`WS_EX_TRANSPARENT`，必要时加 `WS_EX_LAYERED`），使点击落到宿主窗体。
3. 宿主 `RegisterTouchWindow` + `EnableMouseInPointer(true)`，在 `WM_POINTERDOWN` 里用坐标查 `hitmap`（矩形表约 20–50 项，线性查找 <5µs）。
4. 命中即由**外壳自己**通过 WS 发送指令 —— 完全绕开 Chromium 的输入与焦点路径。

### 3.2 代价与风险

| 项 | 影响 |
| :--- | :--- |
| 需要维护矩形表 | 每次布局/分辨率变化重发一次，协议已预留 `hitmap` 消息 |
| 失去 CSS 原生 hover/active | 无影响（触摸屏本就没有 hover） |
| 涟漪反馈 | 由外壳回传 `pointer` 坐标，前端用 `postMessage` 驱动，或直接接受"无涟漪" |
| `WS_EX_TRANSPARENT` 子窗口兼容性 | Win8+ 可用；若渲染异常，退化为"覆盖一层透明 WinForms 控件接输入"（等价但更笨重） |

**决策**：M3 阶段先按 A 实现并在真机验证；若 30 分钟内无法通过验收，立刻切 B（B 的实现量约 1 天，A 的调试可能更久）。

---

## 4. 光标锚定（T3）

系统触摸会在触点落下的瞬间把光标坐标移到那里。FF14 用鼠标做视角与指向，这会直接毁掉操作。

### 4.1 实现

```csharp
// 前端 pointerdown → postMessage("touch_start")，pointerup/cancel → "touch_end"
private POINT? _savedCursor;

void OnTouchStart()
{
    if (!_config.AnchorCursor) return;
    if (!GetCursorPos(out var p)) return;
    if (!IsOnPrimaryScreen(p)) return;   // 光标本来就在副屏就不管
    _savedCursor = p;
}

void OnTouchEnd()
{
    if (_savedCursor is not { } p) return;
    _savedCursor = null;
    // 延迟一帧，等系统把光标挪到触点之后再弹回
    BeginInvoke(() => SetCursorPos(p.X, p.Y));
}
```

要点：

- 保存的是**物理像素**坐标；程序必须是 `PerMonitorV2` DPI 感知，否则跨不同缩放的屏幕会被系统再次缩放。
- `SetCursorPos` 只接受虚拟屏幕坐标（`SM_XVIRTUALSCREEN` 起的绝对坐标），多屏负坐标也合法，不要自己加偏移。
- 用"是否在主屏"判断是否需要锚定，避免用户在副屏上正常用鼠标时被莫名拉回。
- 提供总开关 `--no-cursor-anchor`，以及 `--anchor-delay=…`（默认 0 帧）。

### 4.2 已知失效场景（必须诚实记录）

| 场景 | 现象 | 处理 |
| :--- | :--- | :--- |
| 游戏正在进行右键拖拽/鼠标视角锁定 | 游戏调用了 `ClipCursor`，光标被限制在游戏窗口内，`SetCursorPos` 到区域外**静默失败** | 检测 `GetClipCursor`，若光标被裁剪则跳过本次锚定并记录日志；不做强制解裁（会干扰游戏） |
| 触摸驱动把触点上报为"鼠标"而非"触摸" | 前端收不到 `pointerType === "touch"` | 放宽为所有 `pointerdown` 都触发锚定，代价是副屏用真鼠标时也会被拉回（可用开关关闭） |
| 高 DPI + 多缩放混合 | 光标位置偏移若干像素 | 用 `GetDpiForWindow` 换算，或直接依赖 `PerMonitorV2` 让系统处理 |
| 副屏与主屏不在同一虚拟桌面 | `SetCursorPos` 无效 | 属于极边缘场景，记录为不支持 |

### 4.3 替代思路（不采用，但记录）

- **禁用触摸屏的鼠标模拟**：注册表/驱动层把副屏 HID 的"触摸"能力替换为"笔"或纯触点，可从根本上不移动光标。需改驱动，风险高，不采用。
- **Hook `SetCursorPos`/鼠标消息在本进程内重定向**：只对本进程有效，系统级移动依然发生，无效。

---

## 5. 副屏定位

```csharp
Screen? target =
    args.ScreenIndex is { } idx ? Screen.AllScreens.ElementAtOrDefault(idx)
  : Screen.AllScreens.FirstOrDefault(s => !s.Primary);

if (target is null) { /* 退化为窗口化 1280x600 于主屏，并提示 */ }
else {
    StartPosition = FormStartPosition.Manual;
    Bounds = target.Bounds;              // 物理像素，无边框
    FormBorderStyle = FormBorderStyle.None;
    TopMost = true;
}
```

- 选择规则：默认"非主屏的那块"，其次按 `--screen=N`（1 基，与 Windows 显示设置编号一致）；
- 监听 `Microsoft.Win32.SystemEvents.DisplayChanged`，副屏热插拔后重新定位；
- 若副屏被拔掉：窗口不隐藏（隐藏会让用户以为程序崩了），改为主屏右下角 960×540 窗口化并显示 `SECONDARY DISPLAY LOST`；
- `Screen.Bounds` 是物理像素；`WorkingArea` 在有任务栏时更小，本场景要求真正的全屏贴合，用 `Bounds`。

---

## 6. 输入细节加固

| 项 | 做法 |
| :--- | :--- |
| 触摸延迟 | `RegisterTouchWindow(hwnd, TWF_WANTPALM)`（免去"按住变右键"的 500ms 判定） |
| 长按右键模拟 | `SetGestureConfig` 关闭 `GID_PRESSANDHOLD`；或 `TWF_WANTPALM` 已足够 |
| 双击缩放 | 前端 `touch-action: manipulation` + meta viewport；外壳侧无可控项 |
| 触摸反馈圆圈 | 系统"触摸视觉反馈"可在 Windows 设置关闭；程序不做干预，仅在文档提示 |
| 笔/掌拒 | 非目标（副屏为手指操作），不实现 |
| 误触保护 | 边缘 4px 内不放置任何可点元素（`padding` 保证） |

---

## 7. 验收与诊断工具

### 7.1 焦点日志（外壳 `--debug` 输出）

```text
[FOCUS] 12:00:01.234 fg=0x00120A3C cls=FFXIVGAME     proc=FFXIV.exe      == game (ok)
[FOCUS] 12:00:03.881 fg=0x000B14D0 cls=CockpitShell   proc=CockpitShell.exe  ← 漂移，已还原
[FOCUS] 12:00:03.882 fg=0x00120A3C cls=FFXIVGAME     proc=FFXIV.exe      == restored
```

判定：整段操作中 `漂移` 条数应为 **0**；若不为 0，则方案 A 未压住，切方案 B。

### 7.2 窗口树检查脚本（排查 Chromium 子窗口）

```powershell
Add-Type @"
using System; using System.Text; using System.Runtime.InteropServices; using System.Collections.Generic;
public class W {
  [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  public static List<string> Walk(IntPtr root) {
    var r = new List<string>();
    EnumChildWindows(root, (h,l) => {
      var sb = new StringBuilder(256); GetClassName(h, sb, 256);
      var ex = GetWindowLongPtr(h, -20).ToInt64();
      r.Add($"{h.ToInt64():X8}  {sb,-34}  NOACTIVE={(ex & 0x08000000) != 0}");
      return true;
    }, IntPtr.Zero);
    return r;
  }
}
"@
$p = Get-Process CockpitShell -ErrorAction Stop
[W]::Walk($p.MainWindowHandle) | ForEach-Object { Write-Host $_ }
```

期望：所有 `Chrome_*` 行显示 `NOACTIVE=True`。若为 `False`，说明 §2.2 的压制没生效。

### 7.3 光标锚定检查

1. 把鼠标停在主屏中央；
2. 手指点副屏任意按钮 5 次；
3. 每次点击后立刻在游戏里小幅移动鼠标 —— 若视角突然跳变，说明光标被拽走过；
4. 结束时鼠标应仍在主屏中央附近（±2px）。

### 7.4 无焦点回归测试清单（每次改动后跑）

- [ ] 游戏中按住 `W` + 鼠标右键调视角，同时副屏连点 10 次 → 不中断
- [ ] 副屏点击时 `Alt+Tab` 列表不出现 CockpitShell
- [ ] 副屏窗口无标题栏、无边框、无任务栏占位
- [ ] 关闭外壳后，游戏窗口自动恢复前台（或手动点击后正常）
- [ ] 副屏拔插后窗口重新定位，不出现黑边
- [ ] 触摸点按技能格期间，游戏内鼠标指向技能目标不丢失

---

## 8. 失败模式速查

| 现象 | 最可能原因 | 处置 |
| :--- | :--- | :--- |
| 点副屏时游戏停止响应按键 | 宿主或 Chromium 子窗口被激活 | 跑 7.2，补 `WS_EX_NOACTIVATE` |
| 点击完全无反应 | 误加了 `WS_EX_TRANSPARENT`；或点击被 `MA_ACTIVATEANDEAT` 吞掉 | 检查样式与 `WndProc` 返回值 |
| 点击生效两次 | `pointerdown` 与 `click` 双绑；或去抖阈值太小 | 只绑 `pointerdown`；服务端 120ms 去抖 |
| 光标被拽走且回不来 | 游戏 `ClipCursor` 生效 | 见 §4.2，跳过并记录 |
| CD 倒计时卡顿 | WebView2 窗口被判遮挡而降频 | 加 `--disable-features=CalculateNativeWinOcclusion`，并禁用 `IsVisible` 相关的 `Windows.Occlusion` |
| 副屏出现白底闪烁 | WebView2 默认背景为白 | `DefaultBackgroundColor = Color.FromArgb(255, 5, 8, 10)` |
