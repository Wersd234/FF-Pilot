# 02 · 工程档案（Engineering Spec）

**文档状态**：M0 基线。所有标注 `⚠ 待核实` 的接口签名必须在实现前对照本机安装的 Dalamud / FFXIVClientStructs 版本确认。

---

## 1. 技术选型

| 层 | 选型 | 理由 | 备选（否决原因） |
| :--- | :--- | :--- | :--- |
| 游戏侧取数与执行 | **Dalamud 插件（C#）** | 唯一能在游戏进程内、线程安全地读写队伍与热键栏状态的官方形态 | 内存读取外部进程：易崩、易被反作弊判定、维护成本高 |
| 进程间通信 | **WebSocket（本机回环）+ HTTP** | 双向、低延迟、前端原生支持、调试直观 | 命名管道（前端不可用）、共享内存（无跨语言生态） |
| 图标分发 | **插件内置 HTTP 端点** | 免除前端对 `tex` 格式的处理，统一 PNG 缓存 | 前端直读游戏文件（需解包、无跨平台库） |
| 外壳 | **WinForms + WebView2** | `CreateParams`/`WndProc` 对 HWND 控制最直接，WPF 多一层窗口嵌套更难防夺焦 | Electron（包体大、内部窗口同样会抢焦，且无 Win32 兜底便利） |
| 前端 | **Vite + TypeScript（原生 DOM）** | 20Hz 局部更新场景，框架虚拟 DOM 反而是负担；无构建期依赖风险 | React/Vue（对"每帧只改 style.width"这类场景无收益） |

**关键决策**：前端**不使用前端框架**，用一组极薄的渲染函数 + 手工 DOM 引用缓存（每个卡片、每个格子各自持有 `el` 引用）。理由是 20Hz × (8 行队友 + 40 格) ≈ 300 个数值/帧的更新量，直接改属性是最省且最容易做性能预算的。

---

## 2. 运行时拓扑

```text
┌──────────────────────────── FFXIV.exe ────────────────────────────┐
│ Dalamud 运行时                                                     │
│  └─ CockpitBridge.dll                                             │
│      ├─ Framework 主线程：采集（20Hz 采样，变化检测后推送）           │
│      ├─ WS 服务线程：序列化 + 广播（禁止触碰游戏内存）                │
│      └─ HTTP 监听：静态资源 + /api/icon/{id}.png（图标在主线程生成）  │
└───────────────────────────────┬───────────────────────────────────┘
                                │ ws://127.0.0.1:37990/ws
                                │ http://127.0.0.1:37990/api/icon/…
┌───────────────────────────────┴───────────────────────────────────┐
│ CockpitShell.exe（WinForms 宿主，WS_EX_NOACTIVATE）                │
│  ├─ WebView2 → http://127.0.0.1:37990/ui/index.html               │
│  ├─ WndProc：WM_MOUSEACTIVATE → MA_NOACTIVATE                     │
│  ├─ WinEventHook：前台窗口漂移检测与还原                            │
│  └─ 光标锚定：touch_start / touch_end → SetCursorPos 还原           │
└────────────────────────────────────────────────────────────────────┘
```

**为什么前端由插件提供而不是本地文件？**
`file://` 协议下 `fetch`/WebSocket 的 CORS 与混合内容限制更麻烦，且外壳与插件的端口/版本需要一致。由插件托管 `ui/` 静态资源，前端与数据同源，`fetch('/api/icon/…')` 直接可用，天然规避 CORS。

---

## 3. 仓库结构与职责

