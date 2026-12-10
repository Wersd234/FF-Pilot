using System;
using System.IO;
using System.Text.Json;

namespace CockpitShell;

/// <summary>
/// 外壳的本机设置。换机器时这些值会各自重新学习，不需要重新编译。
/// </summary>
internal sealed class ShellSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>上次使用的显示器设备名（如 \\.\DISPLAY2）。为空表示自动挑。</summary>
    public string? ScreenDevice { get; set; }

    /// <summary>是否拦截光标进入 cockpit 屏。</summary>
    public bool GuardCursor { get; set; } = true;

    /// <summary>桥接层端口（插件会把实际端口持久化，这里记住最近一次可用的）。</summary>
    public int Port { get; set; } = 37990;

    public static string SettingsPath
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CockpitShell");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "settings.json");
        }
    }

    public static ShellSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var text = File.ReadAllText(SettingsPath);
                var parsed = JsonSerializer.Deserialize<ShellSettings>(text);
                if (parsed is not null)
                {
                    return parsed;
                }
            }
        }
        catch
        {
            // 配置坏了就用默认值，不要让外壳起不来
        }

        return new ShellSettings();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // 保存失败不影响运行
        }
    }
}
