using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace VehicleVision.PleasanterTools.Core.Mail;

/// <summary>送信ワーカーの設定。</summary>
/// <remarks>
/// **環境変数の名前はアプリごとに違う**ので、接頭辞（例: <c>APP_MAIL_</c>）を
/// <see cref="FromConfiguration"/> へ引数で渡す。<see cref="MailOptions.FromConfiguration"/> と同じ接頭辞でよい。
/// </remarks>
public sealed class MailSenderOptions
{
    /// <summary>1 分あたりの送信数の上限を指す設定名の末尾（接頭辞に続ける）。</summary>
    public const string MaxSendsPerMinuteSuffix = "SEND_PER_MINUTE";

    /// <summary>このインスタンスで送信ワーカーを動かすかを指す設定名の末尾（接頭辞に続ける）。</summary>
    public const string WorkerSuffix = "WORKER";

    /// <summary>
    /// このインスタンスで送信ワーカーを動かすか（既定 <c>true</c>）。
    /// <b>複数台にするとき、送信を担う台を絞る</b>ために <c>false</c> にできる
    /// （確保は原子的なので、全台で動かしても二重には送らない）。
    /// </summary>
    public bool WorkerEnabled { get; init; } = true;

    /// <summary>ワーカーの名前（確保の持ち主）。</summary>
    public string WorkerName { get; init; } = Environment.MachineName;

    /// <summary>確保の有効期間。落ちても、これが過ぎれば解放される。</summary>
    public TimeSpan LockDuration { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>再送の待ちの基準。再送のたびに倍にする。</summary>
    public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>再送の待ちの上限。</summary>
    public TimeSpan RetryMaxDelay { get; init; } = TimeSpan.FromHours(1);

    /// <summary>再送の上限。<b>届いたらデッドレター</b>。</summary>
    public int MaxRetryCount { get; init; } = 10;

    /// <summary>送るものが無いときの待ち。</summary>
    public TimeSpan IdleDelay { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>期限切れの確保を戻す間隔。</summary>
    public TimeSpan ReleaseExpiredLocksInterval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// 1 分あたりの送信数の上限（既定 60）。送信元の流量の上限を超えると弾かれ、再送で余計に混む。
    /// <b>0 以下なら制限しない。</b>
    /// </summary>
    public int MaxSendsPerMinute { get; init; } = 60;

    /// <summary>通と通の最短の間隔。</summary>
    public TimeSpan MinSendInterval => MaxSendsPerMinute > 0
        ? TimeSpan.FromTicks(TimeSpan.TicksPerMinute / MaxSendsPerMinute)
        : TimeSpan.Zero;

    /// <summary>設定から読む。**読めない値は黙って既定へ落とさず、起動時に落とす。**</summary>
    /// <param name="configuration">設定。</param>
    /// <param name="prefix">環境変数の接頭辞（例: <c>APP_MAIL_</c>）。**アプリごとに決める。**</param>
    public static MailSenderOptions FromConfiguration(IConfiguration configuration, string prefix)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

        var workerKey = prefix + WorkerSuffix;
        var workerRaw = configuration[workerKey];
        var workerEnabled = true;
        if (!string.IsNullOrWhiteSpace(workerRaw))
        {
            workerEnabled = bool.TryParse(workerRaw, out var parsed)
                ? parsed
                : throw new InvalidOperationException($"{workerKey} は true か false で指定する（今の値: {workerRaw}）");
        }

        var perMinuteKey = prefix + MaxSendsPerMinuteSuffix;
        var perMinuteRaw = configuration[perMinuteKey];
        if (string.IsNullOrWhiteSpace(perMinuteRaw))
        {
            return new MailSenderOptions { WorkerEnabled = workerEnabled };
        }

        return int.TryParse(perMinuteRaw, CultureInfo.InvariantCulture, out var perMinute) && perMinute > 0
            ? new MailSenderOptions { MaxSendsPerMinute = perMinute, WorkerEnabled = workerEnabled }
            : throw new InvalidOperationException($"{perMinuteKey} は 1 以上の整数で指定する（今の値: {perMinuteRaw}）");
    }

    /// <summary>次に試す時刻（指数的に伸ばし、上限で止める）。</summary>
    /// <param name="now">いまの時刻。</param>
    /// <param name="retryCount">ここまでの再送の回数（初回の失敗なら 0）。</param>
    public DateTimeOffset NextAttemptAt(DateTimeOffset now, int retryCount)
    {
        var factor = Math.Pow(2, Math.Clamp(retryCount, 0, 16));
        return now + TimeSpan.FromTicks((long)Math.Min(RetryBaseDelay.Ticks * factor, RetryMaxDelay.Ticks));
    }
}
