using System.Security.Cryptography;
using System.Text;

namespace VehicleVision.PleasanterTools.Core.Security;

/// <summary>試行制限の 1 本。<paramref name="Key"/> は接続元や利用者などを表す名前空間つきの文字列。</summary>
public readonly record struct AttemptRule(string Key, int Limit);

/// <summary>
/// 複数の鍵の試行回数を「全部取るか、全部戻す」で数える。鍵は SHA-256 にして保管先へ渡し、接続元や ID を平文で残さない。
/// 試行は照合の前に数え、成功したとき（と、利用者の誤りではなく検証できなかったとき）だけ <see cref="AttemptLease.ReleaseAsync"/> で戻す。
/// </summary>
public sealed class AttemptGuard
{
    private readonly IAttemptStore _store;
    private readonly TimeSpan _window;

    public AttemptGuard(IAttemptStore store, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        _store = store;
        _window = window;
    }

    /// <summary>すべての鍵で 1 回分を取る。1 つでも上限なら、取った分を戻して null。</summary>
    public async ValueTask<AttemptLease?> TryAcquireAsync(IReadOnlyList<AttemptRule> rules, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Count == 0)
        {
            throw new ArgumentException("試行制限の鍵がありません。", nameof(rules));
        }

        var acquired = new List<string>(rules.Count);
        // 戻す操作は、この 1 つを通す（途中で失敗しても、同じ鍵を 2 回戻さない）。
        var lease = new AttemptLease(_store, acquired);
        try
        {
            foreach (var rule in rules)
            {
                ArgumentException.ThrowIfNullOrEmpty(rule.Key);
                var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rule.Key)));
                if (!await _store.TryAcquireAsync(key, rule.Limit, _window, cancellationToken).ConfigureAwait(false))
                {
                    await lease.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
                    return null;
                }

                acquired.Add(key);
            }
        }
        catch
        {
            try
            {
                await lease.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 戻せなくても数えが多く残るだけ（安全側）。最初の例外を呼び出し側へ返す。
            }

            throw;
        }

        return lease;
    }
}

/// <summary><see cref="AttemptGuard"/> で取った試行。戻さずに捨てると、失敗として数えたまま残る。</summary>
public sealed class AttemptLease
{
    private readonly IAttemptStore _store;
    private readonly IReadOnlyList<string> _keys;
    private int _released;

    internal AttemptLease(IAttemptStore store, IReadOnlyList<string> keys)
    {
        _store = store;
        _keys = keys;
    }

    /// <summary>取った 1 回分を戻す。2 回目以降は何もしない。</summary>
    public async ValueTask ReleaseAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _released, 1) != 0)
        {
            return;
        }

        foreach (var key in _keys)
        {
            await _store.ReleaseAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }
}
