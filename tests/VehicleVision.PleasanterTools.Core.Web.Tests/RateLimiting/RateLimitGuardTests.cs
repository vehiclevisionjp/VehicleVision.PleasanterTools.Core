using System.Diagnostics.Metrics;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using VehicleVision.PleasanterTools.Core.Web.RateLimiting;

namespace VehicleVision.PleasanterTools.Core.Web.Tests.RateLimiting;

public sealed class RateLimitGuardTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static (RateLimitGuard Guard, RedisLikeCounter Counter, FakeTimeProvider Time, ListLogger<RateLimitGuard> Log) Create(
        Action<RateLimitGuardOptions> configure, Action<SharedRateLimiterOptions>? limiterOptions = null)
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        var options = new SharedRateLimiterOptions();
        limiterOptions?.Invoke(options);
        var limiter = new SharedRateLimiter(counter, time, NullLogger<SharedRateLimiter>.Instance, options);
        var guardOptions = new RateLimitGuardOptions { Name = "t-" + Guid.NewGuid().ToString("N") };
        configure(guardOptions);
        var log = new ListLogger<RateLimitGuard>();
        return (new RateLimitGuard(guardOptions, limiter, time, log), counter, time, log);
    }

    [Fact]
    public async Task 利用者ごとの窓と全体の窓と日を並べた順に判定し拒否した段階より後ろは数えない()
    {
        var (guard, counter, _, _) = Create(o =>
        {
            o.SubjectLabel = "user";
            o.AddRule("window", RateLimitScope.Subject, 2, RateWindow.Fixed(TimeSpan.FromMinutes(1)));
            o.AddRule("day", RateLimitScope.Subject, 10, RateWindow.Daily("Asia/Tokyo"));
            o.AddRule("window", RateLimitScope.Global, 3, RateWindow.Fixed(TimeSpan.FromMinutes(1)));
        });

        Assert.True((await guard.AcquireAsync("1")).IsAcquired);
        Assert.True((await guard.AcquireAsync("1")).IsAcquired);
        var third = await guard.AcquireAsync("1");

        Assert.Equal("user-window", third.Rejection!.Value.Kind);
        // 3 回目は利用者の窓で止まり、日・全体は数えない（全体は 2 回分）
        Assert.Equal(2, counter.Calls.Count(c => c.Key.Contains(":window:g", StringComparison.Ordinal)));
        Assert.True((await guard.AcquireAsync("2")).IsAcquired); // 全体の 3 回目
        var global = await guard.AcquireAsync("3");
        Assert.Equal("global-window", global.Rejection!.Value.Kind);
    }

    [Fact]
    public async Task 日の上限は日付が変わると戻る()
    {
        var (guard, _, time, _) = Create(o => o.AddRule("day", RateLimitScope.Subject, 1, RateWindow.Daily("Asia/Tokyo")));
        time.SetUtcNow(new DateTimeOffset(2026, 12, 1, 14, 59, 30, TimeSpan.Zero));

        Assert.True((await guard.AcquireAsync("u")).IsAcquired);
        var denied = await guard.AcquireAsync("u");
        Assert.Equal("subject-day", denied.Rejection!.Value.Kind);
        Assert.Equal(30, denied.Rejection.Value.RetryAfterSeconds);

        time.Advance(TimeSpan.FromSeconds(31));
        Assert.True((await guard.AcquireAsync("u")).IsAcquired);
    }

    [Fact]
    public async Task 同時実行は枠を持ち続け解放すると戻る()
    {
        var (guard, _, _, _) = Create(o =>
        {
            o.MaxConcurrentPerSubject = 1;
            o.MaxConcurrentGlobal = 2;
        });

        var first = await guard.AcquireAsync("a");
        var second = await guard.AcquireAsync("a");
        Assert.Equal("subject-concurrency", second.Rejection!.Value.Kind);
        var other = await guard.AcquireAsync("b");
        var third = await guard.AcquireAsync("c");
        Assert.Equal("global-concurrency", third.Rejection!.Value.Kind);
        Assert.Equal(2, guard.InFlight);

        await first.DisposeAsync();
        await other.DisposeAsync();
        Assert.Equal(0, guard.InFlight);
        Assert.True((await guard.AcquireAsync("a")).IsAcquired);
    }

    [Fact]
    public async Task 窓の判定中に保管先が例外や取り消しでも同時実行の枠は戻る()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new ThrowingCounter();
        var limiter = new SharedRateLimiter(counter, time, NullLogger<SharedRateLimiter>.Instance);
        var guard = new RateLimitGuard(new RateLimitGuardOptions { Name = "t-throw", MaxConcurrentPerSubject = 1 }.AddRule("w", RateLimitScope.Subject, 5, RateWindow.Fixed(TimeSpan.FromMinutes(1))), limiter, time);

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await guard.AcquireAsync("a"));

        Assert.Equal(0, guard.InFlight);
    }

    [Fact]
    public async Task 保管先が落ちてFailClosedならstore_unavailableで断り枠を戻す()
    {
        var (guard, counter, _, _) = Create(
            o =>
            {
                o.MaxConcurrentPerSubject = 1;
                o.AddRule("w", RateLimitScope.Subject, 5, RateWindow.Fixed(TimeSpan.FromMinutes(1)));
            },
            l => l.FailureMode = RateLimitFailureMode.FailClosed);
        counter.Fail = true;

        var denied = await guard.AcquireAsync("a");

        Assert.True(denied.Rejection!.Value.IsUnavailable);
        Assert.Equal(0, guard.InFlight);
    }

    [Fact]
    public async Task FailOpenなら保管先が落ちても通す()
    {
        var (guard, counter, _, _) = Create(
            o => o.AddRule("w", RateLimitScope.Subject, 1, RateWindow.Fixed(TimeSpan.FromMinutes(1))),
            l => l.FailureMode = RateLimitFailureMode.FailOpen);
        counter.Fail = true;

        for (var i = 0; i < 4; i++)
        {
            Assert.True((await guard.AcquireAsync("a")).IsAcquired);
        }
    }

    [Fact]
    public async Task 設定が何も無ければ何も数えず通す()
    {
        var (guard, counter, _, _) = Create(_ => { });

        Assert.False(guard.IsActive);
        Assert.Same(RateLimitPermit.Unlimited, await guard.AcquireAsync("a"));
        Assert.Empty(counter.Calls);
    }

    [Fact]
    public void 設定の誤りは作るときに例外にする()
    {
        var limiter = new SharedRateLimiter(new InMemoryRateLimitCounter(), TimeProvider.System, NullLogger<SharedRateLimiter>.Instance);

        Assert.Throws<ArgumentException>(() => new RateLimitGuard(new RateLimitGuardOptions { MaxConcurrentGlobal = -1 }, limiter));
        Assert.Throws<ArgumentException>(() => new RateLimitGuard(
            new RateLimitGuardOptions().AddRule("w", RateLimitScope.Global, 0, RateWindow.Fixed(TimeSpan.FromMinutes(1))), limiter));
        Assert.Throws<ArgumentException>(() => new RateLimitGuard(
            new RateLimitGuardOptions()
                .AddRule("w", RateLimitScope.Global, 1, RateWindow.Fixed(TimeSpan.FromMinutes(1)))
                .AddRule("w", RateLimitScope.Global, 2, RateWindow.Fixed(TimeSpan.FromMinutes(1))), limiter));
    }

    [Fact]
    public async Task 鍵とログに対象の秘密が出ない()
    {
        const string Secret = "tok_SECRET_VALUE_123";
        var (guard, counter, _, log) = Create(o =>
        {
            o.HashSubjectInKey = true;
            o.KeySalt = "salt";
            o.AddRule("w", RateLimitScope.Subject, 1, RateWindow.Fixed(TimeSpan.FromMinutes(1)));
        });

        await guard.AcquireAsync(Secret);
        await guard.AcquireAsync(Secret);

        Assert.DoesNotContain(counter.StoredKeys, k => k.Contains(Secret, StringComparison.Ordinal));
        Assert.All(log.Entries, e => Assert.DoesNotContain(Secret, e.Message, StringComparison.Ordinal));
        Assert.Single(log.Entries);
        Assert.Contains(RateLimitKey.Hash(Secret, "salt")[..8], log.Entries[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ログに対象をそのまま書くのは明示したときだけで同じ拒否は期間に1回だけ()
    {
        var (guard, _, time, log) = Create(o =>
        {
            o.LogRawSubject = true;
            o.AddRule("w", RateLimitScope.Subject, 1, RateWindow.Fixed(TimeSpan.FromMinutes(10)));
        });

        for (var i = 0; i < 5; i++)
        {
            await guard.AcquireAsync("42");
        }

        Assert.Single(log.Entries);
        Assert.Contains("42", log.Entries[0].Message, StringComparison.Ordinal);
        time.Advance(TimeSpan.FromMinutes(2));
        await guard.AcquireAsync("42");
        Assert.Equal(2, log.Entries.Count);
    }

    [Fact]
    public async Task ログに対象をそのまま書く場合も改行は除く()
    {
        var (guard, _, _, log) = Create(o =>
        {
            o.LogRawSubject = true;
            o.AddRule("w", RateLimitScope.Subject, 1, RateWindow.Fixed(TimeSpan.FromMinutes(10)));
        });

        await guard.AcquireAsync("42\r\nforged");
        await guard.AcquireAsync("42\r\nforged");

        var message = Assert.Single(log.Entries).Message;
        Assert.Contains("42forged", message, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", message, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 長い対象は鍵の最大長を超えないようハッシュにする()
    {
        var (guard, counter, _, _) = Create(o => o.AddRule("w", RateLimitScope.Subject, 1, RateWindow.Fixed(TimeSpan.FromMinutes(1))));

        await guard.AcquireAsync(new string('x', 500));

        Assert.All(counter.Calls, c => Assert.True(c.Key.Length <= "app:rate:".Length + RateLimitKey.StoreKeyMaxLength));
    }

    [Fact]
    public void 鍵の組み立てはコロンを含む部品でも別の組が同じ鍵にならない()
    {
        Assert.NotEqual(RateLimitKey.Compose("a:b", "c"), RateLimitKey.Compose("a", "b:c"));
        Assert.Equal(32, RateLimitKey.Hash("1.2.3.4").Length);
        Assert.NotEqual(RateLimitKey.Hash("1.2.3.4"), RateLimitKey.Hash("1.2.3.4", "salt"));
    }

    // ---- メトリクス ----

    [Fact]
    public async Task メトリクスに拒否数と処理中の数が出てタグに対象を含まない()
    {
        var policy = "t-metrics-" + Guid.NewGuid().ToString("N");
        var rejected = 0L;
        var inFlight = 0L;
        var tagKeys = new HashSet<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == RateLimitTelemetry.MeterName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            var mine = false;
            foreach (var tag in tags)
            {
                if (tag.Key == "policy" && Equals(tag.Value, policy))
                {
                    mine = true;
                }
            }

            if (!mine)
            {
                return;
            }

            foreach (var tag in tags)
            {
                tagKeys.Add(tag.Key);
            }

            if (instrument.Name == RateLimitTelemetry.RejectedName)
            {
                Interlocked.Add(ref rejected, value);
            }
            else if (instrument.Name == RateLimitTelemetry.InFlightName)
            {
                Interlocked.Add(ref inFlight, value);
            }
        });
        listener.Start();
        var (guard, _, _, _) = Create(o =>
        {
            o.Name = policy;
            o.MaxConcurrentPerSubject = 1;
        });

        var held = await guard.AcquireAsync("secret-user");
        await guard.AcquireAsync("secret-user");
        Assert.Equal(1, Interlocked.Read(ref inFlight));
        held.Dispose();

        Assert.Equal(0, Interlocked.Read(ref inFlight));
        Assert.Equal(1, Interlocked.Read(ref rejected));
        Assert.Subset(new HashSet<string> { "policy", "kind" }, tagKeys);
    }

    [Fact]
    public async Task 保管先の失敗がメトリクスに数えられる()
    {
        var failures = 0L;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == RateLimitTelemetry.MeterName && instrument.Name == RateLimitTelemetry.StoreFailuresName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "mode" && Equals(tag.Value, "FailOpen"))
                {
                    Interlocked.Add(ref failures, value);
                }
            }
        });
        listener.Start();
        var time = new FakeTimeProvider(Start);
        var limiter = new SharedRateLimiter(new RedisLikeCounter(time) { Fail = true }, time, NullLogger<SharedRateLimiter>.Instance,
            new SharedRateLimiterOptions { FailureMode = RateLimitFailureMode.FailOpen });

        await limiter.CheckAsync("k", 1, TimeSpan.FromMinutes(1));

        Assert.True(Interlocked.Read(ref failures) >= 1);
    }

    // ---- HTTP ----

    private static DefaultHttpContext Http(IServiceProvider services, string ip = "10.0.0.1")
    {
        var http = new DefaultHttpContext { RequestServices = services };
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        http.Response.Body = new MemoryStream();
        return http;
    }

    [Fact]
    public async Task 既定の応答は429とRetryAfterで保管先の障害の拒否は503()
    {
        var http = Http(new ServiceCollection().BuildServiceProvider());
        await StatusCodeRateLimitRejectionHandler.Instance.WriteAsync(http, new RateLimitRejection("user-window", TimeSpan.FromSeconds(12.2), "p"));
        var unavailable = Http(new ServiceCollection().BuildServiceProvider());
        await StatusCodeRateLimitRejectionHandler.Instance.WriteAsync(unavailable, new RateLimitRejection(RateLimitRejection.UnavailableKind, TimeSpan.FromSeconds(5), "p"));

        Assert.Equal(429, http.Response.StatusCode);
        Assert.Equal("13", http.Response.Headers.RetryAfter.ToString());
        Assert.Equal(503, unavailable.Response.StatusCode);
        Assert.Equal(0, http.Response.Body.Length);
    }

    [Fact]
    public async Task JSON_RPCの応答はエラー本文を付けidはnullで他人の情報を出さない()
    {
        var http = Http(new ServiceCollection().BuildServiceProvider());
        await new JsonRpcRateLimitRejectionHandler().WriteAsync(http, new RateLimitRejection("user-day", TimeSpan.FromSeconds(0.2), "mcp"));

        http.Response.Body.Position = 0;
        using var doc = await JsonDocument.ParseAsync(http.Response.Body);
        Assert.Equal(429, http.Response.StatusCode);
        Assert.Equal("1", http.Response.Headers.RetryAfter.ToString());
        Assert.Equal("application/json", http.Response.ContentType);
        Assert.Equal("2.0", doc.RootElement.GetProperty("jsonrpc").GetString());
        Assert.Equal(-32000, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("Rate limit exceeded (user-day). Retry after 1 seconds.", doc.RootElement.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("id").ValueKind);
    }

    [Fact]
    public async Task ガードのフィルタは利用者ごとに数え通した間は枠を持ち断ると指定の応答を書く()
    {
        var time = new FakeTimeProvider(Start);
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<TimeProvider>(time)
            .AddInMemoryRateLimitCounter()
            .AddRateLimitGuard("mcp", o =>
            {
                o.MaxConcurrentPerSubject = 1;
                o.AddRule("window", RateLimitScope.Subject, 100, RateWindow.Fixed(TimeSpan.FromMinutes(1)));
            })
            .BuildServiceProvider();
        var filter = new RateLimitGuardFilter("mcp", h => h.Request.Headers["X-User"].ToString(), new JsonRpcRateLimitRejectionHandler());
        var guard = services.GetRequiredKeyedService<RateLimitGuard>("mcp");
        var inner = (DefaultHttpContext)Http(services);
        inner.Request.Headers["X-User"] = "7";
        var context = new DefaultEndpointFilterInvocationContext(inner);
        var overlapped = false;

        async ValueTask<object?> Next(EndpointFilterInvocationContext c)
        {
            // 処理中に同じ利用者が来たら断られる（枠を持っている）
            var second = Http(services);
            second.Request.Headers["X-User"] = "7";
            var result = await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(second), static _ => ValueTask.FromResult<object?>("never"));
            overlapped = result is IResult && second.Response.StatusCode == 429;
            return "ok";
        }

        var outcome = await filter.InvokeAsync(context, Next);

        Assert.Equal("ok", outcome);
        Assert.True(overlapped);
        Assert.Equal(0, guard.InFlight);
    }

    [Fact]
    public async Task 鍵を選ぶフィルタはnullなら無制限で選んだ鍵をそのまま保管先へ渡す()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<TimeProvider>(time)
            .AddSingleton<IRateLimitCounter>(counter)
            .AddSharedRateLimiter()
            .BuildServiceProvider();
        var filter = new SharedRateLimitFilter(h => h.Request.Headers["X-Key"].ToString() is { Length: > 0 } k ? k : null, "adminLogin", 1, RateWindow.Ttl(TimeSpan.FromMinutes(5)));
        var calls = 0;
        ValueTask<object?> Next(EndpointFilterInvocationContext _)
        {
            calls++;
            return ValueTask.FromResult<object?>("ok");
        }

        for (var i = 0; i < 3; i++)
        {
            await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(Http(services)), Next);
        }

        Assert.Equal(3, calls); // 鍵が無い要求は無制限
        var keyed = Http(services);
        keyed.Request.Headers["X-Key"] = "ip:2001:db8::1";
        await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(keyed), Next);
        var blocked = Http(services);
        blocked.Request.Headers["X-Key"] = "ip:2001:db8::1";
        var result = await filter.InvokeAsync(new DefaultEndpointFilterInvocationContext(blocked), Next);

        Assert.Equal(4, calls);
        Assert.IsAssignableFrom<IResult>(result);
        Assert.Equal("300", blocked.Response.Headers.RetryAfter.ToString());
        Assert.Equal(["app:rate:ip:2001:db8::1"], counter.StoredKeys.ToArray());
    }

    [Fact]
    public void エンドポイントの拡張はフィルタを足す()
    {
        var app = WebApplication.CreateBuilder().Build();

        Assert.NotNull(app.MapGet("/a", () => "ok").RequireRateLimitGuard("mcp"));
        Assert.NotNull(app.MapGet("/b", () => "ok").RequireSharedRateLimit("p", _ => "k", 5, RateWindow.Daily("UTC")));
    }

    [Fact]
    public void ガードの登録は誤りを起動時に例外にする()
    {
        var services = new ServiceCollection();

        Assert.Throws<ArgumentException>(() => services.AddRateLimitGuard("bad", o => o.MaxConcurrentGlobal = -1));
    }

    [Fact]
    public void 設定付きの登録は既存の登録と共存し既定の登録と同じ型を返す()
    {
        var provider = new ServiceCollection()
            .AddLogging()
            .AddInMemoryRateLimitCounter()
            .AddSharedRateLimiter(o => o.FailureMode = RateLimitFailureMode.FailClosed)
            .BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<SharedRateLimiter>());
        Assert.IsType<InMemoryRateLimitCounter>(provider.GetRequiredService<IRateLimitCounter>());
    }

    // ---- ASP.NET Core に依存しない層 ----

    [Fact]
    public void RateLimitingの名前空間の公開型はAspNetCoreの型を露出しない()
    {
        var assembly = typeof(SharedRateLimiter).Assembly;
        var pure = assembly.GetExportedTypes()
            .Where(t => t.Namespace == "VehicleVision.PleasanterTools.Core.Web.RateLimiting")
            .Concat([typeof(SharedRateLimiter), typeof(IRateLimitCounter), typeof(IRateLimitCounterAdvanced), typeof(RateLimitResult), typeof(RateLimitCount), typeof(SharedRateLimiterOptions)])
            .ToList();
        Assert.NotEmpty(pure);

        var offenders = new List<string>();
        foreach (var type in pure)
        {
            foreach (var used in UsedTypes(type))
            {
                if (used.Assembly.GetName().Name?.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) is true)
                {
                    offenders.Add($"{type.Name} -> {used.FullName}");
                }
            }
        }

        Assert.Empty(offenders);
    }

    private static IEnumerable<Type> UsedTypes(Type type)
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var member in type.GetMembers(All))
        {
            switch (member)
            {
                case MethodBase method:
                    foreach (var p in method.GetParameters())
                    {
                        yield return p.ParameterType;
                    }

                    if (method is MethodInfo mi)
                    {
                        yield return mi.ReturnType;
                    }

                    break;
                case FieldInfo f:
                    yield return f.FieldType;
                    break;
                case PropertyInfo p:
                    yield return p.PropertyType;
                    break;
            }
        }
    }

    private sealed class ThrowingCounter : IRateLimitCounter
    {
        public Task<int> HitAsync(string key, long window, CancellationToken cancellationToken = default) => throw new OperationCanceledException();
    }
}
