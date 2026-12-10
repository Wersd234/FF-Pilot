using System;
using System.Collections.Generic;
using CockpitBridge.Dto;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;

namespace CockpitBridge.Collectors;

/// <summary>
/// 目标/焦点的战斗信息：血量、咏唱、以及"自己挂上去的"状态。
/// 全部走 Dalamud 的公开属性（内部是结构体字段读取），只读，framework 线程调用。
/// </summary>
public sealed unsafe class TargetCollector
{
    private const int MaxOwnStatuses = 8;

    /// <summary>四奶的 DOT 名字（国服文本）。用 SourceId 过滤后再按名字挑，避免把搭档的毒算成自己的。</summary>
    private static readonly HashSet<string> HealerDotNames = new()
    {
        // 白魔
        "疾风", "烈风", "天辉",
        // 学者
        "毒菌", "猛毒菌", "蛊毒法",
        // 占星
        "烧灼", "炽灼", "焚灼",
        // 贤者
        "均衡注药", "均衡注药II", "均衡注药III",
    };

    private readonly ITargetManager targetManager;
    private readonly IObjectTable objectTable;
    private readonly IPlayerState playerState;
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;

    private Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Action>? actionSheet;
    private Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Status>? statusSheet;

    public TargetCollector(
        ITargetManager targetManager,
        IObjectTable objectTable,
        IPlayerState playerState,
        IDataManager dataManager,
        IPluginLog log)
    {
        this.targetManager = targetManager;
        this.objectTable = objectTable;
        this.playerState = playerState;
        this.dataManager = dataManager;
        this.log = log;
    }

    public TargetInfoDto? CollectTarget() => this.Collect(this.targetManager.Target);

    public TargetInfoDto? CollectFocus() => this.Collect(this.targetManager.FocusTarget);

    private TargetInfoDto? Collect(IGameObject? gameObject)
    {
        if (gameObject is null || gameObject.Address == IntPtr.Zero)
        {
            return null;
        }

        var dto = new TargetInfoDto
        {
            EntityId = gameObject.EntityId,
            Name = gameObject.Name.TextValue,
        };

        try
        {
            if (gameObject is ICharacter character)
            {
                dto.Hp = character.CurrentHp;
                dto.MaxHp = character.MaxHp;
            }

            if (gameObject is IBattleChara battle)
            {
                dto.IsCasting = battle.IsCasting;
                dto.CastId = battle.CastActionId;
                dto.CastElapsed = battle.CurrentCastTime;
                dto.CastTotal = battle.TotalCastTime;
                if (dto.IsCasting && dto.CastId != 0)
                {
                    dto.CastName = this.LookupActionName(dto.CastId);
                }

                this.CollectOwnStatuses(battle, dto);
                this.CollectAllStatuses(battle, dto);
            }

            dto.IsHostileTarget = IsHostile(gameObject);

            // 自己的 DOT：OwnStatuses 已经按 SourceId 过滤过，这里只按名字挑
            if (dto.IsHostileTarget)
            {
                foreach (var own in dto.OwnStatuses)
                {
                    if (own.Remaining > 0 && HealerDotNames.Contains(own.Name))
                    {
                        dto.DotName = own.Name;
                        dto.DotRemaining = own.Remaining;
                        break;
                    }
                }
            }

            // ToT：Character.TargetId 是字段，读出来再按 ObjectId 反查名字
            dto.TargetOfTargetName = this.ResolveTargetOfTarget(gameObject);
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] 目标信息读取失败: {ex.Message}");
        }

