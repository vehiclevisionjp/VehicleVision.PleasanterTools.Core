using Microsoft.Extensions.Logging;
using VehicleVision.PleasanterTools.Core.Web.RateLimiting;

namespace VehicleVision.PleasanterTools.Core.Web;

/// <summary>
/// 固定窓の数え。複数台で共有する保管先（DB・Redis など）への入口。
/// </summary>
/// <remarks>
/// <para>
/// Core.Web は Core.Data を参照しないため、保管先とはこの抽象で接続する。
/// Core.Data の <c>IRateLimitStore.HitAsync</c> と同じ形なので、アプリ側の橋渡しは 1 行の委譲で済む。
/// </para>
/// <para>
/// 期限で数えを消せる保管先（Redis）や、「最初の 1 回から窓の長さ」の窓（<see cref="RateWindow.Ttl"/>）、
/// 数えずに読む（<see cref="SharedRateLimiter.PeekAsync"/>）には、拡張の <see cref="IRateLimitCounterAdvanced"/> を実装する。
/// </para>
/// </remarks>
public interface IRateLimitCounter
{
    /// <summary>この窓での数えを 1 増やし、増やした後の数を返す（窓が変わっていたら 1 に戻す）。</summary>
    /// <param name="key">数えの鍵。秘密を含めないこと（<see cref="RateLimitKey"/>）。</param>
    /// <param name="window">窓の開始（Unix 秒）。</param>
    /// <param name="cancellationToken">取り消し。</param>
    Task<int> HitAsync(string key, long window, CancellationToken cancellationToken = default);
}

/// <summary><see cref="IRateLimitCounterAdvanced.AddAsync"/> の結果。</summary>
/// <param name="Count">加えた後の数。</param>
/// <param name="Remaining">この数えが 0 に戻るまでの時間（保管先が持つ期限の残り。分からなければ <see cref="TimeSpan.Zero"/>）。</param>
public readonly record struct RateLimitCount(long Count, TimeSpan Remaining);

/// <summary>
/// 窓の長さ・加える数・数えずに読む、に対応する数えの拡張。Redis（<c>INCRBY</c> と最初の加算での <c>PEXPIRE</c>、<c>PTTL</c>）向けの形。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="SharedRateLimiter"/> は、数えがこれを実装していれば <see cref="IRateLimitCounter.HitAsync"/> の代わりにこちらを呼ぶ。
/// <b>Core は Redis の実装を持たない</b>（クライアントの依存を Core.Web に足さない）。アプリが、現行の Lua をそのまま使って実装する。
/// </para>
/// <para>契約（実装はこれを満たすこと）:</para>
/// <list type="bullet">
/// <item><description>
/// <c>windowStart</c> が値のとき（時刻揃えの窓）: その窓の数えに <c>permits</c> を足す。窓（<c>windowStart</c>）が変わっていたら、数えを <c>permits</c> に戻す。
/// <c>windowLength</c> は、窓の長さ（期限の目安。窓の開始から数えが不要になるまで）。
/// </description></item>
/// <item><description>
/// <c>windowStart</c> が <see langword="null"/> のとき（<see cref="RateWindow.Ttl"/>。最初の加算から <c>windowLength</c>）:
/// 数えが無い（または期限切れ）なら <c>permits</c> から始めて期限を <c>windowLength</c> に設定し、あれば足す（期限は延ばさない）。
/// </description></item>
/// <item><description><c>permits</c> が 0 のときは<b>数えず</b>、今の数と残り時間を返す（数えが無ければ 0）。</description></item>
/// <item><description>どちらも、数えは原子的に更新すること（複数台が同時に数えても、数えこぼさない）。</description></item>
/// </list>
/// </remarks>
public interface IRateLimitCounterAdvanced : IRateLimitCounter
{
    /// <summary>数えに <paramref name="permits"/> を足し、足した後の数と残り時間を返す。</summary>
    ValueTask<RateLimitCount> AddAsync(string key, long? windowStart, TimeSpan windowLength, int permits, CancellationToken cancellationToken = default);
}

/// <summary>共有のレート制限の判定。</summary>
/// <param name="Allowed">通してよいか。</param>
/// <param name="RetryAfter">断るとき、次の窓が始まるまでの時間。</param>
public readonly record struct RateLimitDecision(bool Allowed, TimeSpan RetryAfter);

