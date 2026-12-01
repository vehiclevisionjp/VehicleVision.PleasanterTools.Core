using System.Globalization;

namespace VehicleVision.PleasanterTools.Core.Web.RateLimiting;

/// <summary>断った理由。</summary>
/// <param name="Kind">超えた上限の種類。<c>{対象}-{規則名}</c>（例: <c>user-window</c>・<c>user-day</c>・<c>global-window</c>）、<c>{対象}-concurrency</c>、<c>store-unavailable</c>（失敗時の方針が <see cref="RateLimitFailureMode.FailClosed"/> のとき）。</param>
/// <param name="RetryAfter">待つ時間の目安。</param>
/// <param name="Policy">枠の名前。</param>
public readonly record struct RateLimitRejection(string Kind, TimeSpan RetryAfter, string Policy)
{
    /// <summary>数えの保管先が使えないための拒否（<see cref="RateLimitFailureMode.FailClosed"/>。503 相当）か。上限超えは偽（429 相当）。</summary>
    public bool IsUnavailable => Kind == UnavailableKind;

    /// <summary>保管先が使えないための拒否の <see cref="Kind"/>。</summary>
    public const string UnavailableKind = "store-unavailable";

    /// <summary><c>Retry-After</c> に書く秒数（切り上げ、1 以上）。</summary>
    public int RetryAfterSeconds => (int)Math.Clamp(Math.Ceiling(RetryAfter.TotalSeconds), 1, int.MaxValue);

    /// <summary><c>Retry-After</c> の値。</summary>
    public string RetryAfterHeaderValue => RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// 判定の結果。通したなら、<see cref="Dispose"/> で同時実行の枠を返す。
/// </summary>
/// <remarks>
/// <c>using</c> / <c>await using</c> で受けること。例外・キャンセル・長い通信（SSE）の終了でも枠が戻る。
/// 何回 <see cref="Dispose"/> しても、枠を返すのは 1 回だけ（二重解放で他人の枠を食わない）。
/// </remarks>
public sealed class RateLimitPermit : IDisposable, IAsyncDisposable
{
    private Action? _release;

    private RateLimitPermit(Action? release, RateLimitRejection? rejection)
    {
        _release = release;
        Rejection = rejection;
    }

    /// <summary>何も数えない通した結果（制限が無効のとき）。</summary>
    public static RateLimitPermit Unlimited { get; } = new(null, null);

    /// <summary>通したか。</summary>
    public bool IsAcquired => Rejection is null;

    /// <summary>断ったときの理由。通したときは <see langword="null"/>。</summary>
    public RateLimitRejection? Rejection { get; }

    /// <summary>通した結果を作る。<paramref name="release"/> は枠を返す処理（1 回だけ呼ぶ）。</summary>
    internal static RateLimitPermit Acquired(Action? release) => new(release, null);

    /// <summary>断った結果を作る。</summary>
    internal static RateLimitPermit Rejected(RateLimitRejection rejection) => new(null, rejection);

    /// <summary>同時実行の枠を返す。</summary>
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();

    /// <inheritdoc cref="Dispose"/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
