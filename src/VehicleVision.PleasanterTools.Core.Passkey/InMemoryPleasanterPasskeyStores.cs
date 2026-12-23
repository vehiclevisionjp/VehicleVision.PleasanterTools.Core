using System.Collections.Concurrent;

namespace VehicleVision.PleasanterTools.Core.Passkey;

/// <summary>単一プロセス向けのチャレンジの保管。複数台の構成では、共有の保管先を使う。</summary>
public sealed class InMemoryPleasanterPasskeyChallengeStore(TimeProvider? timeProvider = null) : IPleasanterPasskeyChallengeStore
{
    private readonly ConcurrentDictionary<string, (string Json, DateTimeOffset ExpiresAt)> entries = new(StringComparer.Ordinal);
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public Task SaveAsync(string key, string optionsJson, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        foreach (var entry in entries.Where(entry => entry.Value.ExpiresAt <= now))
        {
            entries.TryRemove(entry);
        }

        entries[key] = (optionsJson, expiresAt);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<string?> TakeAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(entries.TryRemove(key, out var entry) && entry.ExpiresAt > time.GetUtcNow() ? entry.Json : null);
}

/// <summary>
/// 単一プロセス向けのカウンターの保管。<b>再起動で消える</b>ため、本番では永続する保管先を使う。
/// </summary>
public sealed class InMemoryPleasanterPasskeyCounterStore : IPleasanterPasskeyCounterStore
{
    private readonly Dictionary<string, uint> counters = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    /// <inheritdoc />
    public Task<bool> TryAdvanceAsync(string key, uint databaseCounter, uint signCount, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var floor = Math.Max(databaseCounter, counters.GetValueOrDefault(key));
            if ((floor > 0 || signCount > 0) && signCount <= floor)
            {
                return Task.FromResult(false);
            }

            counters[key] = signCount;
            return Task.FromResult(true);
        }
    }
}
