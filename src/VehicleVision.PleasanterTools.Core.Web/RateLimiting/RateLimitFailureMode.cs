namespace VehicleVision.PleasanterTools.Core.Web.RateLimiting;

/// <summary>数えの保管先（DB・Redis など）が失敗したときの方針。</summary>
public enum RateLimitFailureMode
{
    /// <summary>
    /// この台の中だけの数えへ落とす（既定。今までの挙動）。要求は止めず、枠は掛け続ける。
    /// ただし台ごとに別に数えるので、N 台なら N 倍通る。
    /// </summary>
    LocalFallback = 0,

    /// <summary>
    /// 数えずに通す。可用性を優先する用途（流量の抑制）向け。保管先の障害の間は、枠が掛からない。
    /// </summary>
    FailOpen = 1,

    /// <summary>
    /// 数えられないので断る。認証の試行回数の制限のように、枠が外れること自体が危険な用途向け。
    /// 保管先の障害が、そのまま利用者の締め出しになる。
    /// </summary>
    FailClosed = 2,
}

/// <summary><see cref="SharedRateLimiter"/> の設定。既定は今までの挙動と同じ。</summary>
public sealed class SharedRateLimiterOptions
{
    /// <summary>保管先が失敗したときの方針。既定は <see cref="RateLimitFailureMode.LocalFallback"/>。</summary>
    public RateLimitFailureMode FailureMode { get; set; } = RateLimitFailureMode.LocalFallback;

    /// <summary>
    /// 保管先が失敗したあと、この時間は保管先を呼ばず、方針（<see cref="FailureMode"/>）だけを適用する。
    /// 保管先が遅い・つながらないときの遅延の連鎖（毎回タイムアウトを待つ）を避ける。既定は 0（毎回呼ぶ。今までの挙動）。
    /// </summary>
    public TimeSpan StoreBreakPeriod { get; set; } = TimeSpan.Zero;

    /// <summary><see cref="RateLimitFailureMode.FailClosed"/> で断る（<see cref="RateLimitOutcome.Unavailable"/>）ときの <c>Retry-After</c>。既定 5 秒。</summary>
    public TimeSpan FailClosedRetryAfter { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 保管先が正常なときも、この台の中の数えを進めておく。既定 <see langword="false"/>。
    /// 真にすると、保管先が落ちた瞬間（<see cref="RateLimitFailureMode.LocalFallback"/>）に、枠が空へ戻らず、障害の直前からの数えを引き継げる。
    /// 代わりに、保管先が拒否した要求もこの台では数えるので、障害直後は厳しい側へ倒れる。台のメモリを使う。
    /// </summary>
    public bool AlwaysAdvanceLocal { get; set; }

    /// <summary>
    /// 保管先の失敗の警告ログを、この間隔に 1 回へ間引く。既定は 0（失敗のたびに記録する。今までの挙動）。
    /// 保管先が落ちると要求ごとに失敗するので、運用では 1 分程度にする。メトリクス（<see cref="RateLimitTelemetry.StoreFailuresName"/>）は間引かない。
    /// </summary>
    public TimeSpan WarningInterval { get; set; } = TimeSpan.Zero;
}
