using CockpitBridge.Dto;
using Dalamud.Plugin.Services;

namespace CockpitBridge.Collectors;

/// <summary>
/// 自身状态采集：职业/等级/HP/MP/目标/焦点。
/// 注意 API 15 里本地玩家在 IObjectTable.LocalPlayer，静态信息在 IPlayerState。
/// </summary>
public sealed class SelfCollector
{
    private readonly IObjectTable objectTable;
    private readonly ITargetManager targetManager;
    private readonly IPlayerState playerState;
    private readonly ICondition condition;

    public SelfCollector(
        IObjectTable objectTable,
        ITargetManager targetManager,
        IPlayerState playerState,
        ICondition condition)
    {
        this.objectTable = objectTable;
        this.targetManager = targetManager;
        this.playerState = playerState;
        this.condition = condition;
    }

    public bool IsLoaded => this.playerState.IsLoaded;

    public bool InCombat
    {
        get
        {
            try
            {
                return this.condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat];
            }
            catch
            {
                return false;
            }
        }
    }

    public void Collect(PlayerDto player)
    {
        var state = this.playerState;
        var (abbr, role) = JobInfo.Get(state.ClassJob.RowId);

        player.Name = state.CharacterName;
        player.EntityId = state.EntityId;
        player.JobAbbr = abbr;
        player.Role = role;
        player.Level = state.Level;

        var local = this.objectTable.LocalPlayer;
        if (local is not null)
        {
            player.CurrentHp = local.CurrentHp;
            player.MaxHp = local.MaxHp;
            player.CurrentMp = (ushort)local.CurrentMp;
            player.MaxMp = (ushort)local.MaxMp;
            player.IsDead = local.IsDead;
        }

        player.TargetEntityId = (uint)(this.targetManager.Target?.EntityId ?? 0);
        player.FocusEntityId = (uint)(this.targetManager.FocusTarget?.EntityId ?? 0);
    }
}
