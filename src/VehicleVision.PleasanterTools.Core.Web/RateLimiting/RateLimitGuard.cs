using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace VehicleVision.PleasanterTools.Core.Web.RateLimiting;

/// <summary>規則が数える単位。</summary>
public enum RateLimitScope
{
    /// <summary>対象（利用者・接続元 IP など）ごとに数える。</summary>
    Subject = 0,

    /// <summary>全対象をまとめて 1 つに数える。</summary>
    Global = 1,
}

/// <summary>窓の規則 1 つ（例: 利用者ごとに 1 分 60 回、全体で 1 日 100 万回）。</summary>
/// <param name="Name">規則の名前（<c>window</c>・<c>day</c> など）。鍵と、断った種類（<c>user-window</c>）に入る。変えると数えが新しくなる。</param>
/// <param name="Scope">数える単位。</param>
/// <param name="Limit">窓の間に通す回数（1 以上）。</param>
/// <param name="Window">窓の切り方（<see cref="RateWindow.Fixed"/>・<see cref="RateWindow.Daily(string)"/>）。</param>
public sealed record RateLimitRule(string Name, RateLimitScope Scope, int Limit, RateWindow Window);

/// <summary><see cref="RateLimitGuard"/> の設定。何も足さなければ、何も制限しない。</summary>
public sealed class RateLimitGuardOptions
{
    /// <summary>最大の回数。</summary>
    public const int MaxLimit = 100_000_000;

    /// <summary>最大の同時実行数。</summary>
    public const int MaxConcurrent = 100_000;

    /// <summary>枠の名前。鍵の先頭とメトリクスの <c>policy</c> タグになる。少数の固定の名前にする（利用者ごとに変えない）。</summary>
    public string Name { get; set; } = "default";

    /// <summary>断った種類の接頭辞（<c>user</c> なら <c>user-window</c>）。既定 <c>subject</c>。</summary>
    public string SubjectLabel { get; set; } = "subject";

    /// <summary>対象ごとの同時実行数（この台の中）。0 は無制限。</summary>
    public int MaxConcurrentPerSubject { get; set; }

    /// <summary>全体の同時実行数（この台の中）。0 は無制限。</summary>
    public int MaxConcurrentGlobal { get; set; }

    /// <summary>同時実行の上限で断るときの <c>Retry-After</c>。既定 5 秒。</summary>
    public TimeSpan ConcurrencyRetryAfter { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>窓の規則。<b>並べた順に判定し、断った規則より後ろは数えない</b>（前の規則の数えは残る）。</summary>
    public IList<RateLimitRule> Rules { get; } = [];

    /// <summary>
    /// 保管先の鍵に、対象をハッシュ（<see cref="RateLimitKey.Hash"/>）にして入れる。既定 <see langword="false"/>（数値 ID などをそのまま入れる）。
    /// 対象が IP・メールアドレスなど、保管先に残したくない値のときは真にする。
    /// 鍵が <see cref="RateLimitKey.StoreKeyMaxLength"/> を超えるときは、設定にかかわらずハッシュにする。
    /// </summary>
    public bool HashSubjectInKey { get; set; }

    /// <summary><see cref="RateLimitKey.Hash"/> の salt（任意）。<see cref="HashSubjectInKey"/> と、ログの対象の短縮ハッシュに使う。</summary>
    public string? KeySalt { get; set; }

    /// <summary>
    /// 拒否のログに対象をそのまま書く。既定 <see langword="false"/>（短縮ハッシュだけを書く）。
    /// 対象が数値 ID だけだと保証できるときに限り、真にする。
    /// </summary>
    public bool LogRawSubject { get; set; }

    /// <summary>同じ種類・対象の拒否を、ログに残す間隔。既定 1 分に 1 回（拒否の嵐でログを埋めない）。</summary>
    public TimeSpan RejectionLogInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>何かの制限が有効か。</summary>
    public bool IsActive => MaxConcurrentPerSubject > 0 || MaxConcurrentGlobal > 0 || Rules.Count > 0;

    /// <summary>規則を足す。</summary>
    public RateLimitGuardOptions AddRule(string name, RateLimitScope scope, int limit, RateWindow window)
    {
        Rules.Add(new RateLimitRule(name, scope, limit, window));
        return this;
    }

    /// <summary>設定の誤りを返す。誤りが無ければ空。</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
        {
            problems.Add("Name が空です。");
        }

        if (string.IsNullOrWhiteSpace(SubjectLabel))
        {
            problems.Add("SubjectLabel が空です。");
        }

        if (MaxConcurrentPerSubject is < 0 or > MaxConcurrent)
        {
            problems.Add($"MaxConcurrentPerSubject は 0（無制限）～{MaxConcurrent} で指定してください。");
        }

        if (MaxConcurrentGlobal is < 0 or > MaxConcurrent)
        {
            problems.Add($"MaxConcurrentGlobal は 0（無制限）～{MaxConcurrent} で指定してください。");
        }

        if (ConcurrencyRetryAfter <= TimeSpan.Zero)
        {
            problems.Add("ConcurrencyRetryAfter は正の時間で指定してください。");
        }

        if (RejectionLogInterval < TimeSpan.Zero)
        {
            problems.Add("RejectionLogInterval は 0 以上で指定してください。");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in Rules)
        {
            if (rule is null || string.IsNullOrWhiteSpace(rule.Name) || rule.Window is null)
            {
                problems.Add("規則の名前または窓が空です。");
                continue;
            }

            if (rule.Limit is < 1 or > MaxLimit)
            {
                problems.Add($"規則 {rule.Name} の Limit は 1～{MaxLimit} で指定してください（無効にするなら規則を足さない）。");
            }

            if (!names.Add($"{rule.Scope}:{rule.Name}"))
            {
                problems.Add($"規則 {rule.Name}（{rule.Scope}）が重複しています。");
            }
        }

        return problems;
    }
}

