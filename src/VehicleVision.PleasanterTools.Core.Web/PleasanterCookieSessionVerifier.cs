using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace VehicleVision.PleasanterTools.Core.Web;

/// <summary>Cookie だけで確認した本人。TenantId が返らない環境では、呼び出し元で利用者のテナントを照合する。</summary>
public sealed record PleasanterCookieSessionResult(
    PleasanterSessionStatus Status, int UserId = 0, string LoginId = "", int? TenantId = null, string Reason = "");

/// <summary>Pleasanter にログイン済みの利用者を、本人の Cookie を使って確認する。</summary>
/// <remarks>
/// <c>AddPleasanterCookieSessionVerifier</c> で登録する。
/// API キーによる代替問い合わせと Pleasanter セッションへの書き込みは行わない。
/// </remarks>
public sealed class PleasanterCookieSessionVerifier(
    IHttpClientFactory clientFactory, ILogger<PleasanterCookieSessionVerifier> logger, TimeProvider? timeProvider = null)
{
    private const int MaxCookieHeaderLength = 8192;

    /// <summary>指定した Cookie とその分割部分だけを、元の値を保って転送用にまとめる。</summary>
    public static string? SelectCookieHeader(StringValues headers, string cookieName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cookieName);
        var (header, count) = PleasanterSessionVerifier.BuildCookieHeader(headers,
            (name, value) => IsSessionCookie(name, cookieName)
                && value.Length > 0 && value.All(character => character is > ' ' and < (char)0x7F
                    and not ';' and not ',' and not '\\'),
            trimPair: false);
        return count > 0 && header.Length <= MaxCookieHeaderLength ? header : null;
    }

    /// <summary>設定済みの Pleasanter へ問い合わせ、本人を確認する。</summary>
    /// <param name="internalBaseUrl">サーバー側の信頼済み設定から取得した、末尾が / の Pleasanter URL。</param>
    /// <param name="cookieHeaders">ブラウザから受け取った Cookie ヘッダー。</param>
    /// <param name="cookieName">転送を許可する Pleasanter の認証 Cookie 名。</param>
    /// <param name="timeout">応答本文の読み取りを含む問い合わせ全体の制限時間。</param>
    /// <param name="trustedClientIp">呼び出し元が信頼済みプロキシの情報から確認した利用者の IP。未確認の場合は null。</param>
    /// <param name="cancellationToken">呼び出し元のキャンセル。</param>
    public async Task<PleasanterCookieSessionResult> VerifyAsync(
        Uri internalBaseUrl, StringValues cookieHeaders, string cookieName, TimeSpan timeout,
        IPAddress? trustedClientIp = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(internalBaseUrl);
        if (!internalBaseUrl.IsAbsoluteUri || internalBaseUrl.Scheme is not ("https" or "http")
            || !internalBaseUrl.AbsolutePath.EndsWith('/') || internalBaseUrl.UserInfo.Length > 0
            || internalBaseUrl.Query.Length > 0 || internalBaseUrl.Fragment.Length > 0)
        {
            throw new ArgumentException("Pleasanter の URL は末尾が / の HTTP(S) の絶対 URL で指定してください。", nameof(internalBaseUrl));
        }
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        var cookie = SelectCookieHeader(cookieHeaders, cookieName);
        if (cookie is null)
        {
            return new(PleasanterSessionStatus.Unauthenticated, Reason: "no-cookie");
        }

        using var deadline = new CancellationTokenSource(timeout, timeProvider ?? TimeProvider.System);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            var (failure, document) = await PleasanterSessionVerifier.PostAsync(clientFactory, logger,
                new Uri(internalBaseUrl, "api/users/get"), PleasanterSessionVerifier.OwnUserQuery, cookie, "",
                linked.Token, trustedClientIp, cookieOnly: true).ConfigureAwait(false);
            if (document is null)
            {
                var status = failure!.Reason == "http-403" ? PleasanterSessionStatus.ApiUnavailable : failure.Status;
                return new(status, Reason: failure.Reason);
            }
            using (document)
            {
                return ParseIdentity(document.RootElement);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(PleasanterSessionStatus.UpstreamError, Reason: "timeout");
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(PleasanterSessionStatus.UpstreamError, Reason: "unreachable");
        }
    }

    private static PleasanterCookieSessionResult ParseIdentity(JsonElement root)
    {
        if (!PleasanterSessionVerifier.TryReadSingleUser(root, allowStringNumbers: true, out var row, out var reason))
        {
            return new(PleasanterSessionStatus.UpstreamError, Reason: reason);
        }
        if (!row.TryGetProperty("UserId", out var user) || !PleasanterSessionVerifier.TryReadInt(user, true, out var userId)
            || userId <= 0 || !row.TryGetProperty("LoginId", out var login)
            || login.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(login.GetString()))
        {
            return new(PleasanterSessionStatus.UpstreamError, Reason: "invalid-row");
        }
        int? tenantId = null;
        if (row.TryGetProperty("TenantId", out var tenant))
        {
            if (!PleasanterSessionVerifier.TryReadInt(tenant, true, out var value) || value <= 0)
            {
                return new(PleasanterSessionStatus.UpstreamError, Reason: "invalid-row");
            }
            tenantId = value;
        }
        return new(PleasanterSessionStatus.Authenticated, userId, login.GetString()!, tenantId);
    }

    private static bool IsSessionCookie(string name, string cookieName)
    {
        if (string.Equals(name, cookieName, StringComparison.Ordinal))
        {
            return true;
        }
        if (!name.StartsWith(cookieName, StringComparison.Ordinal) || name.Length <= cookieName.Length
            || name[cookieName.Length] != 'C')
        {
            return false;
        }
        var suffix = name.AsSpan(cookieName.Length + 1);
        return suffix.Length is >= 1 and <= 3 && suffix.IndexOfAnyExceptInRange('0', '9') < 0;
    }
}
