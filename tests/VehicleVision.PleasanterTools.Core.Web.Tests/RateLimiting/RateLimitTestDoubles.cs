using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace VehicleVision.PleasanterTools.Core.Web.Tests.RateLimiting;

/// <summary>
/// Redis の <c>INCRBY</c>・最初の加算での <c>PEXPIRE</c>・<c>PTTL</c> を模した数え（参照実装の形）。
/// アプリが書く Redis 版が満たすべき契約（<see cref="IRateLimitCounterAdvanced"/>）の試験用。
/// </summary>
internal sealed class RedisLikeCounter(FakeTimeProvider time, string prefix = "app:") : IRateLimitCounterAdvanced
{
    private readonly Dictionary<string, (long Count, DateTimeOffset Expires)> _keys = [];

    public bool Fail { get; set; }

    /// <summary>保管先で見えるキー（接頭辞つき）と、足した数の履歴。</summary>
    public List<(string Key, int Permits)> Calls { get; } = [];

    public IEnumerable<string> StoredKeys => _keys.Keys;

    public Task<int> HitAsync(string key, long window, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("拡張の AddAsync を使うはず");

    public ValueTask<RateLimitCount> AddAsync(string key, long? windowStart, TimeSpan windowLength, int permits, CancellationToken cancellationToken = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("KVS 停止");
        }

        // 時刻揃えの窓はキーに窓を足す（TTL の窓は足さない。Q の Redis キーの形 `{prefix}rate:{key}` を保つ）
        var redisKey = prefix + "rate:" + key + (windowStart is { } w ? "@" + w : string.Empty);
        Calls.Add((redisKey, permits));
        var now = time.GetUtcNow();
        if (_keys.TryGetValue(redisKey, out var existing) && existing.Expires <= now)
        {
            _keys.Remove(redisKey);
        }

        var count = (_keys.TryGetValue(redisKey, out var live) ? live.Count : 0) + permits;
        var expires = count == permits ? now + windowLength : live.Expires;
        _keys[redisKey] = (count, expires);
        return ValueTask.FromResult(new RateLimitCount(count, expires - now));
    }
}

/// <summary>記録するだけのロガー。</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception), exception));
}
