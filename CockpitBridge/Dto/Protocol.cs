using System.Collections.Generic;

namespace CockpitBridge.Dto;

/// <summary>state_snapshot 帧。字段与 docs/03-protocol.md §4.1 一一对应。</summary>
public sealed class SnapshotDto
{
    public string Type { get; set; } = "state_snapshot";

    public long Timestamp { get; set; }

    public bool InCombat { get; set; }

    public PlayerDto Player { get; set; } = new();

    public List<PartyMemberDto> Party { get; set; } = new();

    public GridDto Grid { get; set; } = new();

    /// <summary>主目标（可为 null）。</summary>
    public TargetInfoDto? Target { get; set; }

    /// <summary>焦点目标（可为 null）。</summary>
    public TargetInfoDto? Focus { get; set; }

    /// <summary>全局火控大按钮（3×3），Row 字段复用为按钮序号 0..8。</summary>
    public List<GridCellDto> Globals { get; set; } = new();

    /// <summary>职业量谱（目前支持四个奶妈），其他职业为 null。</summary>
    public GaugeDto? Gauge { get; set; }

    /// <summary>现场诊断：队伍人数 / buddy 人数 / 当前目标类型。</summary>
    public string Diag { get; set; } = string.Empty;

    /// <summary>极限技能量。</summary>
    public LimitBreakDto? LimitBreak { get; set; }

    /// <summary>自己放置的场地技能（庇护所 / 野战治疗阵 / 地星）。</summary>
    public List<GroundEffectDto> GroundEffects { get; set; } = new();
}

public sealed class GroundEffectDto
{
    public string Name { get; set; } = string.Empty;

    public uint ActionId { get; set; }

    /// <summary>剩余秒数。</summary>
    public double Remaining { get; set; }

    /// <summary>总时长（用于画进度）。</summary>
    public double Total { get; set; }
}

public sealed class LimitBreakDto
{
    /// <summary>当前能量单位。</summary>
    public int Current { get; set; }

    /// <summary>单段能量单位（Lumina 侧的原生值，仅用于换算）。</summary>
    public int BarUnits { get; set; }

    /// <summary>段数（通常 3）。</summary>
    public int Bars { get; set; }

    /// <summary>0..1 的总进度，前端据此画三段。</summary>
    public double Percent { get; set; }

    /// <summary>是否已满（可以放 LB3）。</summary>
    public bool Ready { get; set; }
}

/// <summary>职业量谱的通用表示：由若干"段数/进度条/文本"组成，前端不认职业。</summary>
public sealed class GaugeDto
{
    public string Job { get; set; } = string.Empty;

    /// <summary>附注，如占星的"星极牌组 / 灵极牌组"。</summary>
    public string Note { get; set; } = string.Empty;

    /// <summary>占星轮次：astral（星极）/ umbral（灵极）。</summary>
    public string Phase { get; set; } = string.Empty;

    /// <summary>下一轮要用的抽卡名，如"灵极抽卡"。</summary>
    public string DrawNext { get; set; } = string.Empty;

    /// <summary>抽卡剩余冷却秒数；0 表示就绪。</summary>
    public double DrawCooldown { get; set; }

    /// <summary>抽卡是否已就绪（55 秒 CD 走完）。</summary>
    public bool DrawReady { get; set; }

    /// <summary>原始枚举值，仅用于悬停核对（如 ActiveDraw 与三张卡的枚举名）。</summary>
    public string Debug { get; set; } = string.Empty;

    public List<GaugePartDto> Parts { get; set; } = new();
}

public sealed class GaugePartDto
{
    /// <summary>显示名，如"蛇胆"。</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>pips（离散格）| bar（进度）| text（纯文本）。</summary>
    public string Kind { get; set; } = "pips";

    public int Value { get; set; }

    public int Max { get; set; }

    /// <summary>剩余秒数（进度条用）。</summary>
    public double Timer { get; set; }

    public string Text { get; set; } = string.Empty;

    /// <summary>text 类型是否处于"已激活"状态（用于高亮，如均衡 ACTIVE）。</summary>
    public bool Active { get; set; }

    /// <summary>card 类型的效果短标签，如"近+6%"。</summary>
    public string Effect { get; set; } = string.Empty;

    /// <summary>card 类型的配色键：red / blue / green / amber / orange。</summary>
    public string Tone { get; set; } = string.Empty;

    /// <summary>card 类型的图标 ID（游戏原版卡面），0 表示没查到。</summary>
    public uint IconId { get; set; }

    /// <summary>card 类型对应的 Action ID（用于点击出卡）。</summary>
    public uint ActionId { get; set; }
}

/// <summary>目标/焦点的战斗信息：血量、咏唱、以及"我自己挂上去的"状态（DOT 等）。</summary>
public sealed class TargetInfoDto
{
    public uint EntityId { get; set; }

    public string Name { get; set; } = string.Empty;

    public uint Hp { get; set; }

    public uint MaxHp { get; set; }

    public bool IsCasting { get; set; }

    public uint CastId { get; set; }

    public string CastName { get; set; } = string.Empty;

    public double CastElapsed { get; set; }

    public double CastTotal { get; set; }

    /// <summary>目标的目标（ToT）的名字，用于确认当前仇恨在谁身上。</summary>
    public string TargetOfTargetName { get; set; } = string.Empty;

