# 07 · M0 实测结论（本机事实清单）

**执行日期**：2026-12-10
**方法**：`tools/Inspect-DalamudApi.ps1`（读本机已安装程序集的元数据）+ 系统 API 枚举
**结论**：M0 的 7 条待核实项中 **5 条已由实测确认**，2 条需在游戏内确认。本文档取代 `02-engineering.md` §9 的假设。

---

## 1. 环境实测

| 项 | 实测值 | 状态 |
| :--- | :--- | :--- |
| 操作系统 | Windows NT 10.0.**26300**（Windows 11） | ✅ |
| 启动器 | **XIVLauncherCN 6.8.1**（便携版，`C:\Users\rongz\Downloads\XIVLauncherCN-win-Portable`） | ✅ |
| 配置目录 | `%APPDATA%\XIVLauncherCN` | ✅ |
| 游戏 | `D:\FF14\game\ffxiv_dx11.exe`，`ffxivgame.ver` = `2026.11.25.0000.0000` | ✅ |
| Dalamud | **15.0.4.2**（API Level **15**），位于 `addon\Hooks\15.0.4.2` | ✅ |
| FFXIVClientStructs | **7.58.1.9614**（随 Dalamud 分发） | ✅ |
| 已装插件 | 仅 `DcTraveler` | ✅ |
| ReShade | 有（`game\dxgi.dll`）→ 与 WebView2 无冲突，但与 Dalamud 注入顺序相关 | ⚠ 记录 |
| WebView2 Runtime | **158.0.4370.61**（已装，无需用户再装） | ✅ |
| .NET 运行时 | 6.0.36 / 8.0.21 / **10.0.8** + WindowsDesktop 10.0.8 | ✅ |
| **.NET SDK** | **10.0.405**（2026-12-10 补装） | ✅ |
| **Node.js / npm** | **Node 26.15.0 / npm 11.21.3**（补装；registry = npmjs.org） | ✅ |
| Dalamud.NET.Sdk | **15.0.0**（NuGet 上的最新版，与 API 15 对应） | ✅ |
| Microsoft.Web.WebView2 | **1.0.4370.26**（NuGet 解析结果） | ✅ |

> 工具链已全部就位，且已用两个冒烟工程验证过编译（见 §1.2）。M1 不再有环境阻塞。

### 1.1 显示器与触摸（关键，直接影响 04 文档）

| 显示器 | 分辨率（逻辑） | 位置 | 说明 |
| :--- | :--- | :--- | :--- |
| `\\.\DISPLAY1`（主） | **1280 × 800** | (0, 0) | 笔记本内屏，物理 **2560×1600**，缩放 **200%**（GPU 报告 2560×1600） |
| `\\.\DISPLAY2`（副） | **1920 × 720** | (1600, 1600) | 下方横置，**正好 16:6**，与设计基准一致 |

- 面板识别：`TMA / TL134ADXP03`（13.4" 内屏）、`GRA / 12.3FHD`（12.3" 外接）；
- 显卡：AMD Radeon 8060S（Strix Halo 级 APU）；
- **触摸**：`SM_DIGITIZER = 197`（支持触摸 + 多点）、`SM_MAXIMUMTOUCHES = 15`，设备管理器中有 **两个**「符合 HID 标准的触摸屏」→ **主副屏都可触摸**。

**影响 1**：视口基准从 `1920×600` 修正为 **`1920×720`**（16:6 成立）。
**影响 2**：副屏是独立触摸设备，但 Windows 仍会把触点映射为鼠标位置 → [04 文档](04-focusless-shell.md) 的光标锚定是**必需项**，不是可选优化。
**影响 3**：两台设备都是触摸屏，方案 B（宿主层命中测试）的收益更高：WebView2 完全不接输入，规避 Chromium 焦点路径。

### 1.2 工具链验证（冒烟测试，2026-12-10）

两个一次性工程实测，结论：**插件与外壳都能编译**。