```text
FF-Pilot/
├── README.md
├── docs/
├── CockpitBridge/                     # 模块 1：游戏内插件
│   ├── CockpitBridge.csproj           # Dalamud.NET.Sdk
│   ├── CockpitBridge.json             # 插件清单（Author/Name/Punchline/RepoUrl/ApplicableVersion）
│   ├── Plugin.cs                      # IDalamudPlugin 入口、服务注入、生命周期
│   ├── Configuration.cs               # IPluginConfiguration：端口、40 格绑定表、RowTargeting、推送频率
│   ├── Collectors/
│   │   ├── PartyCollector.cs
│   │   ├── GridCollector.cs            # 解析 8×5 绑定 → 槽位快照
│   │   └── SelfCollector.cs            # 自身/目标/焦点/LB
│   ├── Executors/
│   │   └── GameActionExecutor.cs      # 主线程执行 + 指令校验 + 去抖
│   ├── Server/
│   │   ├── LocalBridgeServer.cs       # 监听、路由、WS 生命周期
│   │   ├── SnapshotBroadcaster.cs     # 20Hz 节流 + 变化检测 + 序列化
│   │   └── IconExporter.cs            # 图标 → PNG + 缓存
│   ├── Dto/                           # 快照与指令的序列化模型（与 03 协议一一对应）
│   └── ui/                            # cockpit-ui 构建产物（MSBuild 目标自动拷贝）
│
├── CockpitShell/                      # 模块 2：无焦点外壳
│   ├── CockpitShell.csproj            # net10.0-windows, WebView2, PerMonitorV2 manifest
│   ├── Program.cs
│   ├── MainForm.cs                    # 副屏定位、WebView2 承载、Chrome 挂载
│   ├── FocusGuard.cs                  # 无焦点样式 + 前台还原
│   ├── CursorAnchor.cs                # 光标锚定
│   ├── ScreenLocator.cs               # 显示器选择与热插拔
│   └── NativeMethods.cs               # P/Invoke 集中地
│
└── cockpit-ui/                        # 模块 3：前端
    ├── package.json / tsconfig.json / vite.config.ts
    ├── index.html
    └── src/
        ├── main.ts                    # 引导、布局挂载
        ├── wsClient.ts                # 连接、重连、快照状态机
        ├── renderer/                  # PartyPanel / TelemetryPanel / HotbarPanel
        ├── audio/sfx.ts               # Web Audio 合成音
        ├── util/                      # 数值格式化、节流、命中测试
        └── styles/gundam-hud.css
```

构建顺序：`cockpit-ui` 先 `vite build`，产物拷入 `CockpitBridge/ui/`；插件编译时把 `ui/` 作为内容文件输出到插件目录。M1 阶段可先用 `vite dev` 直连插件，跳过打包。

---

## 4. 模块 1：`CockpitBridge`

### 4.1 项目与清单

```xml
<Project Sdk="Dalamud.NET.Sdk/14.0.0">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <Platforms>x64</Platforms>
    <Nullable>enable</Nullable>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
  </PropertyGroup>
</Project>
```

要点：

- 必须 `x64`，`AnyCPU` 无法加载；
- `Dalamud.NET.Sdk` 自动带上打包目标（`dalamudplugin` + zip），不要再手写旧的 `DalamudPackager` targets；
- SDK 版本需与目标 Dalamud API Level 对齐（见 §9 兼容矩阵）；
- `AllowUnsafeBlocks` 只对 `HotbarCollector` 生效，其余代码避免 `unsafe`。

`CockpitBridge.json` 需填 `ApplicableVersion`（如 `"7.3"` 或 `"any"`），`Tags` 里建议加 `"UI"`。开发期用 Dalamud 的"开发插件位置"（dev plugin path）直接指向 `bin/x64/Debug/`，避免反复打包。

### 4.2 注入服务

| 服务 | 用途 | 备注 |
| :--- | :--- | :--- |
| `IFramework` | 主线程调度、20Hz 采样节拍 | 采集与执行都只能在这里 |
| `IPartyList` | 队伍成员与队长索引 | 未组队时 `Length == 0` |
| `IObjectTable` | `SearchById(entityId)` → `IBattleChara` | 取护盾、位置、是否可见 |
| `ITargetManager` | `Target` / `FocusTarget` 读写 | 执行侧 |
| `IPlayerState` | 本地职业、等级 | ⚠ 若使用 API 15，确认 `IClientState.LocalPlayer` 的替代路径 |
| `ICondition` | `[ConditionFlag]`：战斗中、施法中、死亡、过场 | 决定是否推送与是否允许执行 |
| `IDataManager` | 状态效果 / 技能名称本地化与图标 ID | `Excel` 表查询 |
| `IChatGui` | 可选：执行结果反馈到聊天框（调试开关） | 仅调试期 |
| `IPluginLog` | 日志 | 生产期保持 `Information` 以下 |
| `ITextureProvider` / `ITextureReadbackProvider` | 图标取像素 | ⚠ 签名随版本变化，见 §4.5 |