        return dto;
    }

    private unsafe string ResolveTargetOfTarget(IGameObject gameObject)
    {
        try
        {
            if (gameObject.Address == IntPtr.Zero)
            {
                return string.Empty;
            }

            var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)gameObject.Address;
            var targetId = character->TargetId.Id;
            if (targetId == 0)
            {
                return string.Empty;
            }

            var target = this.objectTable.SearchById(targetId);
            return target?.Name.TextValue ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>目标身上的全部状态（最多 24 条），前端用它点亮雪仇/牵制/昏乱等团减灯。</summary>
    private void CollectAllStatuses(IBattleChara battle, TargetInfoDto dto)
    {
        try
        {
            var statuses = battle.StatusList;
            var sheet = this.GetStatusSheet();

            for (var i = 0; i < statuses.Length && dto.Statuses.Count < 24; i++)
            {
                var status = statuses[i];
                if (status is null || status.StatusId == 0)
                {
                    continue;
                }

                uint iconId = 0;
                var name = string.Empty;
                var canDispel = false;
                try
                {
                    var row = sheet?.GetRow(status.StatusId);
                    if (row is { } r)
                    {
                        iconId = r.Icon;
                        name = r.Name.ToString();
                        canDispel = r.CanDispel;
                    }
                }
                catch
                {
                    // 忽略单条查询失败
                }

                dto.Statuses.Add(new StatusDto
                {
                    Id = status.StatusId,
                    IconId = iconId,
                    Name = name,
                    Remaining = status.RemainingTime,
                    Stacks = status.Param,
                    CanDispel = canDispel,
                });
            }
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] 目标状态列举失败: {ex.Message}");
        }
    }

    /// <summary>只保留 SourceId 是自己的状态，等于"我上的 DOT / 团辅"。</summary>
    /// <summary>
    /// 是否"需要上 DOT 的敌人"。
    /// 注意：剧情辅助器的 NPC 队友 ObjectKind 也是 BattleNpc，必须靠 BattleNpcKind 区分，
    /// 否则选中阿尔菲诺也会报 NO DOT。
    /// </summary>
    private static bool IsHostile(IGameObject gameObject)
    {
        if (gameObject.ObjectKind != ObjectKind.BattleNpc)
        {
            return false;
        }

        if (gameObject is not IBattleNpc npc)
        {
            return true;
        }

        return npc.BattleNpcKind is BattleNpcSubKind.Combatant
            or BattleNpcSubKind.BNpcPart
            or BattleNpcSubKind.None;
    }

    private void CollectOwnStatuses(IBattleChara battle, TargetInfoDto dto)
    {
        try
        {
            var localId = this.playerState.EntityId;
            var statuses = battle.StatusList;
            var sheet = this.GetStatusSheet();

            for (var i = 0; i < statuses.Length && dto.OwnStatuses.Count < MaxOwnStatuses; i++)
            {
                var status = statuses[i];
                if (status is null || status.StatusId == 0 || status.SourceId != localId)
                {
                    continue;
                }

                uint iconId = 0;
                var name = string.Empty;
                try
                {
                    var row = sheet?.GetRow(status.StatusId);
                    if (row is { } r)
                    {
                        iconId = r.Icon;
                        name = r.Name.ToString();
                    }
                }
                catch
                {
                    // 查不到就只显示秒数
                }

                dto.OwnStatuses.Add(new StatusDto
                {
                    Id = status.StatusId,
                    IconId = iconId,
                    Name = name,
                    Remaining = status.RemainingTime,
                    Stacks = status.Param,
                });
            }
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] 自身状态过滤失败: {ex.Message}");
        }
    }

    private string LookupActionName(uint actionId)
    {
        try
        {
            this.actionSheet ??= this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
            var row = this.actionSheet?.GetRow(actionId);
            if (row is { } action)
            {
                var name = action.Name.ToString();
                if (name.Length > 0)
                {
                    return name;
                }
            }
        }
        catch
        {
            // 名字查不到就留空，UI 会退化成"咏唱中"
        }

        return string.Empty;
    }

    private Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Status>? GetStatusSheet()
    {
        if (this.statusSheet is not null)
        {
            return this.statusSheet;
        }

        try
        {
            this.statusSheet = this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Status>();
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] Status 表加载失败: {ex.Message}");
        }

        return this.statusSheet;
    }
}
