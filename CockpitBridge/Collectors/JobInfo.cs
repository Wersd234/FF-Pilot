using System.Collections.Generic;

namespace CockpitBridge.Collectors;

/// <summary>
/// 职业 RowId → 简称 / 职责。
/// 刻意硬编码而不查 Excel：这一层是纯静态映射，查表反而多一条失败路径。
/// </summary>
public static class JobInfo
{
    private static readonly Dictionary<uint, (string Abbr, string Role)> Jobs = new()
    {
        // 基础职业（未转职）
        [1] = ("GLA", "TANK"), [2] = ("PGL", "DPS"), [3] = ("MRD", "TANK"),
        [4] = ("LNC", "DPS"), [5] = ("ARC", "DPS"), [6] = ("CNJ", "HEALER"),
        [7] = ("THM", "DPS"), [26] = ("ACN", "DPS"), [29] = ("ROG", "DPS"),

        // 战斗特职
        [19] = ("PLD", "TANK"), [20] = ("MNK", "DPS"), [21] = ("WAR", "TANK"),
        [22] = ("DRG", "DPS"), [23] = ("BRD", "DPS"), [24] = ("WHM", "HEALER"),
        [25] = ("BLM", "DPS"), [27] = ("SMN", "DPS"), [28] = ("SCH", "HEALER"),
        [30] = ("NIN", "DPS"), [31] = ("MCH", "DPS"), [32] = ("DRK", "TANK"),
        [33] = ("AST", "HEALER"), [34] = ("SAM", "DPS"), [35] = ("RDM", "DPS"),
        [36] = ("BLU", "DPS"), [37] = ("GNB", "TANK"), [38] = ("DNC", "DPS"),
        [39] = ("RPR", "DPS"), [40] = ("SGE", "HEALER"), [41] = ("VPR", "DPS"),
        [42] = ("PCT", "DPS"),
    };

    public static (string Abbr, string Role) Get(uint classJobRowId)
        => Jobs.TryGetValue(classJobRowId, out var v) ? v : ("ADV", "UNKNOWN");
}