### 4.3 采集

**采样节拍**：`IFramework.Update` 内用 `Stopwatch` 自节流到 50ms。**不要**用 `Task.Delay` 循环——它不在主线程，读游戏内存会崩。

**变化检测**：把快照序列化成结构体后做浅比较（`record` 的 `Equals` 或手写 hash），数值未变则不发；同时每 500ms 强制发一次心跳帧，保证前端能判断新鲜度。实测静止站街时流量接近 0，战斗中约 15–25 KB/s。

**`PartyCollector`**
- 遍历 `IPartyList`，每项取 `EntityId / Name / ClassJob / Level`；
- 通过 `IObjectTable.SearchById` 拿 `IBattleChara` 补 `CurrentHp / MaxHp / CurrentMp / MaxMp / IsDead`；
- 护盾：`IBattleChara` 若暴露 `ShieldValue`（百分比），直接取；否则走 FFXIVClientStructs `Character*` 读取 `ShieldPercentage`。⚠ 字段名需对照实际结构体；
- 状态效果：过滤 `StatusId == 0`，取 `Icon`（GameIcon）、`RemainingTime`、`Param`（层数）、`IsDebuff`（用 `StatusFlags` 或 Excel 判定）；
- **排序**：保持游戏内队伍顺序（1→8），不做任何按血量/职业重排——重排会让"第 3 行突然变成别人"而造成误点，这是刻意的取舍。

**`SelfCollector`**
- 职业简称、等级、`Target` / `FocusTarget` 的 `EntityId`；
- 极限技：读取 `PartyList` 之外的 LB 槽（`ActionManager` 或 UI 数据）。⚠ 若取不到数值，退化方案：只显示"可用 / 不可用"，由 LB 热键栏槽位的 `isUsable` 决定。

**`GridCollector`（unsafe）** — 签名已按本机 CS 7.58.1 核实

职责分两步：**先解绑定，再取槽位**。

1. **解绑定**：遍历配置里的 40 条 `(row, col) → (hotbarId, slotIndex)` 记录，未绑定的格子直接产出 `bound:false`；
2. **取槽位**：对已绑定的坐标读 `RaptureHotbarModule`，产出完整槽位快照。

槽位读取要点：

- `RaptureHotbarModule.Instance()` → `StandardHotbars`（`Span<Hotbar>`），索引 `0..9` 对应游戏热键栏 1–10；
- 每个槽位读 `HotbarSlot` 的**公开字段**：`CommandType`（`HotbarSlotType` 枚举）、`CommandId`、`IconId`、`ApparentActionId`、`UsesGeneralDragDropType`；
- **空槽**：直接读属性 `HotbarSlot.IsEmpty`；
- **图标**：直接读 `HotbarSlot.IconId`——**不需要自己查 Excel**。备用路径 `GetIconIdForSlot(slotType, actionId)`；
- **连击 / 变身替换**：槽位上的 `ApparentActionId` 已经是"当前实际生效的技能"（引擎自己算好的），无需调用 `GetAdjustedActionId`；后者留作交叉验证；
- **冷却**：
  - 槽位级（推荐，省事）：`GetSlotActionCooldownPercentage(int* outCooldownSecondsLeft, int a3)` → 剩余秒；
  - 精确级（帧精度）：`ActionManager.GetRecastGroupDetail(recastGroup) → RecastDetail*`，读 `IsActive / Elapsed / Total`（均为 float 秒）；
  - 充能层数：`GetApparentIconRecastCharges()`。
- **可用性**：`IsSlotUsable(slotType, actionId)`，射程另见 `IsSlotActionTargetInRange()`；
- **Proc 高亮**：`IsActionHighlighted(slotType, commandId)` —— 引擎原生判定，**不需要自己推连击状态**；
- **显示名**：`GetDisplayNameForSlot(slotType, actionId)`（仅 tooltip 需要，可省略）。

> 这一组接口的存在意味着 M2 的"图标 + CD + Proc + 充能"全部有官方原生来源，不需要任何启发式推导。