| 冒烟工程 | 内容 | 结果 |
| :--- | :--- | :--- |
| `dalamud-smoke` | `Dalamud.NET.Sdk/15.0.0` + 最小 `IDalamudPlugin` | 编译**成功**（`SmokePlugin.dll`），打包阶段因清单缺字段报错（预期内） |
| `shell-smoke` | `net10.0-windows` + `UseWindowsForms` + `Microsoft.Web.WebView2` + PerMonitorV2 清单 | 编译**成功**（`ShellSmoke.dll`），1 条无害警告 |

**踩到的 4 个坑（已记录，避免重复）**

1. **`DALAMUD_HOME` 必须设**：`Dalamud.NET.Sdk` 默认找 `%APPDATA%\XIVLauncher\addon\Hooks\dev\`，但本机是 **XIVLauncherCN**，实际路径为 `%APPDATA%\XIVLauncherCN\addon\Hooks\dev\`。不设就对不上，报 `Dalamud installation not found`。
   解决：`DALAMUD_HOME=<...>\XIVLauncherCN\addon\Hooks\dev`（SDK 支持该环境变量），或在 csproj 里覆盖 `<DalamudLibPath>`（对 CN 用户更友好的做法，M1 采用后者 + 存在性判断）。
2. **清单字段是硬要求**：`DalamudPackager 15.0.0` 要求 manifest 里有 `Name` / `Author` / `Description` / `Punchline`，缺一个就 `error : xxx is required`。
3. **`npm` 不能直接调用**：脚本执行策略禁止 `npm.ps1`，必须用 **`npm.cmd`**（`& "C:\Program Files\nodejs\npm.cmd" ...`）。本会话新建进程也不会自动继承 PATH，需显式加 `C:\Program Files\nodejs`。
4. **SDK 已自带一批默认值**：`TargetFramework=net10.0-windows`、`LangVersion=14.0`、`PlatformTarget=x64`、`Nullable=enable`、`AllowUnsafeBlocks=true` 都由 `Dalamud.NET.Sdk` 设好，csproj 里不用重复写。

此外 `Dalamud.NET.Sdk` 默认引用（`Private=false`，不随插件分发）：`Dalamud`、`Dalamud.Bindings.ImGui/ImPlot/ImGuizmo`、`FFXIVClientStructs`、`InteropGenerator.Runtime`、`Newtonsoft.Json`、`Lumina`、`Lumina.Excel`、`Serilog`、`Microsoft.Extensions.ObjectPool` → **JSON 可用 Newtonsoft，无需额外引包**。

---

## 2. API 事实（已核实，可直接编码）

> 以下签名摘自本机 `Dalamud.dll 15.0.4.2` 与 `FFXIVClientStructs.dll 7.58.1.9614` 的元数据，非文档推测。

### 2.1 服务与状态

| 事实 | 签名 | 影响 |
| :--- | :--- | :--- |
| 本地玩家在 `IObjectTable` 上 | `IObjectTable.LocalPlayer` → `IPlayerCharacter` | 设计文档的判断正确：`IClientState` 无 `LocalPlayer`，用 `IObjectTable.LocalPlayer` |
| 玩家静态信息 | `IPlayerState`：`IsLoaded / CharacterName / EntityId(uint) / ContentId(ulong) / ClassJob(RowRef) / Level(short) / IsLoaded` | 职业与等级从 `IPlayerState` 取，**不要**从 `IClientState` 取 |
| 目标读写 | `ITargetManager.Target / FocusTarget / MouseOverTarget / SoftTarget / PreviousTarget`（均可写） | `clear_target` = `Target = null`；`target_focus` = `FocusTarget = Target` |
| 队伍 | `IPartyList`：`Length(int) / PartyLeaderIndex(uint) / IsAlliance / Item[int]（indexer）` | 未组队 `Length == 0`，与设计一致 |
| 队员 | `IPartyMember`：`EntityId(**uint32**) / ObjectId / ContentId / Name(SeString) / ClassJob(RowRef) / Level(**byte**) / CurrentHP(**uint32**) / MaxHP / CurrentMP(**uint16**) / MaxMP / Statuses(StatusList) / GameObject / Position(intPtr/Vector3) / World / Territory` | ⚠ **`EntityId` 是 uint32，不是 uint64** → 协议字段类型要改 |
| 敌人/队友对象查找 | `IObjectTable.SearchByEntityId(uint32)` / `SearchById(uint64)` | 用 `SearchByEntityId` |
| 状态效果 | `IStatus`：`StatusId(uint) / GameData(RowRef<Status>) / Param(uint16, 层数) / RemainingTime(float) / SourceId / SourceObject` | ✅ 设计可用；**没有 `IsDebuff`**，需从 `Status` 表判定（见 §4 待办） |
| 状态列表 | `StatusList`：`Length / Item[int] / GetEnumerator()` | 遍历前先判 `Length`，避免访问空槽 |

### 2.2 热键栏与冷却（M2 的全部难点，已解决）

| 事实 | 签名 | 影响 |
| :--- | :--- | :--- |
| 触发槽位 | `RaptureHotbarModule.ExecuteSlotById(uint hotbarId, uint slotId) → byte` | **这就是执行入口**，兼容宏/换装/物品。`hotbarId` 0 基 |
| 备用触发 | `ExecuteSlot(HotbarSlot* slot) → byte` | 已知槽位指针时用 |
| 热键栏容器 | `RaptureHotbarModule.StandardHotbars → Span<Hotbar>` | 索引 0–9 对应游戏热键栏 1–10 |
| 槽位字段 | `HotbarSlot`：`CommandId(uint32) / CommandType(HotbarSlotType) / **IconId(uint32)** / ApparentActionId / OriginalApparentActionId / ApparentSlotType / IsLoaded / CostValue / CostType` | **图标直接读 `IconId`，不需要自己查 Excel**；`ApparentActionId` 就是连击替换后的 ID |
| 空槽 | `HotbarSlot.IsEmpty`（属性） | 不需要自己判 `CommandId == 0` |
| 可用性 | `HotbarSlot.IsSlotUsable(slotType, actionId)`、`IsSlotActionTargetInRange()` | → 协议 `isUsable` |
| **Proc 高亮** | `HotbarSlot.IsActionHighlighted(slotType, commandId)` | → 协议 `isProc`，**不用自己推连击状态** |
| **充能层数** | `HotbarSlot.GetApparentIconRecastCharges()` | → 协议 `charges` |
| **剩余冷却秒** | `HotbarSlot.GetSlotActionCooldownPercentage(int* outCooldownSecondsLeft, int a3)` | → 协议 `cooldownRemaining`（注意是 `int` 秒，精度 1s，见 §4） |
| 冷却组详情 | `ActionManager.GetRecastGroupDetail(int recastGroup) → RecastDetail*`；`RecastDetail { IsActive(bool), ActionId(uint), Elapsed(float), Total(float) }` | 帧级精度的 CD 走这里（`Elapsed/Total` 是 float 秒） |
| 连击替换 | `ActionManager.GetAdjustedActionId(uint actionId) → uint` | 已由 `ApparentActionId` 覆盖，二者可交叉验证 |
| 图标 ID 反查 | `HotbarSlot.GetIconIdForSlot(slotType, actionId)`、`GetDisplayNameForSlot(...)`、`GetCostTextForSlot(...)` | 备用路径 |

> **重要简化**：原设计里"自己查 Excel 算图标 ID"这一步**整个不需要**——槽位自带 `IconId` 与 `ApparentActionId`。M2 的工作量因此下降。

### 2.3 护盾与图标导出

| 事实 | 签名 | 影响 |
| :--- | :--- | :--- |
| 护盾 | `FFXIVClientStructs...Character.ShieldValue`（**byte**，即百分比）；`BattleChara` / `CharacterData` 同名 | ✅ 设计可行：`ShieldValue` 直接就是 0–100 |
| 取纹理 | `ITextureProvider.GetFromGameIcon(GameIconLookup) → ISharedImmediateTexture` | ✅ |
| 取像素 | `ITextureReadbackProvider.GetRawImageAsync(wrap, ...) → Task<(RawImageSpecification, byte[])>` | ✅ |
| **直接存 PNG** | `ITextureReadbackProvider.SaveToFileAsync(wrap, **Guid containerGuid**, string path, ...)` + `GetSupportedImageEncoderInfos() → IEnumerable<IBitmapCodecInfo{ Name, ContainerGuid, Extensions, MimeTypes }>` | 🔥 **不需要 ImageSharp/SkiaSharp**：从编码器列表里挑 PNG 的 `ContainerGuid`，让 Dalamud 自己编码落盘 |

### 2.4 线程

`IFramework.RunOnFrameworkThread(...)` 存在（`Dalamud.Plugin.Services.IFramework`），与设计一致：**所有读写游戏状态的操作必须经它**。

---

## 2.5 运行时实测（M1 真机验证，2026-12-10）

插件在真机加载成功，以下为实测结果：

| 测试 | 结果 |
| :--- | :--- |
| WebSocket 握手 + `hello` | ✅ `apiLevel=15, inGame=true, grid=8×6, rowTargeting=false` |
| `state_snapshot` 20Hz | ✅ 玩家名/等级/HP/职业全部正确 |
| `target_member` | ✅ `ack ok=true`，随后快照 `targetEntityId` 同步变化 |
| 连点同一目标 10 次 | ✅ 10 次全部 `ok`，无丢帧、无异常 |
| `clear_target` | ✅ `targetEntityId` 归 0 |
| `GET /ui/debug.html` | ✅ 200，6774 字节 |
| `GET /api/status` | ✅ `{"ok":true,"port":37990,"clients":0}` |

### 只有真机才会暴露的 4 个坑（已全部修掉）

1. **v15 线程护栏：`Not on main thread!`**
   不只是写目标要切线程——`IObjectTable.SearchByEntityId(...)` 这类**读**操作同样必须在 framework 线程。
   正确做法：把「查对象 + 判定 + 执行」整段都塞进 `RunOnFrameworkThread(() => ...)`，而不是在外层先校验再进去。

2. **Dalamud 以字节流加载插件 → `Assembly.Location` 为空字符串**
   于是 `Path.GetDirectoryName(Assembly.Location)` 得到空串，`Path.Combine("", "ui")` = `"ui"`，静态资源永远 404。
   正确入口：**`IDalamudPluginInterface.AssemblyLocation`（`FileInfo`）**，取 `.DirectoryName`。

3. **`AppContext.BaseDirectory` 是 FFXIV.exe 的目录**，不是插件目录（第一版就是这么 404 的）。

4. **本地插件的安装布局与清单字段**
   ```
   installedPlugins\<InternalName>\<AssemblyVersion>\
       <AssemblyName>.dll / .deps.json / <InternalName>.json
   ```
   清单必须含 `InternalName` / `AssemblyVersion` / `DalamudApiLevel`。
   另外：`InstalledFromUrl` 写 `"OFFICIAL"` 而官方源里没有这个 InternalName 时，Dalamud 会把插件显示为**「已弃用」红叉**（虽然仍可运行）。本地插件应写 `InstalledFromUrl: null` + `IsThirdParty: true`。

### 一条待澄清的观察

在 `/xlsettings` 的「开发版插件位置」里填 `D:\FF高达\CockpitBridge\bin\Debug` 时，UI 报「不是潜在的 Dev 插件的有效路径」。换成纯英文路径未再尝试——最终采用**本地插件目录安装**方式绕过。**未确认**是否与中文路径有关，此处只记录现象，不作为结论。

### 数据层面的两个"非 bug"

- 生产/采集职业 **MP = 0** 是正常的（无 MP 资源）；
- 未组队时 `party` 只有 1 行且 `inParty=false`，是设计内的回退行为；
- 职业映射已补齐 8–18（CRP/BSM/ARM/GSM/LTW/WVR/ALC/CUL、MIN/BTN/FSH），角色标注为 `CRAFTER` / `GATHERER`。

### M1 尚未验证的部分

- 多人队伍（8 行真实数据）——需要进本或组队；
- 断线降级（关游戏 → `lost`）；
- 浏览器端 `debug.html` 的实际交互（未在浏览器里点过，仅验证 HTTP 200）。

---

### 2.6 崩溃复盘：`HotbarSlot` 成员函数不可调用（2026-12-10 16:54）

**现象**：M2 首次绑定 2 个格子后，插件在解析网格时让客户端**直接崩溃**（不是抛异常）。

**崩溃记录**（`dalamud_appcrash_20261210_165403_679_16408.log`）：

```
Unhandled native exception at ffxiv_dx11.exe+8F1EE3   Code: C0000005
Call Stack
  [0] ffxiv_dx11.exe+8F1EE3
  [1] FFXIVClientStructs...RaptureHotbarModule+HotbarSlot.GetApparentIconRecastCharges()
  [2] CockpitBridge.Collectors.GridCollector.FillSlot(...)
  [3] CockpitBridge.Collectors.GridCollector.Collect(...)
  [4] CockpitBridge.Server.SnapshotBroadcaster.OnFrameworkUpdate()
