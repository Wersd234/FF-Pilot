using System;
using System.Threading.Tasks;
using CockpitBridge.Dto;
using Dalamud.Plugin.Services;

namespace CockpitBridge.Executors;

/// <summary>
/// 指令执行器。
///
/// 铁律（踩过一次坑）：**任何触碰游戏对象的代码都必须在 framework 线程内**，
/// 包括 objectTable.SearchByEntityId、targetManager.Target 的读取。
/// Dalamud v15 对这些访问有线程护栏，跨线程会抛 "Not on main thread!"。
/// 因此这里不把校验放在外层——整段 switch 都在 RunOnFrameworkThread 内部完成。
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
        // ping 不碰游戏状态，不必切线程
        if (command.Type == "ping")
        {
            return Ack(command, true, null);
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

            default:
                return Ack(command, false, "bad_params");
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