### 4.4 执行（`GameActionExecutor`）

铁律：**任何来自 WS 的指令都不得在网络线程直接操作游戏**。

```csharp
private async Task HandleCommand(CockpitCommand cmd)
{
    // 1) 校验（在调用方线程做，纯数据、无游戏对象）
    if (!Validate(cmd, out var reason)) { await SendAck(cmd, false, reason); return; }

    // 2) 切主线程执行
    var ok = await framework.RunOnFrameworkThread(() =>
    {
        if (!playerState.IsLoaded) return false;
        switch (cmd.Type)
        {
            case "target_member":     return TargetObject(cmd.EntityId);
            case "clear_target":      targetManager.Target = null; return true;
            case "target_focus":      targetManager.FocusTarget = targetManager.Target; return true;
            case "trigger_cell":        return TriggerCell(cmd.Row, cmd.Col);
            case "trigger_hotbar_slot": return TriggerHotbarSlot(cmd.HotbarId, cmd.SlotIndex);
            default: return false;
        }
    });

    await SendAck(cmd, ok, ok ? null : "exec_failed");
}
```

- `target_member`：`SearchById` 命中且非空 → 赋值；未命中返回 `not_found`。
- `trigger_hotbar_slot`：校验 `hotbarId ∈ [0,9]`、`slotIndex ∈ [0,11]`、槽位非空 → 通过热键栏模块触发该槽位。**不要** `UseAction`（会跳过宏/换装/物品）。
- **去抖**：同一 `(hotbarId, slotIndex)` 在 120ms 内重复到达时只执行一次（触摸抖动 + 连点保护），并回 `ack.ok = false, reason = "debounced"` 让前端闪红。
- **施法中**：`ICondition[ConditionFlag.Casting]` 为真时是否拒绝？**不拒绝**——交给游戏自己的施法队列处理，否则与原生手感不一致。

### 4.5 图标服务（`IconExporter`）

1. 主线程 `ITextureProvider.GetFromGameIcon(new GameIconLookup(iconId))` → `ISharedImmediateTexture`；
2. 取 `IDalamudTextureWrap`，调用 `ITextureReadbackProvider.GetRawImageAsync(wrap, ...)` → `(RawImageSpecification, byte[])`（RGBA）；
3. **编码交给 Dalamud**：启动时 `GetSupportedImageEncoderInfos()` 挑出 `Extensions` 含 `png` 的 `IBitmapCodecInfo`，拿到它的 `ContainerGuid`，然后 `SaveToFileAsync(wrap, pngCodec.ContainerGuid, path, ...)` 直接落盘 PNG。**不引入 ImageSharp / SkiaSharp**（少两个依赖、少一次 native 加载）；
4. 写 `%TEMP%\MS-HUD\icons\{iconId}.png`，内存字典缓存 `iconId → byte[]`；
5. HTTP 响应 `Content-Type: image/png`、`Cache-Control: public, max-age=86400`、支持 `ETag`。

**降级路径（重要）**：若 readback 在当前版本不可用，不要卡在这里——
**方案 B**：插件启动时按需从 `ITextureProvider` 之外的渠道拿图标不可行时，改由配置项决定：允许前端直接请求在线图标源，由**插件代理**（不是浏览器直连）拉取一次并永久落盘缓存，之后完全离线。这样只牺牲首次加载的一次网络请求，长期无依赖。是否启用由 `Configuration.AllowOnlineIconFallback` 控制，默认关闭。

### 4.6 生命周期与异常

- `Plugin` 构造：读配置 → 起 WS/HTTP → 注册 `IFramework.Update` → 注册 `/xlplugins` 命令开关 HUD；
- `Dispose`：先停监听、取消订阅、再释放服务，顺序不能乱（否则 Dalamud 报"dispose 时仍在更新"）；
- 全局兜底：`IFramework.Update` 回调内包 `try/catch`，只记录日志并**停止本轮采集**，绝不让异常冒泡进游戏主循环；
- 端口占用：从 37990 起顺序探测到 37999，成功者的端口写入插件配置目录 `port.txt`。

---

## 5. 模块 2：`CockpitShell`

防夺焦的完整方案见 [04-focusless-shell.md](04-focusless-shell.md)，此处只列工程约束：

