using System;
using System.Collections.Generic;
using CockpitBridge.Dto;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace CockpitBridge.Collectors;

/// <summary>
/// 8×5 网格采集：按绑定表把每个格子解析成槽位快照。
/// 只读，必须在 framework 线程调用。
/// </summary>
public sealed unsafe class GridCollector
{
    private readonly IPluginLog log;

    public GridCollector(IPluginLog log)
    {
        this.log = log;
    }

    public void Collect(Configuration config, List<PartyMemberDto> party, GridDto grid)
    {
        grid.Rows = Math.Max(1, config.GridRows);
        grid.Cols = Math.Max(1, config.GridCols);
        grid.RowTargeting = config.RowTargeting;
        grid.Cells.Clear();

        var module = RaptureHotbarModule.Instance();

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

                this.FillSlot(module, binding, cell);
                grid.Cells.Add(cell);
            }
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

    private void FillSlot(RaptureHotbarModule* module, CellBinding binding, GridCellDto cell)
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

            // ApparentActionId 是引擎算好的"当前实际技能"（连击替换后），优先用它
            cell.ActionId = slot->ApparentActionId != 0 ? slot->ApparentActionId : slot->CommandId;

            // ⚠ 危险区：以下 HotbarSlot 成员函数在 CS 7.58 下从插件调用会触发原生访问冲突，
            // 直接把 ffxiv_dx11.exe 打死（见 docs/07 §2.6 的崩溃栈）：
            //   GetApparentIconRecastCharges() / IsSlotUsable() / IsActionHighlighted()
            //   / GetSlotActionCooldownPercentage()
            // 已全部移除。冷却/充能/Proc 改由 ActionManager 冷却组在后续版本实现，
            // 在此之前这里只做纯字段读取（安全）。
            cell.IsUsable = true;
            cell.IsProc = false;
            cell.Charges = 1;
            cell.MaxCharges = 1;
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] 网格槽位解析失败 ({binding.HotbarId},{binding.SlotIndex}): {ex.Message}");
        }
    }
}
