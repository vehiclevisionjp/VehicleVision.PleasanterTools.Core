using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using VehicleVision.PleasanterTools.Core.Web.RateLimiting;

namespace VehicleVision.PleasanterTools.Core.Web;

/// <summary>共有のレート制限を掛けるエンドポイントフィルタ。既定では接続元（IP）ごとに、枠の名前ごとに数える。</summary>
/// <remarks>
/// <para>
/// 既定の数えの鍵は <c>{policy}:{接続元 IP}</c>。<c>policy</c> は保管先の鍵に入るため、変えると数えが新しくなる。
/// 鍵を自分で組みたいとき（利用者 ID・公開 ID など）は、<c>keySelector</c> を受ける版を使う。
/// 回数と窓は、固定値で渡すか、要求のたびにサービスから引く関数で渡す（設定の変更を反映できる）。
/// </para>
/// <para>
/// 断るときは 429 と <c>Retry-After</c>（秒、1 以上）を返す（保管先が使えず断る方針のときは 503）。
/// 本文の形は <see cref="IRateLimitRejectionHandler"/> で差し替えられる。
/// </para>
/// </remarks>
public sealed class SharedRateLimitFilter : IEndpointFilter
{
    private readonly string _policy;
    private readonly Func<IServiceProvider, RateLimitSize> _resolve;
    private readonly Func<HttpContext, string?>? _keySelector;
    private readonly IRateLimitRejectionHandler? _handler;

    /// <summary>回数と窓を固定で渡す。</summary>
    public SharedRateLimitFilter(string policy, int limit, TimeSpan window)
        : this(policy, limit, window, null)
    {
    }

    /// <summary>回数と窓を固定で渡し、断った応答の書き方を差し替える（例: <see cref="JsonRpcRateLimitRejectionHandler"/>）。</summary>
    public SharedRateLimitFilter(string policy, int limit, TimeSpan window, IRateLimitRejectionHandler? handler)
        : this(policy, _ => new SharedRateLimitPolicy(limit, window), handler)
    {
    }

    /// <summary>回数と窓を、要求のたびにサービスから引く。</summary>
    public SharedRateLimitFilter(string policy, Func<IServiceProvider, SharedRateLimitPolicy> resolve)
        : this(policy, resolve, null)
    {
    }

    /// <summary>回数と窓を要求のたびにサービスから引き、断った応答の書き方を差し替える。<paramref name="handler"/> が <see langword="null"/> なら既定。</summary>
    public SharedRateLimitFilter(string policy, Func<IServiceProvider, SharedRateLimitPolicy> resolve, IRateLimitRejectionHandler? handler)
        : this(policy, ToSize(resolve), null, handler)
    {
    }

    /// <summary>
    /// 鍵を自分で組み、窓の切り方（日・最初の 1 回から）も選ぶ。鍵は<b>そのまま</b>保管先へ渡る（<c>policy</c> を足さない）。
    /// <paramref name="keySelector"/> が <see langword="null"/> を返した要求は、数えずに通す（無制限）。
    /// </summary>
    public SharedRateLimitFilter(Func<HttpContext, string?> keySelector, string policy, int limit, RateWindow window, IRateLimitRejectionHandler? handler = null)
        : this(policy, _ => new RateLimitSize(limit, window), keySelector, handler)
    {
        ArgumentNullException.ThrowIfNull(window);
    }

    /// <summary>鍵を自分で組み、回数と窓を要求のたびにサービスから引く。</summary>
    public SharedRateLimitFilter(Func<HttpContext, string?> keySelector, string policy, Func<IServiceProvider, RateLimitSize> resolve, IRateLimitRejectionHandler? handler = null)
        : this(policy, resolve, keySelector, handler)
    {
        ArgumentNullException.ThrowIfNull(keySelector);
    }

    private SharedRateLimitFilter(string policy, Func<IServiceProvider, RateLimitSize> resolve, Func<HttpContext, string?>? keySelector, IRateLimitRejectionHandler? handler)
    {
        ArgumentException.ThrowIfNullOrEmpty(policy);
        ArgumentNullException.ThrowIfNull(resolve);
        _policy = policy;
        _resolve = resolve;
        _keySelector = keySelector;
        _handler = handler;
    }

    private static Func<IServiceProvider, RateLimitSize> ToSize(Func<IServiceProvider, SharedRateLimitPolicy> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        return sp =>
        {
            var size = resolve(sp);
            return new RateLimitSize(size.Limit, RateWindow.Fixed(size.Window));
        };
    }

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        string key;
        if (_keySelector is null)
        {
            key = $"{_policy}:{http.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
        }
        else if (_keySelector(http) is { Length: > 0 } selected)
        {
            key = selected;
        }
        else
        {
            return await next(context).ConfigureAwait(false);
        }

        var size = _resolve(http.RequestServices);
        var result = await http.RequestServices.GetRequiredService<SharedRateLimiter>()
            .EvaluateAsync(key, size.Limit, size.Window, http.RequestAborted).ConfigureAwait(false);
        if (result.Allowed)
        {
            return await next(context).ConfigureAwait(false);
        }

        var unavailable = result.Outcome == RateLimitOutcome.Unavailable;
        var rejection = new RateLimitRejection(unavailable ? RateLimitRejection.UnavailableKind : "window", result.RetryAfter, _policy);
        RateLimitTelemetry.RecordRejected(_policy, rejection.Kind);
        if (_handler is not null)
        {
            await _handler.WriteAsync(http, rejection).ConfigureAwait(false);
            return Results.Empty;
        }

        http.Response.Headers.RetryAfter = rejection.RetryAfterHeaderValue;
        return Results.StatusCode(RateLimitResponse.StatusFor(rejection));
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

    /// <summary>
    /// <see cref="SharedRateLimiter"/> を、設定（失敗時の方針・保管先を呼ばない時間）付きで登録する。
    /// 設定を省いた版と同じく、すでに登録されていれば何もしない。
    /// </summary>
    public static IServiceCollection AddSharedRateLimiter(this IServiceCollection services, Action<SharedRateLimiterOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new SharedRateLimiterOptions();
        configure(options);
        services.TryAddSingleton(options);
        return services.AddSharedRateLimiter();
    }

    /// <summary>共有のレート制限（固定の回数と窓）を掛ける。</summary>
    public static TBuilder RequireSharedRateLimit<TBuilder>(this TBuilder builder, string policy, int limit, TimeSpan window)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(new SharedRateLimitFilter(policy, limit, window));
    }

    /// <summary>
    /// 共有のレート制限を、自分で組んだ鍵で掛ける（<paramref name="keySelector"/> が <see langword="null"/> を返したら無制限）。窓の切り方も選べる。
    /// </summary>
    public static TBuilder RequireSharedRateLimit<TBuilder>(
        this TBuilder builder, string policy, Func<HttpContext, string?> keySelector, int limit, RateWindow window, IRateLimitRejectionHandler? handler = null)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(new SharedRateLimitFilter(keySelector, policy, limit, window, handler));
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
