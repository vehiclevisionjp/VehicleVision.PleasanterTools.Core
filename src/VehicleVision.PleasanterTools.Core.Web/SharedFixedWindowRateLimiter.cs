using System.Threading.RateLimiting;
using VehicleVision.PleasanterTools.Core.Web.RateLimiting;

namespace VehicleVision.PleasanterTools.Core.Web;

/// <summary>標準の <c>RateLimiter</c> の拒否のリースに付く、Core 独自のメタデータ。</summary>
public static class SharedRateLimitMetadata
{
    /// <summary>
    /// 数えの保管先が使えないための拒否（<see cref="RateLimitFailureMode.FailClosed"/>）なら <see langword="true"/>。
    /// <c>RateLimiterOptions.OnRejected</c> で、429 ではなく 503 を返すかの判定に使う。上限超えのリースには付かない。
    /// </summary>
    public static MetadataName<bool> Unavailable { get; } = MetadataName.Create<bool>("VehicleVision.PleasanterTools.RateLimit.Unavailable");
}

/// <summary>
/// 共有の数え（<see cref="SharedRateLimiter"/>）を、標準の <see cref="RateLimiter"/> として使えるようにしたもの。
/// <c>UseRateLimiter</c> の <c>GlobalLimiter</c> や名前付きの方針（<c>RequireRateLimiting</c>）を、方針名を変えずに複数台共有へ置き換えられる。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// <b>同期の取得（<c>AttemptAcquire</c>）は常に拒否する</b>（共有の保管先は非同期でしか呼べないため、同期で通すと共有の枠を迂回する）。
/// <c>UseRateLimiter</c> は非同期で取得するので影響しない。
/// </description></item>
/// <item><description>
/// 保管先が使えないときの挙動は <see cref="SharedRateLimiter"/> の設定による。ローカルへ落としつつ、保管先が正常なときも
/// この台の数えを進める（<see cref="SharedRateLimiterOptions.AlwaysAdvanceLocal"/>）と、障害の瞬間に枠が空へ戻らない。
/// 断るときは <c>RetryAfter</c> のメタデータが付く。
/// </description></item>
/// <item><description>
/// 鍵（<c>key</c>）は呼び出し側が組む。保管先へは<b>そのままの文字列</b>で渡る（エスケープしない）ので、
/// 既存の保管先の鍵の形（例: Redis の <c>rate:{scope}:{partition}</c>）を保てる。
/// </description></item>
/// </list>
/// </remarks>
public sealed class SharedFixedWindowRateLimiter : RateLimiter
{
    private readonly SharedRateLimiter _limiter;
    private readonly string _key;
    private readonly int _permitLimit;
    private readonly RateWindow _window;
    private long _lastActivity;
    private long _successes;
    private long _failures;

    /// <summary>作る。</summary>
    /// <param name="limiter">共有の判定器。</param>
    /// <param name="key">保管先の鍵（そのまま渡す）。</param>
    /// <param name="permitLimit">窓の間に通す回数。</param>
    /// <param name="window">窓の切り方。<see cref="RateWindow.Ttl"/>（最初の 1 回から）なら、既存の TTL 方式の保管先と挙動が揃う。</param>
    public SharedFixedWindowRateLimiter(SharedRateLimiter limiter, string key, int permitLimit, RateWindow window)
    {
        ArgumentNullException.ThrowIfNull(limiter);
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(permitLimit, 1);
        ArgumentNullException.ThrowIfNull(window);
        _limiter = limiter;
        _key = key;
        _permitLimit = permitLimit;
        _window = window;
        _lastActivity = limiter.TimeProvider.GetTimestamp();
    }

    /// <inheritdoc />
    public override TimeSpan? IdleDuration => _limiter.TimeProvider.GetElapsedTime(Volatile.Read(ref _lastActivity));

    /// <inheritdoc />
    public override RateLimiterStatistics? GetStatistics() => new()
    {
        CurrentAvailablePermits = _permitLimit,
        CurrentQueuedCount = 0,
        TotalFailedLeases = Interlocked.Read(ref _failures),
        TotalSuccessfulLeases = Interlocked.Read(ref _successes),
    };

    /// <inheritdoc />
    protected override RateLimitLease AttemptAcquireCore(int permitCount)
    {
        Interlocked.Increment(ref _failures);
        return new SharedLease(TimeSpan.Zero, false);
    }

    /// <inheritdoc />
    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
    {
        Volatile.Write(ref _lastActivity, _limiter.TimeProvider.GetTimestamp());
        var result = await _limiter.EvaluateAsync(_key, _permitLimit, _window, permitCount, cancellationToken).ConfigureAwait(false);
        if (result.Allowed)
        {
            Interlocked.Increment(ref _successes);
            return SharedLease.Acquired;
        }

        Interlocked.Increment(ref _failures);
        return new SharedLease(result.RetryAfter, result.Outcome == RateLimitOutcome.Unavailable);
    }

    private sealed class SharedLease(TimeSpan? retryAfter, bool unavailable) : RateLimitLease
    {
        public static readonly SharedLease Acquired = new(null, false);

        public override bool IsAcquired => retryAfter is null;

        public override IEnumerable<string> MetadataNames
        {
            get
            {
                if (retryAfter is null)
                {
                    return [];
                }

                return unavailable
                    ? [MetadataName.RetryAfter.Name, SharedRateLimitMetadata.Unavailable.Name]
                    : [MetadataName.RetryAfter.Name];
            }
        }

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (retryAfter is { } value && metadataName == MetadataName.RetryAfter.Name)
            {
                metadata = value;
                return true;
            }

            if (retryAfter is not null && unavailable && metadataName == SharedRateLimitMetadata.Unavailable.Name)
            {
                metadata = true;
                return true;
            }

            metadata = null;
            return false;
        }
    }
}

/// <summary><c>PartitionedRateLimiter</c>（<c>UseRateLimiter</c> の <c>GlobalLimiter</c>・名前付きの方針）へ渡す、共有の枠のパーティション。</summary>
public static class SharedRateLimitPartitions
{
    /// <summary>
    /// 共有の枠のパーティションを作る。保管先の鍵は <c>{scope}:{partition}</c>（そのまま。エスケープしない）、
    /// メモリ内のパーティションの識別は <c>{scope}:{partition}|limit:{permitLimit}</c>（上限を変えたら別の枠になる）。
    /// </summary>
    /// <param name="limiter">共有の判定器（登録したものを渡す）。</param>
    /// <param name="scope">枠の種類（<c>survey</c>・<c>ip</c> など）。</param>
    /// <param name="partition">分割の値（IP・公開 ID など。秘密を含めないこと）。</param>
    /// <param name="permitLimit">窓の間に通す回数。</param>
    /// <param name="window">窓の切り方。</param>
    public static RateLimitPartition<string> FixedWindow(SharedRateLimiter limiter, string scope, string partition, int permitLimit, RateWindow window)
    {
        ArgumentNullException.ThrowIfNull(limiter);
        ArgumentException.ThrowIfNullOrEmpty(scope);
        ArgumentException.ThrowIfNullOrEmpty(partition);
        var storeKey = scope + ":" + partition;
        return new RateLimitPartition<string>(
            $"{storeKey}|limit:{permitLimit}",
            _ => new SharedFixedWindowRateLimiter(limiter, storeKey, permitLimit, window));
    }
}
