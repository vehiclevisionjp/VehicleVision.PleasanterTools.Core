namespace VehicleVision.PleasanterTools.Core.Security;

/// <summary>ログイン名の対応規則。</summary>
public enum WindowsLoginIdFormat
{
    /// <summary><c>ドメイン名\アカウント名</c> をそのまま使う（既定）。</summary>
    Exact,

    /// <summary>ドメイン名を除いた <c>アカウント名</c> だけを使う。</summary>
    AccountName
}

/// <summary>Windows 認証で確定した利用者。呼び出し側が <c>ClaimsPrincipal</c> などから組み立てる（OS 依存の型を受けない）。</summary>
public sealed record WindowsLoginIdentity(
    bool IsAuthenticated,
    string? AuthenticationType,
    string? Name,
    bool IsAnonymous = false,
    bool IsGuest = false);

/// <summary>ログイン名の規則。</summary>
public sealed record WindowsLoginOptions
{
    /// <summary>信頼する認証方式（大文字小文字を区別しない）。Basic や Digest は資格情報を上位へ渡すので既定に含めない。</summary>
    public IReadOnlyList<string> TrustedAuthenticationTypes { get; init; } = ["Negotiate", "Kerberos", "NTLM"];

    /// <summary>受け付けるドメイン名（大文字小文字を区別しない）。空なら絞らない。</summary>
    public IReadOnlyList<string> AllowedDomains { get; init; } = [];

    public WindowsLoginIdFormat LoginIdFormat { get; init; } = WindowsLoginIdFormat.Exact;
}

/// <summary>
/// 解決の結果。成功なら <see cref="LoginId"/>、失敗なら固定の <see cref="Reason"/>
/// （<c>windows_not_authenticated</c>・<c>windows_auth_type_not_allowed</c>・<c>windows_anonymous</c>・
/// <c>windows_name_empty</c>・<c>windows_domain_not_allowed</c>）。資格情報や名前は理由に含めない。
/// </summary>
public sealed record WindowsLoginResult(string? LoginId, string? Reason)
{
    public bool Succeeded => LoginId is not null;
}

/// <summary>Windows 認証で認証された本人から、ログイン名（<c>LoginId</c>）を決める純粋な規則。</summary>
public static class WindowsLoginResolver
{
    public const string NotAuthenticatedReason = "windows_not_authenticated";
    public const string AuthTypeNotAllowedReason = "windows_auth_type_not_allowed";
    public const string AnonymousReason = "windows_anonymous";
    public const string NameEmptyReason = "windows_name_empty";
    public const string DomainNotAllowedReason = "windows_domain_not_allowed";

    private const int MaxNameLength = 512;

    public static WindowsLoginResult Resolve(WindowsLoginIdentity? identity, WindowsLoginOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (identity is not { IsAuthenticated: true })
        {
            return Fail(NotAuthenticatedReason);
        }

        if (!options.TrustedAuthenticationTypes.Contains(identity.AuthenticationType ?? string.Empty,
                StringComparer.OrdinalIgnoreCase))
        {
            return Fail(AuthTypeNotAllowedReason);
        }

        if (identity.IsAnonymous || identity.IsGuest)
        {
            return Fail(AnonymousReason);
        }

        var name = identity.Name;
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength || name.Any(char.IsControl))
        {
            return Fail(NameEmptyReason);
        }

        var split = name.IndexOf('\\');
        var domain = split > 0 ? name[..split] : null;
        var account = split >= 0 ? name[(split + 1)..] : name;
        if (account.Length == 0)
        {
            return Fail(NameEmptyReason);
        }

        if (options.AllowedDomains.Count > 0
            && (domain is null || !options.AllowedDomains.Contains(domain, StringComparer.OrdinalIgnoreCase)))
        {
            return Fail(DomainNotAllowedReason);
        }

        return new WindowsLoginResult(options.LoginIdFormat == WindowsLoginIdFormat.AccountName ? account : name, null);
    }

    private static WindowsLoginResult Fail(string reason) => new(null, reason);
}
