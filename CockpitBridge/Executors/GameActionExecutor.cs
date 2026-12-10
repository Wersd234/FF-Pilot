using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CockpitBridge.Dto;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace CockpitBridge.Executors;

/// <summary>
/// 指令执行器。
///
/// 铁律（踩过一次坑）：**任何触碰游戏对象的代码都必须在 framework 线程内**，
/// 包括 objectTable.SearchByEntityId、targetManager.Target 的读取。
/// 因此整段 switch 都在 RunOnFrameworkThread 内部完成。
///
/// 去抖：同一目标 / 同一格（含"两个格子绑同一槽位"）在窗口内只执行一次，
/// 后续回 debounced，让前端做红色闪边反馈。
/// </summary>
public sealed class GameActionExecutor
{
    private const int CellDebounceMs = 120;
    private const int TargetDebounceMs = 80;

    private readonly IFramework framework;
    private readonly IObjectTable objectTable;
    private readonly ITargetManager targetManager;
    private readonly IPartyList partyList;
    private readonly IDataManager dataManager;
    private readonly Configuration configuration;
    private readonly IPluginLog log;

    private Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Action>? actionSheet;

    private readonly Dictionary<string, long> lastRunAt = new();
    private readonly object debounceGate = new();

    public GameActionExecutor(
        IFramework framework,
        IObjectTable objectTable,
        ITargetManager targetManager,
        IPartyList partyList,
        IDataManager dataManager,
        Configuration configuration,
        IPluginLog log)
    {
        this.framework = framework;
        this.objectTable = objectTable;
        this.targetManager = targetManager;
        this.partyList = partyList;
        this.dataManager = dataManager;
        this.configuration = configuration;
        this.log = log;
    }

