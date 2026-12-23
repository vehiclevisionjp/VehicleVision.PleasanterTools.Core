namespace VehicleVision.PleasanterTools.Core.Ldap;

/// <summary>通信の保護。暗号化しない接続は用意しない。</summary>
public enum LdapTransportSecurity
{
    /// <summary>接続の最初から TLS。</summary>
    Ldaps,

    /// <summary>接続の後に StartTLS を必須にする。</summary>
    StartTls
}

/// <summary>
/// LDAP の接続の設定。設定のキー名・読み取り・値の上限はアプリが持つ。
/// record にしない（自動の <c>ToString</c> が検索用アカウントのパスワードを出すため）。
/// </summary>
public sealed class LdapConnectionSettings
{
    /// <summary>サーバーのホスト名。</summary>
    public string Host { get; init; } = "";

    /// <summary>ポート（1〜65535）。</summary>
    public int Port { get; init; } = 636;

    /// <summary>通信の保護。</summary>
    public LdapTransportSecurity Security { get; init; } = LdapTransportSecurity.Ldaps;

    /// <summary>検索の基点の DN。</summary>
    public string BaseDn { get; init; } = "";

    /// <summary>入力された ID と突き合わせる属性。</summary>
    public string SearchProperty { get; init; } = "sAMAccountName";

    /// <summary>空でなければ検索フィルター。<c>{loginId}</c> を、エスケープした入力で置き換える。</summary>
    public string SearchPattern { get; init; } = "";

    /// <summary>検索用アカウントの DN。空なら匿名で検索する。</summary>
    public string SearchUserDn { get; init; } = "";

    /// <summary>検索用アカウントのパスワード。</summary>
    public string SearchUserPassword { get; init; } = "";

    /// <summary>私的な認証局の証明書（PEM）のパス。空ならシステムの信頼だけ。</summary>
    public string CaCertificatePath { get; init; } = "";

    /// <summary>接続から検証までの上限。</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    // 値（ホスト名・DN・パスワード）は、例外のメッセージに入れない。
    internal void Validate()
    {
        Require(!string.IsNullOrWhiteSpace(Host), nameof(Host));
        Require(Port is >= 1 and <= 65535, nameof(Port));
        Require(Enum.IsDefined(Security), nameof(Security));
        Require(!string.IsNullOrWhiteSpace(BaseDn), nameof(BaseDn));
        Require(SearchPattern.Length > 0
            ? SearchPattern.Contains("{loginId}", StringComparison.Ordinal)
            : SearchProperty.Length > 0 && SearchProperty.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.'),
            SearchPattern.Length > 0 ? nameof(SearchPattern) : nameof(SearchProperty));
        // 空パスワードの DN 指定のバインドは、LDAP によっては匿名の成功として扱われる。
        Require(SearchUserDn.Length == 0 || SearchUserPassword.Length > 0, nameof(SearchUserPassword));
        Require(Timeout > TimeSpan.Zero && Timeout <= TimeSpan.FromHours(1), nameof(Timeout));
    }

    private static void Require(bool valid, string name)
    {
        if (!valid)
        {
            throw new ArgumentException($"LDAP の接続の設定が正しくありません（{name}）。", name);
        }
    }
}
