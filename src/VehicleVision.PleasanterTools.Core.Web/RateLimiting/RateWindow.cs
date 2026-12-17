namespace VehicleVision.PleasanterTools.Core.Web.RateLimiting;

/// <summary>ある時刻が属する窓（数えの区切り）。</summary>
/// <param name="Id">窓の識別子。窓の開始（Unix 秒）。<see cref="IRateLimitCounter.HitAsync(string, long, CancellationToken)"/> の <c>window</c> にそのまま渡す。</param>
/// <param name="Start">窓の開始。</param>
/// <param name="End">次の窓の開始（この時刻になったら数えを 1 に戻す）。</param>
public readonly record struct WindowBucket(long Id, DateTimeOffset Start, DateTimeOffset End);

/// <summary>
/// 窓の切り方。固定の長さ（<see cref="Fixed"/>）と、タイムゾーンの暦日（<see cref="Daily(TimeZoneInfo)"/>）がある。
/// </summary>
/// <remarks>
/// <para>
/// どちらも<b>固定窓</b>（窓が変わったら数えを 1 に戻す）。境界をまたぐと、短い間に最大で上限の 2 倍が通る
/// （窓の終わり際に上限いっぱい、次の窓の始まりに上限いっぱい）。濫用の抑止が目的で、厳密な課金の上限ではない使い方を想定している。
/// 厳しく抑えたいときは、短い窓と長い窓を重ねる（例: 1 分に 60 回かつ 1 日に 5000 回）。
/// </para>
/// <para>
/// 日の窓は暦日なので、夏時間のあるタイムゾーンでは 23 時間・25 時間の日がある。窓の識別子は常に「その日の最初の瞬間（Unix 秒）」で、
/// 共有の保管先（Core.Data の <c>Core_RateLimits</c> など）の「窓が新しければ 1 に戻す」規則に、そのまま乗る。
/// </para>
/// </remarks>
public abstract class RateWindow
{
    private protected RateWindow()
    {
    }

    /// <summary>固定の長さの窓。エポック（1970-01-01T00:00:00Z）から切る。</summary>
    /// <param name="length">窓の長さ（1 秒以上。秒未満は切り捨てる）。</param>
    public static RateWindow Fixed(TimeSpan length) => new FixedRateWindow(length);

    /// <summary>タイムゾーンの暦日の窓。日の区切りは、そのタイムゾーンの 0 時。</summary>
    public static RateWindow Daily(TimeZoneInfo zone) => new DailyRateWindow(zone);

    /// <summary>タイムゾーン ID（<c>Asia/Tokyo</c>・<c>UTC</c> など）で指定する暦日の窓。</summary>
    /// <exception cref="TimeZoneNotFoundException">
    /// ID が見つからない。Linux のコンテナでは tzdata が入っていないと、<c>Asia/Tokyo</c> は見つからない。
    /// </exception>
    public static RateWindow Daily(string timeZoneId)
    {
        ArgumentException.ThrowIfNullOrEmpty(timeZoneId);
        return new DailyRateWindow(TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));
    }

    /// <summary>
    /// 最初の 1 回から窓の長さの窓（TTL 方式）。数えが無い状態から始めた 1 回目の時刻が窓の開始で、そこから <paramref name="length"/> が過ぎたら 0 に戻す。
    /// </summary>
    /// <remarks>
    /// 時刻に揃えないので、境界をまたいで上限の 2 倍が通る性質が無い（どの時点から見ても、窓の長さの間は上限以内）。
    /// 代わりに、窓の開始と終わりは数えの保管先が持つので、<see cref="IRateLimitCounterAdvanced"/>（Redis の <c>PEXPIRE</c> など）が必要。
    /// 既存の数えをこの窓に切り替えると、保管先のキーの形や期限の持ち方が変わる場合は、切り替えの時点で数えが 0 に戻る。
    /// </remarks>
    public static RateWindow Ttl(TimeSpan length) => new TtlRateWindow(length);

    /// <summary>窓の開始・終わりを数えの保管先が決める（<see cref="Ttl"/>）か。真なら <see cref="GetBucket"/> の値は目安で、<see cref="WindowBucket.Id"/> は使わない。</summary>
    public virtual bool IsFirstHit => false;

    /// <summary>この時刻が属する窓を返す。</summary>
    public abstract WindowBucket GetBucket(DateTimeOffset now);

    private sealed class TtlRateWindow : RateWindow
    {
        private readonly TimeSpan _length;

        public TtlRateWindow(TimeSpan length)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(length, TimeSpan.FromMilliseconds(1));
            _length = length;
        }

        public override bool IsFirstHit => true;

        public override WindowBucket GetBucket(DateTimeOffset now) => new(0, now, now + _length);
    }

    private sealed class FixedRateWindow : RateWindow
    {
        private readonly long _seconds;

        public FixedRateWindow(TimeSpan length)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(length, TimeSpan.FromSeconds(1));
            _seconds = (long)length.TotalSeconds;
        }

        public override WindowBucket GetBucket(DateTimeOffset now)
        {
            var start = now.ToUnixTimeSeconds() / _seconds * _seconds;
            var startAt = DateTimeOffset.FromUnixTimeSeconds(start);
            return new WindowBucket(start, startAt, startAt + TimeSpan.FromSeconds(_seconds));
        }
    }

    private sealed class DailyRateWindow : RateWindow
    {
        private readonly TimeZoneInfo _zone;

        public DailyRateWindow(TimeZoneInfo zone)
        {
            ArgumentNullException.ThrowIfNull(zone);
            _zone = zone;
        }

        public override WindowBucket GetBucket(DateTimeOffset now)
        {
            var date = TimeZoneInfo.ConvertTime(now, _zone).Date;
            var start = StartOf(date);
            if (start > now)
            {
                date = date.AddDays(-1);
                start = StartOf(date);
            }

            var end = StartOf(date.AddDays(1));
            if (end <= now)
            {
                date = date.AddDays(1);
                start = end;
                end = StartOf(date.AddDays(1));
            }

            return new WindowBucket(start.ToUnixTimeSeconds(), start, end);
        }

        /// <summary>その暦日の最初の瞬間。0 時が無い日（夏時間の開始）は、その日の最初に存在する時刻。0 時が 2 回ある日は、早い方。</summary>
        private DateTimeOffset StartOf(DateTime date)
        {
            var wall = DateTime.SpecifyKind(date, DateTimeKind.Unspecified);
            var offset = _zone.IsAmbiguousTime(wall)
                ? _zone.GetAmbiguousTimeOffsets(wall).Max()
                : _zone.GetUtcOffset(wall);
            return new DateTimeOffset(wall.Ticks - offset.Ticks, TimeSpan.Zero);
        }
    }
}
