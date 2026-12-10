using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CockpitBridge.Server;

internal readonly record struct WebSocketFrame(byte Opcode, byte[] Payload);

/// <summary>
/// 极简 WebSocket（RFC 6455）服务端连接：只支持文本帧、单帧、≤64KB。
/// 本项目两端都由自己控制，不需要分片、扩展协商或二进制帧。
/// </summary>
internal sealed class WebSocketConnection : IDisposable
{
    private const string HandshakeGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const int MaxPayload = 64 * 1024;

    private readonly NetworkStream stream;
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private volatile bool disposed;

    public WebSocketConnection(NetworkStream stream)
    {
        this.stream = stream;
    }

    public bool IsClosed => this.disposed;

    public static string ComputeAccept(string key)
        => Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(key + HandshakeGuid)));

    public async Task SendTextAsync(string payload, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(payload);
        await this.writeLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await this.stream.WriteAsync(BuildFrame(0x1, bytes), token).ConfigureAwait(false);
            await this.stream.FlushAsync(token).ConfigureAwait(false);
        }
        finally
        {
            this.writeLock.Release();
        }
    }

    public async Task SendPongAsync(byte[] payload, CancellationToken token)
    {
        await this.writeLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await this.stream.WriteAsync(BuildFrame(0xA, payload), token).ConfigureAwait(false);
            await this.stream.FlushAsync(token).ConfigureAwait(false);
        }
        finally
        {
            this.writeLock.Release();
        }
    }

    public async Task SendCloseAsync(CancellationToken token)
    {
        try
        {
            await this.writeLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await this.stream.WriteAsync(BuildFrame(0x8, Array.Empty<byte>()), token).ConfigureAwait(false);
                await this.stream.FlushAsync(token).ConfigureAwait(false);
            }
            finally
            {
                this.writeLock.Release();
            }
        }
        catch
        {
            // 对端已断，无所谓
        }
    }

    public async Task<WebSocketFrame> ReadFrameAsync(CancellationToken token)
    {
        var header = new byte[2];
        await ReadExactAsync(header, token).ConfigureAwait(false);

        var opcode = (byte)(header[0] & 0x0F);
        var masked = (header[1] & 0x80) != 0;
        long length = header[1] & 0x7F;

        if (length == 126)
        {
            var ext = new byte[2];
            await ReadExactAsync(ext, token).ConfigureAwait(false);
            length = (ext[0] << 8) | ext[1];
        }
        else if (length == 127)
        {
            var ext = new byte[8];
            await ReadExactAsync(ext, token).ConfigureAwait(false);
            length = 0;
            for (var i = 0; i < 8; i++)
            {
                length = (length << 8) | ext[i];
            }
        }

        if (length > MaxPayload)
        {
            throw new IOException($"帧过大: {length}");
        }

        var mask = new byte[4];
        if (masked)
        {
            await ReadExactAsync(mask, token).ConfigureAwait(false);
        }

        var payload = new byte[length];
        if (length > 0)
        {
            await ReadExactAsync(payload, token).ConfigureAwait(false);
        }

        if (masked)
        {
            for (var i = 0; i < payload.Length; i++)
            {
                payload[i] ^= mask[i % 4];
            }
        }

        return new WebSocketFrame(opcode, payload);
    }

    private async Task ReadExactAsync(byte[] buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await this.stream.ReadAsync(buffer.AsMemory(offset), token).ConfigureAwait(false);
            if (read <= 0)
            {
                throw new IOException("连接已关闭");
            }

            offset += read;
        }
    }

    private static byte[] BuildFrame(byte opcode, byte[] payload)
    {
        byte[] header;
        if (payload.Length < 126)
        {
            header = new[] { (byte)(0x80 | opcode), (byte)payload.Length };
        }
        else if (payload.Length <= 0xFFFF)
        {
            header = new[] { (byte)(0x80 | opcode), (byte)126, (byte)(payload.Length >> 8), (byte)(payload.Length & 0xFF) };
        }
        else
        {
            header = new byte[10];
            header[0] = (byte)(0x80 | opcode);
            header[1] = 127;
            var len = (long)payload.Length;
            for (var i = 0; i < 8; i++)
            {
                header[9 - i] = (byte)(len >> (8 * i));
            }
        }

        var framed = new byte[header.Length + payload.Length];
        Buffer.BlockCopy(header, 0, framed, 0, header.Length);
        Buffer.BlockCopy(payload, 0, framed, header.Length, payload.Length);
        return framed;
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        try
        {
            this.stream.Dispose();
        }
        catch
        {
            // ignore
        }

        this.writeLock.Dispose();
    }
}
