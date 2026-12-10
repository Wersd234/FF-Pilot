using System;
using System.Collections.Generic;
using CockpitBridge.Dto;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace CockpitBridge.Collectors;

/// <summary>
/// 8×5 网格采集：按绑定表把每个格子解析成槽位快照。
/// 只读，必须在 framework 线程调用。
/// </summary>
public sealed unsafe class GridCollector
{
    /// <summary>GCD 在 Lumina 里是 58，对应 Cooldowns 下标 57。</summary>
    private const int GcdGroupIndex = 57;
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Action>? actionSheet;

    public GridCollector(IDataManager dataManager, IPluginLog log)
    {
        this.dataManager = dataManager;
        this.log = log;
    }

    private Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Action>? GetActionSheet()
    {
        if (this.actionSheet is not null)
        {
            return this.actionSheet;
        }

        try
        {
            this.actionSheet = this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] Action 表加载失败: {ex.Message}");
        }

        return this.actionSheet;
    }

    public void Collect(Configuration config, List<PartyMemberDto> party, PlayerDto player, GridDto grid)
    {
        grid.Rows = Math.Max(1, config.GridRows);
        grid.Cols = Math.Max(1, config.GridCols);
        grid.RowTargeting = config.RowTargeting;
        grid.GroundMode = config.GroundMode;
        grid.Cells.Clear();

        var module = RaptureHotbarModule.Instance();
        Dictionary<uint, (double Total, double Remaining)>? cooldowns =
            config.EnableCooldown ? BuildCooldownMap() : null;
        Dictionary<int, (double Total, double Remaining)>? groupCooldowns =
            config.EnableCooldown ? BuildRecastGroupMap() : null;

        for (var row = 0; row < grid.Rows; row++)
        {
            var member = row < party.Count ? party[row] : null;

            for (var col = 0; col < grid.Cols; col++)
            {
                var cell = new GridCellDto
                {
                    Row = row,
                    Col = col,
                    RowEntityId = member?.EntityId ?? 0,
                };

                var binding = config.GetBinding(row, col);
                if (binding is null)
                {
                    grid.Cells.Add(cell);
                    continue;
                }

                cell.Bound = true;
                cell.Binding = new BindingDto { HotbarId = binding.HotbarId, SlotIndex = binding.SlotIndex };

                if (module is null)
                {
                    grid.Cells.Add(cell);
                    continue;
                }

                this.FillSlot(module, binding, cell, cooldowns, groupCooldowns, player);
                grid.Cells.Add(cell);
            }
        }
    }

    /// <summary>全局火控大按钮（3×3）：与网格用同一套槽位解析，只是绑定表独立。</summary>
    public void CollectGlobals(Configuration config, PlayerDto player, List<GridCellDto> output)
    {
        output.Clear();
        var module = RaptureHotbarModule.Instance();
        Dictionary<uint, (double Total, double Remaining)>? cooldowns =
            config.EnableCooldown ? BuildCooldownMap() : null;
        Dictionary<int, (double Total, double Remaining)>? groupCooldowns =
            config.EnableCooldown ? BuildRecastGroupMap() : null;

        var count = Math.Max(1, config.GlobalCount);
        for (var i = 0; i < count; i++)
        {
            var cell = new GridCellDto { Row = i, Col = 0 };
            var binding = config.GetGlobalBinding(i);
            if (binding is null)
            {
                output.Add(cell);
                continue;
            }

            cell.Bound = true;
            cell.Binding = new BindingDto { HotbarId = binding.HotbarId, SlotIndex = binding.SlotIndex };

            if (module is not null)
            {
                this.FillSlot(module, binding, cell, cooldowns, groupCooldowns, player);
            }

            output.Add(cell);
        }
    }

    private static string MapKind(RaptureHotbarModule.HotbarSlotType type) => type switch
    {
        RaptureHotbarModule.HotbarSlotType.Empty => "Other",
        RaptureHotbarModule.HotbarSlotType.Action or RaptureHotbarModule.HotbarSlotType.CraftAction or RaptureHotbarModule.HotbarSlotType.PetAction
            or RaptureHotbarModule.HotbarSlotType.PvPCombo or RaptureHotbarModule.HotbarSlotType.PhantomAction => "Action",
        RaptureHotbarModule.HotbarSlotType.Macro => "Macro",
        RaptureHotbarModule.HotbarSlotType.Item or RaptureHotbarModule.HotbarSlotType.InventoryItem or RaptureHotbarModule.HotbarSlotType.EventItem
            or RaptureHotbarModule.HotbarSlotType.KeyItem or RaptureHotbarModule.HotbarSlotType.LostFindsItem => "Item",
        RaptureHotbarModule.HotbarSlotType.GeneralAction or RaptureHotbarModule.HotbarSlotType.MainCommand or RaptureHotbarModule.HotbarSlotType.ExtraCommand
            or RaptureHotbarModule.HotbarSlotType.BuddyAction or RaptureHotbarModule.HotbarSlotType.Companion => "GeneralAction",
        RaptureHotbarModule.HotbarSlotType.GearSet or RaptureHotbarModule.HotbarSlotType.ClassJob => "GearSet",
        RaptureHotbarModule.HotbarSlotType.Emote => "Emote",
        RaptureHotbarModule.HotbarSlotType.Mount => "Mount",
        _ => "Other",
    };

    /// <summary>
    /// 冷却组映射：Cooldowns 的索引就是 recast group 的 0 基下标。
    /// Lumina 的 CooldownGroup / AdditionalCooldownGroup 是 1 基，使用时减 1。
    /// </summary>
    public static unsafe Dictionary<int, (double Total, double Remaining)> BuildRecastGroupMap()
    {
        var map = new Dictionary<int, (double, double)>();
        var manager = ActionManager.Instance();
        if (manager is null)
        {
            return map;
        }

        var span = manager->Cooldowns;
        for (var i = 0; i < span.Length; i++)
        {
            ref var detail = ref span[i];
            if (!detail.IsActive)
            {
                continue;
            }

            var remaining = detail.Total - detail.Elapsed;
            if (remaining <= 0)
            {
                continue;
            }

            map[i] = (Math.Round(detail.Total, 2), Math.Round(remaining, 2));
        }

        return map;
    }

    /// <summary>
    /// 从 ActionManager.Cooldowns（managed Span 属性）一次性建立 actionId → 冷却 的映射。
    /// 只读字段（IsActive / ActionId / Elapsed / Total），不调用任何原生成员函数。
    /// </summary>
    public static unsafe Dictionary<uint, (double Total, double Remaining)> BuildCooldownMap()
    {
        var map = new Dictionary<uint, (double, double)>();
        var manager = ActionManager.Instance();
        if (manager is null)
        {
            return map;
        }

        var span = manager->Cooldowns;
        for (var i = 0; i < span.Length; i++)
        {
            ref var detail = ref span[i];
            if (detail.ActionId == 0 || !detail.IsActive)
            {
                continue;
            }

            var total = detail.Total;
            var remaining = detail.Total - detail.Elapsed;
            if (total <= 0 || remaining <= 0)
            {
                continue;
            }

            map[detail.ActionId] = (Math.Round(total, 2), Math.Round(remaining, 2));
        }

        return map;
    }

    private void FillSlot(
        RaptureHotbarModule* module,
        CellBinding binding,
        GridCellDto cell,
        Dictionary<uint, (double Total, double Remaining)>? cooldowns,
        Dictionary<int, (double Total, double Remaining)>? groupCooldowns,
        PlayerDto player)
    {
        try
        {
            var slot = module->GetSlotById((uint)binding.HotbarId, (uint)binding.SlotIndex);
            if (slot == null)
            {
                cell.IsEmpty = true;
                return;
            }

            cell.IsEmpty = slot->IsEmpty;
            cell.IconId = slot->IconId;
            cell.Kind = MapKind(slot->CommandType);

            var rawId = slot->CommandId;
            var adjustedId = slot->ApparentActionId != 0 ? slot->ApparentActionId : rawId;
            cell.ActionId = adjustedId;

            // 技能已变身（礼仪之铃→引爆、地星→爆炸、星极→灵极抽卡）：
            // 图标与冷却只认变身后的技能，否则 180 秒大 CD 会把 1 秒的续键按钮盖黑。
            var transformed = adjustedId != 0 && adjustedId != rawId;
            cell.IsStage2 = transformed && slot->CommandType == RaptureHotbarModule.HotbarSlotType.Action;

            // —— 先读 Action 表：最大充能、单层充能时间、主冷却组 ——
            var sheet = this.GetActionSheet();
            var actionRow = sheet is null ? default : sheet.GetRow(adjustedId);
            if (actionRow.RowId == 0 && sheet is not null && rawId != adjustedId)
            {
                actionRow = sheet.GetRow(rawId);
            }

            var sheetPerCharge = actionRow.RowId != 0 ? actionRow.Recast100ms / 10.0 : 0.0;
            var mainGroup = actionRow.RowId != 0 ? actionRow.CooldownGroup - 1 : -1;

            // 充能层数必须问游戏：Action 表的 MaxCharges 只是基础值，
            // 第 2 层往往来自特性（如神祝祷）。
            var manager = ActionManager.Instance();
            var maxCharges = actionRow.RowId != 0 ? Math.Max(1, (int)actionRow.MaxCharges) : 1;
            if (manager != null && adjustedId != 0)
            {
                try
                {
                    var apiMax = ActionManager.GetMaxCharges(adjustedId, (uint)Math.Max(1, player.Level));
                    if (apiMax > 0)
                    {
                        maxCharges = apiMax;
                    }
                }
                catch (Exception ex)
                {
                    this.log.Debug($"[MS-HUD] GetMaxCharges 失败 ({adjustedId}): {ex.Message}");
                }
            }

            cell.MaxCharges = maxCharges;
            cell.Charges = maxCharges;
            cell.ChargeTotal = sheetPerCharge;

            if (maxCharges > 1 && manager != null)
            {
                var perCharge = sheetPerCharge;
                try
                {
                    var ms = ActionManager.GetAdjustedRecastTime(ActionType.Action, adjustedId, true);
                    if (ms > 0)
                    {
                        perCharge = ms / 1000.0;
                    }
                }
                catch (Exception ex)
                {
                    this.log.Debug($"[MS-HUD] GetAdjustedRecastTime 失败 ({adjustedId}): {ex.Message}");
                }

                try
                {
                    var current = manager->GetCurrentCharges(adjustedId);
                    cell.Charges = Math.Clamp((int)current, 0, maxCharges);
                }
                catch (Exception ex)
                {
                    this.log.Debug($"[MS-HUD] GetCurrentCharges 失败 ({adjustedId}): {ex.Message}");
                }

                if (perCharge > 0.05)
                {
                    cell.ChargeTotal = perCharge;

                    if (groupCooldowns is not null && mainGroup >= 0
                        && groupCooldowns.TryGetValue(mainGroup, out var chargeDetail))
                    {
                        var poolRemaining = Math.Max(0, chargeDetail.Remaining);
                        var mod = poolRemaining % perCharge;
                        cell.ChargeRemaining = mod > 0.05 ? mod : (poolRemaining > 0.05 ? perCharge : 0);
                    }
                }
            }

            // 还有层数时，主冷却组不许画扇形（但 GCD 与其它附加锁照常）
            var skipChargeGroup = maxCharges > 1 && cell.Charges > 0;

            var bestRemaining = 0.0;
            var bestTotal = 0.0;
            var gcdRemaining = 0.0;
            var gcdTotal = 0.0;

            void ConsiderAction(uint actionId)
            {
                if (skipChargeGroup && actionId == adjustedId)
                {
                    return;
                }

                if (cooldowns is not null
                    && cooldowns.TryGetValue(actionId, out var direct)
                    && direct.Remaining > bestRemaining)
                {
                    bestRemaining = direct.Remaining;
                    bestTotal = direct.Total;
                }
            }

            void ConsiderGroup(int group)
            {
                if (groupCooldowns is null || group < 0 || !groupCooldowns.TryGetValue(group, out var detail))
                {
                    return;
                }

                if (group == GcdGroupIndex)
                {
                    if (detail.Remaining > gcdRemaining)
                    {
                        gcdRemaining = detail.Remaining;
                        gcdTotal = detail.Total;
                    }

                    return;
                }

                if (skipChargeGroup && group == mainGroup)
                {
                    return;
                }

                if (detail.Remaining > bestRemaining)
                {
                    bestRemaining = detail.Remaining;
                    bestTotal = detail.Total;
                }
            }

            var idsToCheck = transformed ? new[] { adjustedId } : new[] { rawId, adjustedId };

            foreach (var actionId in idsToCheck)
            {
                ConsiderAction(actionId);

                var action = sheet is null ? default : sheet.GetRow(actionId);
                if (action.RowId == 0)
                {
                    continue;
                }

                ConsiderGroup(action.CooldownGroup - 1);
                ConsiderGroup(action.AdditionalCooldownGroup - 1);
            }

            // 0 层时扇形显示"恢复到第 1 层的时间"，而不是整个池子（60s → 显示 30s）
            if (maxCharges > 1 && cell.Charges == 0 && cell.ChargeRemaining > 0)
            {
                bestRemaining = cell.ChargeRemaining;
                bestTotal = cell.ChargeTotal;
            }

            if (bestRemaining > 0)
            {
                cell.CooldownRemaining = bestRemaining;
                cell.CooldownTotal = bestTotal;
            }

            if (gcdRemaining > 0)
            {
                cell.GcdRemaining = gcdRemaining;
                cell.GcdTotal = gcdTotal;
            }

            cell.IsProc = false;

            // MP 不足灰化（PrimaryCostType == 1 视为 MP）；
            // 充能技能只要还有层数就保持可用，0 层才算不可用
            var mpShort = actionRow.RowId != 0
                && actionRow.PrimaryCostType == 1
                && actionRow.PrimaryCostValue > 0
                && actionRow.PrimaryCostValue > player.CurrentMp;

            cell.IsUsable = !mpShort && (maxCharges <= 1 || cell.Charges > 0);
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] 网格槽位解析失败 ({binding.HotbarId},{binding.SlotIndex}): {ex.Message}");
        }
    }
}
