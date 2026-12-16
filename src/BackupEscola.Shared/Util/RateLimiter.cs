using System.Diagnostics;

namespace BackupEscola.Shared.Util;

/// <summary>
/// Limitador de taxa assíncrono (balde de fichas com "dívida").
/// Limite 0 = sem limite. Pode ser alterado em tempo real.
/// </summary>
public sealed class RateLimiter
{
    private readonly object _lock = new();
    private long _bytesPerSecond;
    private double _tokens;
    private long _lastTimestamp = Stopwatch.GetTimestamp();

    public RateLimiter(long bytesPerSecond = 0) => _bytesPerSecond = bytesPerSecond;

    public long BytesPerSecond
    {
        get => Interlocked.Read(ref _bytesPerSecond);
        set
        {
            lock (_lock)
            {
                _bytesPerSecond = Math.Max(0, value);
                _tokens = 0;
                _lastTimestamp = Stopwatch.GetTimestamp();
            }
        }
    }

    public async ValueTask WaitAsync(int bytes, CancellationToken ct = default)
    {
        TimeSpan delay;
        lock (_lock)
        {
            long rate = _bytesPerSecond;
            if (rate <= 0) return;
            long now = Stopwatch.GetTimestamp();
            double elapsed = (now - _lastTimestamp) / (double)Stopwatch.Frequency;
            _lastTimestamp = now;
            _tokens = Math.Min(_tokens + elapsed * rate, rate * 0.25); // rajada máx. de 250 ms
            _tokens -= bytes;
            if (_tokens >= 0) return;
            delay = TimeSpan.FromSeconds(-_tokens / rate);
        }
        if (delay > TimeSpan.FromMilliseconds(1))
            await Task.Delay(delay, ct).ConfigureAwait(false);
    }
}

/// <summary>Medidor de velocidade com média móvel exponencial.</summary>
public sealed class SpeedMeter
{
    private readonly object _lock = new();
    private long _total;
    private long _lastTotal;
    private long _lastTs = Stopwatch.GetTimestamp();
    private double _rate;

    public void Add(long bytes) => Interlocked.Add(ref _total, bytes);

    public long Total => Interlocked.Read(ref _total);

    /// <summary>Atualiza e devolve a velocidade em bytes/s. Chamar periodicamente (ex.: a cada 0,5–1 s).</summary>
    public double Sample()
    {
        lock (_lock)
        {
            long now = Stopwatch.GetTimestamp();
            double dt = (now - _lastTs) / (double)Stopwatch.Frequency;
            if (dt < 0.2) return _rate;
            long total = Interlocked.Read(ref _total);
            double inst = (total - _lastTotal) / dt;
            _rate = _rate <= 0 ? inst : _rate * 0.7 + inst * 0.3;
            if (inst == 0 && _rate < 1024) _rate = 0;
            _lastTotal = total;
            _lastTs = now;
            return _rate;
        }
    }

    public double Current
    {
        get { lock (_lock) return _rate; }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _rate = 0;
            _lastTotal = Interlocked.Read(ref _total);
            _lastTs = Stopwatch.GetTimestamp();
        }
    }
}
