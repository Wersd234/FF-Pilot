using System;
using System.IO;
using CockpitBridge.Collectors;
using CockpitBridge.Executors;
using CockpitBridge.Server;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace CockpitBridge;

public sealed class Plugin : IDalamudPlugin
{
    private readonly Configuration configuration;
    private readonly LocalBridgeServer server;
    private readonly SnapshotBroadcaster broadcaster;
    private readonly IPartyList partyList;
    private readonly IBuddyList buddyList;
    private readonly IFramework framework;
    private readonly IPluginLog log;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        IFramework framework,
        IPluginLog log,
        IPartyList partyList,
        IBuddyList buddyList,
        IObjectTable objectTable,
        ITargetManager targetManager,
        IPlayerState playerState,
        ICondition condition,
        IDataManager dataManager,
        IJobGauges jobGauges,
        ITextureProvider textureProvider,
        ITextureReadbackProvider textureReadbackProvider)
    {
        this.framework = framework;
        this.log = log;

        this.configuration = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        this.configuration.Initialize(pluginInterface);

        var self = new SelfCollector(objectTable, targetManager, playerState, condition);
        var party = new PartyCollector(partyList, buddyList, objectTable, dataManager, log);
        var grid = new GridCollector(dataManager, log);
        var target = new TargetCollector(targetManager, objectTable, playerState, dataManager, log);
        var jobGauge = new JobGaugeCollector(jobGauges, playerState, dataManager, log);

        var executor = new GameActionExecutor(
            framework,
            objectTable,
            targetManager,
            partyList,
            dataManager,
            this.configuration,
            log);

        var iconExporter = new IconExporter(
            textureProvider,
            textureReadbackProvider,
            Path.Combine(Path.GetTempPath(), "MS-HUD"),
            log);

        this.server = new LocalBridgeServer(
            this.configuration.Port,
            pluginInterface.AssemblyLocation?.DirectoryName ?? string.Empty,
            log);

        if (this.server.Port != this.configuration.Port)
        {
            this.log.Information($"[MS-HUD] 端口 {this.configuration.Port} 被占用，改用 {this.server.Port}");
            this.configuration.Port = this.server.Port;
            this.configuration.Save();
        }

        this.broadcaster = new SnapshotBroadcaster(self, party, grid, target, jobGauge, this.server, this.configuration, log);
        this.partyList = partyList;
        this.buddyList = buddyList;
        this.server.Handler = executor.HandleAsync;
        this.server.HelloProvider = this.broadcaster.BuildHello;
        this.server.IconProvider = iconId => iconExporter.GetPngAsync(iconId);
        this.server.Start();

        this.framework.Update += this.OnFrameworkUpdate;

        this.log.Information(
            $"[MS-HUD] Bridge 已启动: http://127.0.0.1:{this.server.Port}/ui/debug.html " +
            $"(图标缓存 {iconExporter.CacheDirectory})");
    }

    public string Name => "MS-HUD Cockpit Bridge";

    private void OnFrameworkUpdate(IFramework framework)
    {
        this.broadcaster.diag = $"party={this.partyList.Length} buddy={this.buddyList.Length}";
        this.broadcaster.OnFrameworkUpdate();
    }

    public void Dispose()
    {
        this.framework.Update -= this.OnFrameworkUpdate;
        this.server.Dispose();
        this.log.Information("[MS-HUD] Bridge 已停止");
    }
}
