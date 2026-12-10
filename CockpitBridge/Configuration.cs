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
    public int Version { get; set; } = 4;

    /// <summary>监听端口。被占用时 LocalBridgeServer 会顺延并写回实际端口。</summary>
    public int Port { get; set; } = 37990;

    /// <summary>
    /// 点格子时是否先选中该行队友。**默认关闭**（=单次触控只产生一个原生动作）。
    /// </summary>
    public bool RowTargeting { get; set; }

    /// <summary>推送频率，毫秒。20Hz = 50。</summary>
    public int PushIntervalMs { get; set; } = 50;

    /// <summary>
    /// 是否读取冷却（ActionManager.Cooldowns 字段级读取）。
    /// 默认关闭：该路径尚未在真机验证过，先用 probe_cd 探针确认安全再打开。
    /// </summary>
    public bool EnableCooldown { get; set; }

    /// <summary>网格尺寸。协议里也会广播，前端不硬编码。</summary>
    public int GridRows { get; set; } = 8;

    public int GridCols { get; set; } = 6;

    /// <summary>键为 "row,col"，值为绑定的热键栏坐标。</summary>
    public Dictionary<string, CellBinding> Bindings { get; set; } = new();

    /// <summary>全局火控大按钮（3×3）的绑定，键为 "0".."8"，与网格互不影响。</summary>
    public Dictionary<string, CellBinding> GlobalBindings { get; set; } = new();

    /// <summary>全局火控按钮数量（4×4 = 16）。</summary>
    public int GlobalCount { get; set; } = 16;

    /// <summary>
    /// 地面目标技能的放置方式：
    /// native = 弹准星，鼠标左键点地面落地（游戏原生手感，默认）
    /// auto   = 直接落在目标/自己脚下，不弹准星
    /// </summary>
    public string GroundMode { get; set; } = "native";

    [JsonIgnore]
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pi)
    {
        this.pluginInterface = pi;

        // v1 → v2：网格从 8×5 扩到 8×6，老配置需要跟着迁移
        if (this.Version < 2)
        {
            this.GridCols = Math.Max(this.GridCols, 6);
            this.Version = 2;
        }

        // v3 → v4：全局火控从 3×3(9) 扩到 4×4(16)
        if (this.Version < 4)
        {
            this.GlobalCount = Math.Max(this.GlobalCount, 16);
            this.Version = 4;
        }

        this.Save();
    }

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

    public CellBinding? GetGlobalBinding(int index)
        => this.GlobalBindings.TryGetValue(index.ToString(), out var b) ? b : null;

    public void SetGlobalBinding(int index, CellBinding? binding)
    {
        var key = index.ToString();
        if (binding is null)
        {
            this.GlobalBindings.Remove(key);
        }
        else
        {
            this.GlobalBindings[key] = binding;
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