    /// <summary>是否是敌对目标（BattleNpc）。前端用它区分"队友"和"该上毒的怪"。</summary>
    public bool IsHostileTarget { get; set; }

    /// <summary>自己挂在这只怪身上的治疗 DOT 剩余秒数；没有则为 null。</summary>
    public double? DotRemaining { get; set; }

    /// <summary>那条 DOT 的名字（用于提示是哪一个）。</summary>
    public string DotName { get; set; } = string.Empty;

    /// <summary>只包含 SourceId == 本地玩家 的状态（自己的 DOT/团辅）。</summary>
    public List<StatusDto> OwnStatuses { get; set; } = new();

    /// <summary>目标身上的全部状态（UI 用来点亮团减灯）。</summary>
    public List<StatusDto> Statuses { get; set; } = new();
}

public sealed class GridDto
{
    public int Rows { get; set; } = 8;

    public int Cols { get; set; } = 5;

    public bool RowTargeting { get; set; }

    /// <summary>地面技能放置方式：native（准星）/ auto（直接落点）。</summary>
    public string GroundMode { get; set; } = "native";

    public List<GridCellDto> Cells { get; set; } = new();
}

/// <summary>8×5 网格中的一格。字段见 docs/03-protocol.md §4.1「字段表：cells[]」。</summary>
public sealed class GridCellDto
{
    public int Row { get; set; }

    public int Col { get; set; }

    public bool Bound { get; set; }

    public BindingDto? Binding { get; set; }

    public uint RowEntityId { get; set; }

    public bool IsEmpty { get; set; }

    public string Kind { get; set; } = "Other";

    public uint ActionId { get; set; }

    public string Name { get; set; } = string.Empty;

    public uint IconId { get; set; }

    public double CooldownTotal { get; set; }

    public double CooldownRemaining { get; set; }

    /// <summary>GCD（公共冷却）剩余秒。与技能自身冷却分开，前端画细线而不是大扇形。</summary>
    public double GcdRemaining { get; set; }

    public double GcdTotal { get; set; }

    /// <summary>充能技能：距离恢复下一层还剩的秒数；0 表示满层。</summary>
    public double ChargeRemaining { get; set; }

    /// <summary>充能技能：单层充能所需秒数。</summary>
    public double ChargeTotal { get; set; }

    public int Charges { get; set; }

    public int MaxCharges { get; set; } = 1;

    public bool IsProc { get; set; }

    public bool IsUsable { get; set; } = true;

    /// <summary>原始技能已变成二段续键（如礼仪之铃引爆、地星爆炸）。</summary>
    public bool IsStage2 { get; set; }
}

public sealed class BindingDto
{
    public int HotbarId { get; set; }

    public int SlotIndex { get; set; }
}

public sealed class PlayerDto
{
    public uint EntityId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string JobAbbr { get; set; } = "ADV";

    public string Role { get; set; } = "UNKNOWN";

    public int Level { get; set; }

    public uint CurrentHp { get; set; }

    public uint MaxHp { get; set; }

    public ushort CurrentMp { get; set; }

    public ushort MaxMp { get; set; }

    public bool IsDead { get; set; }

    public uint TargetEntityId { get; set; }

    public string TargetName { get; set; } = string.Empty;

    public uint TargetHp { get; set; }

    public uint TargetMaxHp { get; set; }

    public uint FocusEntityId { get; set; }
}

public sealed class PartyMemberDto
{
    public int Index { get; set; }

    public uint EntityId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string JobAbbr { get; set; } = "ADV";

    public string Role { get; set; } = "UNKNOWN";

    public int Level { get; set; }

    public uint Hp { get; set; }

    public uint MaxHp { get; set; }

    public int ShieldPct { get; set; }

    public ushort Mp { get; set; }

    public ushort MaxMp { get; set; }

    public bool IsDead { get; set; }

    public bool IsInRange { get; set; } = true;

    public bool InParty { get; set; }

    public List<StatusDto> Statuses { get; set; } = new();
}

public sealed class StatusDto
{
    public uint Id { get; set; }

    public uint IconId { get; set; }

    public string Name { get; set; } = string.Empty;

    public float Remaining { get; set; }

    public int Stacks { get; set; }

    public bool IsDebuff { get; set; }

    /// <summary>是否可被康复类技能驱散（Status 表的 CanDispel）。</summary>
    public bool CanDispel { get; set; }
}

/// <summary>ack 回执。前端用它做 200ms 红色闪边。</summary>
public sealed class AckDto
{
    public string Type { get; set; } = "ack";

    public int Id { get; set; }

    public bool Ok { get; set; }

    public string? Reason { get; set; }

    public long Timestamp { get; set; }
}

public sealed class HelloDto
{
    public string Type { get; set; } = "hello";

    public string ServerVersion { get; set; } = "0.1.0";

    public int ApiLevel { get; set; } = 15;

    public bool InGame { get; set; }

    public GridInfoDto Grid { get; set; } = new();

    public long Timestamp { get; set; }
}

public sealed class GridInfoDto
{
    public int Rows { get; set; } = 8;

    public int Cols { get; set; } = 5;

    public int Bound { get; set; }

    public bool RowTargeting { get; set; }
}
