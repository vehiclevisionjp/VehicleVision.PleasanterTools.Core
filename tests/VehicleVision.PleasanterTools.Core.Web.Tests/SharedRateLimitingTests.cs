using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace VehicleVision.PleasanterTools.Core.Web.Tests;

public sealed class SharedRateLimitingTests
{
    private sealed class FakeCounter : IRateLimitCounter
    {
        private readonly Dictionary<string, (long Window, int Count)> _rows = [];

        public bool Fail { get; set; }

        public Task<int> HitAsync(string key, long window, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("DB 不調");
            }

            var count = _rows.TryGetValue(key, out var row) && row.Window == window ? row.Count + 1 : 1;
            _rows[key] = (window, count);
            return Task.FromResult(count);
        }
    }

    private sealed record PolicyHolder(SharedRateLimitPolicy Value);

    private static readonly DateTimeOffset Start = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);

    private static (SharedRateLimiter Limiter, FakeCounter Counter, FakeTimeProvider Time) Create()
    {
        var counter = new FakeCounter();
        var time = new FakeTimeProvider(Start);
        return (new SharedRateLimiter(counter, time, NullLogger<SharedRateLimiter>.Instance), counter, time);
    }

    [Fact]
    public async Task 回数までは通し超えたら断る()
    {
        var (limiter, _, _) = Create();
        for (var i = 0; i < 3; i++)
        {
            Assert.True((await limiter.CheckAsync("k", 3, TimeSpan.FromMinutes(5))).Allowed);
        }

        Assert.False((await limiter.CheckAsync("k", 3, TimeSpan.FromMinutes(5))).Allowed);
        Assert.True((await limiter.CheckAsync("other", 3, TimeSpan.FromMinutes(5))).Allowed);
    }

    [Fact]
    public async Task 次の窓までの時間を返し窓が変われば数え直す()
    {
        var (limiter, _, time) = Create();
        time.Advance(TimeSpan.FromSeconds(100));
        await limiter.CheckAsync("k", 1, TimeSpan.FromMinutes(5));
        var denied = await limiter.CheckAsync("k", 1, TimeSpan.FromMinutes(5));

        Assert.False(denied.Allowed);
        Assert.Equal(TimeSpan.FromSeconds(200), denied.RetryAfter);

        time.Advance(TimeSpan.FromSeconds(200));
        Assert.True((await limiter.CheckAsync("k", 1, TimeSpan.FromMinutes(5))).Allowed);
    }

    [Fact]
    public async Task 保管先が不調ならこの台だけの数えへ落とし枠は掛け続ける()
    {
        var (limiter, counter, _) = Create();
        counter.Fail = true;

        Assert.True((await limiter.CheckAsync("k", 2, TimeSpan.FromMinutes(5))).Allowed);
        Assert.True((await limiter.CheckAsync("k", 2, TimeSpan.FromMinutes(5))).Allowed);
        Assert.False((await limiter.CheckAsync("k", 2, TimeSpan.FromMinutes(5))).Allowed);
    }

    [Fact]
    public async Task 取り消しは握りつぶさず伝える()
    {
        var limiter = new SharedRateLimiter(new CancelingCounter(), new FakeTimeProvider(Start), NullLogger<SharedRateLimiter>.Instance);

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await limiter.CheckAsync("k", 1, TimeSpan.FromMinutes(1)));
    }

    private sealed class CancelingCounter : IRateLimitCounter
    {
        public Task<int> HitAsync(string key, long window, CancellationToken cancellationToken = default) =>
            throw new OperationCanceledException();
    }

    [Fact]
    public async Task 引数の誤りは例外にする()
    {
        var (limiter, _, _) = Create();

        await Assert.ThrowsAsync<ArgumentException>(async () => await limiter.CheckAsync("", 1, TimeSpan.FromMinutes(1)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await limiter.CheckAsync("k", 1, TimeSpan.FromMilliseconds(500)));
    }

    private static (DefaultHttpContext Http, EndpointFilterInvocationContext Context) HttpFor(
        SharedRateLimiter limiter, string ip, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton(limiter);
        configure?.Invoke(services);
        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        return (http, new DefaultEndpointFilterInvocationContext(http));
    }

    [Fact]
    public async Task フィルタは超えたら429とRetryAfterを返し接続元ごとに数える()
    {
        var (limiter, _, _) = Create();
        var filter = new SharedRateLimitFilter("login", 1, TimeSpan.FromMinutes(5));
        var calls = 0;
        ValueTask<object?> Next(EndpointFilterInvocationContext _)
        {
            calls++;
            return ValueTask.FromResult<object?>("ok");
        }

        var (_, first) = HttpFor(limiter, "10.0.0.1");
        Assert.Equal("ok", await filter.InvokeAsync(first, Next));

        var (blockedHttp, blocked) = HttpFor(limiter, "10.0.0.1");
        var result = await filter.InvokeAsync(blocked, Next);
        Assert.Equal(1, calls);
        Assert.Equal("300", blockedHttp.Response.Headers.RetryAfter.ToString());
        await ExecuteAsync(blockedHttp, result);
        Assert.Equal(StatusCodes.Status429TooManyRequests, blockedHttp.Response.StatusCode);

        var (_, otherIp) = HttpFor(limiter, "10.0.0.2");
        Assert.Equal("ok", await filter.InvokeAsync(otherIp, Next));
    }

    [Fact]
    public async Task 枠の名前が違えば別に数える()
    {
        var (limiter, _, _) = Create();
        var login = new SharedRateLimitFilter("login", 1, TimeSpan.FromMinutes(5));
        var sso = new SharedRateLimitFilter("sso", 1, TimeSpan.FromMinutes(5));
        static ValueTask<object?> Next(EndpointFilterInvocationContext _) => ValueTask.FromResult<object?>("ok");

        Assert.Equal("ok", await login.InvokeAsync(HttpFor(limiter, "10.0.0.1").Context, Next));
        Assert.Equal("ok", await sso.InvokeAsync(HttpFor(limiter, "10.0.0.1").Context, Next));
    }

    [Fact]
    public async Task 回数と窓を要求のたびにサービスから引ける()
    {
        var (limiter, _, _) = Create();
        var filter = new SharedRateLimitFilter("login", sp => sp.GetRequiredService<PolicyHolder>().Value);
        var calls = 0;
        ValueTask<object?> Next(EndpointFilterInvocationContext _)
        {
            calls++;
            return ValueTask.FromResult<object?>("ok");
        }

        var context = HttpFor(limiter, "10.0.0.1", s => s.AddSingleton(new PolicyHolder(new SharedRateLimitPolicy(2, TimeSpan.FromMinutes(1))))).Context;
        await filter.InvokeAsync(context, Next);
        await filter.InvokeAsync(context, Next);
        await filter.InvokeAsync(context, Next);

        Assert.Equal(2, calls);
    }

    [Fact]
    public void 登録は判定器を足し既存のTimeProviderを上書きしない()
    {
        var time = new FakeTimeProvider(Start);
        var provider = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IRateLimitCounter>(new FakeCounter())
            .AddSingleton<TimeProvider>(time)
            .AddSharedRateLimiter()
            .BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<SharedRateLimiter>());
        Assert.Same(time, provider.GetRequiredService<TimeProvider>());
    }

    [Fact]
    public void エンドポイントの拡張はフィルタを足す()
    {
        var builder = WebApplication.CreateBuilder();
        var app = builder.Build();
        var route = app.MapGet("/x", () => "ok").RequireSharedRateLimit("login", 10, TimeSpan.FromMinutes(5));

        Assert.NotNull(route);
    }

    private static async Task ExecuteAsync(HttpContext http, object? result)
    {
        if (result is IResult r)
        {
            await r.ExecuteAsync(http);
        }
    }
}
