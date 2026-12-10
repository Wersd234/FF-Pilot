using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CockpitBridge.Dto;
using Dalamud.Plugin.Services;

namespace CockpitBridge.Server;

/// <summary>
/// 本地桥服务：TcpListener 手写 HTTP/1.1 + WebSocket。
/// 刻意不用 HttpListener（非管理员会因 URL ACL 报 AccessDenied），也不用第三方库。
/// 只绑定 127.0.0.1。
/// </summary>
public sealed class LocalBridgeServer : IDisposable
{
    private const int MaxHeaderBytes = 16 * 1024;

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".png"] = "image/png",
        [".svg"] = "image/svg+xml",
        [".ico"] = "image/x-icon",
        [".woff2"] = "font/woff2",
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly IPluginLog log;
    private readonly TcpListener listener;
    private readonly CancellationTokenSource cts = new();
    private readonly List<WebSocketConnection> clients = new();
    private readonly object clientsGate = new();
    private readonly string uiRoot;
    private bool disposed;

    public LocalBridgeServer(int preferredPort, string pluginDirectory, IPluginLog log)
    {
        this.log = log;

        // Dalamud 可能以字节流方式加载插件（Assembly.Location 为空），
        // 因此优先用 IDalamudPluginInterface.AssemblyLocation 传进来的目录，再做两级兜底。
        var root = pluginDirectory;
        if (string.IsNullOrEmpty(root))
        {
            root = Path.GetDirectoryName(typeof(LocalBridgeServer).Assembly.Location) ?? string.Empty;
        }

        if (string.IsNullOrEmpty(root))
        {
            root = AppContext.BaseDirectory;
        }

        this.uiRoot = Path.Combine(root, "ui");
        this.log.Information($"[MS-HUD] 静态目录: {this.uiRoot} (exists={Directory.Exists(this.uiRoot)})");

        TcpListener? bound = null;
        var port = preferredPort;
        for (var attempt = 0; attempt < 10; attempt++, port++)
        {
            try
            {
                var candidate = new TcpListener(IPAddress.Loopback, port);

                // 允许绑定处于 TIME_WAIT 的端口：游戏重启后会话残留的 socket
                // 不应该把桥挤到下一个端口，否则外壳还指着旧端口，直接黑屏。
                candidate.Server.ExclusiveAddressUse = false;
                candidate.Server.SetSocketOption(
                    SocketOptionLevel.Socket,
                    SocketOptionName.ReuseAddress,
                    true);

                candidate.Start();
                bound = candidate;
                break;
            }
            catch (SocketException)
            {
                this.log.Debug($"[MS-HUD] 端口 {port} 被占用，尝试下一个");
            }
        }

        this.listener = bound ?? throw new InvalidOperationException($"端口 {preferredPort}–{preferredPort + 9} 全部被占用");
        this.Port = port;
    }

    public int Port { get; }

    /// <summary>上行指令处理器。返回 null 表示拒收（回 bad_params）。</summary>
    public Func<CommandDto, Task<AckDto>>? Handler { get; set; }

    /// <summary>连接建立时发的 hello 帧。</summary>
    public Func<string>? HelloProvider { get; set; }

    /// <summary>图标 PNG 提供者（iconId → png bytes）。</summary>
    public Func<uint, Task<byte[]?>>? IconProvider { get; set; }

    public void Start() => _ = Task.Run(this.AcceptLoopAsync);

    public void Broadcast(string payload)
    {
        WebSocketConnection[] snapshot;
        lock (this.clientsGate)
        {
            snapshot = this.clients.ToArray();
        }

        foreach (var client in snapshot)
        {
            _ = client.SendTextAsync(payload, this.cts.Token).ContinueWith(
                t => _ = t.Exception,
                TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (!this.cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await this.listener.AcceptTcpClientAsync(this.cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                this.log.Debug($"[MS-HUD] accept 失败: {ex.Message}");
                continue;
            }

            _ = Task.Run(() => this.HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        using (var stream = client.GetStream())
        {
            try
            {
                var (requestLine, headers) = await ReadRequestHeadAsync(stream, this.cts.Token).ConfigureAwait(false);
                if (requestLine is null)
                {
                    return;
                }

                if (headers.TryGetValue("Upgrade", out var upgrade) &&
                    upgrade.Contains("websocket", StringComparison.OrdinalIgnoreCase))
                {
                    await this.HandleWebSocketAsync(stream, headers).ConfigureAwait(false);
                }
                else
                {
                    await this.HandleHttpAsync(stream, requestLine).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // 正常退出
            }
            catch (IOException)
            {
                // 对端断开
            }
            catch (Exception ex)
            {
                this.log.Debug($"[MS-HUD] 连接处理异常: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private static async Task<(string? RequestLine, Dictionary<string, string> Headers)> ReadRequestHeadAsync(
        NetworkStream stream,
        CancellationToken token)
    {
        var buffer = new byte[2048];
        var builder = new StringBuilder();

        while (builder.Length < MaxHeaderBytes)
        {
            var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read <= 0)
            {
                return (null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
            }

            builder.Append(Encoding.ASCII.GetString(buffer, 0, read));
            var text = builder.ToString();
            var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end < 0)
            {
                continue;
            }

            var lines = text.Substring(0, end).Split("\r\n");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; i < lines.Length; i++)
            {
                var colon = lines[i].IndexOf(':');
                if (colon <= 0)
                {
                    continue;
                }

                headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
            }

            return (lines.Length > 0 ? lines[0] : null, headers);
        }

        return (null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    private async Task HandleWebSocketAsync(NetworkStream stream, Dictionary<string, string> headers)
    {
        if (!headers.TryGetValue("Sec-WebSocket-Key", out var key))
        {
            await WriteHttpAsync(stream, 400, "Bad Request", "text/plain", "missing Sec-WebSocket-Key"u8.ToArray(), false)
                .ConfigureAwait(false);
            return;
        }

        var accept = WebSocketConnection.ComputeAccept(key);
        var handshake = "HTTP/1.1 101 Switching Protocols\r\n" +
                        "Upgrade: websocket\r\n" +
                        "Connection: Upgrade\r\n" +
                        $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(handshake), this.cts.Token).ConfigureAwait(false);
        await stream.FlushAsync(this.cts.Token).ConfigureAwait(false);

        using var connection = new WebSocketConnection(stream);
        lock (this.clientsGate)
        {
            this.clients.Add(connection);
        }

        try
        {
            if (this.HelloProvider is not null)
            {
                await connection.SendTextAsync(this.HelloProvider(), this.cts.Token).ConfigureAwait(false);
            }

            while (!this.cts.IsCancellationRequested && !connection.IsClosed)
            {
                var frame = await connection.ReadFrameAsync(this.cts.Token).ConfigureAwait(false);
                switch (frame.Opcode)
                {
                    case 0x1: // text
                        await this.HandleTextFrameAsync(connection, frame.Payload).ConfigureAwait(false);
                        break;

                    case 0x8: // close
                        await connection.SendCloseAsync(this.cts.Token).ConfigureAwait(false);
                        return;

                    case 0x9: // ping → pong（回显 payload）
                        await connection.SendPongAsync(frame.Payload, this.cts.Token).ConfigureAwait(false);
                        break;

                    default:
                        break;
                }
            }
        }
        finally
        {
            lock (this.clientsGate)
            {
                this.clients.Remove(connection);
            }
        }
    }

    private async Task HandleTextFrameAsync(WebSocketConnection connection, byte[] payload)
    {
        var text = Encoding.UTF8.GetString(payload);
        var command = CommandDto.Parse(text);
        if (command is null)
        {
            await connection.SendTextAsync(
                JsonSerializer.Serialize(new AckDto { Ok = false, Reason = "bad_params" }, JsonOptions),
                this.cts.Token).ConfigureAwait(false);
            return;
        }

        AckDto ack;
        if (this.Handler is null)
        {
            ack = new AckDto { Id = command.Id, Ok = false, Reason = "not_ready" };
        }
        else
        {
            try
            {
                ack = await this.Handler(command).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.log.Warning($"[MS-HUD] 指令处理异常: {ex.Message}");
                ack = new AckDto { Id = command.Id, Ok = false, Reason = "exec_failed" };
            }
        }

        ack.Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await connection.SendTextAsync(JsonSerializer.Serialize(ack, JsonOptions), this.cts.Token).ConfigureAwait(false);
    }

    private async Task HandleHttpAsync(NetworkStream stream, string requestLine)
    {
        var parts = requestLine.Split(' ');
        var path = parts.Length > 1 ? parts[1] : "/";
        var query = string.Empty;
        var q = path.IndexOf('?');
        if (q >= 0)
        {
            query = path.Substring(q + 1);
            path = path.Substring(0, q);
        }

        if (path is "/api/status")
        {
            var body = Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(new { ok = true, port = this.Port, clients = this.ClientCount }, JsonOptions));
            await WriteHttpAsync(stream, 200, "OK", "application/json; charset=utf-8", body, false).ConfigureAwait(false);
            return;
        }

        if (path.StartsWith("/api/icon/", StringComparison.OrdinalIgnoreCase))
        {
            var name = path.Substring("/api/icon/".Length);
            var dot = name.IndexOf('.');
            if (dot >= 0)
            {
                name = name.Substring(0, dot);
            }

            if (uint.TryParse(name, out var iconId) && this.IconProvider is not null)
            {
                byte[]? png = null;
                try
                {
                    png = await this.IconProvider(iconId).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    this.log.Debug($"[MS-HUD] 图标 {iconId} 生成失败: {ex.Message}");
                }

                if (png is { Length: > 0 })
                {
                    await WriteHttpAsync(stream, 200, "OK", "image/png", png, true, "public, max-age=86400")
                        .ConfigureAwait(false);
                    return;
                }
            }

            await WriteHttpAsync(
                    stream,
                    404,
                    "Not Found",
                    "application/json; charset=utf-8",
                    Encoding.UTF8.GetBytes("{\"error\":\"icon_not_found\"}"),
                    false)
                .ConfigureAwait(false);
            return;
        }

        if (path is "/" or "/index.html")
        {
            path = "/index.html";
        }

        var relative = path.TrimStart('/');
        if (relative.StartsWith("ui/", StringComparison.OrdinalIgnoreCase))
        {
            relative = relative.Substring(3);
        }

        var full = Path.GetFullPath(Path.Combine(this.uiRoot, relative));
        if (!full.StartsWith(Path.GetFullPath(this.uiRoot), StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
        {
            await WriteHttpAsync(stream, 404, "Not Found", "text/plain; charset=utf-8",
                Encoding.UTF8.GetBytes($"not found: {path}"), false).ConfigureAwait(false);
            return;
        }

        var extension = Path.GetExtension(full);
        var contentType = ContentTypes.TryGetValue(extension, out var ct) ? ct : "application/octet-stream";
        var content = await File.ReadAllBytesAsync(full, this.cts.Token).ConfigureAwait(false);
        await WriteHttpAsync(stream, 200, "OK", contentType, content, false).ConfigureAwait(false);
    }

    private static async Task WriteHttpAsync(
        NetworkStream stream,
        int status,
        string reason,
        string contentType,
        byte[] body,
        bool keepAlive,
        string cacheControl = "no-store")
    {
        var header = $"HTTP/1.1 {status} {reason}\r\n" +
                     $"Content-Type: {contentType}\r\n" +
                     $"Content-Length: {body.Length}\r\n" +
                     $"Cache-Control: {cacheControl}\r\n" +
                     (keepAlive ? "Connection: keep-alive\r\n" : "Connection: close\r\n") +
                     "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header)).ConfigureAwait(false);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body).ConfigureAwait(false);
        }

        await stream.FlushAsync().ConfigureAwait(false);
    }

    public int ClientCount
    {
        get
        {
            lock (this.clientsGate)
            {
                return this.clients.Count;
            }
        }
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.cts.Cancel();

        try
        {
            this.listener.Stop();
        }
        catch
        {
            // ignore
        }

        WebSocketConnection[] snapshot;
        lock (this.clientsGate)
        {
            snapshot = this.clients.ToArray();
            this.clients.Clear();
        }

        foreach (var client in snapshot)
        {
            client.Dispose();
        }

        this.cts.Dispose();
    }
}
