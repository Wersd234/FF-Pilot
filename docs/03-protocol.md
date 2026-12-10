# 03 · 通信协议规格（Protocol Spec）

**版本**：`v1`（协议版本号随不兼容变更递增）
**传输**：仅回环地址 `127.0.0.1`，无鉴权（见 §8 安全说明）

---

## 1. 端点一览

| 端点 | 方法 | 用途 |
| :--- | :--- | :--- |
| `ws://127.0.0.1:37990/ws` | WebSocket | 快照推送（服务端→前端）+ 指令与回执（前端→服务端） |
| `http://127.0.0.1:37990/api/icon/{iconId}.png` | GET | 图标 PNG |
| `http://127.0.0.1:37990/api/status` | GET | 健康检查：`{ok:true, version, apiLevel, inGame, uptime}` |
| `http://127.0.0.1:37990/ui/…` | GET | 前端静态资源（`index.html`、`assets/*`） |

端口从 `37990` 起顺序探测，实际端口写入插件配置目录的 `port.txt`（纯文本，一行数字）。外壳与调试页均先读该文件。

---

## 2. 消息信封

所有 WS 消息都是**单层 JSON 对象**，必须含 `type` 与 `v`（协议主版本）。

```json
{ "v": 1, "type": "state_snapshot", "...": "..." }
```

| 字段 | 类型 | 说明 |
| :--- | :--- | :--- |
| `type` | string | 消息类型，见 §4 / §5 |
| `v` | number | 协议主版本；不一致时服务端发送 `version_mismatch` 并停止推送 |
| `seq` | number | 单调递增序号（可选，服务端消息带），用于前端检测丢帧 |
| `timestamp` | number | 服务端产生该消息的 `DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()` |

---

## 3. HTTP：图标

### 请求

```http
GET /api/icon/3282.png HTTP/1.1
Host: 127.0.0.1:37990
```

### 响应

| 状态 | 含义 | 响应头 |
| :--- | :--- | :--- |
| `200` | PNG 二进制 | `Content-Type: image/png`、`Cache-Control: public, max-age=86400`、`ETag: "<iconId>-<hash>"` |
| `304` | 未修改（带 `If-None-Match` 时） | `ETag` |
| `404` | 图标 ID 不存在 / 无法解包 | `{ "error": "icon_not_found", "iconId": 999999 }` |
| `503` | 当前不在游戏内（无纹理上下文） | `{ "error": "not_in_game" }` |

**约定**

- 首次请求触发主线程解包，可能耗时 10–80ms；前端必须**并发限流 8 个**，并对图片做 `decoding="async"`。
- 失败时前端使用内置占位图（灰色 `?` 方块），**不重试**（避免雪崩），等到下次热键栏变化再试。
- 图标缓存命中率应接近 100%，第二次启动后不再产生解包。

---

## 4. 服务端 → 前端

### 4.1 `state_snapshot`（核心帧，20Hz）

```json
{
  "v": 1,
  "type": "state_snapshot",
  "seq": 12043,
  "timestamp": 1765352520000,
  "inCombat": true,
  "player": {
    "entityId": 268435457,
    "name": "Pilot Name",
    "jobAbbr": "SGE",
    "role": "HEALER",
    "level": 100,
    "currentHp": 78000,
    "maxHp": 78000,
    "currentMp": 10000,
    "maxMp": 10000,
    "isDead": false,
    "targetEntityId": 1073741824,
    "focusEntityId": 1073741824,
    "limitBreak": { "current": 24000, "max": 30000, "bars": 2.4, "available": true }
  },
  "party": [
    {
      "index": 0,
      "entityId": 268435457,
      "name": "Warrior One",
      "jobAbbr": "WAR",
      "role": "TANK",
      "level": 100,
      "hp": 145000,
      "maxHp": 160000,
      "shieldPct": 15,
      "mp": 10000,
      "maxMp": 10000,
      "isDead": false,
      "isInRange": true,
      "inParty": true,
      "statuses": [
        { "id": 1191, "iconId": 212554, "remaining": 12.4, "stacks": 0, "isDebuff": false }
      ]
    }
  ],
  "hotbars": [
    {
      "hotbarId": 3,
      "slots": [
        {
          "slotIndex": 0,
          "isEmpty": false,
          "kind": "Action",
          "actionId": 24283,
          "name": "Dosis III",
          "iconId": 3282,
          "cooldownTotal": 2.5,
          "cooldownRemaining": 1.2,
          "charges": 1,
          "maxCharges": 1,
          "isProc": false,
          "isUsable": true
        }
      ]
    }
  ]
}
```

#### 字段表：`player`

