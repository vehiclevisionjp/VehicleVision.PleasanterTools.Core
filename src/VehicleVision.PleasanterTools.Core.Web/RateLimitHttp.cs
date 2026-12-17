using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using VehicleVision.PleasanterTools.Core.Web.RateLimiting;

namespace VehicleVision.PleasanterTools.Core.Web;

/// <summary>断ったときの HTTP 応答の書き方。差し替えると、本文の形（JSON-RPC など）を変えられる。</summary>
/// <remarks>
/// 実装は <b>429 と <c>Retry-After</c> を必ず付ける</b>こと。他人の情報（他の利用者の数・内部の鍵）を本文に出さない。
/// </remarks>
public interface IRateLimitRejectionHandler
{
    /// <summary>断った応答を書く。</summary>
    ValueTask WriteAsync(HttpContext context, RateLimitRejection rejection);
}

/// <summary>断った応答のステータス。上限超えは 429、保管先が使えない（<see cref="RateLimitFailureMode.FailClosed"/>）ときは 503。</summary>
public static class RateLimitResponse
{
    /// <summary>断った理由に合うステータスコード。</summary>
    public static int StatusFor(RateLimitRejection rejection) =>
        rejection.IsUnavailable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status429TooManyRequests;
}

/// <summary>既定の応答。429（保管先が使えず断ったときは 503）と <c>Retry-After</c>（秒、1 以上）だけで、本文は空。</summary>
public sealed class StatusCodeRateLimitRejectionHandler : IRateLimitRejectionHandler
{
    /// <summary>共有のインスタンス。</summary>
    public static StatusCodeRateLimitRejectionHandler Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask WriteAsync(HttpContext context, RateLimitRejection rejection)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = RateLimitResponse.StatusFor(rejection);
            context.Response.Headers.RetryAfter = rejection.RetryAfterHeaderValue;
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// JSON-RPC のエラー本文を付ける応答（MCP など）。429（保管先が使えないときは 503）・<c>Retry-After</c> に加え、
/// <c>{"jsonrpc":"2.0","error":{"code":-32000,"message":"..."},"id":null}</c> を返す。
/// </summary>
/// <remarks>
/// 要求の <c>id</c> は読まないので <c>null</c>。メッセージには断った種類と待つ秒数だけを入れる（英語。プロトコルの文字列のため）。
/// </remarks>
public sealed class JsonRpcRateLimitRejectionHandler(int errorCode = -32000) : IRateLimitRejectionHandler
{
    /// <inheritdoc />
    public async ValueTask WriteAsync(HttpContext context, RateLimitRejection rejection)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.StatusCode = RateLimitResponse.StatusFor(rejection);
        context.Response.Headers.RetryAfter = rejection.RetryAfterHeaderValue;
        context.Response.ContentType = "application/json";
        var body = new
        {
            jsonrpc = "2.0",
            error = new { code = errorCode, message = $"Rate limit exceeded ({rejection.Kind}). Retry after {rejection.RetryAfterSeconds} seconds." },
            id = (string?)null,
        };
        await context.Response.WriteAsync(JsonSerializer.Serialize(body), context.RequestAborted).ConfigureAwait(false);
    }
}

/// <summary>
/// 名前付きの <see cref="RateLimitGuard"/>（<see cref="RateLimitGuardExtensions.AddRateLimitGuard"/> で登録）を掛けるエンドポイントフィルタ。
/// 通した間は同時実行の枠を持ち、応答が終わったら返す。
/// </summary>
/// <remarks>
/// 対象は <c>subject</c> 関数で決める（既定は接続元 IP）。<b>関数は秘密を返さないこと</b>。
/// 対象を決められない（<see langword="null"/>）要求は、まとめて 1 つの対象（<c>unknown</c>）として数える。
/// </remarks>
public sealed class RateLimitGuardFilter : IEndpointFilter
{
    private readonly string _name;
    private readonly Func<HttpContext, string?> _subject;
    private readonly IRateLimitRejectionHandler _handler;

