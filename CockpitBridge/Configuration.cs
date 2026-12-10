using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Dalamud.Plugin;
using Newtonsoft.Json;

namespace CockpitBridge;

/// <summary>
/// 插件配置。绑定表在 M2 才会被消费，但结构先立好，避免之后迁移。
/// </summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>监听端口。被占用时 LocalBridgeServer 会顺延并写回实际端口。</summary>
    public int Port { get; set; } = 37990;

    /// <summary>
    /// 点格子时是否先选中该行队友。**默认关闭**（=单次触控只产生一个原生动作）。
    /// </summary>
    public bool RowTargeting { get; set; }

    /// <summary>推送频率，毫秒。20Hz = 50。</summary>
    public int PushIntervalMs { get; set; } = 50;

    /// <summary>网格尺寸。协议里也会广播，前端不硬编码。</summary>
    public int GridRows { get; set; } = 8;

    public int GridCols { get; set; } = 5;

    /// <summary>键为 "row,col"，值为绑定的热键栏坐标。M1 只持久化，不消费。</summary>
    public Dictionary<string, CellBinding> Bindings { get; set; } = new();

    [JsonIgnore]
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pi) => this.pluginInterface = pi;

    public void Save() => this.pluginInterface?.SavePluginConfig(this);

    public CellBinding? GetBinding(int row, int col)
        => this.Bindings.TryGetValue($"{row},{col}", out var b) ? b : null;

    public void SetBinding(int row, int col, CellBinding? binding)
    {
        var key = $"{row},{col}";
        if (binding is null)
        {
            this.Bindings.Remove(key);
        }
        else
        {
            this.Bindings[key] = binding;
        }
    }
}

[Serializable]
public sealed class CellBinding
{
    /// <summary>0 基热键栏索引（0 = 游戏内"热键栏 1"）。</summary>
    public int HotbarId { get; set; }

    /// <summary>0–11。</summary>
    public int SlotIndex { get; set; }
}