| 字段 | 类型 | 说明 |
| :--- | :--- | :--- |
| `entityId` | uint32 | 实体 ID；`0` 表示无（`IPartyMember.EntityId` 为 `uint32`） |
| `name` | string | 角色名（含服务器后缀可选，默认不带） |
| `jobAbbr` | string | 3 字母职业简称，如 `SGE` / `WAR` |
| `role` | enum | `TANK` \| `HEALER` \| `DPS` \| `UNKNOWN` |
| `level` | int | 1–100 |
| `currentHp` / `maxHp` | int | 绝对值 |
| `currentMp` / `maxMp` | int | 无 MP 职业两者皆为 `0` |
| `isDead` | bool | HP 为 0 或处于死亡状态 |
| `targetEntityId` | uint32 | 当前目标；`0` = 无 |
| `focusEntityId` | uint32 | 焦点目标；`0` = 无 |
| `limitBreak.current/max` | int | 原始 LB 值（游戏内部单位） |
| `limitBreak.bars` | number | 折算成 Bar 数（`0`–`3`，一位小数），**前端只显示这个** |
| `limitBreak.available` | bool | 当前是否可释放 |

#### 字段表：`party[]`

| 字段 | 类型 | 说明 |
| :--- | :--- | :--- |
| `index` | int | **游戏内队伍顺序** `0`–`7`，前端必须按此排序，不得重排 |
| `entityId` | uint32 | 用于 `target_member` |
| `name` | string | 显示名；过长由前端截断 |
| `jobAbbr` | string | 3 字母简称 |
| `role` | enum | 同上 |
| `level` | int | |
| `hp` / `maxHp` | int | |
| `shieldPct` | int | 护盾占最大 HP 百分比，`0`–`100` |
| `mp` / `maxMp` | int | 无 MP 职业为 `0` |
| `isDead` | bool | |
| `isInRange` | bool | 是否在当前可交互范围内（用于 40% 降透明） |
| `inParty` | bool | `false` 表示这是"单人回退行"（自己），前端不显示职责色条以外的队伍装饰 |
| `statuses[]` | array | 最多 12 个，前端只渲染前 6 个 |

#### 字段表：`statuses[]`

| 字段 | 类型 | 说明 |
| :--- | :--- | :--- |
| `id` | uint32 | Status ID（`0` 已被服务端过滤） |
| `iconId` | uint32 | 图标 ID，用于 `/api/icon/` |
| `remaining` | number | 剩余秒数，一位小数；永久 Buff 用 `0` |
| `stacks` | int | 层数，`0` 表示不显示 |
| `isDebuff` | bool | 决定红色描边 |

#### 字段表：`hotbars[]`

| 字段 | 类型 | 说明 |
| :--- | :--- | :--- |
| `hotbarId` | int | **0 基**热键栏索引：`0` = 游戏内"热键栏 1"，`3` = "热键栏 4"。协议统一用 0 基，UI 文案用 1 基，避免歧义 |
| `slots[]` | array | 固定 **12** 项（游戏热键栏固定 12 格），前端按 `slotIndex` 定位，不按数组下标 |

#### 字段表：`slots[]`

| 字段 | 类型 | 说明 |
| :--- | :--- | :--- |
| `slotIndex` | int | `0`–`11` |
| `isEmpty` | bool | 空槽，前端画虚线框且不可点 |
| `kind` | enum | `Action` \| `Macro` \| `Item` \| `GeneralAction` \| `GearSet` \| `Emote` \| `Mount` \| `Other` |
| `actionId` | uint32? | 仅 `Action` 有值，且为**已调整（Adjusted）**后的 ID，即连击阶段对应的那个 |
| `name` | string | 显示名（本地化），可用于 tooltip |
| `iconId` | uint32 | 图标 ID |
| `cooldownTotal` | number | 总冷却秒；无冷却为 `0` |
| `cooldownRemaining` | number | 剩余秒，一位小数；无冷却为 `0` |
| `charges` | int | 当前充能数 |
| `maxCharges` | int | 最大充能数（`1` 表示不是充能技能） |
| `isProc` | bool | 连击/触发高亮 |
| `isUsable` | bool | 当前是否可用（MP/距离/条件）；仅用于视觉，不阻断点击 |

### 4.2 `ack`（指令回执）

```json
{ "v": 1, "type": "ack", "id": 42, "ok": true, "reason": null, "timestamp": 1765352520013 }
```

| 字段 | 类型 | 说明 |
| :--- | :--- | :--- |
| `id` | int | 对应上行指令的 `id`（前端自增） |
| `ok` | bool | 是否已执行 |
| `reason` | string? | 失败原因：`not_found` \| `debounced` \| `not_in_game` \| `bad_params` \| `exec_failed` |

前端对 `ok == false` 做**一次 200ms 红色闪边**，不弹窗、不写文字（战斗中没有阅读预算）。