    /// <summary>作る。</summary>
    /// <param name="name">登録した枠の名前。</param>
    /// <param name="subject">対象を返す関数。<see langword="null"/> なら接続元 IP。</param>
    /// <param name="handler">断った応答の書き方。<see langword="null"/> なら 429 と <c>Retry-After</c> だけ。</param>
    public RateLimitGuardFilter(string name, Func<HttpContext, string?>? subject = null, IRateLimitRejectionHandler? handler = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        _name = name;
        _subject = subject ?? (static http => http.Connection.RemoteIpAddress?.ToString());
        _handler = handler ?? StatusCodeRateLimitRejectionHandler.Instance;
    }

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var guard = http.RequestServices.GetRequiredKeyedService<RateLimitGuard>(_name);
        await using var lease = await guard.AcquireAsync(_subject(http) ?? "unknown", http.RequestAborted).ConfigureAwait(false);
        if (lease.IsAcquired)
        {
            return await next(context).ConfigureAwait(false);
        }

        await _handler.WriteAsync(http, lease.Rejection!.Value).ConfigureAwait(false);
        return Results.Empty;
    }
}

/// <summary><see cref="RateLimitGuard"/>・メモリ内の数えの登録と、エンドポイントへの掛け方。</summary>
public static class RateLimitGuardExtensions
{
    /// <summary>
    /// 名前付きの <see cref="RateLimitGuard"/> を登録する（<c>GetRequiredKeyedService&lt;RateLimitGuard&gt;(name)</c> で取れる）。
    /// <see cref="SharedRateLimiter"/> も足す（<see cref="IRateLimitCounter"/> はアプリが登録する）。設定の誤りは、登録の時点で例外にする。
    /// </summary>
    public static IServiceCollection AddRateLimitGuard(this IServiceCollection services, string name, Action<RateLimitGuardOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new RateLimitGuardOptions { Name = name };
        configure(options);
        options.Name = name;
        var problems = options.Validate();
        if (problems.Count > 0)
        {
            throw new ArgumentException($"レート制限 {name} の設定が不正です: " + string.Join(" ", problems), nameof(configure));
        }

        services.AddSharedRateLimiter();
        services.AddKeyedSingleton(name, (sp, _) => new RateLimitGuard(
            options, sp.GetRequiredService<SharedRateLimiter>(), sp.GetRequiredService<TimeProvider>(), sp.GetService<ILogger<RateLimitGuard>>()));
        return services;
    }

    /// <summary>
    /// メモリ内の <see cref="IRateLimitCounter"/>（<see cref="InMemoryRateLimitCounter"/>。単一インスタンス・試験用）を、まだ無ければ登録する。
    /// アプリが共有の保管先の <see cref="IRateLimitCounter"/> を登録済みなら、そちらが優先される。
    /// </summary>
    public static IServiceCollection AddInMemoryRateLimitCounter(this IServiceCollection services, Action<InMemoryRateLimitCounterOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new InMemoryRateLimitCounterOptions();
        configure?.Invoke(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IRateLimitCounter>(sp => new InMemoryRateLimitCounter(options, sp.GetRequiredService<TimeProvider>()));
        return services;
    }

    /// <summary>名前付きの <see cref="RateLimitGuard"/> を掛ける。</summary>
    /// <param name="builder">エンドポイント。</param>
    /// <param name="name">登録した枠の名前。</param>
    /// <param name="subject">対象を返す関数（秘密を返さない）。<see langword="null"/> なら接続元 IP。</param>
    /// <param name="handler">断った応答の書き方。<see langword="null"/> なら 429 と <c>Retry-After</c> だけ。</param>
    public static TBuilder RequireRateLimitGuard<TBuilder>(
        this TBuilder builder, string name, Func<HttpContext, string?>? subject = null, IRateLimitRejectionHandler? handler = null)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(new RateLimitGuardFilter(name, subject, handler));
    }
}
