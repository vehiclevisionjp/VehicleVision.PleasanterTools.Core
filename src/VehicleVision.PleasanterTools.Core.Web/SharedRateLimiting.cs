using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace VehicleVision.PleasanterTools.Core.Web;

/// <summary>
/// 固定窓の数え。複数台で共有する保管先（DB など）への入口。
/// </summary>
/// <remarks>
/// Core.Web は Core.Data を参照しないため、保管先とはこの抽象で接続する。
/// Core.Data の <c>IRateLimitStore.HitAsync</c> と同じ形なので、アプリ側の橋渡しは 1 行の委譲で済む。
/// </remarks>
public interface IRateLimitCounter
{
    /// <summary>この窓での数えを 1 増やし、増やした後の数を返す（窓が変わっていたら 1 に戻す）。</summary>
    /// <param name="key">数えの鍵。</param>
    /// <param name="window">窓の開始（Unix 秒）。</param>
    /// <param name="cancellationToken">取り消し。</param>
    Task<int> HitAsync(string key, long window, CancellationToken cancellationToken = default);
}

/// <summary>共有のレート制限の判定。</summary>
/// <param name="Allowed">通してよいか。</param>
/// <param name="RetryAfter">断るとき、次の窓が始まるまでの時間。</param>
public readonly record struct RateLimitDecision(bool Allowed, TimeSpan RetryAfter);

/// <summary>1 つの枠の大きさ（窓の間に通す回数と、窓の長さ）。</summary>
/// <param name="Limit">窓の間に通す回数。</param>
/// <param name="Window">窓の長さ（1 秒以上）。</param>
public readonly record struct SharedRateLimitPolicy(int Limit, TimeSpan Window);

/// <summary>
/// 複数台で数えを共有する固定窓のレート制限。
/// </summary>
/// <remarks>
/// <para>
/// 標準のレート制限はメモリ内で数えるので、台ごとに別に数える（3 台なら 3 倍通る）。
/// この判定は <see cref="IRateLimitCounter"/> を共有して、台をまたいで同じ枠で数える。
/// </para>
/// <para>
/// <b>数えを読み書きできないときは、この台の中だけの数えへ落とす</b>（要求は止めないが、枠は掛け続ける）。
/// </para>
/// <para>
/// 標準の枠はミドルウェアが同期で判定するため、保管先を非同期で呼ぶこの枠は
/// エンドポイントフィルタ（<see cref="SharedRateLimitFilter"/>）で掛ける。
/// </para>
/// </remarks>
public sealed class SharedRateLimiter(IRateLimitCounter counter, TimeProvider time, ILogger<SharedRateLimiter> logger)
{
    /// <summary>この台だけの数えがこの件数を超えたら、古い窓の分を捨てる。</summary>
    private const int LocalPruneThreshold = 10_000;

    private readonly object _gate = new();
    private readonly Dictionary<string, (long Window, int Count)> _local = [];

    /// <summary>1 回の要求を数え、通してよいかを返す。</summary>
    /// <param name="key">数えの鍵。</param>
    /// <param name="limit">窓の間に通す回数。</param>
    /// <param name="window">窓の長さ（1 秒以上）。</param>
    /// <param name="cancellationToken">取り消し。</param>
    public async ValueTask<RateLimitDecision> CheckAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.FromSeconds(1));

        var now = time.GetUtcNow();
        var seconds = (long)window.TotalSeconds;
        var start = now.ToUnixTimeSeconds() / seconds * seconds;

        int count;
        try
        {
            count = await counter.HitAsync(key, start, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "レート制限の数えを共有の保管先に残せませんでした。この台の中だけで数えます");
            count = HitLocally(key, start);
        }

        var retryAfter = DateTimeOffset.FromUnixTimeSeconds(start) + TimeSpan.FromSeconds(seconds) - now;
        return new RateLimitDecision(count <= limit, retryAfter);
    }

    /// <summary>この台の中だけの数え（保管先が使えないとき）。</summary>
    private int HitLocally(string key, long start)
    {
        lock (_gate)
        {
            var count = _local.TryGetValue(key, out var entry) && entry.Window == start ? entry.Count + 1 : 1;
            _local[key] = (start, count);

            // 古い窓の分を捨てる（増え続けない）
            if (_local.Count > LocalPruneThreshold)
            {
                foreach (var stale in _local.Where(e => e.Value.Window < start).Select(e => e.Key).ToList())
                {
                    _local.Remove(stale);
                }
            }

            return count;
        }
    }
}

/// <summary>共有のレート制限を掛けるエンドポイントフィルタ。接続元（IP）ごとに、枠の名前ごとに数える。</summary>
/// <remarks>
/// 数えの鍵は <c>{policy}:{接続元 IP}</c>。<c>policy</c> は保管先の鍵に入るため、変えると数えが新しくなる。
/// 回数と窓は、固定値で渡すか、要求のたびにサービスから引く関数で渡す（設定の変更を反映できる）。
/// 断るときは 429 と <c>Retry-After</c>（秒、1 以上）を返す。
/// </remarks>
public sealed class SharedRateLimitFilter : IEndpointFilter
{
    private readonly string _policy;
    private readonly Func<IServiceProvider, SharedRateLimitPolicy> _resolve;

    /// <summary>回数と窓を固定で渡す。</summary>
    public SharedRateLimitFilter(string policy, int limit, TimeSpan window)
        : this(policy, _ => new SharedRateLimitPolicy(limit, window))
    {
    }

    /// <summary>回数と窓を、要求のたびにサービスから引く。</summary>
    public SharedRateLimitFilter(string policy, Func<IServiceProvider, SharedRateLimitPolicy> resolve)
    {
        ArgumentException.ThrowIfNullOrEmpty(policy);
        ArgumentNullException.ThrowIfNull(resolve);
        _policy = policy;
        _resolve = resolve;
    }

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var key = $"{_policy}:{http.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
        var size = _resolve(http.RequestServices);
        var decision = await http.RequestServices.GetRequiredService<SharedRateLimiter>()
            .CheckAsync(key, size.Limit, size.Window, http.RequestAborted).ConfigureAwait(false);
        if (decision.Allowed)
        {
            return await next(context).ConfigureAwait(false);
        }

        http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(decision.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }
}

/// <summary>共有のレート制限の登録と、エンドポイントへの掛け方。</summary>
public static class SharedRateLimitingExtensions
{
    /// <summary>
    /// <see cref="SharedRateLimiter"/> を登録する。<see cref="IRateLimitCounter"/> はアプリが登録する
    /// （Core.Data の <c>IRateLimitStore</c> への委譲）。<see cref="TimeProvider"/> が無ければ <see cref="TimeProvider.System"/> を足す。
    /// </summary>
    public static IServiceCollection AddSharedRateLimiter(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<SharedRateLimiter>();
        return services;
    }

    /// <summary>共有のレート制限（固定の回数と窓）を掛ける。</summary>
    public static TBuilder RequireSharedRateLimit<TBuilder>(this TBuilder builder, string policy, int limit, TimeSpan window)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(new SharedRateLimitFilter(policy, limit, window));
    }

    /// <summary>共有のレート制限を掛ける。回数と窓は、要求のたびにサービスから引く。</summary>
    public static TBuilder RequireSharedRateLimit<TBuilder>(
        this TBuilder builder, string policy, Func<IServiceProvider, SharedRateLimitPolicy> resolve)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(new SharedRateLimitFilter(policy, resolve));
    }
}
