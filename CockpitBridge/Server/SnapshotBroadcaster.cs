using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using CockpitBridge.Collectors;
using CockpitBridge.Dto;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace CockpitBridge.Server;

/// <summary>
/// 20Hz 快照推送：节流 + 变化检测 + 500ms 强制心跳。
/// 必须只在 framework 线程调用。
/// </summary>
public sealed class SnapshotBroadcaster
{
    private const long HeartbeatMs = 500;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly SelfCollector self;
    private readonly PartyCollector party;
    private readonly GridCollector gridCollector;
    private readonly TargetCollector targetCollector;
    /// <summary>极限技能量：纯字段读取（BarCount / CurrentUnits / BarUnits）。</summary>
    private static unsafe LimitBreakDto? CollectLimitBreak()
    {
        try
        {
            var controller = LimitBreakController.Instance();
            if (controller is null)
            {
                return null;
            }

            var bars = Math.Max(1, (int)controller->BarCount);
            var barUnits = (int)controller->BarUnits;
            var current = (int)controller->CurrentUnits;
            var total = Math.Max(1, barUnits * bars);
            var percent = Math.Clamp(current / (double)total, 0, 1);

            return new LimitBreakDto
            {
                Current = current,
                BarUnits = barUnits,
                Bars = bars,
                Percent = Math.Round(percent, 4),
                Ready = percent >= 0.999,
            };
        }
        catch
        {
            return null;
        }
    }

    private readonly JobGaugeCollector gaugeCollector;

    /// <summary>由 Plugin 每帧写入，供前端/探针核对队伍来源。</summary>
    public string diag = string.Empty;
    private readonly LocalBridgeServer server;
    private readonly Configuration config;
    private readonly IPluginLog log;

    private readonly PlayerDto player = new();
    private readonly List<PartyMemberDto> partyBuffer = new();
    private readonly GridDto gridBuffer = new();
    private readonly List<GridCellDto> globalsBuffer = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private long lastPushMs;
    private long lastForcedMs;
    private string lastPayload = string.Empty;

    public SnapshotBroadcaster(
        SelfCollector self,
        PartyCollector party,
        GridCollector gridCollector,
        TargetCollector targetCollector,
        JobGaugeCollector gaugeCollector,
        LocalBridgeServer server,
        Configuration config,
        IPluginLog log)
    {
        this.self = self;
        this.party = party;
        this.gridCollector = gridCollector;
        this.targetCollector = targetCollector;
        this.gaugeCollector = gaugeCollector;
        this.server = server;
        this.config = config;
        this.log = log;
    }

    public string BuildHello()
    {
        var hello = new HelloDto
        {
            InGame = this.self.IsLoaded,
            Timestamp = Now(),
            Grid = new GridInfoDto
            {
                Rows = this.config.GridRows,
                Cols = this.config.GridCols,
                Bound = this.config.Bindings.Count,
                RowTargeting = this.config.RowTargeting,
            },
        };
        return JsonSerializer.Serialize(hello, JsonOptions);
    }

    public void OnFrameworkUpdate()
    {
        try
        {
            if (!this.self.IsLoaded)
            {
                return;
            }

            var now = this.clock.ElapsedMilliseconds;
            var interval = Math.Max(10, this.config.PushIntervalMs);
            if (now - this.lastPushMs < interval)
            {
                return;
            }

            this.lastPushMs = now;

            this.self.Collect(this.player);
            this.party.Collect(this.player, this.partyBuffer);
            this.gridCollector.Collect(this.config, this.partyBuffer, this.player, this.gridBuffer);
            this.gridCollector.CollectGlobals(this.config, this.player, this.globalsBuffer);

            var snapshot = new SnapshotDto
            {
                Timestamp = Now(),
                InCombat = this.self.InCombat,
                Player = this.player,
                Party = this.partyBuffer,
                Grid = this.gridBuffer,
                Globals = this.globalsBuffer,
                Target = this.targetCollector.CollectTarget(),
                Focus = this.targetCollector.CollectFocus(),
                Gauge = this.gaugeCollector.Collect(),
                Diag = this.diag,
                LimitBreak = CollectLimitBreak(),
                GroundEffects = GroundEffectTracker.Snapshot(),
            };

            var payload = JsonSerializer.Serialize(snapshot, JsonOptions);
            var force = now - this.lastForcedMs >= HeartbeatMs;
            if (!force && payload == this.lastPayload)
            {
                return;
            }

            this.lastPayload = payload;
            this.lastForcedMs = now;
            this.server.Broadcast(payload);
        }
        catch (Exception ex)
        {
            // 绝不让异常冒泡进游戏主循环
            this.log.Debug($"[MS-HUD] 快照推送异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
