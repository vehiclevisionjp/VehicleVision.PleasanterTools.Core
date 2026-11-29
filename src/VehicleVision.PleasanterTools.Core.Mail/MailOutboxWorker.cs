using Microsoft.Extensions.Logging;

namespace VehicleVision.PleasanterTools.Core.Mail;

/// <summary>1 回の送信の結果。</summary>
public enum MailSendOutcome
{
    /// <summary>送るものが無かった。</summary>
    Idle,

    /// <summary>送れた。</summary>
    Sent,

    /// <summary>再送待ちへ戻した。</summary>
    Rescheduled,

    /// <summary>デッドレターへ回した。</summary>
    DeadLettered,
}

/// <summary>送信待ちから 1 通ずつ取って送る送信ワーカー。</summary>
/// <remarks>
/// <para>
/// 送信上限（1 分あたり）・再送の指数バックオフ・確保の期間・期限切れの確保の解放を持つ。
/// **時計は <see cref="TimeProvider"/> で差し替えられる**（待ちも <see cref="TimeProvider"/> で行うので、試験で進められる）。
/// </para>
/// <para>
/// ASP.NET Core の <c>BackgroundService</c> には依存しない（Core.Mail は <c>Microsoft.Extensions.Hosting</c> を参照しない）。
/// アプリは自分の <c>BackgroundService</c> から <see cref="RunAsync"/> を呼ぶ。
/// </para>
/// <para>
/// ⚠️ **ログに宛先・本文を入れない。** 失敗の理由は <see cref="MailDeliveryException"/> の文言（宛先を含めない約束）だけ。
/// </para>
/// </remarks>
public sealed class MailOutboxWorker
{
    private readonly IMailOutboxSource _outbox;
    private readonly IMailTransport _transport;
    private readonly IMailPayloadProtector _protector;
    private readonly Func<MailSenderOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<MailOutboxWorker> _logger;

    /// <summary>設定を毎回読み直す形で作る（管理画面で編集した設定を、再起動なしで効かせたいとき）。</summary>
    /// <param name="outbox">送信待ち。</param>
    /// <param name="transport">送信経路。</param>
    /// <param name="protector">送信待ちの中身の復号。</param>
    /// <param name="options">その時点の設定を返す関数。</param>
    /// <param name="time">時計。</param>
    /// <param name="logger">ログ。</param>
    public MailOutboxWorker(
        IMailOutboxSource outbox,
        IMailTransport transport,
        IMailPayloadProtector protector,
        Func<MailSenderOptions> options,
        TimeProvider time,
        ILogger<MailOutboxWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _outbox = outbox;
        _transport = transport;
        _protector = protector;
        _options = options;
        _time = time;
        _logger = logger;
    }

    /// <summary>固定の設定で作る。</summary>
    public MailOutboxWorker(
        IMailOutboxSource outbox,
        IMailTransport transport,
        IMailPayloadProtector protector,
        MailSenderOptions options,
        TimeProvider time,
        ILogger<MailOutboxWorker> logger)
        : this(outbox, transport, protector, () => options, time, logger)
    {
        ArgumentNullException.ThrowIfNull(options);
    }

