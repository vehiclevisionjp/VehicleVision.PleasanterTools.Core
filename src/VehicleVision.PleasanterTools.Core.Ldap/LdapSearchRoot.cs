namespace VehicleVision.PleasanterTools.Core.Ldap;

/// <summary><c>ldaps://ホスト:ポート/基点の DN</c>（<c>ldap://</c> は StartTLS）の分解結果。Pleasanter の <c>LdapSearchRoot</c> の書式。</summary>
public sealed record LdapSearchRoot(string Host, int Port, LdapTransportSecurity Security, string BaseDn)
{
    /// <summary>解析する。形が違えば <see langword="null"/>。基点の DN は空でも返す（要否は呼び出し側が決める）。</summary>
    public static LdapSearchRoot? TryParse(string? value)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return null;
        }

        LdapTransportSecurity? security = uri.Scheme.ToLowerInvariant() switch
        {
            "ldaps" => LdapTransportSecurity.Ldaps,
            "ldap" => LdapTransportSecurity.StartTls,
            _ => null
        };
        if (security is null)
        {
            return null;
        }

        var dn = uri.AbsolutePath.Length > 1 ? Uri.UnescapeDataString(uri.AbsolutePath[1..]) : "";
        var port = uri.IsDefaultPort || uri.Port < 0 ? security == LdapTransportSecurity.Ldaps ? 636 : 389 : uri.Port;
        return new LdapSearchRoot(uri.IdnHost, port, security.Value, dn);
    }
}
