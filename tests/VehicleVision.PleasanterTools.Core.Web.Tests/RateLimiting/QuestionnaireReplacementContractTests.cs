using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using VehicleVision.PleasanterTools.Core.Web.RateLimiting;

namespace VehicleVision.PleasanterTools.Core.Web.Tests.RateLimiting;

/// <summary>
/// Redis ＋ 標準の <c>RateLimiter</c> を使う利用側（Questionnaire）の、独自の共有レート制限の 3 つの部品
/// （共有の固定窓の <c>RateLimiter</c>・ルックアップの枠・管理 API トークンの枠）を、Core の部品で置き換えられることの契約テスト。
/// 利用側のコードは読んだだけで、ここへ複写していない。挙動（鍵の形・窓の持ち方・失敗時の方針・読むだけの数え方）を、
/// Redis の <c>INCRBY</c>・<c>PEXPIRE</c>・<c>PTTL</c> を模した数え（<see cref="RedisLikeCounter"/>）で確かめる。
/// </summary>
public sealed class QuestionnaireReplacementContractTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static SharedRateLimiter Limiter(RedisLikeCounter counter, FakeTimeProvider time, Action<SharedRateLimiterOptions>? configure = null)
    {
        var options = new SharedRateLimiterOptions();
        configure?.Invoke(options);
        return new SharedRateLimiter(counter, time, NullLogger<SharedRateLimiter>.Instance, options);
    }

    // ---- 共有の固定窓の RateLimiter（SharedFixedWindowRateLimiter 相当）----

    private static RateLimiter Survey(SharedRateLimiter limiter, string publicId, int limit) =>
        SharedRateLimitPartitions.FixedWindow(limiter, "survey", publicId, limit, RateWindow.Ttl(TimeSpan.FromMinutes(1))).Factory(publicId);

    [Fact]
    public async Task 別プロセス相当の枠を合計して上限を守る()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        using var a = Survey(Limiter(counter, time), "pub1", 3);
        using var b = Survey(Limiter(counter, time), "pub1", 3);

        var acquired = 0;
        foreach (var limiter in new[] { a, b, a, b, a })
        {
            using var lease = await limiter.AcquireAsync();
            acquired += lease.IsAcquired ? 1 : 0;
        }

        Assert.Equal(3, acquired);
    }

    [Fact]
    public async Task 同期取得では通さず非同期取得で共有枠を使う()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        using var limiter = Survey(Limiter(counter, time), "pub1", 3);

        using (var sync = limiter.AttemptAcquire())
        {
            Assert.False(sync.IsAcquired);
        }

        Assert.Empty(counter.Calls);
        using var asyncLease = await limiter.AcquireAsync();
        Assert.True(asyncLease.IsAcquired);
        Assert.Single(counter.Calls);
    }

    [Fact]
    public async Task 拒否のリースにRetryAfterが付き窓の残りと一致する()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        using var limiter = Survey(Limiter(counter, time), "pub1", 1);
        (await limiter.AcquireAsync()).Dispose();
        time.Advance(TimeSpan.FromSeconds(20));

        using var denied = await limiter.AcquireAsync();

        Assert.False(denied.IsAcquired);
        Assert.True(denied.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter));
        Assert.Equal(TimeSpan.FromSeconds(40), retryAfter);
        Assert.False(denied.TryGetMetadata(SharedRateLimitMetadata.Unavailable, out _));
    }

    [Fact]
    public async Task KVSが落ちてもプロセス内の上限を超えた要求は拒否する()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        var shared = Limiter(counter, time, o => o.AlwaysAdvanceLocal = true);
        using var limiter = Survey(shared, "pub1", 3);
        for (var i = 0; i < 2; i++)
        {
            using var ok = await limiter.AcquireAsync();
            Assert.True(ok.IsAcquired);
        }

        counter.Fail = true;

        // 障害の前に 2 回、共有側が正常でもこの台で数えているので、3 回目は通り、4 回目は拒否される
        using var third = await limiter.AcquireAsync();
        using var fourth = await limiter.AcquireAsync();
        Assert.True(third.IsAcquired);
        Assert.False(fourth.IsAcquired);
    }

    [Fact]
    public async Task 保管先のキーは接頭辞とrateとscopeとpartitionのままでIPv6のコロンもエスケープしない()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time, "q:");
        var shared = Limiter(counter, time);
        using var survey = Survey(shared, "pub1", 5);
        using var ip = SharedRateLimitPartitions.FixedWindow(shared, "ip", "2001:db8::1|api", 5, RateWindow.Ttl(TimeSpan.FromMinutes(1))).Factory("x");

        (await survey.AcquireAsync()).Dispose();
        (await ip.AcquireAsync()).Dispose();

        Assert.Equal(["q:rate:survey:pub1", "q:rate:ip:2001:db8::1|api"], counter.StoredKeys.ToArray());
    }

    [Fact]
    public async Task 窓は最初の加算からで期限が来れば数え直す()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        using var limiter = Survey(Limiter(counter, time), "pub1", 1);

        Assert.True((await limiter.AcquireAsync()).IsAcquired);
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.False((await limiter.AcquireAsync()).IsAcquired);
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.True((await limiter.AcquireAsync()).IsAcquired);
    }

    [Fact]
    public async Task PartitionedRateLimiterから使える()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        var shared = Limiter(counter, time);
        using var partitioned = PartitionedRateLimiter.Create<string, string>(
            id => SharedRateLimitPartitions.FixedWindow(shared, "survey", id, 1, RateWindow.Ttl(TimeSpan.FromMinutes(1))));

        Assert.True((await partitioned.AcquireAsync("a")).IsAcquired);
        Assert.False((await partitioned.AcquireAsync("a")).IsAcquired);
        Assert.True((await partitioned.AcquireAsync("b")).IsAcquired);
    }

    [Fact]
    public async Task 保管先の障害で断る方針のリースにはUnavailableの印が付く()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time) { Fail = true };
        using var limiter = Survey(Limiter(counter, time, o => o.FailureMode = RateLimitFailureMode.FailClosed), "pub1", 3);

        using var lease = await limiter.AcquireAsync();

        Assert.False(lease.IsAcquired);
        Assert.True(lease.TryGetMetadata(SharedRateLimitMetadata.Unavailable, out var unavailable));
        Assert.True(unavailable);
    }

    // ---- ルックアップの枠（LookupRateGate 相当。障害時は拒否の 503、ストア無しはプロセス内）----

    private static async Task<(RateLimitOutcome Outcome, TimeSpan RetryAfter)> Lookup(SharedRateLimiter limiter, string scope, string key, int limit, TimeSpan window)
    {
        var result = await limiter.EvaluateAsync($"lookup:{scope}:{key}", limit, RateWindow.Ttl(window));
        return (result.Outcome, result.RetryAfter);
    }

    [Fact]
    public async Task ルックアップは上限までAllowedで超えるとLimitedに窓の残りを返す()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        var limiter = Limiter(counter, time, o => o.FailureMode = RateLimitFailureMode.FailClosed);

        Assert.Equal(RateLimitOutcome.Allowed, (await Lookup(limiter, "ip", "1.2.3.4", 2, TimeSpan.FromMinutes(1))).Outcome);
        Assert.Equal(RateLimitOutcome.Allowed, (await Lookup(limiter, "ip", "1.2.3.4", 2, TimeSpan.FromMinutes(1))).Outcome);
        time.Advance(TimeSpan.FromSeconds(10));
        var limited = await Lookup(limiter, "ip", "1.2.3.4", 2, TimeSpan.FromMinutes(1));

        Assert.Equal(RateLimitOutcome.Limited, limited.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(50), limited.RetryAfter);
        Assert.Equal(["app:rate:lookup:ip:1.2.3.4"], counter.StoredKeys.ToArray());
    }

    [Fact]
    public async Task ルックアップはストアの障害でプロセス内へ退避せずUnavailableで5秒後に再試行させる()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time) { Fail = true };
        var limiter = Limiter(counter, time, o => o.FailureMode = RateLimitFailureMode.FailClosed);

        for (var i = 0; i < 3; i++)
        {
            var result = await Lookup(limiter, "ip", "1.2.3.4", 1000, TimeSpan.FromMinutes(1));
            Assert.Equal(RateLimitOutcome.Unavailable, result.Outcome);
            Assert.Equal(TimeSpan.FromSeconds(5), result.RetryAfter);
        }
    }

    [Fact]
    public async Task ルックアップはストアが無ければメモリ内の数えで窓を保つ()
    {
        var time = new FakeTimeProvider(Start);
        var limiter = new SharedRateLimiter(new InMemoryRateLimitCounter(time: time), time, NullLogger<SharedRateLimiter>.Instance);

        Assert.Equal(RateLimitOutcome.Allowed, (await Lookup(limiter, "ip", "k", 1, TimeSpan.FromMinutes(1))).Outcome);
        Assert.Equal(RateLimitOutcome.Limited, (await Lookup(limiter, "ip", "k", 1, TimeSpan.FromMinutes(1))).Outcome);
        time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        Assert.Equal(RateLimitOutcome.Allowed, (await Lookup(limiter, "ip", "k", 1, TimeSpan.FromMinutes(1))).Outcome);
    }

    // ---- 管理 API トークンの枠（AdminApiTokenRateGate 相当）----

    private static readonly RateWindow FailureWindow = RateWindow.Ttl(TimeSpan.FromMinutes(5));
    private static readonly RateWindow TokenWindow = RateWindow.Ttl(TimeSpan.FromMinutes(1));

    [Fact]
    public async Task 失敗が上限に達した送信元は見るだけで止まり見るだけでは数えない()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        var limiter = Limiter(counter, time, o => o.AlwaysAdvanceLocal = true);
        const string key = "admin-token-fail:10.0.0.1";

        for (var i = 0; i < 10; i++)
        {
            Assert.True((await limiter.PeekAsync(key, 3, FailureWindow)).Allowed);
        }

        await limiter.RecordAsync(key, FailureWindow);
        await limiter.RecordAsync(key, FailureWindow);
        Assert.True((await limiter.PeekAsync(key, 3, FailureWindow)).Allowed);
        await limiter.RecordAsync(key, FailureWindow);
        var blocked = await limiter.PeekAsync(key, 3, FailureWindow);

        Assert.False(blocked.Allowed);
        Assert.Equal(TimeSpan.FromMinutes(5), blocked.RetryAfter);
        // 見るときは 0 足し、数えるときは 1 足す
        Assert.All(counter.Calls, c => Assert.Contains(c.Permits, new[] { 0, 1 }));
        Assert.Equal(3, counter.Calls.Count(c => c.Permits == 1));
    }

    [Fact]
    public async Task 窓が過ぎれば戻り恒久の締め出しはしない()
    {
        var time = new FakeTimeProvider(Start);
        var limiter = Limiter(new RedisLikeCounter(time), time);
        const string key = "admin-token-fail:10.0.0.1";
        await limiter.RecordAsync(key, FailureWindow);
        Assert.False((await limiter.PeekAsync(key, 1, FailureWindow)).Allowed);

        time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        Assert.True((await limiter.PeekAsync(key, 1, FailureWindow)).Allowed);
    }

    [Fact]
    public async Task ストアが落ちたらプロセス内の数えへ倒れて見るも数えるも続く()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        var limiter = Limiter(counter, time, o => o.AlwaysAdvanceLocal = true);
        const string key = "admin-token-fail:10.0.0.1";
        await limiter.RecordAsync(key, FailureWindow);
        counter.Fail = true;

        Assert.True((await limiter.PeekAsync(key, 3, FailureWindow)).Allowed);
        await limiter.RecordAsync(key, FailureWindow);
        await limiter.RecordAsync(key, FailureWindow);

        // 障害の前の 1 回（正常時もこの台で進めた分）と、障害中の 2 回で 3 回
        Assert.False((await limiter.PeekAsync(key, 3, FailureWindow)).Allowed);
    }

    [Fact]
    public async Task トークンの枠は読み取りと書き込みで別でトークンごとに数える()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time);
        var limiter = Limiter(counter, time, o => o.AlwaysAdvanceLocal = true);
        var tokenA = Guid.NewGuid().ToString("N");
        var tokenB = Guid.NewGuid().ToString("N");

        Assert.True((await limiter.EvaluateAsync($"admin-token:write:{tokenA}", 1, TokenWindow)).Allowed);
        Assert.False((await limiter.EvaluateAsync($"admin-token:write:{tokenA}", 1, TokenWindow)).Allowed);
        Assert.True((await limiter.EvaluateAsync($"admin-token:read:{tokenA}", 1, TokenWindow)).Allowed);
        Assert.True((await limiter.EvaluateAsync($"admin-token:write:{tokenB}", 1, TokenWindow)).Allowed);

        Assert.Equal(3, counter.StoredKeys.Count());
        time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        Assert.True((await limiter.EvaluateAsync($"admin-token:write:{tokenA}", 1, TokenWindow)).Allowed);
    }

    [Fact]
    public async Task トークンの枠はストアが落ちたらこの台の数えで判定する()
    {
        var time = new FakeTimeProvider(Start);
        var counter = new RedisLikeCounter(time) { Fail = true };
        var limiter = Limiter(counter, time, o => o.AlwaysAdvanceLocal = true);

        Assert.True((await limiter.EvaluateAsync("admin-token:read:t", 2, TokenWindow)).Allowed);
        Assert.True((await limiter.EvaluateAsync("admin-token:read:t", 2, TokenWindow)).Allowed);
        Assert.False((await limiter.EvaluateAsync("admin-token:read:t", 2, TokenWindow)).Allowed);
    }
}
