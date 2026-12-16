using System.Buffers;
using System.Security.Cryptography;

namespace BackupEscola.Shared.Protocol;

public sealed class SendResult
{
    public bool Aborted { get; init; }
    public long BytesSent { get; init; }
    public long TotalBytes { get; init; }
    public string Sha256 { get; init; } = "";
}

/// <summary>Envio de um arquivo em blocos, calculando o SHA-256 durante a leitura.</summary>
public static class FileSender
{
    /// <param name="openPath">Caminho físico usado para abrir (pode ser uma cópia de sombra).</param>
    /// <param name="infoPath">Caminho original (para datas).</param>
    public static async Task<SendResult> SendAsync(
        FramedConnection conn,
        long jobId,
        long fileId,
        string openPath,
        long offset,
        Func<int, CancellationToken, ValueTask>? throttle,
        Func<bool> shouldAbort,
        Action<long>? onBytes,
        bool fromShadow = false,
        CancellationToken ct = default)
    {
        using var fs = new FileStream(openPath, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite | FileShare.Delete,
            BufferSize = 0,
            Options = FileOptions.SequentialScan,
        });

        long size = fs.Length;
        var fi = new FileInfo(openPath);
        long mtime = SafeTicks(() => fi.LastWriteTimeUtc);
        long ctime = SafeTicks(() => fi.CreationTimeUtc);
        if (offset < 0 || offset > size) offset = 0;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buf = ArrayPool<byte>.Shared.Rent(ProtocolInfo.ChunkSize);
        try
        {
            // Recalcula o hash do trecho já transferido (retomada).
            long hashed = 0;
            while (hashed < offset)
            {
                int toRead = (int)Math.Min(buf.Length, offset - hashed);
                int n = await fs.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
                if (n <= 0) break;
                hash.AppendData(buf, 0, n);
                hashed += n;
            }
            offset = hashed;

            await conn.SendAsync(new FileBeginMsg
            {
                JobId = jobId,
                FileId = fileId,
                Size = size,
                MTime = mtime,
                CTime = ctime,
                Offset = offset,
            }, flush: false, ct).ConfigureAwait(false);

            long sent = 0;
            while (true)
            {
                if (shouldAbort())
                {
                    return new SendResult { Aborted = true, BytesSent = sent, TotalBytes = offset + sent };
                }
                int n = await fs.ReadAsync(buf.AsMemory(0, ProtocolInfo.ChunkSize), ct).ConfigureAwait(false);
                if (n <= 0) break;
                hash.AppendData(buf, 0, n);
                if (throttle != null) await throttle(n, ct).ConfigureAwait(false);
                await conn.SendChunkAsync(jobId, fileId, buf.AsMemory(0, n), ct).ConfigureAwait(false);
                sent += n;
                onBytes?.Invoke(n);
            }

            string sha = Convert.ToHexString(hash.GetHashAndReset());
            await conn.SendAsync(new FileEndMsg
            {
                JobId = jobId,
                FileId = fileId,
                Sha256 = sha,
                TotalBytes = offset + sent,
                FromShadowCopy = fromShadow,
            }, flush: false, ct).ConfigureAwait(false);
            return new SendResult { BytesSent = sent, TotalBytes = offset + sent, Sha256 = sha };
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    private static long SafeTicks(Func<DateTime> f)
    {
        try { return f().Ticks; } catch { return 0; }
    }
}

/// <summary>Recepção de um arquivo em um arquivo temporário (.bkpart), com hash incremental.</summary>
public sealed class FileReceiver : IDisposable
{
    public const string PartialExtension = ".bkpart";

    private readonly FileStream _fs;
    private readonly IncrementalHash _hash;
    private bool _closed;

    public long JobId { get; }
    public long FileId { get; }
    public string PartialPath { get; }
    public string FinalPath { get; }
    public long Expected { get; }
    public long MTime { get; }
    public long CTime { get; }
    public long Written { get; private set; }
    public long StartOffset { get; }

    private FileReceiver(long jobId, long fileId, string finalPath, string partialPath, FileStream fs, IncrementalHash hash, long offset, long expected, long mtime, long ctime)
    {
        JobId = jobId;
        FileId = fileId;
        FinalPath = finalPath;
        PartialPath = partialPath;
        _fs = fs;
        _hash = hash;
        Written = offset;
        StartOffset = offset;
        Expected = expected;
        MTime = mtime;
        CTime = ctime;
    }

    /// <summary>Abre (ou continua) o arquivo parcial. Se o parcial for menor que o deslocamento, lança exceção.</summary>
    public static FileReceiver Open(long jobId, long fileId, string finalPath, long offset, long expected, long mtime, long ctime)
    {
        string partial = finalPath + PartialExtension;
        string? dir = Path.GetDirectoryName(partial);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var fs = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1024 * 1024);
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            if (offset > 0)
            {
                if (fs.Length < offset) throw new InvalidDataException("Arquivo parcial menor que o esperado.");
                byte[] buf = ArrayPool<byte>.Shared.Rent(ProtocolInfo.ChunkSize);
                try
                {
                    fs.Position = 0;
                    long done = 0;
                    while (done < offset)
                    {
                        int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, offset - done));
                        if (n <= 0) throw new InvalidDataException("Falha ao ler arquivo parcial.");
                        hash.AppendData(buf, 0, n);
                        done += n;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buf);
                }
            }
            fs.SetLength(offset);
            fs.Position = offset;
        }
        catch
        {
            hash.Dispose();
            fs.Dispose();
            throw;
        }
        return new FileReceiver(jobId, fileId, finalPath, partial, fs, hash, offset, expected, mtime, ctime);
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        _hash.AppendData(data.Span);
        await _fs.WriteAsync(data, ct).ConfigureAwait(false);
        Written += data.Length;
    }

    /// <summary>Fecha o parcial e devolve o hash calculado.</summary>
    public string Close()
    {
        if (_closed) return "";
        _closed = true;
        _fs.Flush(flushToDisk: false);
        _fs.Dispose();
        string sha = Convert.ToHexString(_hash.GetHashAndReset());
        _hash.Dispose();
        return sha;
    }

    /// <summary>Move o parcial para o destino final e aplica as datas originais.</summary>
    public void Commit(string? targetPath = null, bool overwrite = true)
    {
        string target = targetPath ?? FinalPath;
        File.Move(PartialPath, target, overwrite);
        ApplyTimes(target, CTime, MTime);
    }

    public static void ApplyTimes(string path, long ctime, long mtime)
    {
        try
        {
            if (ctime > 0) File.SetCreationTimeUtc(path, new DateTime(ctime, DateTimeKind.Utc));
        }
        catch
        {
            // nem todo sistema de arquivos suporta data de criação
        }
        try
        {
            if (mtime > 0) File.SetLastWriteTimeUtc(path, new DateTime(mtime, DateTimeKind.Utc));
        }
        catch
        {
        }
    }

    /// <summary>Fecha sem confirmar (mantém o parcial para retomada).</summary>
    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        try { _fs.Flush(flushToDisk: false); } catch { }
        try { _fs.Dispose(); } catch { }
        _hash.Dispose();
    }
}