### 4.3 `hello` / `version_mismatch` / `pong`

```json
{ "v": 1, "type": "hello", "serverVersion": "0.1.0", "apiLevel": 14, "inGame": true, "hotbars": [3,4,5] }
{ "v": 1, "type": "version_mismatch", "serverVersion": 2, "clientVersion": 1 }
{ "v": 1, "type": "pong", "timestamp": 1765352520020 }
```

- 连接建立后服务端**立即**发 `hello`，前端据此知道插件是否在游戏内、镜像了哪些热键栏；
- `inGame == false`（登录界面）时服务端不发 `state_snapshot`，前端展示 `WAITING FOR LOGIN`；
- 前端每 10s 发 `ping`，服务端回 `pong`；连续 3 次无 `pong` 视为断线并主动重连（应对"TCP 半开"）。

---

## 5. 前端 → 服务端

```json
{ "v": 1, "type": "target_member", "entityId": 268435457, "id": 41 }
{ "v": 1, "type": "trigger_hotbar_slot", "hotbarId": 3, "slotIndex": 0, "id": 42 }
{ "v": 1, "type": "clear_target", "id": 43 }
{ "v": 1, "type": "target_focus", "id": 44 }
{ "v": 1, "type": "ping", "id": 45 }
```

| 类型 | 必填 | 校验规则 | 失败 reason |
| :--- | :--- | :--- | :--- |
| `target_member` | `entityId > 0` | 实体存在于 `IObjectTable` 且为队友或可选中对象 | `not_found` |
| `trigger_hotbar_slot` | `hotbarId ∈ [0,9]`、`slotIndex ∈ [0,11]` | 槽位非空 | `bad_params` / `not_found` |
| `clear_target` | — | 无 | — |
| `target_focus` | — | 需要有当前目标 | `not_found` |
| `ping` | — | 无 | — |

### 去抖规则（服务端强制）

- 同一 `(hotbarId, slotIndex)` 在 **120ms** 内的重复指令只执行第一条，后续回 `{ok:false, reason:"debounced"}`；
- 同一 `entityId` 的 `target_member` 在 **80ms** 内重复只执行一次；
- 限流：单连接每秒超过 **30** 条指令时，丢弃超出的部分并回 `{ok:false, reason:"rate_limited"}`（正常人手速远低于此）。

---

## 6. 典型时序

```text
前端                         服务端(插件)
 │  连接 ws://…/ws             │
 │────────────────────────────>│
 │                             │ 校验协议版本
 │<────────────────────────────│ hello {apiLevel, inGame, hotbars}
 │                             │
 │                             │ 进入游戏后，每 50ms 采样
 │<────────────────────────────│ state_snapshot(seq=1)
 │<────────────────────────────│ state_snapshot(seq=2)
 │                             │
 │  用户点击队友 B              │
 │────────────────────────────>│ trigger… 实为 target_member
 │                             │ → RunOnFrameworkThread → Target = B
 │<────────────────────────────│ ack {id:41, ok:true}
 │<────────────────────────────│ state_snapshot(seq=3)  // targetEntityId 变为 B
 │                             │
 │  用户连点同一技能格 3 次      │
 │────────────────────────────>│ trigger_hotbar_slot
 │────────────────────────────>│ trigger_hotbar_slot   ← 120ms 内
 │────────────────────────────>│ trigger_hotbar_slot
 │<────────────────────────────│ ack {ok:true}
 │<────────────────────────────│ ack {ok:false, reason:"debounced"}
 │<────────────────────────────│ ack {ok:false, reason:"debounced"}
 │                             │
 │  每 10s ping                │
 │────────────────────────────>│
 │<────────────────────────────│ pong
```

---

## 7. 变更管理

- 新增**可选字段**：不升版本（前端需容忍未知字段）。
- 删除字段、改语义、改类型：`v` +1，服务端对旧版本直接回 `version_mismatch`，避免静默错乱。
- 协议文档与 `Dto/` 目录必须同一次提交修改，PR 检查项。

---

## 8. 安全说明

- 监听地址硬编码为 `127.0.0.1`，**不提供**绑定外网卡/局域网的选项，避免同类工具被远程利用。
- 无鉴权：本机任意进程都能连上并下指令。风险等级评估为可接受（与大多数本地插件一致），但**不做**以下扩展以免抬高攻击面：不引入任意宏执行、不引入文件写入、不引入进程启动。
- 指令白名单严格限定为 §5 的 4 种，服务端对未知 `type` 一律回 `bad_params` 且不记录敏感内容。
- 前端不加载任何第三方 CDN 资源（无外链脚本/字体/图片），完全离线，杜绝供应链注入。
