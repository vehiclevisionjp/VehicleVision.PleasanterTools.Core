using VehicleVision.PleasanterTools.Core.Security;

namespace VehicleVision.PleasanterTools.Core.Security.Tests;

public sealed class AuthenticationStoreTests
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeSeconds(1_000_000);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // 保管先が途中で失敗する場合の偽物。
    private sealed class FailingStore(InMemoryAttemptStore inner, int failOnAcquire) : IAttemptStore
    {
        private int _count;

        public int Released { get; private set; }

        public ValueTask<bool> TryAcquireAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken = default)
        {
            if (++_count == failOnAcquire)
            {
                throw new InvalidOperationException("store");
            }

            return inner.TryAcquireAsync(key, limit, window, cancellationToken);
        }

        public ValueTask ReleaseAsync(string key, CancellationToken cancellationToken = default)
        {
            Released++;
            return inner.ReleaseAsync(key, cancellationToken);
        }
    }

    [Fact]
    public async Task 同時に取っても上限までしか通らない()
    {
        var store = new InMemoryAttemptStore();
        var results = await Task.WhenAll(Enumerable.Range(0, 100)
            .Select(_ => Task.Run(async () => await store.TryAcquireAsync("k", 5, Window))));
        Assert.Equal(5, results.Count(x => x));
    }

    [Fact]
    public async Task 拒否は数えず戻すと1回だけ通り窓が過ぎると数え直す()
    {
        var clock = new Clock();
        var store = new InMemoryAttemptStore(clock);
        Assert.True(await store.TryAcquireAsync("k", 1, Window));
        Assert.False(await store.TryAcquireAsync("k", 1, Window));
        Assert.False(await store.TryAcquireAsync("k", 1, Window));
        await store.ReleaseAsync("k");
        await store.ReleaseAsync("k");
        Assert.True(await store.TryAcquireAsync("k", 1, Window));
        Assert.False(await store.TryAcquireAsync("k", 1, Window));
        clock.Now += Window;
        Assert.True(await store.TryAcquireAsync("k", 1, Window));
    }

    [Fact]
    public async Task 一部の鍵が上限なら取った分を戻す()
    {
        var guard = new AttemptGuard(new InMemoryAttemptStore(), Window);
        Assert.NotNull(await guard.TryAcquireAsync([new("id:a", 1)]));
        Assert.Null(await guard.TryAcquireAsync([new("ip:1", 1), new("id:a", 1)]));
        Assert.NotNull(await guard.TryAcquireAsync([new("ip:1", 1)]));
    }

    [Fact]
    public async Task 貸し出しを戻すのは1回だけ()
    {
        var guard = new AttemptGuard(new InMemoryAttemptStore(), Window);
        AttemptRule[] rules = [new("k", 2)];
        var first = await guard.TryAcquireAsync(rules);
        Assert.NotNull(await guard.TryAcquireAsync(rules));
        await first!.ReleaseAsync();
        await first.ReleaseAsync();
        Assert.NotNull(await guard.TryAcquireAsync(rules));
        Assert.Null(await guard.TryAcquireAsync(rules));
    }

    [Fact]
    public async Task 保管先の失敗は例外のまま返し取った分を戻す()
    {
        var store = new FailingStore(new InMemoryAttemptStore(), failOnAcquire: 2);
        var guard = new AttemptGuard(store, Window);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await guard.TryAcquireAsync([new("a", 1), new("b", 1)]));
        Assert.Equal(1, store.Released);
    }

    [Fact]
    public async Task 鍵がないと例外にする()
        => await Assert.ThrowsAsync<ArgumentException>(async () => await new AttemptGuard(new InMemoryAttemptStore(), Window).TryAcquireAsync([]));

    [Fact]
    public async Task 時間枠は大きいときだけ進む()
    {
        var clock = new Clock();
        var store = new InMemoryTotpStepStore(clock);
        var expires = clock.Now.AddMinutes(1);
        Assert.True(await store.TryAdvanceAsync("u", 10, expires));
        Assert.False(await store.TryAdvanceAsync("u", 10, expires));
        Assert.False(await store.TryAdvanceAsync("u", 9, expires));
        Assert.True(await store.TryAdvanceAsync("u", 11, expires));
        Assert.True(await store.TryAdvanceAsync("v", 9, expires));
        Assert.False(await store.TryAdvanceAsync("w", 1, clock.Now));
    }

    [Fact]
    public async Task 同じ時間枠を同時に記録できるのは1回だけ()
    {
        var store = new InMemoryTotpStepStore();
        var expires = DateTimeOffset.UtcNow.AddMinutes(1);
        var results = await Task.WhenAll(Enumerable.Range(0, 100)
            .Select(_ => Task.Run(async () => await store.TryAdvanceAsync("u", 10, expires))));
        Assert.Single(results, x => x);
    }

    [Fact]
    public async Task 票は1回だけ消費でき期限切れは使えない()
    {
        var clock = new Clock();
        var store = new InMemoryOneTimeStore(clock);
        Assert.True(await store.TryCreateAsync("t", Window));
        Assert.False(await store.TryCreateAsync("t", Window));
        var results = await Task.WhenAll(Enumerable.Range(0, 100)
            .Select(_ => Task.Run(async () => await store.ConsumeAsync("t"))));
        Assert.Single(results, x => x);

        Assert.True(await store.TryCreateAsync("t", Window));
        clock.Now += Window;
        Assert.False(await store.ConsumeAsync("t"));
    }
}
