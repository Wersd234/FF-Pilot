# 08 · 待办与已知限制（Backlog）

> 记录"先不做但必须记得"的事项。每条都写明**为什么没做**和**做的时候要注意什么**，避免下次重新推理一遍。

---

## A. 打包与分发（优先级：中）

**现状**：`CockpitShell` 只有 `bin\Debug` 的开发版，拿到另一台机器需要整目录拷贝，且必须已安装 **.NET 10 桌面运行时**（否则双击无反应）。

**两个方案**

| 方案 | 命令 | 体积 | 代价 |
| :--- | :--- | :--- | :--- |
| 自包含单文件 | `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true` | ~70–90 MB | 双击即用，无需运行时 |
| 依赖运行时 | `dotnet publish -c Release -r win-x64 --self-contained false` | ~1 MB | 目标机需装 .NET 10 Desktop Runtime |

**推荐**：自包含。这是个人自用工具，体积不敏感，**"双击就能跑"** 的价值远大于 80 MB。

**注意**
- WebView2 **不在** self-contained 里，目标机仍需 Edge WebView2 Runtime（Win10/11 通常自带；没有时要提示下载）。
- 插件侧（`CockpitBridge`）不能自包含，它由 Dalamud 加载，必须用 SDK 打包出的 `dalamudplugin` 产物。
- 发布后要再验一次：换机器 → 首启动是否能自动选屏、探端口（见 `ShellSettings`）。

---

## B. 冷却 / 充能 / Proc（优先级：中高）

| 项 | 状态 | 说明 |
| :--- | :--- | :--- |
| CD 倒计时 | 🟡 代码已就绪 | `ActionManager.Cooldowns` 的**字段级**读取已验证不崩（探针返回过 1 条活跃记录），但**还没在真实技能冷却中看到格子显示**。需要一次「按 Sprint → 看格子」的验证 |
| 充能层数 | 🔴 不可用 | 官方入口 `GetApparentIconRecastCharges()` 会**崩客户端**（见 [07 §2.6](07-m0-findings.md)），需找纯字段替代（如按 `Cooldowns` 里同一 action 的多条记录推断） |
| Proc 高亮 | 🔴 不可用 | 同理，`IsActionHighlighted()` 已移除，暂无安全替代 |

**铁律**：CS 的**成员函数**和**字段读取**是两级风险；前者必须逐个灰度验证，且要能立刻回滚（崩溃 = 玩家掉线）。

---

## C. 数据完整性（优先级：中）

| 项 | 现状 | 补法 |
| :--- | :--- | :--- |
| `IsDebuff` | 恒为 `false` | 用 `Status` 表的 `StatusCategory` 或 `Flags` 判定（需先确认哪个字段可靠） |
| 极限技（LB） | 字段留空 | `player.limitBreak` 未实现，中舱的 LB 三段条因此空着 |
| 充能技能的 `maxCharges` | 恒等于 `charges` | 同上，等安全 API |
| 队伍 `isInRange` | 恒为 `true` | 需要距离计算（`IObjectTable` + 自身位置） |

---

## D. 外壳与多屏（优先级：中）

- **混合 DPI**：主屏 200%、副屏 100% 的组合目前可用，但没在"三块屏各自不同缩放"下实测过。
- **四屏重叠**：光标拦截用的是「取最近边推回」。如果 cockpit 屏与别的屏在垂直方向重叠，可能把光标推到重叠屏的边界而不是用户预期的方向。需要按实际排列再调。
- **游戏 `ClipCursor`**：游戏右键拖拽时自己会锁光标，可能与守门线程互相打架（表现为视角轻微抖动）。目前未观察到，但要留意。
- **显示器热插拔后 WebView2 缓冲区**：`WM_DISPLAYCHANGE` 现在只重新定位，没有重建 WebView2；若出现"位置对了但内容空白"，需要补一次 `CoreWebView2.Reload()`。

---

## E. 界面（M4 剩余）

- 中舱（`RESERVED`）还没定内容：极限技三段条 / 目标信息 / 模式页签，三选一。
- 音效（Web Audio 合成）未做——设计文档里定义了 `tap / deny / lock` 三种。
- 视觉目前是"克制版"：扫描线、四角括号、扇形 CD、低血脉冲。若之后要加机甲感，**最多再加切角边框**，不要加呼吸/流光。

---

## F. 工程债

- 调试页 `debug.html` 同时承担"协议调试"和"临时 HUD"两个职责，M4 时应该拆成 `debug.html` + 正式的 `hud.html`。
- `ShellSettings` 没有版本号，字段改名会导致旧配置读失败（目前会静默回落默认值，可接受，但加个 `Version` 字段更稳）。
- 指令去抖的表 `lastRunAt` 只增不减，长时间运行会缓慢变大（当前规模可忽略，但值得加一次清理）。
