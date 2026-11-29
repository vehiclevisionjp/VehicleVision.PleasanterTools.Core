namespace VehicleVision.PleasanterTools.Core.Mail;

/// <summary>確保した送信待ち 1 通。</summary>
/// <param name="MailId">識別子。</param>
/// <param name="Kind">種類。<b>値の意味はアプリが決める</b>（Core は意味を持たない）。</param>
/// <param name="SubjectId">何に紐づくか。アプリが任意に持つ。無ければ <c>null</c>。</param>
/// <param name="PayloadProtected">宛先・件名・本文を 1 つにまとめて暗号化したもの。</param>
/// <param name="RetryCount">ここまでの再送の回数。</param>
public sealed record ClaimedMail(Guid MailId, int Kind, Guid? SubjectId, string PayloadProtected, int RetryCount);

/// <summary>送信ワーカーが送信待ちを扱う口（取得・ロック・完了・失敗）。</summary>
/// <remarks>
/// <para>
/// **Core.Mail と Core.Data は互いを参照しない**ので、ワーカー（<see cref="MailOutboxWorker"/>）は
/// この口だけを知る。Core.Data の <c>IMailOutbox</c> へ繋ぐ橋渡しは、アプリ側に数十行で書く
/// （メソッドの形を <c>IMailOutbox</c> と揃えてあるので、1 対 1 で委譲するだけ）。
/// </para>
/// <para>
/// 実装に求める約束:
/// </para>
/// <list type="bullet">
/// <item><see cref="ClaimAsync"/> は**原子的**であること（複数のワーカーが同じ 1 通を取らない）</item>
/// <item>確保したまま落ちても、期限が切れれば <see cref="ReleaseExpiredLocksAsync"/> が戻すこと（メールは失われない）</item>
/// <item><see cref="CompleteAsync"/> は行ごと消すこと（宛先と本文を持ち続けない）</item>
/// </list>
/// <para>
/// 積む側（<c>EnqueueAsync</c>）はここに含めない。送信ワーカーは積まない。
/// </para>
/// </remarks>
public interface IMailOutboxSource
{
    /// <summary>送れる 1 通を確保する。無ければ <c>null</c>。</summary>
    /// <param name="lockedBy">確保の持ち主（ワーカーの名前）。</param>
    /// <param name="lockDuration">確保の有効期間。</param>
    /// <param name="cancellationToken">取り消し。</param>
    Task<ClaimedMail?> ClaimAsync(string lockedBy, TimeSpan lockDuration, CancellationToken cancellationToken = default);

    /// <summary>送れたので消す。</summary>
    Task CompleteAsync(Guid mailId, CancellationToken cancellationToken = default);

    /// <summary>再送待ちへ戻す（再送の回数を 1 増やす）。</summary>
    Task RescheduleAsync(Guid mailId, DateTimeOffset nextAttemptAt, string? error, CancellationToken cancellationToken = default);

    /// <summary>再送しても送れないので分離する。</summary>
    Task DeadLetterAsync(Guid mailId, string error, CancellationToken cancellationToken = default);

    /// <summary>確保したまま期限が切れた行を戻す。解放した件数を返す。</summary>
    Task<int> ReleaseExpiredLocksAsync(CancellationToken cancellationToken = default);
}
