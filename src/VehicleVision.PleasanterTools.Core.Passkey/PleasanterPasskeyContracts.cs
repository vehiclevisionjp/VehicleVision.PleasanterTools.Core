namespace VehicleVision.PleasanterTools.Core.Passkey;

/// <summary>パスキーを検証する側の固定値。要求のヘッダからは決めない。</summary>
/// <param name="RpId">本体の <c>Passkeys</c> を登録したときの RP ID（本体の <c>ServerDomain</c>）。</param>
/// <param name="Origin">
/// 本人確認の画面を出すオリジン（<c>https://host[:port]</c>）。RP ID の配下でなくてもよい
/// （Related Origin Requests を使う場合）。使えるかどうかはブラウザーが判断する。
/// </param>
public sealed record PleasanterPasskeyOptions(string RpId, string Origin);

/// <summary>本体の <c>Passkeys</c> の 1 行のうち、検証に使う列。</summary>
/// <param name="CredentialId">資格情報 ID（base64url の文字列）。</param>
/// <param name="UserId">本体の利用者 ID。</param>
/// <param name="PasskeyData">公開鍵と署名カウンターを含む JSON。</param>
public sealed record PleasanterPasskeyRecord(string CredentialId, int UserId, string PasskeyData)
{
    /// <summary>資格情報 ID と公開鍵を、ログや例外へ出さない。</summary>
    public override string ToString() => $"{nameof(PleasanterPasskeyRecord)} {{ UserId = {UserId} }}";
}

/// <summary>本体の <c>Passkeys</c> を読む口。<b>読み取りだけ</b>で、書く操作は持たない。</summary>
public interface IPleasanterPasskeyStore
{
    /// <summary>資格情報 ID で 1 件を引く。無ければ <see langword="null"/>。失敗は例外で返す（通さない）。</summary>
    Task<PleasanterPasskeyRecord?> FindAsync(string credentialId, CancellationToken cancellationToken);
}

/// <summary>発行したチャレンジ（オプション JSON）の保管先。</summary>
public interface IPleasanterPasskeyChallengeStore
{
    /// <summary>同じキーの前の内容は置き換える。</summary>
    Task SaveAsync(string key, string optionsJson, DateTimeOffset expiresAt, CancellationToken cancellationToken);

    /// <summary>
    /// 取り出して<b>同時に消す</b>（不可分）。無い・期限切れ・使用済みは <see langword="null"/>。
    /// 同じキーを並行して取り出しても、成功は 1 回だけにする。
    /// </summary>
    Task<string?> TakeAsync(string key, CancellationToken cancellationToken);
}

/// <summary>署名カウンターの最大値の保管先。本体の DB へは書けないため、製品側の状態に持つ。</summary>
public interface IPleasanterPasskeyCounterStore
{
    /// <summary>
    /// 本体の値と保管した値の大きい方を下限にする。下限か <paramref name="signCount"/> のどちらかが 0 でなく、
    /// <paramref name="signCount"/> が下限以下なら <see langword="false"/>（保管値は変えない）。
    /// それ以外は <paramref name="signCount"/> を保管して <see langword="true"/>。<b>比較と保管は不可分にする。</b>
    /// </summary>
    Task<bool> TryAdvanceAsync(string key, uint databaseCounter, uint signCount, CancellationToken cancellationToken);
}

/// <summary>パスキーの検証の結果。画面には区別して出さず、監査の固定語に使う。</summary>
public enum PleasanterPasskeyStatus
{
    /// <summary>成功。</summary>
    Succeeded,

    /// <summary>チャレンジが無い（未発行・期限切れ・使用済み）。</summary>
    ChallengeMissing,

    /// <summary>ブラウザーの応答が読めない。</summary>
    InvalidResponse,

    /// <summary>資格情報が本体に無い。</summary>
    UnknownCredential,

    /// <summary>本体の保存値が読めない。</summary>
    InvalidRecord,

    /// <summary>オリジン・RP ID・UP／UV・署名・利用者ハンドルのどれかが合わない。</summary>
    VerificationFailed,

    /// <summary>署名カウンターが下限以下（複製の疑い）。</summary>
    CounterRejected,
}

/// <summary>検証の結果。<see cref="UserId"/> は成功のときだけ 0 より大きい。</summary>
public sealed record PleasanterPasskeyResult(PleasanterPasskeyStatus Status, int UserId = 0)
{
    /// <summary>成功したか。</summary>
    public bool Succeeded => Status == PleasanterPasskeyStatus.Succeeded;
}
