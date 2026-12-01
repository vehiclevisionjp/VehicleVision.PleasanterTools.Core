using System.Diagnostics.Metrics;

namespace VehicleVision.PleasanterTools.Core.Web.RateLimiting;

/// <summary>
/// レート制限のメトリクス（<c>System.Diagnostics.Metrics</c>）の名前と、値を送る入口。
/// </summary>
/// <remarks>
/// <para>
/// OpenTelemetry なら <c>AddMeter(RateLimitTelemetry.MeterName)</c> で拾える。
/// タグは <c>policy</c>（枠の名前。呼び出し側が決める少数の値）、<c>kind</c>（拒否の種類）、<c>mode</c>（失敗時の方針）だけ。
/// <b>利用者・IP などの値はタグに入れない</b>（値が増え続けて、メトリクスの保管先を圧迫する。秘密も漏れうる）。
/// </para>
/// <list type="bullet">
/// <item><description><see cref="RejectedName"/>: 拒否した数。<c>policy</c>・<c>kind</c></description></item>
/// <item><description><see cref="StoreFailuresName"/>: 数えの保管先が失敗した数。<c>mode</c></description></item>
/// <item><description><see cref="InFlightName"/>: 処理中の数（同時実行の制限が有効なときだけ）。<c>policy</c>。この台の中の数</description></item>
/// </list>
/// </remarks>
public static class RateLimitTelemetry
{
    /// <summary><see cref="Meter"/> の名前。</summary>
    public const string MeterName = "VehicleVision.PleasanterTools.Core.RateLimiting";

    /// <summary>拒否した数のカウンタ名。</summary>
    public const string RejectedName = "vvpt.ratelimit.rejected";

    /// <summary>保管先の失敗の数のカウンタ名。</summary>
    public const string StoreFailuresName = "vvpt.ratelimit.store_failures";

    /// <summary>処理中の数のカウンタ名。</summary>
    public const string InFlightName = "vvpt.ratelimit.in_flight";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Rejected = Meter.CreateCounter<long>(
        RejectedName, description: "レート制限が拒否した数");

    private static readonly Counter<long> StoreFailures = Meter.CreateCounter<long>(
        StoreFailuresName, description: "レート制限の数えの保管先が失敗した数");

    private static readonly UpDownCounter<long> InFlight = Meter.CreateUpDownCounter<long>(
        InFlightName, description: "この台で処理中の数（同時実行の制限が有効なときだけ数える）");

    internal static void RecordRejected(string policy, string kind) =>
        Rejected.Add(1, new KeyValuePair<string, object?>("policy", policy), new KeyValuePair<string, object?>("kind", kind));

    internal static void RecordStoreFailure(RateLimitFailureMode mode) =>
        StoreFailures.Add(1, new KeyValuePair<string, object?>("mode", mode.ToString()));

    internal static void RecordInFlight(string policy, int delta) =>
        InFlight.Add(delta, new KeyValuePair<string, object?>("policy", policy));
}