    /// <summary>1 通だけ送る。</summary>
    public async Task<MailSendOutcome> SendOnceAsync(CancellationToken cancellationToken = default)
    {
        var options = _options();
        var claimed = await _outbox.ClaimAsync(options.WorkerName, options.LockDuration, cancellationToken).ConfigureAwait(false);
        if (claimed is null)
        {
            return MailSendOutcome.Idle;
        }

        try
        {
            return await ProcessAsync(claimed, options, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 確保したまま止まっても、期限が切れれば解放される。メールは失われない
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "メールの送信で想定外の失敗が起きました");
            return await RescheduleAsync(claimed, "想定外の失敗", options, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>止められるまで送り続ける。**1 通の失敗で止まらない。**</summary>
    /// <param name="stoppingToken">止める合図。</param>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        var options = _options();
        if (!options.WorkerEnabled)
        {
            _logger.LogInformation("このインスタンスではメール送信ワーカーを動かしません");
            return;
        }

        _logger.LogInformation("メール送信ワーカーを開始しました（{Worker}）", options.WorkerName);
        var state = new LoopState(_time.GetUtcNow());

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await StepAsync(state, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // ここで落とさない。間隔を置いて続ける
                _logger.LogError(ex, "メール送信ワーカーで失敗が起きました。間隔を置いて続けます");
                try
                {
                    await Task.Delay(_options().IdleDelay, _time, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        _logger.LogInformation("メール送信ワーカーを停止しました");
    }

    /// <summary>ループの 1 周。期限切れの解放 → 流量の待ち → 1 通送る → 空なら待つ。</summary>
    internal async Task StepAsync(LoopState state, CancellationToken cancellationToken)
    {
        // 設定の変更を反映するため毎周読む
        var options = _options();

        // 確保したまま落ちた行を戻す。ワーカーが落ちてもメールは失われない
        if (_time.GetUtcNow() >= state.NextRelease)
        {
            var released = await _outbox.ReleaseExpiredLocksAsync(cancellationToken).ConfigureAwait(false);
            if (released > 0)
            {
                _logger.LogWarning("期限切れの確保を {Count} 件解放しました（メール）", released);
            }

            state.NextRelease = _time.GetUtcNow() + options.ReleaseExpiredLocksInterval;
        }

        // 送信元の流量の上限を超えない。今の時刻から数える（遅れを「借り」として溜め込まない）
        if (options.MinSendInterval > TimeSpan.Zero)
        {
            var wait = state.NextSend - _time.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, _time, cancellationToken).ConfigureAwait(false);
            }

            state.NextSend = _time.GetUtcNow() + options.MinSendInterval;
        }

        if (await SendOnceAsync(cancellationToken).ConfigureAwait(false) is MailSendOutcome.Idle)
        {
            await Task.Delay(options.IdleDelay, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<MailSendOutcome> ProcessAsync(ClaimedMail claimed, MailSenderOptions options, CancellationToken cancellationToken)
    {
        var mail = _protector.Unprotect(claimed.PayloadProtected);
        if (mail is null)
        {
            // 鍵が変わった・行が壊れた。何度やっても読めないので分離する
            return await DeadLetterAsync(claimed, "送信待ちの中身を復号できません（鍵の変更か破損）", cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await _transport.SendAsync(mail, cancellationToken).ConfigureAwait(false);
        }
        catch (MailDeliveryException ex)
        {
            // 再送する価値があるかは送信経路が判定済み（4xx は一時、5xx は恒久）
            return ex.IsTransient
                ? await RescheduleAsync(claimed, ex.Message, options, cancellationToken).ConfigureAwait(false)
                : await DeadLetterAsync(claimed, ex.Message, cancellationToken).ConfigureAwait(false);
        }

        // 送れたら消す。宛先も本文も残さない
        await _outbox.CompleteAsync(claimed.MailId, cancellationToken).ConfigureAwait(false);
        return MailSendOutcome.Sent;
    }

    private async Task<MailSendOutcome> RescheduleAsync(ClaimedMail claimed, string error, MailSenderOptions options, CancellationToken cancellationToken)
    {
        if (claimed.RetryCount >= options.MaxRetryCount)
        {
            return await DeadLetterAsync(claimed, $"再送の上限に達しました（{claimed.RetryCount} 回）: {error}", cancellationToken).ConfigureAwait(false);
        }

        await _outbox.RescheduleAsync(claimed.MailId, options.NextAttemptAt(_time.GetUtcNow(), claimed.RetryCount), error, cancellationToken).ConfigureAwait(false);
        return MailSendOutcome.Rescheduled;
    }

    private async Task<MailSendOutcome> DeadLetterAsync(ClaimedMail claimed, string error, CancellationToken cancellationToken)
    {
        // 黙って溜め続けない。ログに残す（宛先・本文は入れない）
        _logger.LogError("メールをデッドレターへ回しました: {Reason}", error);
        await _outbox.DeadLetterAsync(claimed.MailId, error, cancellationToken).ConfigureAwait(false);
        return MailSendOutcome.DeadLettered;
    }

    /// <summary>ループの持ち越し（次に解放する時刻・次に送ってよい時刻）。</summary>
    internal sealed class LoopState(DateTimeOffset start)
    {
        public DateTimeOffset NextRelease { get; set; } = start;

        public DateTimeOffset NextSend { get; set; } = start;
    }
}
