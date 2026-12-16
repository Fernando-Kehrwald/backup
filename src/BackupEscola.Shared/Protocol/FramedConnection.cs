using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace BackupEscola.Shared.Protocol;

public enum FrameType : byte
{
    Json = 1,
    Chunk = 2,
}

/// <summary>Quadro recebido. O buffer vem do ArrayPool e deve ser devolvido com Dispose().</summary>
public readonly struct Frame : IDisposable
{
    public FrameType Type { get; }
    public byte[] Buffer { get; }
    public int Length { get; }

    public Frame(FrameType type, byte[] buffer, int length)
    {
        Type = type;
        Buffer = buffer;
        Length = length;
    }

    public Message ParseMessage()
        => JsonSerializer.Deserialize<Message>(new ReadOnlySpan<byte>(Buffer, 0, Length), Json.Options)
           ?? throw new InvalidDataException("Mensagem vazia.");

    public long ChunkJobId => BinaryPrimitives.ReadInt64LittleEndian(Buffer.AsSpan(0, 8));
    public long ChunkFileId => BinaryPrimitives.ReadInt64LittleEndian(Buffer.AsSpan(8, 8));
    public ReadOnlyMemory<byte> ChunkData => new(Buffer, 16, Length - 16);

    public void Dispose()
    {
        if (Buffer is { Length: > 0 }) ArrayPool<byte>.Shared.Return(Buffer);
    }
}

/// <summary>
/// Conexão TCP full-duplex com quadros [tamanho 4B][tipo 1B][conteúdo].
/// Escritas são serializadas por um semáforo; leitura deve ser feita por um único laço.
/// </summary>
public sealed class FramedConnection : IAsyncDisposable, IDisposable
{
    private readonly Socket _socket;
    private readonly NetworkStream _net;
    private readonly BufferedStream _reader;
    private readonly BufferedStream _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly byte[] _readHeader = new byte[5];
    private readonly byte[] _writeHeader = new byte[21];
    private int _disposed;
    private long _lastReceiveTicks = DateTime.UtcNow.Ticks;

    public long BytesSent;
    public long BytesReceived;

    public FramedConnection(Socket socket)
    {
        _socket = socket;
        _socket.NoDelay = true;
        try
        {
            _socket.SendBufferSize = 1024 * 1024;
            _socket.ReceiveBufferSize = 1024 * 1024;
            _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        }
        catch
        {
            // opções opcionais
        }

        _net = new NetworkStream(_socket, ownsSocket: true);
        _reader = new BufferedStream(_net, 256 * 1024);
        _writer = new BufferedStream(_net, 1024 * 1024);
        RemoteEndPoint = socket.RemoteEndPoint as IPEndPoint;
        LocalEndPoint = socket.LocalEndPoint as IPEndPoint;
    }

    public IPEndPoint? RemoteEndPoint { get; }
    public IPEndPoint? LocalEndPoint { get; }
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    public DateTime LastReceiveUtc => new(Interlocked.Read(ref _lastReceiveTicks), DateTimeKind.Utc);

    public static async Task<FramedConnection> ConnectAsync(IPEndPoint ep, TimeSpan timeout, CancellationToken ct)
    {
        var s = new Socket(ep.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await s.ConnectAsync(ep, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            s.Dispose();
            throw;
        }
        return new FramedConnection(s);
    }

    public async Task SendAsync(Message msg, bool flush = true, CancellationToken ct = default)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(msg, Json.Options);
        if (json.Length > ProtocolInfo.MaxFrameSize) throw new InvalidDataException("Mensagem muito grande.");
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(_writeHeader, json.Length);
            _writeHeader[4] = (byte)FrameType.Json;
            await _writer.WriteAsync(_writeHeader.AsMemory(0, 5), CancellationToken.None).ConfigureAwait(false);
            await _writer.WriteAsync(json, CancellationToken.None).ConfigureAwait(false);
            if (flush) await _writer.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            Interlocked.Add(ref BytesSent, json.Length + 5);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SendChunkAsync(long jobId, long fileId, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(_writeHeader, data.Length + 16);
            _writeHeader[4] = (byte)FrameType.Chunk;
            BinaryPrimitives.WriteInt64LittleEndian(_writeHeader.AsSpan(5), jobId);
            BinaryPrimitives.WriteInt64LittleEndian(_writeHeader.AsSpan(13), fileId);
            await _writer.WriteAsync(_writeHeader.AsMemory(0, 21), CancellationToken.None).ConfigureAwait(false);
            await _writer.WriteAsync(data, CancellationToken.None).ConfigureAwait(false);
            Interlocked.Add(ref BytesSent, data.Length + 21);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task FlushAsync(CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _writer.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async ValueTask<Frame> ReceiveAsync(CancellationToken ct)
    {
        await _reader.ReadExactlyAsync(_readHeader, ct).ConfigureAwait(false);
        int len = BinaryPrimitives.ReadInt32LittleEndian(_readHeader);
        var type = (FrameType)_readHeader[4];
        if (len < 0 || len > ProtocolInfo.MaxFrameSize) throw new InvalidDataException($"Quadro inválido ({len} bytes).");
        if (type != FrameType.Json && type != FrameType.Chunk) throw new InvalidDataException($"Tipo de quadro desconhecido ({type}).");
        if (type == FrameType.Chunk && len < 16) throw new InvalidDataException("Bloco de dados inválido.");
        byte[] buf = ArrayPool<byte>.Shared.Rent(Math.Max(len, 1));
        try
        {
            await _reader.ReadExactlyAsync(buf.AsMemory(0, len), ct).ConfigureAwait(false);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buf);
            throw;
        }
        Interlocked.Add(ref BytesReceived, len + 5);
        Interlocked.Exchange(ref _lastReceiveTicks, DateTime.UtcNow.Ticks);
        return new Frame(type, buf, len);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _socket.Shutdown(SocketShutdown.Both); } catch { }
        try { _net.Dispose(); } catch { }
        try { _socket.Dispose(); } catch { }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
