namespace VehicleVision.PleasanterTools.Core.Web.RateLimiting;

/// <summary>
/// 同時実行数の制限（対象ごと・全体の二段）。<b>この台の中だけで数える</b>（複数台では「台ごとの上限」）。
/// </summary>
/// <remarks>
/// <para>
/// 取得は同期（保管先を呼ばない）。<see cref="TryAcquire"/> が返す <see cref="RateLimitPermit"/> を <c>using</c> で受けると、
/// 例外・キャンセル・長い通信の終了でも枠が戻る。二重に解放しても、戻すのは 1 回だけ。
/// </para>
/// <para>
/// 複数台で同時実行を共有する方式は採らない。枠を解放できないまま落ちた台の分を掃除する仕組み（期限・ハートビート）が要り、
/// 実装と運用が重くなるため。必要なら、各台の上限を「全体の上限 ÷ 台数」に設定する。
/// </para>
/// </remarks>
public sealed class ConcurrencyLimiter
{
    private readonly string _policy;
    private readonly string _subjectLabel;
    private readonly int _perSubject;
    private readonly int _global;
    private readonly TimeSpan _retryAfter;
    private readonly object _gate = new();
    private readonly Dictionary<string, int> _bySubject = [];
    private int _inFlight;

    /// <summary>作る。</summary>
    /// <param name="policy">枠の名前（メトリクスの <c>policy</c> タグ）。</param>
    /// <param name="perSubjectLimit">対象（利用者など）ごとの同時実行数。0 は無制限。</param>
    /// <param name="globalLimit">全体の同時実行数。0 は無制限。</param>
    /// <param name="subjectLabel">断ったときの種類の接頭辞（<c>user</c> なら <c>user-concurrency</c>）。</param>
    /// <param name="retryAfter">断ったときの <c>Retry-After</c>。既定 5 秒。</param>
    public ConcurrencyLimiter(string policy, int perSubjectLimit, int globalLimit, string subjectLabel = "subject", TimeSpan? retryAfter = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(policy);
        ArgumentException.ThrowIfNullOrEmpty(subjectLabel);
        ArgumentOutOfRangeException.ThrowIfNegative(perSubjectLimit);
        ArgumentOutOfRangeException.ThrowIfNegative(globalLimit);
        _policy = policy;
        _subjectLabel = subjectLabel;
        _perSubject = perSubjectLimit;
        _global = globalLimit;
        _retryAfter = retryAfter ?? TimeSpan.FromSeconds(5);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_retryAfter, TimeSpan.Zero);
    }

    /// <summary>制限が有効か（どちらかの上限が 1 以上）。</summary>
    public bool IsActive => _perSubject > 0 || _global > 0;

    /// <summary>今処理中の数（この台の中）。</summary>
    public int InFlight
    {
        get
        {
            lock (_gate)
            {
                return _inFlight;
            }
        }
    }

    /// <summary>枠を取る。取れなければ、断った結果（<see cref="RateLimitPermit.Rejection"/>）を返す。判定は 対象 → 全体 の順。</summary>
    /// <param name="subject">対象（利用者など）。秘密を含めないこと。</param>
    public RateLimitPermit TryAcquire(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (!IsActive)
        {
            return RateLimitPermit.Unlimited;
        }

        string? rejectedKind = null;
        lock (_gate)
        {
            _bySubject.TryGetValue(subject, out var mine);
            if (_perSubject > 0 && mine >= _perSubject)
            {
                rejectedKind = $"{_subjectLabel}-concurrency";
            }
            else if (_global > 0 && _inFlight >= _global)
            {
                rejectedKind = "global-concurrency";
            }
            else
            {
                _bySubject[subject] = mine + 1;
                _inFlight++;
            }
        }

        if (rejectedKind is not null)
        {
            RateLimitTelemetry.RecordRejected(_policy, rejectedKind);
            return RateLimitPermit.Rejected(new RateLimitRejection(rejectedKind, _retryAfter, _policy));
        }

        RateLimitTelemetry.RecordInFlight(_policy, 1);
        return RateLimitPermit.Acquired(() => Release(subject));
    }

    private void Release(string subject)
    {
        lock (_gate)
        {
            if (_bySubject.TryGetValue(subject, out var mine))
            {
                if (mine <= 1)
                {
                    _bySubject.Remove(subject);
                }
                else
                {
                    _bySubject[subject] = mine - 1;
                }
            }

            _inFlight--;
        }

        RateLimitTelemetry.RecordInFlight(_policy, -1);
    }
}
