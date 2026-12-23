namespace VehicleVision.PleasanterTools.Core.Ldap;

/// <summary>LDAP での検証の結果。</summary>
public enum LdapOutcome
{
    /// <summary>検索で 1 件のエントリが見つかり、その DN と入力パスワードでのバインドに成功した。</summary>
    Authenticated,

    /// <summary>誤パスワード・見つからない・複数に一致・空のパスワードなど（利用者には区別して見せない）。</summary>
    Failed,

    /// <summary>接続・TLS（証明書の検証を含む）・検索用アカウントのバインド・設定の誤りなど、LDAP として検証できなかった。</summary>
    Unavailable
}

/// <summary>LDAP の ID・パスワードの検証。パスワードは引数としてだけ受け、保持しない。</summary>
public interface ILdapAuthenticator
{
    /// <summary>ID とパスワードを検証する。呼び出し側の取り消しだけは例外になる。</summary>
    Task<LdapOutcome> AuthenticateAsync(string loginId, string password, CancellationToken cancellationToken);
}