- `net10.0-windows`，`UseWindowsForms`，`UseWPF=false`；
- 清单中声明 `dpiAwareness = PerMonitorV2`，所有坐标用**物理像素**换算（`Screen.Bounds` 已是物理像素，但 WebView2 内部逻辑像素需除以缩放比）；
- WebView2 需在 `Program.Main` 里设置 `CoreWebView2Environment`，`AdditionalBrowserArguments` 至少包含 `--disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows`（避免窗口被判"遮挡"后降频，导致 CD 倒计时卡顿）；
- 关闭所有会引入焦点的默认能力：`AreDefaultContextMenusEnabled=false`、`IsStatusBarEnabled=false`、`AreDevToolsEnabled`（仅在 `--debug` 时开）、`IsZoomControlEnabled=false`、`IsSwipeNavigationEnabled=false`、`AllowExternalDrop=false`；
- 前端与外壳的桥接只走 `window.chrome.webview.postMessage`（`touch_start` / `touch_end` / `resize`），**不要**注入 `AddHostObjectToScript`（会引入额外进程间焦点行为）。

---

## 6. 模块 3：`cockpit-ui`

### 6.1 渲染模型

```ts
type SlotRef = { hotbarId: number; slotIndex: number };

// 每格只创建一次
class SlotView {
  el: HTMLDivElement;
  cdArc: SVGPathElement;
  cdText: HTMLSpanElement;
  lastKey = '';
  update(s: SlotSnapshot) {
    const key = `${s.iconId}|${s.cooldownRemaining.toFixed(1)}|${s.charges}|${s.isProc}|${s.isUsable}`;
    if (key === this.lastKey) return;   // 未变化直接跳过（主要性能来源）
    this.lastKey = key;
    /* …只改必要的属性… */
  }
}
```

**性能预算**：单帧 DOM 写入 ≤ 200 次属性变更，单帧 JS ≤ 2ms（10.5 寸低端屏常配低功耗主机，按 60fps 的一半余量设计）。

### 6.2 连接与重连

- `wsClient` 状态机：`connecting → open → stale → lost → connecting…`；
- 重连退避：250ms / 500ms / 1s / 2s / 4s，上限 4s，无限重试；
- 断线期间**保留最后一帧数据**并降低不透明度，不清空界面（清空会造成"队友全消失"的惊吓）；
- 每次重连成功发一次 `hello`，携带前端版本，服务端版本不匹配时回 `version_mismatch` 并展示提示条。

### 6.3 输入

- 全部可交互元素用 `<div role="button">`，**禁止** `<button>` / `<input>` / `[tabindex]`（见 04 文档：任何可获焦元素都会提高 Chromium 请求焦点的概率）；
- 统一监听 `pointerdown`（`touch-action: manipulation`），不使用 `click`；
- 命中测试用 `elementFromPoint` 或事件委托到舱容器 + `closest('[data-slot]')`，避免 15 个独立监听器；
- 全局 `user-select: none`、`-webkit-touch-callout: none`、禁用长按手势与双击缩放（`<meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no">`）。

---

## 7. 配置与部署

| 项 | 位置 | 说明 |
| :--- | :--- | :--- |
| 插件配置 | `%APPDATA%\XIVLauncherCN\pluginConfigs\CockpitBridge\…`（CN 启动器） | 端口、**40 格绑定表 `GridBindings`**、`RowTargeting` 开关、推送频率、在线图标回退开关 |
| 运行期端口 | 插件配置目录 `port.txt` | 外壳与前端读取 |
| 图标缓存 | `%TEMP%\MS-HUD\icons` | 可安全删除，自动重建 |
| 前端日志 | 外壳 `--debug` 时开 DevTools | 生产环境不落盘 |
| 插件日志 | Dalamud 日志 | 默认 `Info` 以下 |

**启动顺序**：先开游戏与插件 → 再开 `CockpitShell.exe`。外壳启动时若读不到 `port.txt` 或端口不通，显示 `WAITING FOR BRIDGE` 并每 1s 重试（而不是直接退出）。

---

## 8. 性能与资源预算

