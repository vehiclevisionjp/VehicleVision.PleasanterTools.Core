using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using VehicleVision.PleasanterTools.Core.Web.RateLimiting;

namespace VehicleVision.PleasanterTools.Core.Web.Tests.RateLimiting;

public sealed class SharedRateLimiterModeTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static (SharedRateLimiter Limiter, RedisLikeCounter Counter, FakeTimeProvider Time) Create(Action<SharedRateLimiterOptions>? configure = null)
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        var options = new SharedRateLimiterOptions();
        configure?.Invoke(options);
        return (new SharedRateLimiter(counter, time, NullLogger<SharedRateLimiter>.Instance, options), counter, time);
    }

    private static readonly RateWindow Minute = RateWindow.Fixed(TimeSpan.FromMinutes(1));

    [Fact]
    public async Task 失敗時の既定はこの台だけの数えへ落とし枠は掛け続ける()
    {
        var (limiter, counter, _) = Create();
        counter.Fail = true;

        Assert.True((await limiter.EvaluateAsync("k", 2, Minute)).Allowed);
        Assert.True((await limiter.EvaluateAsync("k", 2, Minute)).Allowed);
        var third = await limiter.EvaluateAsync("k", 2, Minute);

        Assert.Equal(RateLimitOutcome.Limited, third.Outcome);
        Assert.True(third.StoreFailed);
    }

    [Fact]
    public async Task FailOpenは通しFailClosedはUnavailableで断る()
    {
        var (open, openCounter, _) = Create(o => o.FailureMode = RateLimitFailureMode.FailOpen);
        var (closed, closedCounter, _) = Create(o =>
        {
            o.FailureMode = RateLimitFailureMode.FailClosed;
            o.FailClosedRetryAfter = TimeSpan.FromSeconds(7);
        });
        openCounter.Fail = true;
        closedCounter.Fail = true;

        for (var i = 0; i < 5; i++)
        {
            Assert.True((await open.EvaluateAsync("k", 1, Minute)).Allowed);
        }

        var denied = await closed.EvaluateAsync("k", 100, Minute);
        Assert.Equal(RateLimitOutcome.Unavailable, denied.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(7), denied.RetryAfter);
        Assert.False((await closed.CheckAsync("k", 100, TimeSpan.FromMinutes(1))).Allowed);
    }

    [Fact]
    public async Task 保管先を呼ばない時間の間は方針だけを適用し期間が過ぎれば呼び直す()
    {
        var (limiter, counter, time) = Create(o =>
        {
            o.FailureMode = RateLimitFailureMode.FailOpen;
            o.StoreBreakPeriod = TimeSpan.FromSeconds(5);
        });
        counter.Fail = true;
        await limiter.EvaluateAsync("k", 1, Minute);
        counter.Fail = false;

        await limiter.EvaluateAsync("k", 1, Minute);
        Assert.Empty(counter.Calls);

        time.Advance(TimeSpan.FromSeconds(6));
        await limiter.EvaluateAsync("k", 1, Minute);
        Assert.Single(counter.Calls);
    }

    [Fact]
    public async Task 既定では保管先が正常なときこの台の数えを進めない()
    {
        var (limiter, counter, _) = Create();
        for (var i = 0; i < 3; i++)
        {
            await limiter.EvaluateAsync("k", 100, Minute);
        }

        counter.Fail = true;

        // 障害の直後は、この台の数えが 1 回目から
        var first = await limiter.EvaluateAsync("k", 1, Minute);
        Assert.True(first.Allowed);
    }

    [Fact]
    public async Task AlwaysAdvanceLocalなら障害の瞬間に枠が空へ戻らない()
    {
        var (limiter, counter, _) = Create(o => o.AlwaysAdvanceLocal = true);
        for (var i = 0; i < 3; i++)
        {
            Assert.True((await limiter.EvaluateAsync("k", 3, Minute)).Allowed);
        }

        counter.Fail = true;

        var result = await limiter.EvaluateAsync("k", 3, Minute);
        Assert.Equal(RateLimitOutcome.Limited, result.Outcome);
        Assert.Equal(4, result.Count);
    }

    [Fact]
    public async Task 警告ログは既定では毎回で間引きを指定すると期間に1回だけ()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time) { Fail = true };
        var every = new ListLogger<SharedRateLimiter>();
        var thinned = new ListLogger<SharedRateLimiter>();
        var a = new SharedRateLimiter(counter, time, every);
        var b = new SharedRateLimiter(counter, time, thinned, new SharedRateLimiterOptions { WarningInterval = TimeSpan.FromMinutes(1) });

        for (var i = 0; i < 5; i++)
        {
            await a.EvaluateAsync("k", 100, Minute);
            await b.EvaluateAsync("k", 100, Minute);
        }

        Assert.Equal(5, every.Entries.Count(e => e.Level == LogLevel.Warning));
        Assert.Single(thinned.Entries);

        time.Advance(TimeSpan.FromMinutes(2));
        await b.EvaluateAsync("k", 100, Minute);
        Assert.Equal(2, thinned.Entries.Count);
    }

    [Fact]
    public async Task 数えずに読むは数えを進めず次の1回が通るかを返す()
    {
        var (limiter, counter, _) = Create();
        var ttl = RateWindow.Ttl(TimeSpan.FromMinutes(5));

        Assert.True((await limiter.PeekAsync("f", 3, ttl)).Allowed);
        await limiter.RecordAsync("f", ttl);
        await limiter.RecordAsync("f", ttl);
        Assert.True((await limiter.PeekAsync("f", 3, ttl)).Allowed); // 2 回目まで: 次の 1 回（3 回目）は上限以内
        var third = await limiter.RecordAsync("f", ttl);
        Assert.Equal(3, third.Count);
        var blocked = await limiter.PeekAsync("f", 3, ttl);

        Assert.Equal(RateLimitOutcome.Limited, blocked.Outcome);
        Assert.Equal(3, blocked.Count);
        Assert.Equal([1, 1, 0, 1, 0], counter.Calls.Select(c => c.Permits).Skip(1)); // 初回の Peek(0)・Record×2・Peek(0)・Record・Peek(0)
    }

    [Fact]
    public async Task 数えずに読むは拡張の数えが無ければ未対応にする()
    {
        var plain = new SharedRateLimiter(new PlainCounter(), new FakeTimeProvider(Start), NullLogger<SharedRateLimiter>.Instance);

        await Assert.ThrowsAsync<NotSupportedException>(async () => await plain.PeekAsync("k", 1, Minute));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await plain.EvaluateAsync("k", 1, RateWindow.Ttl(TimeSpan.FromMinutes(1))));
        Assert.True((await plain.EvaluateAsync("k", 1, Minute)).Allowed);
    }

    [Fact]
    public async Task 最初の1回から窓の長さの窓は境界をまたいでも上限を超えない()
    {
        var (limiter, _, time) = Create();
        var ttl = RateWindow.Ttl(TimeSpan.FromSeconds(60));
        time.Advance(TimeSpan.FromSeconds(50));

        // 時刻揃えの窓なら、10 秒後の窓の切り替わりでまた通る。TTL 窓は最初の 1 回から 60 秒の間、上限を保つ
        Assert.True((await limiter.EvaluateAsync("k", 2, ttl)).Allowed);
        Assert.True((await limiter.EvaluateAsync("k", 2, ttl)).Allowed);
        time.Advance(TimeSpan.FromSeconds(15));
        var limited = await limiter.EvaluateAsync("k", 2, ttl);

        Assert.Equal(RateLimitOutcome.Limited, limited.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(45), limited.RetryAfter);
        time.Advance(TimeSpan.FromSeconds(46));
        Assert.True((await limiter.EvaluateAsync("k", 2, ttl)).Allowed);
    }

    [Fact]
    public async Task 時刻揃えの固定窓は境界をまたぐと短時間に上限の2倍が通る()
    {
        var (limiter, _, time) = Create();
        time.Advance(TimeSpan.FromSeconds(55));
        var passed = 0;
        for (var i = 0; i < 6; i++)
        {
            passed += (await limiter.EvaluateAsync("k", 3, Minute)).Allowed ? 1 : 0;
        }

        time.Advance(TimeSpan.FromSeconds(6));
        for (var i = 0; i < 6; i++)
        {
            passed += (await limiter.EvaluateAsync("k", 3, Minute)).Allowed ? 1 : 0;
        }

        Assert.Equal(6, passed); // 11 秒の間に、上限 3 の 2 倍
    }

    [Fact]
    public async Task 日の窓で数え日付が変わると戻る()
    {
        var (limiter, counter, time) = Create();
        var day = RateWindow.Daily("Asia/Tokyo");
        time.SetUtcNow(new DateTimeOffset(2026, 12, 1, 14, 59, 0, TimeSpan.Zero));

        Assert.True((await limiter.EvaluateAsync("d", 1, day)).Allowed);
        var limited = await limiter.EvaluateAsync("d", 1, day);
        Assert.False(limited.Allowed);
        Assert.Equal(TimeSpan.FromSeconds(60), limited.RetryAfter);

        time.Advance(TimeSpan.FromSeconds(60));
        Assert.True((await limiter.EvaluateAsync("d", 1, day)).Allowed);
        Assert.Equal(2, counter.StoredKeys.Count());
    }

    [Fact]
    public async Task 呼び出しの引数の誤りは例外にする()
    {
        var (limiter, _, _) = Create();

        await Assert.ThrowsAsync<ArgumentException>(async () => await limiter.EvaluateAsync("", 1, Minute));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await limiter.EvaluateAsync("k", 1, null!));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await limiter.EvaluateAsync("k", 1, Minute, -1));
    }

    private sealed class PlainCounter : IRateLimitCounter
    {
        private int _n;

        public Task<int> HitAsync(string key, long window, CancellationToken cancellationToken = default) => Task.FromResult(++_n);
    }
}
