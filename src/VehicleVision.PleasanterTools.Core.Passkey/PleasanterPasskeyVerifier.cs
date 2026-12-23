using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fido2NetLib;
using Fido2NetLib.Objects;

namespace VehicleVision.PleasanterTools.Core.Passkey;

/// <summary>
/// Pleasanter 本体に登録済みのパスキーで本人確認する。登録・削除はしない。本体の DB へは書かない。
/// </summary>
/// <remarks>
/// <b>利用者の状態（無効・ロックアウト・期限・接続元の制限）と試行制限は、呼び出し側が確かめる。</b>
/// 成功は「この利用者 ID の資格情報を持っている」ことだけを意味する。
/// ユーザー検証（UV）は常に必須にする（本体の設定には依存しない）。
/// </remarks>
public sealed class PleasanterPasskeyVerifier
{
    /// <summary>チャレンジの有効期間。</summary>
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);

    private const int MaxResponseLength = 32 * 1024;

    private readonly PleasanterPasskeyOptions options;
    private readonly IPleasanterPasskeyStore credentials;
    private readonly IPleasanterPasskeyChallengeStore challenges;
    private readonly IPleasanterPasskeyCounterStore counters;
    private readonly TimeProvider timeProvider;
    private readonly Fido2 fido2;

    /// <summary>検証の部品を作る。</summary>
    /// <exception cref="ArgumentException">RP ID かオリジンが使えない形。</exception>
    public PleasanterPasskeyVerifier(
        PleasanterPasskeyOptions options,
        IPleasanterPasskeyStore credentials,
        IPleasanterPasskeyChallengeStore challenges,
        IPleasanterPasskeyCounterStore counters,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(challenges);
        ArgumentNullException.ThrowIfNull(counters);
        if (!IsValidRpId(options.RpId))
        {
            throw new ArgumentException("RP ID must be a host name.", nameof(options));
        }

        if (!IsValidOrigin(options.Origin))
        {
            throw new ArgumentException("Origin must be an HTTPS origin without a path.", nameof(options));
        }

        this.options = options;
        this.credentials = credentials;
        this.challenges = challenges;
        this.counters = counters;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        fido2 = new Fido2(new Fido2Configuration
        {
            RPID = options.RpId,
            RPName = options.RpId,
            Origins = new HashSet<string>(StringComparer.Ordinal) { options.Origin },
            ChallengeSize = 32,
        });
    }

    /// <summary>RP ID として使える（小文字のホスト名。IP リテラルは不可）か。</summary>
    public static bool IsValidRpId(string? value) =>
        !string.IsNullOrEmpty(value)
        && value.Length <= 253
        && value == value.ToLowerInvariant()
        && Uri.CheckHostName(value) == UriHostNameType.Dns;

    /// <summary><c>https://host[:port]</c>（開発用の localhost だけ http も可）の形か。</summary>
    public static bool IsValidOrigin(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.GetLeftPart(UriPartial.Authority) == value
        && uri.UserInfo.Length == 0
        && (uri.Scheme == Uri.UriSchemeHttps
            || (uri.Scheme == Uri.UriSchemeHttp && (uri.Host == "localhost" || uri.Host.EndsWith(".localhost", StringComparison.Ordinal))));

    /// <summary>
    /// <c>navigator.credentials.get</c> に渡すオプション（JSON）を発行する。
    /// </summary>
    /// <param name="transactionKey">認可の 1 回分を表すキー（承認チケットなど）。推測できない値にする。</param>
    /// <param name="cancellationToken">取り消し。</param>
    public async Task<string> BeginAsync(string transactionKey, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(transactionKey);
        var assertion = fido2.GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = [],
            UserVerification = UserVerificationRequirement.Required,
        });
        var json = assertion.ToJson();
        await challenges.SaveAsync(
            transactionKey, json, timeProvider.GetUtcNow() + ChallengeLifetime, cancellationToken).ConfigureAwait(false);
        return json;
    }

    /// <summary>ブラウザーの応答を検証する。チャレンジは、成否にかかわらず使い切る。</summary>
    /// <param name="transactionKey"><see cref="BeginAsync"/> に渡したキー。</param>
    /// <param name="assertionJson"><c>PublicKeyCredential</c> を JSON にしたもの。</param>
    /// <param name="cancellationToken">取り消し。</param>
    public async Task<PleasanterPasskeyResult> CompleteAsync(
        string transactionKey, string? assertionJson, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(transactionKey);
        var issued = await challenges.TakeAsync(transactionKey, cancellationToken).ConfigureAwait(false);
        if (issued is null)
        {
            return new PleasanterPasskeyResult(PleasanterPasskeyStatus.ChallengeMissing);
        }

        var response = ParseResponse(assertionJson);
        if (response?.RawId is not { Length: > 0 } rawId || response.Response?.UserHandle is not { Length: > 0 } userHandle)
        {
            return new PleasanterPasskeyResult(PleasanterPasskeyStatus.InvalidResponse);
        }

        var credentialId = Base64Url.EncodeToString(rawId);
        var record = await credentials.FindAsync(credentialId, cancellationToken).ConfigureAwait(false);
        // DB の照合順序が大文字・小文字を区別しない場合（SQL Server の既定）があるため、ここで完全一致を確かめる。
        if (record is null || !string.Equals(record.CredentialId, credentialId, StringComparison.Ordinal))
        {
            return new PleasanterPasskeyResult(PleasanterPasskeyStatus.UnknownCredential);
        }

        if (record.UserId <= 0 || !TryReadPasskeyData(record.PasskeyData, out var publicKey, out var databaseCounter))
        {
            return new PleasanterPasskeyResult(PleasanterPasskeyStatus.InvalidRecord);
        }

        var expectedHandle = Encoding.UTF8.GetBytes(record.UserId.ToString(CultureInfo.InvariantCulture));
        if (!userHandle.AsSpan().SequenceEqual(expectedHandle))
        {
            return new PleasanterPasskeyResult(PleasanterPasskeyStatus.VerificationFailed);
        }

        uint signCount;
        try
        {
            var verified = await fido2.MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = response,
                OriginalOptions = AssertionOptions.FromJson(issued),
                StoredPublicKey = publicKey,
                // 下限との比較は、下の保管先でまとめて行う（拒否の理由を分けるため）。
                StoredSignatureCounter = 0,
                IsUserHandleOwnerOfCredentialIdCallback = (_, _) => Task.FromResult(true),
            }, cancellationToken).ConfigureAwait(false);
            signCount = verified.SignCount;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 壊れた入力は、ライブラリがさまざまな型の例外を出す。どれも通さない。例外の内容は外へ出さない。
            return new PleasanterPasskeyResult(PleasanterPasskeyStatus.VerificationFailed);
        }

        var counterKey = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(options.RpId + "\n" + credentialId)));
        return await counters.TryAdvanceAsync(counterKey, databaseCounter, signCount, cancellationToken).ConfigureAwait(false)
            ? new PleasanterPasskeyResult(PleasanterPasskeyStatus.Succeeded, record.UserId)
            : new PleasanterPasskeyResult(PleasanterPasskeyStatus.CounterRejected);
    }

    private static AuthenticatorAssertionRawResponse? ParseResponse(string? json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > MaxResponseLength)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AuthenticatorAssertionRawResponse>(json);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static bool TryReadPasskeyData(string json, out byte[] publicKey, out uint signCount)
    {
        publicKey = [];
        signCount = 0;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("PublicKey", out var key)
                || key.ValueKind != JsonValueKind.String
                || !key.TryGetBytesFromBase64(out var bytes)
                || bytes.Length == 0)
            {
                return false;
            }

            if (root.TryGetProperty("SignCount", out var count)
                && (count.ValueKind != JsonValueKind.Number || !count.TryGetUInt32(out signCount)))
            {
                return false;
            }

            publicKey = bytes;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return false;
        }
    }
}