| 指标 | 预算 | 备注 |
| :--- | :--- | :--- |
| 插件主线程占用 | ≤ 0.3 ms / 帧 | 20Hz 采样，非每帧 |
| 快照体积 | ≤ 25 KB / 帧（战斗中） | 8 人 + 40 格（未绑定格子只发 `bound:false`，体积很小） |
| 带宽 | ≤ 30 KB/s | 回环，无实际成本，但影响序列化 CPU |
| 外壳 CPU | ≤ 3%（空闲）/ ≤ 10%（交互） | 含 WebView2 |
| 内存 | 插件 ≤ 80 MB，外壳 ≤ 250 MB | WebView2 占大头 |
| 触控 → 游戏动作延迟 | ≤ 40 ms | 采样 50ms 周期是主要延迟来源；执行路径不额外排队 |
| 前台切换次数 | **0** | M3 硬性验收 |

---

## 9. 兼容矩阵与待核实项

| 组件 | 实测版本（2026-12-10） | 状态 |
| :--- | :--- | :--- |
| Windows | 11 build 26300 | ✅ |
| .NET 运行时 | 6.0.36 / 8.0.21 / **10.0.8** + WindowsDesktop 10.0.8 | ✅ |
| **.NET SDK** | **10.0.405** | ✅ 已验证可编译插件与外壳 |
| **Node.js** | **26.15.0 / npm 11.21.3** | ✅ |
| Dalamud | **15.0.4.2（API Level 15）** | ✅ 用 `Dalamud.NET.Sdk` 15.x |
| FFXIVClientStructs | **7.58.1.9614** | ✅ |
| 游戏 | `D:\FF14\game`，ver `2026.11.25` | ✅ |
| WebView2 Runtime | **158.0.4370.61** | ✅ 无需用户再装 |

**待核实清单（M0 已完成，见 [07-m0-findings.md](07-m0-findings.md)）**

| # | 问题 | 结论 |
| :-- | :--- | :--- |
| 1 | Dalamud API Level / SDK 版本 | **API 15 / Dalamud 15.0.4.2** |
| 2 | 本地玩家入口 | **`IObjectTable.LocalPlayer`**；`IPlayerState` 提供职业/等级 |
| 3 | 护盾百分比 | **`Character.ShieldValue`（byte，即 0–100）** |
| 4 | 图标导出 | **`GetFromGameIcon` → `GetRawImageAsync` → `SaveToFileAsync(wrap, pngCodec.ContainerGuid, path)`**，无需第三方图像库 |
| 5 | 冷却查询 | **`ActionManager.GetRecastGroupDetail(int) → RecastDetail{IsActive,Elapsed,Total}`**，槽位级用 `GetSlotActionCooldownPercentage` |
| 6 | 热键栏触发入口 | **`RaptureHotbarModule.ExecuteSlotById(uint hotbarId, uint slotId)`** |
| 7 | 副屏参数 | **1920×720，16:6，独立触摸屏，位于主屏下方** |

---

## 10. 开发与调试

```powershell
# 0) 前置：本机是 XIVLauncherCN，必须让 Dalamud.NET.Sdk 找到 dev 目录
$env:DALAMUD_HOME = "$env:APPDATA\XIVLauncherCN\addon\Hooks\dev"
#    （M1 的 csproj 已内置该回退逻辑，通常无需手动设）

# 1) 前端（Node 不在 PATH 时用绝对路径，且必须用 npm.cmd，npm.ps1 会被执行策略拦）
$env:PATH = "C:\Program Files\nodejs;$env:PATH"
cd cockpit-ui; & npm.cmd i; & npm.cmd run dev -- --host 127.0.0.1 --port 5173

# 2) 插件
cd CockpitBridge; dotnet build -c Debug

# 3) 外壳
cd CockpitShell; dotnet run -c Debug -- --screen=2 --debug
```

调试手段：
- 协议：直接 `wscat` / 浏览器 console 连 `ws://127.0.0.1:37990/ws` 看原始帧；
- 焦点问题：`--debug` 下外壳打印每次前台窗口变化的 `HWND` + 类名（见 04 文档验收脚本）；
- 数据正确性：先用纯文本 JSON 调试页（`/ui/debug.html`）核对字段，再上视觉层。