/// <summary>
/// 流量制限をまとめた入口。同時実行（対象 → 全体）→ 窓の規則（並べた順）を判定し、通したら <see cref="RateLimitPermit"/> を返す。
/// </summary>
/// <remarks>
/// <para>
/// 利用者単位・全体・同時実行・日（タイムゾーン付き）を 1 つの入口で扱うための部品。ASP.NET Core に依存しない
/// （HTTP への接続は <c>RateLimitGuardFilter</c> と、<c>IRateLimitRejectionHandler</c>）。
/// </para>
/// <para>
/// 数えの保管先の失敗は <see cref="SharedRateLimiter"/> の方針（<see cref="SharedRateLimiterOptions.FailureMode"/>）に従う。
/// 失敗時の方針が <see cref="RateLimitFailureMode.FailClosed"/> で断るときの種類は <c>store-unavailable</c>。
/// </para>
/// <para>
/// 窓は固定窓なので、境界をまたぐと最大で上限の 2 倍が短時間に通る（<see cref="RateWindow"/>）。
/// 同時実行はこの台の中だけで数える（<see cref="ConcurrencyLimiter"/>）。
/// </para>
/// <para>
/// <b>対象（subject）に秘密を入れないこと。</b>数値 ID・接続元 IP などを渡す。対象は保管先の鍵に残る
/// （<see cref="RateLimitGuardOptions.HashSubjectInKey"/> でハッシュにできる）。ログには短縮ハッシュだけを書く。
/// </para>
/// </remarks>
public sealed class RateLimitGuard
{
    private const int MaxLogKeys = 10_000;

    private readonly string _name;
    private readonly string _subjectLabel;
    private readonly RateLimitRule[] _rules;
    private readonly ConcurrencyLimiter _concurrency;
    private readonly SharedRateLimiter _limiter;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly bool _hashSubject;
    private readonly string? _salt;
    private readonly bool _logRaw;
    private readonly TimeSpan _logInterval;
    private readonly Dictionary<string, DateTimeOffset> _lastLogged = [];

