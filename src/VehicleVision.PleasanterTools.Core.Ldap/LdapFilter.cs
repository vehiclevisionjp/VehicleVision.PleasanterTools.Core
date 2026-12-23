using System.Text;

namespace VehicleVision.PleasanterTools.Core.Ldap;

/// <summary>RFC 4515 の検索フィルターの値のエスケープと、フィルターの組み立て。</summary>
public static class LdapFilter
{
    /// <summary>検索フィルターの値としてエスケープする。</summary>
    public static string Escape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': builder.Append("\\5c"); break;
                case '*': builder.Append("\\2a"); break;
                case '(': builder.Append("\\28"); break;
                case ')': builder.Append("\\29"); break;
                case '\0': builder.Append("\\00"); break;
                default: builder.Append(c); break;
            }
        }

        return builder.ToString();
    }

    /// <summary>設定と入力の ID から、検索フィルターを組み立てる。</summary>
    public static string Build(LdapConnectionSettings settings, string loginId)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var escaped = Escape(loginId);
        return settings.SearchPattern.Length > 0
            ? settings.SearchPattern.Replace("{loginId}", escaped, StringComparison.Ordinal)
            : $"({settings.SearchProperty}={escaped})";
    }
}
