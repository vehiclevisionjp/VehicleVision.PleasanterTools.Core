using Microsoft.Extensions.Time.Testing;
using VehicleVision.PleasanterTools.Core.Web.RateLimiting;

namespace VehicleVision.PleasanterTools.Core.Web.Tests.RateLimiting;

public sealed class ConcurrencyAndMemoryTests
{
    [Fact]
    public void 対象ごとと全体の二段で枠を数える()
    {
        var limiter = new ConcurrencyLimiter("t-two-level", 2, 3, "user");

        var a1 = limiter.TryAcquire("a");
        var a2 = limiter.TryAcquire("a");
        var a3 = limiter.TryAcquire("a");
        var b1 = limiter.TryAcquire("b");
        var c1 = limiter.TryAcquire("c");

        Assert.True(a1.IsAcquired);
        Assert.True(a2.IsAcquired);
        Assert.Equal("user-concurrency", a3.Rejection!.Value.Kind);
        Assert.True(b1.IsAcquired);
        Assert.Equal("global-concurrency", c1.Rejection!.Value.Kind);
        Assert.Equal(3, limiter.InFlight);

        a1.Dispose();
        Assert.True(limiter.TryAcquire("c").IsAcquired);
    }

    [Fact]
    public void 二重解放しても枠は1回しか戻らない()
    {
        var limiter = new ConcurrencyLimiter("t-double", 1, 0);
        var first = limiter.TryAcquire("a");

        first.Dispose();
        first.Dispose();
        var second = limiter.TryAcquire("a");
        first.Dispose();

        Assert.True(second.IsAcquired);
        Assert.False(limiter.TryAcquire("a").IsAcquired);
        Assert.Equal(1, limiter.InFlight);
    }

    [Fact]
    public async Task 例外とキャンセルとawait_usingでも枠が戻る()
    {
        var limiter = new ConcurrencyLimiter("t-exception", 1, 0);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using var lease = limiter.TryAcquire("a");
            await Task.Yield();
            throw new InvalidOperationException();
        });
        Assert.Equal(0, limiter.InFlight);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await using var lease = limiter.TryAcquire("a");
            await Task.Delay(Timeout.Infinite, cts.Token);
        });
        Assert.Equal(0, limiter.InFlight);

        await using (limiter.TryAcquire("a"))
        {
            Assert.Equal(1, limiter.InFlight);
        }

        Assert.Equal(0, limiter.InFlight);
    }

    [Fact]
    public async Task 並列に取っても上限を超えず全部解放すると0に戻る()
    {
        var limiter = new ConcurrencyLimiter("t-parallel", 5, 20);
        var current = 0;
        var maxSeen = 0;
        var tasks = Enumerable.Range(0, 200).Select(i => Task.Run(async () =>
        {
            var lease = limiter.TryAcquire("user" + (i % 4));
            if (!lease.IsAcquired)
            {
                return;
            }

            using (lease)
            {
                var now = Interlocked.Increment(ref current);
                int seen;
                while (now > (seen = Volatile.Read(ref maxSeen)) && Interlocked.CompareExchange(ref maxSeen, now, seen) != seen)
                {
                }

                await Task.Delay(5);
                Interlocked.Decrement(ref current);
            }
        }));

        await Task.WhenAll(tasks);

        Assert.InRange(maxSeen, 1, 20);
        Assert.Equal(0, limiter.InFlight);
    }

    [Fact]
    public void 上限0なら無制限で何も数えない()
    {
        var limiter = new ConcurrencyLimiter("t-off", 0, 0);

        Assert.False(limiter.IsActive);
        Assert.Same(RateLimitPermit.Unlimited, limiter.TryAcquire("a"));
        Assert.Equal(0, limiter.InFlight);
    }

    [Fact]
    public async Task メモリの数えは窓が変われば1に戻り期限が来たら掃除される()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var counter = new InMemoryRateLimitCounter(new InMemoryRateLimitCounterOptions { SweepInterval = TimeSpan.FromSeconds(10) }, time);

        Assert.Equal(1, await counter.HitAsync("k", 100));
        Assert.Equal(2, await counter.HitAsync("k", 100));
        Assert.Equal(1, await counter.HitAsync("k", 200));
        Assert.Equal(1, (await counter.AddAsync("short", 100, TimeSpan.FromSeconds(30), 1)).Count);
        Assert.Equal(2, counter.Count);

        time.Advance(TimeSpan.FromSeconds(31));
        await counter.HitAsync("other", 300);

        Assert.Equal(2, counter.Count); // k（既定の期限 25 時間）と other。short は掃除された
        Assert.Equal(1, (await counter.AddAsync("short", 100, TimeSpan.FromSeconds(30), 1)).Count);
    }

    [Fact]
    public async Task 期限を過ぎた同じ窓の数えは1から数え直す()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var counter = new InMemoryRateLimitCounter(time: time);
        await counter.AddAsync("k", 100, TimeSpan.FromSeconds(10), 1);
        await counter.AddAsync("k", 100, TimeSpan.FromSeconds(10), 1);

        time.Advance(TimeSpan.FromSeconds(11));

        Assert.Equal(1, (await counter.AddAsync("k", 100, TimeSpan.FromSeconds(10), 1)).Count);
    }

    [Fact]
    public async Task 最大件数を超えたら期限の近い順に減らす()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var counter = new InMemoryRateLimitCounter(new InMemoryRateLimitCounterOptions { MaxEntries = 10 }, time);
        for (var i = 0; i < 25; i++)
        {
            await counter.AddAsync("k" + i, 1, TimeSpan.FromMinutes(1 + i), 1);
        }

        Assert.InRange(counter.Count, 1, 10);
        // 期限の遠い（新しい）鍵は残る
        Assert.Equal(2, (await counter.AddAsync("k24", 1, TimeSpan.FromMinutes(25), 1)).Count);
    }

    [Fact]
    public async Task メモリの数えは並列でも数えこぼさない()
    {
        var counter = new InMemoryRateLimitCounter();
        await Task.WhenAll(Enumerable.Range(0, 500).Select(_ => Task.Run(() => counter.HitAsync("k", 1))));

        Assert.Equal(501, await counter.HitAsync("k", 1));
    }

    [Fact]
    public async Task メモリの数えは取り消しを伝える()
    {
        var counter = new InMemoryRateLimitCounter();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await counter.AddAsync("k", 1, TimeSpan.FromMinutes(1), 1, cts.Token));
    }
}