    /// <summary>作る。設定に誤りがあれば <see cref="ArgumentException"/>。</summary>
    public RateLimitGuard(RateLimitGuardOptions options, SharedRateLimiter limiter, TimeProvider? time = null, ILogger<RateLimitGuard>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(limiter);
        var problems = options.Validate();
        if (problems.Count > 0)
        {
            throw new ArgumentException("レート制限の設定が不正です: " + string.Join(" ", problems), nameof(options));
        }

        _name = options.Name;
        _subjectLabel = options.SubjectLabel;
        _rules = [.. options.Rules];
        _concurrency = new ConcurrencyLimiter(
            options.Name, options.MaxConcurrentPerSubject, options.MaxConcurrentGlobal, options.SubjectLabel, options.ConcurrencyRetryAfter);
        _limiter = limiter;
        _time = time ?? TimeProvider.System;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        _hashSubject = options.HashSubjectInKey;
        _salt = options.KeySalt;
        _logRaw = options.LogRawSubject;
        _logInterval = options.RejectionLogInterval;
        IsActive = options.IsActive;
    }

    /// <summary>何かの制限が有効か。無効なら <see cref="AcquireAsync"/> は何も数えず通す。</summary>
    public bool IsActive { get; }

    /// <summary>今処理中の数（この台の中。同時実行の制限が有効なときだけ数える）。</summary>
    public int InFlight => _concurrency.InFlight;

    /// <summary>
    /// 1 回の要求を判定する。通したら <see cref="RateLimitPermit.IsAcquired"/> が真。<b>通した結果は必ず <c>using</c> で受ける</b>
    /// （同時実行の枠を、処理の終わりまで持ち、終わったら返す）。
    /// </summary>
    /// <param name="subject">対象（利用者の数値 ID・接続元 IP など。秘密を入れない）。</param>
    /// <param name="cancellationToken">取り消し。取り消しや保管先の例外のときも、取った同時実行の枠は返す。</param>
    public async ValueTask<RateLimitPermit> AcquireAsync(string subject, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(subject);
        if (!IsActive)
        {
            return RateLimitPermit.Unlimited;
        }

        var lease = _concurrency.TryAcquire(subject);
        if (!lease.IsAcquired)
        {
            LogRejection(lease.Rejection!.Value, subject);
            return lease;
        }

        try
        {
            foreach (var rule in _rules)
            {
                var key = KeyFor(rule, subject);
                var result = await _limiter.EvaluateAsync(key, rule.Limit, rule.Window, cancellationToken).ConfigureAwait(false);
                if (result.Allowed)
                {
                    continue;
                }

                var kind = result.Outcome == RateLimitOutcome.Unavailable
                    ? RateLimitRejection.UnavailableKind
                    : $"{(rule.Scope == RateLimitScope.Global ? "global" : _subjectLabel)}-{rule.Name}";
                var rejection = new RateLimitRejection(kind, result.RetryAfter, _name);
                lease.Dispose();
                RateLimitTelemetry.RecordRejected(_name, kind);
                LogRejection(rejection, subject);
                return RateLimitPermit.Rejected(rejection);
            }
        }
        catch
        {
            lease.Dispose();
            throw;
        }

        return lease;
    }

    private string KeyFor(RateLimitRule rule, string subject)
    {
        if (rule.Scope == RateLimitScope.Global)
        {
            return RateLimitKey.Compose(_name, rule.Name, "g");
        }

        var key = RateLimitKey.Compose(_name, rule.Name, "s", _hashSubject ? RateLimitKey.Hash(subject, _salt) : subject);
        return key.Length > RateLimitKey.StoreKeyMaxLength
            ? RateLimitKey.Compose(_name, rule.Name, "s", RateLimitKey.Hash(subject, _salt))
            : key;
    }

    private void LogRejection(RateLimitRejection rejection, string subject)
    {
        // 対象は呼び出し側が渡す値なので、そのまま書く場合も改行を除く（ログの偽装を防ぐ）。
        var shown = _logRaw
            ? subject.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal)
            : RateLimitKey.Hash(subject, _salt)[..8];
        var now = _time.GetUtcNow();
        var logKey = $"{rejection.Kind}:{shown}";
        lock (_lastLogged)
        {
            if (_lastLogged.TryGetValue(logKey, out var last) && now - last < _logInterval)
            {
                return;
            }

            if (_lastLogged.Count >= MaxLogKeys)
            {
                _lastLogged.Clear();
            }

            _lastLogged[logKey] = now;
        }

        _logger.LogWarning(
            "レート制限を超えたため拒否しました（枠 {Policy}、種類 {Kind}、対象 {Subject}）。同じ種類・対象の拒否は {Interval} に 1 回だけ記録します",
            _name, rejection.Kind, shown, _logInterval);
    }
}