    public async Task<AckDto> HandleAsync(CommandDto command)
    {
        if (command.Type == "ping")
        {
            return Ack(command, true, null);
        }

        if (this.IsDebounced(command, out var debouncedKey))
        {
            return Ack(command, false, "debounced");
        }

        try
        {
            return await this.framework.RunOnFrameworkThread(() => this.Execute(command)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            this.log.Warning($"[MS-HUD] 指令 {command.Type} 执行失败: {ex.GetType().Name}: {ex.Message}");
            return Ack(command, false, "exec_failed");
        }
    }

    /// <summary>只在 framework 线程上被调用。</summary>
    private AckDto Execute(CommandDto command)
    {
        switch (command.Type)
        {
            case "target_member":
            {
                if (command.EntityId == 0)
                {
                    return Ack(command, false, "bad_params");
                }

                var target = this.objectTable.SearchByEntityId(command.EntityId);
                if (target is null)
                {
                    return Ack(command, false, "not_found");
                }

                this.targetManager.Target = target;
                return Ack(command, true, null);
            }

            case "clear_target":
                this.targetManager.Target = null;
                return Ack(command, true, null);

            case "target_nearest_enemy":
                return this.TargetNearestEnemy(command);

            case "use_limit_break":
                return this.UseLimitBreak(command);

            case "target_focus":
            {
                var current = this.targetManager.Target;
                if (current is null)
                {
                    return Ack(command, false, "not_found");
                }

                this.targetManager.FocusTarget = current;
                return Ack(command, true, null);
            }

            case "trigger_cell":
                return this.TriggerCell(command);

            case "trigger_global":
                return this.TriggerGlobal(command);

            case "play_card":
                return this.PlayCard(command);

            case "set_global_binding":
                return this.SetGlobalBinding(command);

            case "fill_bindings":
                return this.FillBindings(command);

            case "bind_cells":
                return this.BindCells(command);

            case "clear_global_binding":
                return this.ClearGlobalBinding(command);

            case "set_binding":
                return this.SetBinding(command);

            case "clear_binding":
                return this.ClearBinding(command);

            case "set_row_targeting":
                this.configuration.RowTargeting = command.Enabled;
                this.configuration.Save();
                return Ack(command, true, null);

            case "set_ground_mode":
            {
                var mode = string.Equals(command.Text, "auto", StringComparison.OrdinalIgnoreCase) ? "auto" : "native";
                this.configuration.GroundMode = mode;
                this.configuration.Save();
                return Ack(command, true, mode);
            }

            case "set_cooldown_enabled":
                this.configuration.EnableCooldown = command.Enabled;
                this.configuration.Save();
                return Ack(command, true, null);

            case "probe_cd":
                return this.ProbeCooldown(command);

            case "probe_action":
                return this.ProbeAction(command);

            case "probe_actions":
                return this.ProbeActions(command);

            case "probe_cell":
                return this.ProbeCell(command);

            default:
                return Ack(command, false, "bad_params");
        }
    }

    /// <summary>
    /// 冷却探针：灰度验证 ActionManager.Cooldowns 的字段读取路径是否安全。
    /// 返回值塞进 ack.reason，形如 "cd:total/remaining/entries"。
    /// </summary>
    /// <summary>探针：查 Action 表的 costType / costValue / maxCharges / recast，用于确认"缺蓝灰化"用的字段是否正确。</summary>
    /// <summary>探针：按名字片段搜索 Action 表，返回 id:name:icon，用来定位"出卡"到底该用哪个 ID。</summary>
    private AckDto ProbeActions(CommandDto command)
    {
        try
        {
            this.actionSheet ??= this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
            if (this.actionSheet is null || command.Text.Length == 0)
            {
                return Ack(command, false, "bad_params");
            }

            var hits = new List<string>();
            for (uint id = 1; id <= 40000 && hits.Count < 12; id++)
            {
                var action = this.actionSheet.GetRow(id);
                if (action.RowId == 0)
                {
                    continue;
                }

                var name = action.Name.ToString();
                if (name.Length > 0 && name.Contains(command.Text, StringComparison.Ordinal))
                {
                    hits.Add($"{id}:{name}:{action.Icon}");
                }
            }

            return Ack(command, true, "hits=" + string.Join(";", hits));
        }
        catch (Exception ex)
        {
            return Ack(command, false, $"probe_failed:{ex.GetType().Name}");
        }
    }

    /// <summary>
    /// 探针：把一个热键栏槽位的原始字段、Action 表数值、以及所有相关冷却组条目打出来。
    /// 用来核对充能层数算得对不对。
    /// </summary>
    private unsafe AckDto ProbeCell(CommandDto command)
    {
        var module = RaptureHotbarModule.Instance();
        if (module == null)
        {
            return Ack(command, false, "not_in_game");
        }

        var slot = module->GetSlotById((uint)command.HotbarId, (uint)command.SlotIndex);
        if (slot == null)
        {
            return Ack(command, false, "not_found");
        }

        var rawId = slot->CommandId;
        var adjId = slot->ApparentActionId != 0 ? slot->ApparentActionId : rawId;

        var sb = new StringBuilder();
        sb.Append($"type={slot->CommandType} raw={rawId} adj={adjId} empty={slot->IsEmpty}");

        this.actionSheet ??= this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
        foreach (var id in new[] { rawId, adjId })
        {
            var action = this.actionSheet is null ? default : this.actionSheet.GetRow(id);
            if (action.RowId == 0)
            {
                continue;
            }

            sb.Append(
                $" | {id}: maxCh={action.MaxCharges} rec100={action.Recast100ms}" +
                $" cg={action.CooldownGroup} acg={action.AdditionalCooldownGroup}" +
                $" area={action.TargetArea} cost={action.PrimaryCostType}/{action.PrimaryCostValue}");
        }

        var manager = ActionManager.Instance();
        if (manager != null)
        {
            var span = manager->Cooldowns;
            for (var i = 0; i < span.Length; i++)
            {
                ref var detail = ref span[i];
                if (!detail.IsActive)
                {
                    continue;
                }

                if (detail.ActionId == rawId || detail.ActionId == adjId)
                {
                    sb.Append($" | g{i}: act={detail.ActionId} total={detail.Total:F1} elapsed={detail.Elapsed:F1}");
                }
            }
        }

        return Ack(command, true, sb.ToString());
    }

    private AckDto ProbeAction(CommandDto command)
    {
        try
        {
            this.actionSheet ??= this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
            var row = this.actionSheet?.GetRow(command.ActionId);
            if (row is { } action)
            {
                return Ack(command, true,
                    $"action:type={action.PrimaryCostType},cost={action.PrimaryCostValue}," +
                    $"maxCharges={action.MaxCharges},recast={action.Recast100ms / 10.0:F1}s," +
                    $"name={(action.Name.ToString().Length > 0 ? action.Name.ToString() : "?")}");
            }

            return Ack(command, false, "not_found");
        }
        catch (Exception ex)
        {
            return Ack(command, false, $"probe_failed:{ex.GetType().Name}");
        }
    }

    private AckDto ProbeCooldown(CommandDto command)
    {
        try
        {
            var map = Collectors.GridCollector.BuildCooldownMap();
            if (command.ActionId != 0 && map.TryGetValue(command.ActionId, out var hit))
            {
                return Ack(command, true, $"cd:{hit.Total:F2}/{hit.Remaining:F2}/{map.Count}");
            }

            // 没有指定 actionId 时，把当前活跃的冷却列出来（最多 6 条）
            var parts = map
                .OrderByDescending(kv => kv.Value.Remaining)
                .Take(6)
                .Select(kv => $"{kv.Key}@{kv.Value.Remaining:F1}s/{kv.Value.Total:F1}s");

            return Ack(command, true, $"cd:none/{map.Count}|" + string.Join(";", parts));
        }
        catch (Exception ex)
        {
            return Ack(command, false, $"probe_failed:{ex.GetType().Name}");
        }
    }

    private unsafe AckDto TriggerCell(CommandDto command)
    {
        if (command.Row < 0 || command.Row >= this.configuration.GridRows ||
            command.Col < 0 || command.Col >= this.configuration.GridCols)
        {
            return Ack(command, false, "bad_params");
        }

        var binding = this.configuration.GetBinding(command.Row, command.Col);
        if (binding is null)
        {
            return Ack(command, false, "unbound");
        }

        // 行指向：先选中本行队友再施放（默认关闭）
        if (this.configuration.RowTargeting)
        {
            var entityId = this.ResolveRowEntityId(command.Row);
            if (entityId == 0)
            {
                return Ack(command, false, "target_missing");
            }

            var memberObject = this.objectTable.SearchByEntityId(entityId);
            if (memberObject is null)
            {
                return Ack(command, false, "target_missing");
            }

            this.targetManager.Target = memberObject;
        }

        var module = RaptureHotbarModule.Instance();
        if (module == null)
        {
            return Ack(command, false, "not_in_game");
        }

        return this.ExecuteSlot(binding.HotbarId, binding.SlotIndex, command);
    }

    /// <summary>
    /// 执行一个热键栏槽位。
    /// 地面目标技能（地星 / 庇护所 / 罩子 / 礼仪之铃第一段）不走热键触发，
    /// 否则会在主屏弹出准星等人点地面；这里直接落到目标（或自己）脚下。
    /// </summary>
    private unsafe AckDto ExecuteSlot(int hotbarId, int slotIndex, CommandDto command)
    {
        var module = RaptureHotbarModule.Instance();
        if (module == null)
        {
            return Ack(command, false, "not_in_game");
        }

        var slot = module->GetSlotById((uint)hotbarId, (uint)slotIndex);
        if (slot == null || slot->IsEmpty)
        {
            return Ack(command, false, "not_found");
        }

        var rawId = slot->CommandId;
        var adjustedId = slot->ApparentActionId != 0 ? slot->ApparentActionId : rawId;

        if (slot->CommandType == RaptureHotbarModule.HotbarSlotType.Action && adjustedId != 0
            && string.Equals(this.configuration.GroundMode, "auto", StringComparison.OrdinalIgnoreCase))
        {
            this.actionSheet ??= this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
            var row = this.actionSheet is null ? default : this.actionSheet.GetRow(adjustedId);

            if (row.RowId != 0 && row.TargetArea)
            {
                var anchor = this.targetManager.Target ?? (IGameObject?)this.objectTable.LocalPlayer;
                var manager = ActionManager.Instance();
                if (anchor is not null && manager is not null)
                {
                    var position = anchor.Position;
                    var placed = manager->UseActionLocation(
                        ActionType.Action,
                        adjustedId,
                        anchor.GameObjectId,
                        &position,
                        0,
                        0);

                    this.log.Debug($"[MS-HUD] ground {adjustedId} -> {placed}");

                    if (placed)
                    {
                        this.actionSheet ??= this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
                        var nameRow = this.actionSheet is null ? default : this.actionSheet.GetRow(adjustedId);
                        var name = nameRow.RowId != 0 ? nameRow.Name.ToString() : $"#{adjustedId}";
                        CockpitBridge.Collectors.GroundEffectTracker.Add(name, adjustedId);
                    }

                    return Ack(command, placed, placed ? null : "exec_failed");
                }
            }
        }

        var result = module->ExecuteSlotById((uint)hotbarId, (uint)slotIndex);
        this.log.Debug($"[MS-HUD] ExecuteSlotById({hotbarId},{slotIndex}) -> {result}");
        return Ack(command, true, null);
    }

    /// <summary>
    /// 智能 TAB：
    /// - 当前没选中敌人（空目标或队友）→ 锁最近的敌人
    /// - 已经选中敌人 → 按距离顺序切下一只，最后一只绕回第一只
    /// 只认 Combatant / BNpcPart，且要求可选中、存活、50 米内。
    /// </summary>
    /// <summary>
    /// 放极限技：动作 ID 由 LimitBreakController.GetActionId 按职业/等级算出来，
    /// 因为治疗/TANK/DPS 的 LB 是不同 Action。
    /// </summary>
    private unsafe AckDto UseLimitBreak(CommandDto command)
    {
        var player = this.objectTable.LocalPlayer;
        if (player is null)
        {
            return Ack(command, false, "not_in_game");
        }

        var controller = FFXIVClientStructs.FFXIV.Client.Game.UI.LimitBreakController.Instance();
        var manager = ActionManager.Instance();
        if (controller is null || manager is null)
        {
            return Ack(command, false, "not_in_game");
        }

        uint actionId;
        try
        {
            actionId = controller->GetActionId(
                (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address,
                (byte)Math.Clamp((int)player.Level, 1, 100));
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] LB GetActionId 失败: {ex.Message}");
            return Ack(command, false, "no_lb");
        }

        if (actionId == 0)
        {
            return Ack(command, false, "no_lb");
        }

        var target = this.targetManager.Target ?? (IGameObject)player;
        var used = manager->UseAction(
            ActionType.Action,
            actionId,
            target.GameObjectId,
            0,
            ActionManager.UseActionMode.None,
            0,
            null);

        this.log.Debug($"[MS-HUD] LB {actionId} -> {used}");
        return Ack(command, used, used ? $"lb:{actionId}" : "exec_failed");
    }

    private AckDto TargetNearestEnemy(CommandDto command)
    {
        var player = this.objectTable.LocalPlayer;
        if (player is null)
        {
            return Ack(command, false, "not_in_game");
        }

        var playerPosition = player.Position;
        const float MaxRangeSq = 50f * 50f;

        var enemies = new List<(IGameObject Obj, float DistanceSq)>();
        for (var i = 0; i < this.objectTable.Length; i++)
        {
            try
            {
                if (this.objectTable[i] is not IBattleNpc npc)
                {
                    continue;
                }

                if (!npc.IsValid() || !npc.IsTargetable || npc.IsDead || npc.CurrentHp == 0)
                {
                    continue;
                }

                if (npc.BattleNpcKind is not (BattleNpcSubKind.Combatant or BattleNpcSubKind.BNpcPart))
                {
                    continue;
                }

                if (npc.EntityId == player.EntityId)
                {
                    continue;
                }

                var distance = System.Numerics.Vector3.DistanceSquared(npc.Position, playerPosition);
                if (distance > MaxRangeSq)
                {
                    continue;
                }

                enemies.Add((npc, distance));
            }
            catch
            {
                // 单个对象读取失败直接跳过
            }
        }

        if (enemies.Count == 0)
        {
            return Ack(command, false, "no_enemy");
        }

        enemies.Sort((a, b) => a.DistanceSq.CompareTo(b.DistanceSq));

        var current = this.targetManager.Target;
        var currentIndex = -1;
        if (current is not null)
        {
            currentIndex = enemies.FindIndex(e => e.Obj.GameObjectId == current.GameObjectId);
        }

        var nextIndex = currentIndex < 0 ? 0 : (currentIndex + 1) % enemies.Count;
        var next = enemies[nextIndex].Obj;
        this.targetManager.Target = next;

        return Ack(command, true, $"target:{next.Name.TextValue}#{nextIndex + 1}/{enemies.Count}");
    }
    /// 目标必须是可选中的队员；actionId 由后端在卡面解析时一并给出。
    /// </summary>
    private unsafe AckDto PlayCard(CommandDto command)
    {
        if (command.ActionId == 0)
        {
            return Ack(command, false, "bad_params");
        }

        // 没有目标时就发给自己（占星卡本来就只能对队友用，自己也算队友）
        var target = this.targetManager.Target ?? this.objectTable.LocalPlayer;
        if (target is null)
        {
            return Ack(command, false, "not_in_game");
        }

        var manager = ActionManager.Instance();
        if (manager is null)
        {
            return Ack(command, false, "not_in_game");
        }

        var used = manager->UseAction(
            ActionType.Action,
            command.ActionId,
            target.GameObjectId,
            0,
            ActionManager.UseActionMode.None,
            0,
            null);

        this.log.Debug($"[MS-HUD] play_card {command.ActionId} -> {used}");
        return Ack(command, used, used ? null : "exec_failed");
    }

    private unsafe AckDto TriggerGlobal(CommandDto command)
    {
        var index = command.Row;
        if (index < 0 || index >= Math.Max(1, this.configuration.GlobalCount))
        {
            return Ack(command, false, "bad_params");
        }

        var binding = this.configuration.GetGlobalBinding(index);
        if (binding is null)
        {
            return Ack(command, false, "unbound");
        }

        var module = RaptureHotbarModule.Instance();
        if (module == null)
        {
            return Ack(command, false, "not_in_game");
        }

        return this.ExecuteSlot(binding.HotbarId, binding.SlotIndex, command);
    }

    private AckDto SetGlobalBinding(CommandDto command)
    {
        if (command.Row < 0 || command.Row >= Math.Max(1, this.configuration.GlobalCount) ||
            command.HotbarId < 0 || command.HotbarId > 9 ||
            command.SlotIndex < 0 || command.SlotIndex > 11)
        {
            return Ack(command, false, "bad_params");
        }

        this.configuration.SetGlobalBinding(command.Row, new CellBinding
        {
            HotbarId = command.HotbarId,
            SlotIndex = command.SlotIndex,
        });
        this.configuration.Save();
        return Ack(command, true, null);
    }

    private AckDto ClearGlobalBinding(CommandDto command)
    {
        if (command.Row < 0 || command.Row >= Math.Max(1, this.configuration.GlobalCount))
        {
            return Ack(command, false, "bad_params");
        }

        this.configuration.SetGlobalBinding(command.Row, null);
        this.configuration.Save();
        return Ack(command, true, null);
    }

    /// <summary>
    /// 批量绑定：把同一个热键栏槽位写到一片格子上。
    /// Row >= 0 表示只这一行；Col >= 0 表示只这一列；都为 -1 表示全部。
    /// Text == "global" 时作用于火控按钮。
    /// </summary>
    private AckDto FillBindings(CommandDto command)
    {
        if (command.HotbarId < 0 || command.HotbarId > 9 ||
            command.SlotIndex < 0 || command.SlotIndex > 11)
        {
            return Ack(command, false, "bad_params");
        }

        var binding = new CellBinding { HotbarId = command.HotbarId, SlotIndex = command.SlotIndex };
        var count = 0;

        if (string.Equals(command.Text, "global", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 0; i < Math.Max(1, this.configuration.GlobalCount); i++)
            {
                this.configuration.SetGlobalBinding(i, binding);
                count++;
            }
        }
        else
        {
            var rows = Math.Max(1, this.configuration.GridRows);
            var cols = Math.Max(1, this.configuration.GridCols);

            for (var row = 0; row < rows; row++)
            {
                for (var col = 0; col < cols; col++)
                {
                    if (command.Row >= 0 && row != command.Row)
                    {
                        continue;
                    }

                    if (command.Col >= 0 && col != command.Col)
                    {
                        continue;
                    }

                    this.configuration.SetBinding(row, col, binding);
                    count++;
                }
            }
        }

        this.configuration.Save();
        return Ack(command, true, $"filled:{count}");
    }

    /// <summary>
    /// 自由框选：text 里是 "r,c;r,c;..." 的格子列表，一次写入同一个槽位。
    /// 用于"整行整列都不合适，只想改其中几格"的情况。
    /// </summary>
    private AckDto BindCells(CommandDto command)
    {
        if (command.HotbarId < 0 || command.HotbarId > 9 ||
            command.SlotIndex < 0 || command.SlotIndex > 11 ||
            string.IsNullOrWhiteSpace(command.Text))
        {
            return Ack(command, false, "bad_params");
        }

        var rows = Math.Max(1, this.configuration.GridRows);
        var cols = Math.Max(1, this.configuration.GridCols);
        var binding = new CellBinding { HotbarId = command.HotbarId, SlotIndex = command.SlotIndex };
        var count = 0;

        foreach (var part in command.Text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split(',');
            if (pair.Length != 2 ||
                !int.TryParse(pair[0], out var row) ||
                !int.TryParse(pair[1], out var col))
            {
                continue;
            }

            if (row < 0 || row >= rows || col < 0 || col >= cols)
            {
                continue;
            }

            this.configuration.SetBinding(row, col, binding);
            count++;
        }

        this.configuration.Save();
        return Ack(command, true, $"filled:{count}");
    }

    private AckDto SetBinding(CommandDto command)
    {
        if (command.Row < 0 || command.Row >= this.configuration.GridRows ||
            command.Col < 0 || command.Col >= this.configuration.GridCols ||
            command.HotbarId < 0 || command.HotbarId > 9 ||
            command.SlotIndex < 0 || command.SlotIndex > 11)
        {
            return Ack(command, false, "bad_params");
        }

        this.configuration.SetBinding(command.Row, command.Col, new CellBinding
        {
            HotbarId = command.HotbarId,
            SlotIndex = command.SlotIndex,
        });
        this.configuration.Save();
        return Ack(command, true, null);
    }

    private AckDto ClearBinding(CommandDto command)
    {
        if (command.Row < 0 || command.Row >= this.configuration.GridRows ||
            command.Col < 0 || command.Col >= this.configuration.GridCols)
        {
            return Ack(command, false, "bad_params");
        }

        this.configuration.SetBinding(command.Row, command.Col, null);
        this.configuration.Save();
        return Ack(command, true, null);
    }

    private uint ResolveRowEntityId(int row)
    {
        if (this.partyList.Length == 0)
        {
            // 单人：第 0 行就是自己
            return row == 0 ? (uint)(this.objectTable.LocalPlayer?.EntityId ?? 0) : 0;
        }

        if (row >= this.partyList.Length)
        {
            return 0;
        }

        return this.partyList[row]?.EntityId ?? 0;
    }

    private bool IsDebounced(CommandDto command, out string key)
    {
        key = command.Type switch
        {
            "trigger_cell" => this.PendingCellKey(command),
            "trigger_global" => $"global:{command.Row}",
            "play_card" => $"play:{command.ActionId}",
            "target_member" => $"target:{command.EntityId}",
            _ => string.Empty,
        };

        if (key.Length == 0)
        {
            return false;
        }

        var window = command.Type == "target_member" ? TargetDebounceMs : CellDebounceMs;
        var now = Environment.TickCount64;

        lock (this.debounceGate)
        {
            if (this.lastRunAt.TryGetValue(key, out var last) && now - last < window)
            {
                return true;
            }

            this.lastRunAt[key] = now;
            return false;
        }
    }

    /// <summary>
    /// 格子去抖键同时包含"格子坐标"与"解析出的槽位"，
    /// 这样两个格子绑同一技能时不会因为连点而双发。
    /// </summary>
    private string PendingCellKey(CommandDto command)
    {
        var binding = this.configuration.GetBinding(command.Row, command.Col);
        var slotKey = binding is null ? "-" : $"{binding.HotbarId}:{binding.SlotIndex}";
        return $"cell:{command.Row}:{command.Col}|slot:{slotKey}";
    }

    private static AckDto Ack(CommandDto command, bool ok, string? reason) => new()
    {
        Id = command.Id,
        Ok = ok,
        Reason = reason,
        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
    };
}
