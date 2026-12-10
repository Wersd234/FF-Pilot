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

    /// <summary>M1 阶段固定为空数组（网格在 M2 实现）。</summary>
    public List<object> GridCells { get; set; } = new();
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

    public float Remaining { get; set; }

    public int Stacks { get; set; }

    public bool IsDebuff { get; set; }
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