```

**结论**：`HotbarSlot` 的成员函数在 CS 7.58 下从插件上下文调用会解引用无效指针：

| 方法 | 结果 |
| :--- | :--- |
| `GetApparentIconRecastCharges()` | ❌ 崩溃（已实测复现） |
| `GetSlotActionCooldownPercentage(int*, int)` | ❌ 未单独复现，按同类风险移除 |
| `IsSlotUsable(type, id)` | ❌ 同上，移除 |
| `IsActionHighlighted(type, id)` | ❌ 同上，移除 |

**关键教训**：**原生 AV 不会被 C# `try/catch` 捕获**——`catch (Exception)` 对访问冲突完全无效，进程照样死。所以"每个调用包一层 try"是错误的防御思路，唯一可靠的防御是**不调用**。

**处理**：M2 v1 只读公开字段（纯内存读，安全）：

```csharp
cell.IsEmpty = slot->IsEmpty;          // 字段
cell.IconId  = slot->IconId;           // 字段
cell.Kind    = MapKind(slot->CommandType);
cell.ActionId = slot->ApparentActionId != 0 ? slot->ApparentActionId : slot->CommandId;
```

`cooldownRemaining / charges / isProc / isUsable` 暂固定为默认值，后续改走 `ActionManager.GetRecastGroupDetail`（拿指针读 `Elapsed/Total` 字段，不做成员函数调用）并**逐个灰度验证**。

**通用规则（写进 02 文档）**：对 FFXIVClientStructs 的使用要区分两级风险——
- **读字段**：安全，可直接用；
- **调成员函数**：必须逐个验证，且要有"崩了能立刻回滚"的部署方式。

---

### 2.7 光标锚定：触摸时机的坑（2026-12-10）

**现象**：外壳里点副屏，鼠标仍被拽到副屏，锚定看起来没生效（`SetCursorPos` 明明返回 `True`）。

**根因**：Windows 在**投递 `pointerdown` 之前**就已经把系统光标移到了触点。所以
「在 `touch_start` 里 `GetCursorPos` 保存位置」保存到的是**副屏坐标**，抬手后弹回原地 = 什么都没发生。

**解法**：
- 外壳每 **30ms** 采样一次光标，**只缓存落在主屏（`Screen.PrimaryScreen.Bounds`）内的坐标**；
- `touch_start` 不做任何记录，`touch_end` 用缓存点 `SetCursorPos`；
- 仅在「铺在非主屏」时启用，窗口化调试模式下关闭，避免和正常用鼠标打架。

**验证**（`%TEMP%\cockpitshell.log`）：

```
17:34:34 touch_start
17:34:34 touch_end -> SetCursorPos(1170,792) ok=True
17:34:37 touch_end -> SetCursorPos(1204,755) ok=True   （连点 5 次全部 ok）
```

复查 `GetCursorPos` → (260, 702)，仍在主屏。

**教训**：涉及「系统副作用」的功能，**副作用的时间点往往早于事件回调**；要记录"变化前"的状态，只能持续采样，不能等到事件里再读。

---

### 2.8 占星：卡牌效果动作 ≠ 出卡动作（2026-12-10）

**现象**：对卡片调用 `UseAction(ActionType.Action, 4403, target, ...)`，游戏回「当前职业无法使用」。

**根因**：`太阳神之衡`（4403）这类是**卡牌效果动作**，玩家不能直接施放；真正的入口是**出卡 I / II / III 与小奥秘卡**：

| 用途 | Action ID | 图标 |
| :--- | :--- | :--- |
| 出卡 I | **37019** | 3116 |
| 出卡 II | **37020** | 3117 |
| 出卡 III | **37021** | 3118 |
| 小奥秘卡 | **37022** | 3119 |
| 星极抽卡 | 37017 | 3564 |
| 灵极抽卡 | 37018 | 3565 |

**注意**：`小奥秘卡` 在 Action 表里有三条历史版本（7443 / 10027 / 37022），必须取 **id 最大**的那条才是当前版本。

**做法**：卡面图标取卡牌效果条目（那是卡脸），点击施放取 `出卡 I/II/III`；两者用同一次 Action 表扫描一次性收集。

**通用教训**：FF14 里「效果动作」和「可施放入口」经常是两个 ID。凡是"点了没反应 / 提示当前职业无法使用"，先怀疑 ID 层级错了，用 `probe_actions` 按名字搜一遍再定。

---

## 3. 文档需要同步修改的点（已执行）

| 位置 | 原假设 | 实测后 |
| :--- | :--- | :--- |
| 01 §3 视口 | `1920×600` | **`1920×720`** |
| 01 §3 副屏 | "10.5 寸，需实测" | **12.3" 外接，1920×720，位于主屏下方** |
| 03 `player.entityId` / `party[].entityId` / `targetEntityId` | `uint64` | **`uint32`** |
| 02 §4.5 图标 | ImageSharp 编码 | **Dalamud 内置编码器（`IBitmapCodecInfo.ContainerGuid`）** |
| 02 §4.3 热键栏 | 自己查 Excel 图标 + 推连击 | **`IconId` / `ApparentActionId` / `IsActionHighlighted`** |
| 02 §9 待核实清单 | 7 条假设 | **5 条已核实**，见本文档 |

---

## 4. 仍待确认（需要你，或 M1 运行时观测）

| # | 问题 | 为什么需要 | 怎么确认 |
| :-- | :--- | :--- | :--- |
| Q1 | 副屏的 DPI 缩放是多少？ | 决定 `SetCursorPos` 与坐标换算是否需要额外处理 | 显示设置 → 副屏「缩放」；或跑一次 `GetDpiForMonitor` |
| Q2 | 副屏触控时，鼠标指针是否真的会移动？ | 若驱动把触点当笔而非鼠标，光标锚定可省一半工作 | 打开「鼠标设置」看光标，点一次副屏，观察是否跳过去 |
| Q3 | ~~热键栏打算镜像哪几条~~ → **已定：不按热键栏镜像，改为 8×6 = 48 格自由绑定**（每格绑「热键栏 N 第 M 格」，行对齐队友） | 已确定 | 已决 |
| Q4 | 游戏用全屏独占还是无边框窗口？ | 独占全屏下副屏点击可能引起 DWM 模式切换 | 系统设置 → 画面设置 |
| Q5 | 是否使用右键调视角？ | 直接决定 `ClipCursor` 失效场景是否会命中 | 自己操作习惯 |

**这几条不影响 M1 开工**（M1 不碰副屏与光标），只影响 M3 的实现细节。

---

## 5. 下一动作

1. ~~环境准备~~ → **已完成**：.NET SDK 10.0.405、Node 26.15.0、`Dalamud.NET.Sdk 15.0.0`、WebView2 包全部验证可编译；
2. 回复 **Q3（镜像哪几条热键栏）**，我据此把 `Configuration` 默认值写死；
3. 我出 M1 骨架：`CockpitBridge.csproj`（内置 CN 启动器的 `DalamudLibPath` 兼容）+ 清单 + `Plugin.cs` + `PartyCollector` + `SelfCollector` + `LocalBridgeServer` + `ui/debug.html`。
