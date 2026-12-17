using VehicleVision.PleasanterTools.Core.Web.RateLimiting;

namespace VehicleVision.PleasanterTools.Core.Web.Tests.RateLimiting;

public sealed class RateWindowTests
{
    [Fact]
    public void 固定窓はエポックから切り境界で次の窓になる()
    {
        var window = RateWindow.Fixed(TimeSpan.FromMinutes(5));
        var at = new DateTimeOffset(2026, 12, 1, 0, 7, 30, TimeSpan.Zero);

        var bucket = window.GetBucket(at);

        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 5, 0, TimeSpan.Zero), bucket.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 10, 0, TimeSpan.Zero), bucket.End);
        Assert.Equal(bucket.Start.ToUnixTimeSeconds(), bucket.Id);
        Assert.Equal(bucket.End.ToUnixTimeSeconds(), window.GetBucket(bucket.End).Id);
        Assert.Equal(bucket.Id, window.GetBucket(bucket.End - TimeSpan.FromMilliseconds(1)).Id);
    }

    [Fact]
    public void 固定窓は1秒未満を拒む()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RateWindow.Fixed(TimeSpan.FromMilliseconds(999)));
    }

    [Fact]
    public void 日の窓はTokyoの0時で区切る()
    {
        var window = RateWindow.Daily("Asia/Tokyo");
        // 2026-12-01 23:59:59 JST = 14:59:59Z
        var before = window.GetBucket(new DateTimeOffset(2026, 12, 1, 14, 59, 59, TimeSpan.Zero));
        var after = window.GetBucket(new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateTimeOffset(2026, 11, 30, 15, 0, 0, TimeSpan.Zero), before.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero), before.End);
        Assert.Equal(before.End, after.Start);
        Assert.NotEqual(before.Id, after.Id);
    }

    [Fact]
    public void 日の窓はUTCなら協定世界時の0時で区切る()
    {
        var bucket = RateWindow.Daily(TimeZoneInfo.Utc).GetBucket(new DateTimeOffset(2026, 12, 1, 23, 59, 59, TimeSpan.Zero));

        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), bucket.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), bucket.End);
    }

    [Fact]
    public void 夏時間のある日は23時間と25時間になる()
    {
        var window = RateWindow.Daily("America/New_York");

        var spring = window.GetBucket(new DateTimeOffset(2026, 3, 8, 12, 0, 0, TimeSpan.Zero));
        var autumn = window.GetBucket(new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero));
        var normal = window.GetBucket(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(TimeSpan.FromHours(23), spring.End - spring.Start);
        Assert.Equal(TimeSpan.FromHours(25), autumn.End - autumn.Start);
        Assert.Equal(TimeSpan.FromHours(24), normal.End - normal.Start);
        // 春の日の開始は 0 時（EST = UTC-5）= 05:00Z
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 5, 0, 0, TimeSpan.Zero), spring.Start);
    }

    [Fact]
    public void 窓は連続し隙間も重なりもない()
    {
        var window = RateWindow.Daily("America/New_York");
        var at = new DateTimeOffset(2026, 3, 6, 0, 0, 0, TimeSpan.Zero);
        var bucket = window.GetBucket(at);
        for (var i = 0; i < 10; i++)
        {
            var next = window.GetBucket(bucket.End);
            Assert.Equal(bucket.End, next.Start);
            Assert.Equal(bucket.End, window.GetBucket(bucket.End).Start);
            Assert.Equal(bucket.Id, window.GetBucket(bucket.End - TimeSpan.FromSeconds(1)).Id);
            bucket = next;
        }
    }

    [Fact]
    public void 日の0時が存在しない日と2回ある日でも窓が連続する()
    {
        // キューバは 0 時に夏時間が切り替わる（春は 0 時が無く、秋は 0 時が 2 回ある）
        var window = RateWindow.Daily("America/Havana");
        foreach (var from in new[] { new DateTimeOffset(2026, 3, 6, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.Zero) })
        {
            var bucket = window.GetBucket(from);
            for (var i = 0; i < 6; i++)
            {
                Assert.True(bucket.Start <= from || i > 0);
                var next = window.GetBucket(bucket.End);
                Assert.Equal(bucket.End, next.Start);
                Assert.Equal(bucket.Id, window.GetBucket(bucket.End - TimeSpan.FromSeconds(1)).Id);
                Assert.InRange(next.End - next.Start, TimeSpan.FromHours(22), TimeSpan.FromHours(26));
                bucket = next;
            }
        }
    }

    [Fact]
    public void 存在しないタイムゾーンは例外にする()
    {
        Assert.Throws<TimeZoneNotFoundException>(() => RateWindow.Daily("Nowhere/Land"));
    }
}
