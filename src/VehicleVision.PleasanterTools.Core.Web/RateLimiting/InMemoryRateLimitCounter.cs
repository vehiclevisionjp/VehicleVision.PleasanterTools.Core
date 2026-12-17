namespace VehicleVision.PleasanterTools.Core.Web.RateLimiting;

/// <summary><see cref="InMemoryRateLimitCounter"/> の設定。</summary>
public sealed class InMemoryRateLimitCounterOptions
{
    /// <summary>
    /// 数えの最大件数。超えたら、期限切れを掃除し、それでも超えるときは期限の近い順に 1 割まで減らす。
    /// <b>減らされた鍵は数えが 0 に戻る</b>（鍵を大量に作る攻撃で、他の鍵の数えが消える）。メモリを守るための割り切り。既定 100,000。
    /// </summary>
    public int MaxEntries { get; set; } = 100_000;

    /// <summary>窓の長さを知らない呼び出し（<see cref="IRateLimitCounter.HitAsync"/>）で、数えを残す時間。既定 25 時間。</summary>
    public TimeSpan DefaultRetention { get; set; } = TimeSpan.FromHours(25);

    /// <summary>期限切れを掃除する間隔。既定 30 秒。</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// メモリ内の <see cref="IRateLimitCounterAdvanced"/>。単一インスタンス・試験用。
/// </summary>
/// <remarks>
/// <para>
/// <b>再起動で消え、複数台では共有されない</b>（N 台なら N 倍通る）。複数台で枠を共有するなら、DB（Core.Data の <c>RateLimitStore</c>）
/// や Redis の実装を <see cref="IRateLimitCounter"/> として登録する。
/// </para>
/// <para>
/// 時刻揃えの窓（<c>windowStart</c> が値）と、最初の加算から窓の長さの窓（<see cref="RateWindow.Ttl"/>）の両方に対応する。
/// 期限（窓の長さ）を過ぎた数えは、掃除で消える。<see cref="SharedRateLimiter"/> の「この台だけの数え」も、これを使う。
/// </para>
/// </remarks>
public sealed class InMemoryRateLimitCounter : IRateLimitCounterAdvanced
{
    private readonly TimeProvider _time;
    private readonly int _maxEntries;
    private readonly TimeSpan _defaultRetention;
    private readonly TimeSpan _sweepInterval;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = [];
    private DateTimeOffset _nextSweep = DateTimeOffset.MinValue;

    /// <summary>作る。</summary>
    public InMemoryRateLimitCounter(InMemoryRateLimitCounterOptions? options = null, TimeProvider? time = null)
    {
        options ??= new InMemoryRateLimitCounterOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxEntries, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.DefaultRetention, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.SweepInterval, TimeSpan.Zero);
        _maxEntries = options.MaxEntries;
        _defaultRetention = options.DefaultRetention;
        _sweepInterval = options.SweepInterval;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>今残っている数えの件数（試験・監視用）。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <inheritdoc />
    public async Task<int> HitAsync(string key, long window, CancellationToken cancellationToken = default) =>
        (int)Math.Min(int.MaxValue, (await AddAsync(key, window, _defaultRetention, 1, cancellationToken).ConfigureAwait(false)).Count);

    /// <inheritdoc />
    public ValueTask<RateLimitCount> AddAsync(string key, long? windowStart, TimeSpan windowLength, int permits, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentOutOfRangeException.ThrowIfNegative(permits);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(windowLength, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (now >= _nextSweep)
            {
                Sweep(now);
                _nextSweep = now + _sweepInterval;
            }

            var live = _entries.TryGetValue(key, out var entry) && entry.Expires > now;
            if (live && SameWindow(entry, windowStart))
            {
                var updated = entry with { Count = entry.Count + permits };
                _entries[key] = updated;
                return ValueTask.FromResult(new RateLimitCount(updated.Count, updated.Expires - now));
            }

            if (permits == 0)
            {
                return ValueTask.FromResult(new RateLimitCount(0, TimeSpan.Zero));
            }

            _entries[key] = new Entry(windowStart, permits, now + windowLength);
            if (_entries.Count > _maxEntries)
            {
                Shrink(now);
            }

            return ValueTask.FromResult(new RateLimitCount(permits, windowLength));
        }
    }

    // 時刻揃えの窓: 同じ窓（時計の戻りで古い窓が来たときも、新しい窓の数えに足す）。最初の加算から: 期限内なら同じ窓
    private static bool SameWindow(Entry entry, long? windowStart) =>
        windowStart is null ? entry.Window is null : entry.Window is { } stored && windowStart <= stored;

    private void Sweep(DateTimeOffset now)
    {
        foreach (var expired in _entries.Where(e => e.Value.Expires <= now).Select(e => e.Key).ToList())
        {
            _entries.Remove(expired);
        }
    }

    private void Shrink(DateTimeOffset now)
    {
        Sweep(now);
        if (_entries.Count <= _maxEntries)
        {
            return;
        }

        var target = Math.Max(1, _maxEntries * 9 / 10);
        foreach (var victim in _entries.OrderBy(e => e.Value.Expires).Take(_entries.Count - target).Select(e => e.Key).ToList())
        {
            _entries.Remove(victim);
        }
    }

    private readonly record struct Entry(long? Window, long Count, DateTimeOffset Expires);
}