/// <summary>判定の結果の種類。</summary>
public enum RateLimitOutcome
{
    /// <summary>通してよい。</summary>
    Allowed = 0,

    /// <summary>上限を超えた（429 相当）。</summary>
    Limited = 1,

    /// <summary>数えの保管先が使えず、失敗時の方針（<see cref="RateLimitFailureMode.FailClosed"/>）で断った（503 相当）。</summary>
    Unavailable = 2,
}

/// <summary>判定の詳細。<see cref="RateLimitDecision"/> に、3 値の結果と数を足したもの。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="RetryAfter">断るとき（<see cref="RateLimitOutcome.Limited"/>・<see cref="RateLimitOutcome.Unavailable"/>）、待つ時間。</param>
/// <param name="Count">判定に使った数（足した後の数。分からないとき（通した・保管先が失敗）は -1）。</param>
/// <param name="StoreFailed">数えの保管先が使えず、失敗時の方針で決めたか。</param>
public readonly record struct RateLimitResult(RateLimitOutcome Outcome, TimeSpan RetryAfter, long Count, bool StoreFailed)
{
    /// <summary>通してよいか。</summary>
    public bool Allowed => Outcome == RateLimitOutcome.Allowed;
}

/// <summary>1 つの枠の大きさ（窓の間に通す回数と、窓の長さ）。</summary>
/// <param name="Limit">窓の間に通す回数。</param>
/// <param name="Window">窓の長さ（1 秒以上）。</param>
public readonly record struct SharedRateLimitPolicy(int Limit, TimeSpan Window);

/// <summary>1 つの枠の大きさ（窓の切り方つき。日の窓・最初の 1 回からの窓を使える版）。</summary>
/// <param name="Limit">窓の間に通す回数。</param>
/// <param name="Window">窓の切り方。</param>
public readonly record struct RateLimitSize(int Limit, RateWindow Window);

/// <summary>
/// 複数台で数えを共有するレート制限。
/// </summary>
/// <remarks>
/// <para>
/// 標準のレート制限はメモリ内で数えるので、台ごとに別に数える（3 台なら 3 倍通る）。
/// この判定は <see cref="IRateLimitCounter"/> を共有して、台をまたいで同じ枠で数える。
/// </para>
/// <para>
/// <b>数えを読み書きできないときの既定は、この台の中だけの数えへ落とす</b>（要求は止めないが、枠は掛け続ける）。
/// <see cref="SharedRateLimiterOptions.FailureMode"/> で、通す（<see cref="RateLimitFailureMode.FailOpen"/>）・
/// 断る（<see cref="RateLimitFailureMode.FailClosed"/>）にも変えられる。方針の違う用途は、別のインスタンスを作る
/// （保管先を呼ばない時間の状態もインスタンスごと）。
/// </para>
/// <para>
/// 窓は、時刻に揃える固定窓（<see cref="RateWindow.Fixed"/>・<see cref="RateWindow.Daily(string)"/>。既定）と、
/// 最初の 1 回から窓の長さ（<see cref="RateWindow.Ttl"/>。<see cref="IRateLimitCounterAdvanced"/> が必要）。
/// </para>
/// <para>
/// 標準の枠はミドルウェアが同期で判定するため、保管先を非同期で呼ぶこの枠はエンドポイントフィルタ
/// （<see cref="SharedRateLimitFilter"/>）、または標準の <c>RateLimiter</c> の形（<see cref="SharedFixedWindowRateLimiter"/>）で掛ける。
/// </para>
/// </remarks>
public sealed class SharedRateLimiter
{
    private readonly IRateLimitCounter _counter;
    private readonly ILogger<SharedRateLimiter> _logger;
    private readonly RateLimitFailureMode _mode;
    private readonly bool _alwaysAdvanceLocal;
    private readonly TimeSpan _breakPeriod;
    private readonly TimeSpan _failClosedRetryAfter;
    private readonly TimeSpan _warningInterval;
    private readonly InMemoryRateLimitCounter _local;
    private long _breakerUntilTicks;
    private long _nextWarningTicks;

    /// <summary>既定の設定（保管先が失敗したら、この台だけの数えへ落とす）で作る。</summary>
    public SharedRateLimiter(IRateLimitCounter counter, TimeProvider time, ILogger<SharedRateLimiter> logger)
        : this(counter, time, logger, null)
    {
    }

