using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;

namespace CockpitBridge.Server;

/// <summary>
/// 图标导出：游戏图标 → PNG（磁盘缓存 + 内存去重）。
/// 编码交给 Dalamud 自己的编码器（IBitmapCodecInfo.ContainerGuid），不引入第三方图像库。
/// </summary>
public sealed class IconExporter
{
    private readonly ITextureProvider textureProvider;
    private readonly ITextureReadbackProvider readback;
    private readonly IPluginLog log;
    private readonly string cacheDir;
    private readonly SemaphoreSlim gate = new(1, 1);

    private Guid? pngContainer;
    private bool codecResolved;

    public IconExporter(
        ITextureProvider textureProvider,
        ITextureReadbackProvider readback,
        string cacheRoot,
        IPluginLog log)
    {
        this.textureProvider = textureProvider;
        this.readback = readback;
        this.log = log;
        this.cacheDir = Path.Combine(cacheRoot, "icons");
    }

    public string CacheDirectory => this.cacheDir;

    public async Task<byte[]?> GetPngAsync(uint iconId, CancellationToken token = default)
    {
        if (iconId == 0)
        {
            return null;
        }

        var path = Path.Combine(this.cacheDir, $"{iconId}.png");

        try
        {
            if (File.Exists(path))
            {
                return await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            // 落到下面重新生成
        }

        await this.gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (File.Exists(path))
            {
                return await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
            }

            return await this.GenerateAsync(iconId, path, token).ConfigureAwait(false);
        }
        finally
        {
            this.gate.Release();
        }
    }

    private async Task<byte[]?> GenerateAsync(uint iconId, string path, CancellationToken token)
    {
        var container = this.ResolvePngContainer();
        if (container is not { } guid)
        {
            this.log.Warning("[MS-HUD] 找不到 PNG 编码器，图标服务不可用");
            return null;
        }

        try
        {
            Directory.CreateDirectory(this.cacheDir);
            var shared = this.textureProvider.GetFromGameIcon(new GameIconLookup(iconId));
            using var wrap = await shared.RentAsync(token).ConfigureAwait(false);
            await this.readback.SaveToFileAsync(wrap, guid, path).ConfigureAwait(false);
            return await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] 图标 {iconId} 导出失败: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private Guid? ResolvePngContainer()
    {
        if (this.codecResolved)
        {
            return this.pngContainer;
        }

        this.codecResolved = true;
        try
        {
            foreach (var info in this.readback.GetSupportedImageEncoderInfos())
            {
                var isPng = info.Extensions.Any(e => string.Equals(e, "png", StringComparison.OrdinalIgnoreCase))
                            || info.Name.Contains("png", StringComparison.OrdinalIgnoreCase)
                            || info.MimeTypes.Any(m => m.Contains("png", StringComparison.OrdinalIgnoreCase));
                if (isPng)
                {
                    this.pngContainer = info.ContainerGuid;
                    this.log.Information($"[MS-HUD] PNG 编码器: {info.Name} ({info.ContainerGuid})");
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            this.log.Warning($"[MS-HUD] 枚举图像编码器失败: {ex.Message}");
        }

        return this.pngContainer;
    }
}
