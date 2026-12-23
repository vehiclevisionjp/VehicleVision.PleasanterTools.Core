namespace VehicleVision.PleasanterTools.Core.Security;

// 単体構成と試験用のメモリの保管先。再起動で消え、複数台では共有されない。

/// <summary>メモリの <see cref="IAttemptStore"/>。</summary>
public sealed class InMemoryAttemptStore(TimeProvider? time = null) : IAttemptStore
{
    private readonly ExpiringDictionary<int> _attempts = new(time ?? TimeProvider.System);

    public ValueTask<bool> TryAcquireAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_attempts.Run((entries, now) =>
        {
            if (!entries.TryGetValue(key, out var entry) || entry.Expires <= now)
            {
                entries[key] = (1, now + window);
                return true;
            }

            if (entry.Value >= limit)
            {
                return false;
            }

            entries[key] = (entry.Value + 1, entry.Expires);
            return true;
        }));
    }

    public ValueTask ReleaseAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _attempts.Run((entries, now) =>
        {
            if (entries.TryGetValue(key, out var entry) && entry.Expires > now && entry.Value > 0)
            {
                entries[key] = (entry.Value - 1, entry.Expires);
            }

            return true;
        });
        return ValueTask.CompletedTask;
    }
}

/// <summary>メモリの <see cref="ITotpStepStore"/>。</summary>
public sealed class InMemoryTotpStepStore(TimeProvider? time = null) : ITotpStepStore
{
    private readonly ExpiringDictionary<long> _steps = new(time ?? TimeProvider.System);

    public ValueTask<bool> TryAdvanceAsync(string key, long timeStep, DateTimeOffset expires, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_steps.Run((entries, now) =>
        {
            // 受付の終わった枠は記録を待たずに断る。
            if (expires <= now || (entries.TryGetValue(key, out var entry) && entry.Expires > now && entry.Value >= timeStep))
            {
                return false;
            }

            entries[key] = (timeStep, expires);
            return true;
        }));
    }
}

/// <summary>メモリの <see cref="IOneTimeStore"/>。</summary>
public sealed class InMemoryOneTimeStore(TimeProvider? time = null) : IOneTimeStore
{
    private readonly ExpiringDictionary<bool> _issued = new(time ?? TimeProvider.System);

    public ValueTask<bool> TryCreateAsync(string id, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lifetime, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_issued.Run((entries, now) =>
        {
            if (entries.TryGetValue(id, out var entry) && entry.Expires > now)
            {
                return false;
            }

            entries[id] = (true, now + lifetime);
            return true;
        }));
    }

    public ValueTask<bool> ConsumeAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_issued.Run((entries, now) => entries.Remove(id, out var entry) && entry.Expires > now));
    }
}

/// <summary>期限つきの辞書。件数が増えたら期限切れを掃除する。</summary>
internal sealed class ExpiringDictionary<TValue>(TimeProvider time)
{
    private const int SweepThreshold = 10_000;
    private readonly Dictionary<string, (TValue Value, DateTimeOffset Expires)> _entries = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private int _nextSweep = SweepThreshold;

    public bool Run(Func<Dictionary<string, (TValue Value, DateTimeOffset Expires)>, DateTimeOffset, bool> action)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            if (_entries.Count >= _nextSweep)
            {
                foreach (var (key, entry) in _entries)
                {
                    if (entry.Expires <= now)
                    {
                        _entries.Remove(key);
                    }
                }

                // 有効な行ばかりのときに、毎回全件をなめないようにする。
                _nextSweep = Math.Max(SweepThreshold, _entries.Count * 2);
            }

            return action(_entries, now);
        }
    }
}
