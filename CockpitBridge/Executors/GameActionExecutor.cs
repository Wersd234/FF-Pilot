using System;
using System.Threading.Tasks;
using CockpitBridge.Dto;
using Dalamud.Plugin.Services;

namespace CockpitBridge.Executors;

/// <summary>
/// 指令执行器。铁律：任何来自 WebSocket 的指令都必须经
/// <see cref="IFramework.RunOnFrameworkThread(Func{Task})"/> 切回主线程再碰游戏对象。
/// </summary>
public sealed class GameActionExecutor
{
    private readonly IFramework framework;
    private readonly IObjectTable objectTable;
    private readonly ITargetManager targetManager;
    private readonly IPluginLog log;

    public GameActionExecutor(
        IFramework framework,
        IObjectTable objectTable,
        ITargetManager targetManager,
        IPluginLog log)
    {
        this.framework = framework;
        this.objectTable = objectTable;
        this.targetManager = targetManager;
        this.log = log;
    }

    public async Task<AckDto> HandleAsync(CommandDto command)
    {
        switch (command.Type)
        {
            case "ping":
                return Ack(command, true, null);

            case "target_member":
                return await this.SetTargetAsync(command);

            case "clear_target":
                return await this.RunOnMainAsync(
                    () => this.targetManager.Target = null,
                    command);

            case "target_focus":
                return await this.RunOnMainAsync(
                    () =>
                    {
                        var current = this.targetManager.Target;
                        if (current is not null)
                        {
                            this.targetManager.FocusTarget = current;
                        }
                    },
                    command);

            default:
                return Ack(command, false, "bad_params");
        }
    }

    private async Task<AckDto> SetTargetAsync(CommandDto command)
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

        return await this.RunOnMainAsync(
            () => this.targetManager.Target = target,
            command);
    }

    private async Task<AckDto> RunOnMainAsync(Action action, CommandDto command)
    {
        try
        {
            await this.framework.RunOnFrameworkThread(action);
            return Ack(command, true, null);
        }
        catch (Exception ex)
        {
            this.log.Warning($"[MS-HUD] 指令 {command.Type} 执行失败: {ex.Message}");
            return Ack(command, false, "exec_failed");
        }
    }

    private static AckDto Ack(CommandDto command, bool ok, string? reason) => new()
    {
        Id = command.Id,
        Ok = ok,
        Reason = reason,
        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
    };
}
