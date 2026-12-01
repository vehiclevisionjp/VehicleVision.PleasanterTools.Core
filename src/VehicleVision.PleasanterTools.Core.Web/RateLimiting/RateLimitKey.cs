using System.Security.Cryptography;
using System.Text;

namespace VehicleVision.PleasanterTools.Core.Web.RateLimiting;

/// <summary>
/// 数えの鍵の組み立て。
/// </summary>
/// <remarks>
/// <b>鍵は保管先（DB の行・Redis のキー）やログに残る。鍵には秘密（API キー・トークン・パスワード・ログイン ID・メールアドレス）を入れないこと。</b>
/// 入れてよいのは、数値の ID（UserId など）、接続元 IP、枠の名前、またはそれらの <see cref="Hash"/>。
/// </remarks>
public static class RateLimitKey
{
    /// <summary>共有の保管先（Core.Data の <c>Core_RateLimits.LimitKey</c>）の鍵の最大長。</summary>
    public const int StoreKeyMaxLength = 200;

    /// <summary>
    /// 部品を <c>:</c> でつないで鍵にする。部品の中の <c>:</c> と <c>%</c> はエスケープするので、部品の組が違えば鍵も必ず違う。
    /// </summary>
    public static string Compose(params string?[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return string.Join(':', parts.Select(static p =>
            (p ?? string.Empty).Replace("%", "%25", StringComparison.Ordinal).Replace(":", "%3A", StringComparison.Ordinal)));
    }

    /// <summary>
    /// 値の HMAC-SHA256 の先頭 16 バイトを、小文字の 16 進（32 文字）で返す。鍵やログに値そのものを残したくないときに使う。
    /// </summary>
    /// <param name="value">ハッシュにする値。</param>
    /// <param name="salt">HMAC の鍵（任意）。salt が違えば、同じ値でもハッシュが変わる。IP・数値 ID は空間が小さく、ハッシュから総当たりで元の値を探られるので、守りたいときは指定する。</param>
    public static string Hash(string value, string? salt = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(salt ?? string.Empty), Encoding.UTF8.GetBytes(value));
        return Convert.ToHexStringLower(digest.AsSpan(0, 16));
    }
}