    /// <summary>設定を指定して作る。<paramref name="options"/> が <see langword="null"/> なら既定。</summary>
    public SharedRateLimiter(IRateLimitCounter counter, TimeProvider time, ILogger<SharedRateLimiter> logger, SharedRateLimiterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(counter);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        options ??= new SharedRateLimiterOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.StoreBreakPeriod, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.FailClosedRetryAfter, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.WarningInterval, TimeSpan.Zero);
        if (!Enum.IsDefined(options.FailureMode))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "FailureMode が不正です。");
        }

        _counter = counter;
        TimeProvider = time;
        _logger = logger;
        _mode = options.FailureMode;
        _alwaysAdvanceLocal = options.AlwaysAdvanceLocal;
        _breakPeriod = options.StoreBreakPeriod;
        _failClosedRetryAfter = options.FailClosedRetryAfter;
        _warningInterval = options.WarningInterval;
        _local = new InMemoryRateLimitCounter(time: time);
    }

    internal TimeProvider TimeProvider { get; }

    /// <summary>1 回の要求を数え、通してよいかを返す。</summary>
    /// <param name="key">数えの鍵。</param>
    /// <param name="limit">窓の間に通す回数。</param>
    /// <param name="window">窓の長さ（1 秒以上。時刻に揃える固定窓）。</param>
    /// <param name="cancellationToken">取り消し。</param>
    public async ValueTask<RateLimitDecision> CheckAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var result = await EvaluateAsync(key, limit, RateWindow.Fixed(window), cancellationToken).ConfigureAwait(false);
        return new RateLimitDecision(result.Allowed, result.RetryAfter);
    }

    /// <summary>1 回の要求を、窓の切り方（<see cref="RateWindow"/>。日の窓・最初の 1 回からの窓を含む）を指定して数える。</summary>
    public async ValueTask<RateLimitDecision> CheckAsync(string key, int limit, RateWindow window, CancellationToken cancellationToken = default)
    {
        var result = await EvaluateAsync(key, limit, window, cancellationToken).ConfigureAwait(false);
        return new RateLimitDecision(result.Allowed, result.RetryAfter);
    }

    /// <summary>
    /// 1 回の要求を数え、3 値の結果（通した・上限超え・保管先が使えず断った）を返す。
    /// 数えの後の数が <paramref name="limit"/> 以下なら通す。
    /// </summary>
    public ValueTask<RateLimitResult> EvaluateAsync(string key, int limit, RateWindow window, CancellationToken cancellationToken = default) =>
        EvaluateAsync(key, limit, window, 1, cancellationToken);

    /// <summary>
    /// <paramref name="permits"/> 回分をまとめて数える（標準の <c>RateLimiter</c> の <c>permitCount</c>）。0 なら <see cref="PeekAsync"/> と同じ。
    /// </summary>
    public ValueTask<RateLimitResult> EvaluateAsync(string key, int limit, RateWindow window, int permits, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(permits);
        return permits == 0
            ? PeekAsync(key, limit, window, cancellationToken)
            : CoreAsync(key, limit, window, permits, Judge.Add, cancellationToken);
    }

    /// <summary>
    /// <b>数えずに読む</b>。次の 1 回を数えても上限以内（今の数 &lt; <paramref name="limit"/>）なら通す。
    /// 認証の失敗の枠のように、「見るのは認証の前、数えるのは失敗した後（<see cref="RecordAsync"/>）」に使う。
    /// 数えが <see cref="IRateLimitCounterAdvanced"/> でなければ <see cref="NotSupportedException"/>。
    /// </summary>
    public ValueTask<RateLimitResult> PeekAsync(string key, int limit, RateWindow window, CancellationToken cancellationToken = default) =>
        CoreAsync(key, limit, window, 0, Judge.Peek, cancellationToken);

    /// <summary>
    /// <b>数えるだけ</b>で、上限は判定しない（保管先が使えず方針が <see cref="RateLimitFailureMode.FailClosed"/> のときだけ
    /// <see cref="RateLimitOutcome.Unavailable"/>。それ以外は通した結果）。<see cref="RateLimitResult.Count"/> に数を返す。
    /// </summary>
    public ValueTask<RateLimitResult> RecordAsync(string key, RateWindow window, CancellationToken cancellationToken = default) =>
        CoreAsync(key, int.MaxValue, window, 1, Judge.Add, cancellationToken);

    private enum Judge
    {
        /// <summary>足した後の数が上限以下。</summary>
        Add,

        /// <summary>今の数が上限未満。</summary>
        Peek,
    }

    private async ValueTask<RateLimitResult> CoreAsync(
        string key, int limit, RateWindow window, int permits, Judge judge, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(window);
        var advanced = _counter as IRateLimitCounterAdvanced;
        if (permits == 0 && advanced is null)
        {
            throw new NotSupportedException("数えずに読むには、IRateLimitCounterAdvanced を実装した数えが要ります。");
        }

        if (window.IsFirstHit && advanced is null)
        {
            throw new InvalidOperationException("RateWindow.Ttl（最初の 1 回からの窓）には、IRateLimitCounterAdvanced を実装した数えが要ります。");
        }

        var now = TimeProvider.GetUtcNow();
        var bucket = window.GetBucket(now);
        long? start = window.IsFirstHit ? null : bucket.Id;
        var length = bucket.End - bucket.Start;
        var alignedRetry = bucket.End - now;

        // 保管先が落ちた瞬間に枠が空へ戻らないよう、保管先が正常でもこの台の数えを進めておく（任意）
        long? advancedLocal = null;
        if (_alwaysAdvanceLocal && permits > 0)
        {
            advancedLocal = (await _local.AddAsync(key, start, length, permits, cancellationToken).ConfigureAwait(false)).Count;
        }

        if (_breakPeriod > TimeSpan.Zero && Volatile.Read(ref _breakerUntilTicks) > now.UtcTicks)
        {
            return await OnStoreFailureAsync(key, limit, start, length, permits, judge, advancedLocal, alignedRetry, window, cancellationToken).ConfigureAwait(false);
        }

        RateLimitCount counted;
        try
        {
            counted = advanced is not null
                ? await advanced.AddAsync(key, start, length, permits, cancellationToken).ConfigureAwait(false)
                : new RateLimitCount(await _counter.HitAsync(key, bucket.Id, cancellationToken).ConfigureAwait(false), alignedRetry);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Warn(ex);
            RateLimitTelemetry.RecordStoreFailure(_mode);
            if (_breakPeriod > TimeSpan.Zero)
            {
                Volatile.Write(ref _breakerUntilTicks, (now + _breakPeriod).UtcTicks);
            }

            return await OnStoreFailureAsync(key, limit, start, length, permits, judge, advancedLocal, alignedRetry, window, cancellationToken).ConfigureAwait(false);
        }

        return Judged(counted.Count, limit, judge, window.IsFirstHit ? counted.Remaining : alignedRetry, false);
    }

    private static RateLimitResult Judged(long count, int limit, Judge judge, TimeSpan retryAfter, bool storeFailed)
    {
        var allowed = judge == Judge.Add ? count <= limit : count < limit;
        return new RateLimitResult(allowed ? RateLimitOutcome.Allowed : RateLimitOutcome.Limited, retryAfter, count, storeFailed);
    }

    private async ValueTask<RateLimitResult> OnStoreFailureAsync(
        string key, int limit, long? start, TimeSpan length, int permits, Judge judge, long? advancedLocal,
        TimeSpan alignedRetry, RateWindow window, CancellationToken cancellationToken)
    {
        switch (_mode)
        {
            case RateLimitFailureMode.FailOpen:
                return new RateLimitResult(RateLimitOutcome.Allowed, alignedRetry, -1, true);
            case RateLimitFailureMode.FailClosed:
                return new RateLimitResult(RateLimitOutcome.Unavailable, _failClosedRetryAfter, -1, true);
            default:
                var local = advancedLocal is not null
                    ? await _local.AddAsync(key, start, length, 0, cancellationToken).ConfigureAwait(false)
                    : await _local.AddAsync(key, start, length, permits, cancellationToken).ConfigureAwait(false);
                return Judged(local.Count, limit, judge, window.IsFirstHit ? local.Remaining : alignedRetry, true);
        }
    }

    private void Warn(Exception ex)
    {
        if (_warningInterval > TimeSpan.Zero)
        {
            var now = TimeProvider.GetUtcNow().UtcTicks;
            var next = Volatile.Read(ref _nextWarningTicks);
            if (now < next || Interlocked.CompareExchange(ref _nextWarningTicks, now + _warningInterval.Ticks, next) != next)
            {
                return;
            }
        }

        _logger.LogWarning(ex, "レート制限の数えを共有の保管先に残せませんでした。失敗時の方針は {Mode} です", _mode);
    }
}
