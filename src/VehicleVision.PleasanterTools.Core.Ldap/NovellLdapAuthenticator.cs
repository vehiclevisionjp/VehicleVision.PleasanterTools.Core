using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Novell.Directory.Ldap;

namespace VehicleVision.PleasanterTools.Core.Ldap;

/// <summary>
/// Novell 方式（Pleasanter 本体と同じ <c>Novell.Directory.Ldap.NETStandard</c>）。検索用アカウントで DN を引き、見つけた DN と入力パスワードで再バインドする。
/// パスワードは引数としてだけ受け、フィールド・ログ・例外に残さない。接続はログインのたびに作り、終わると閉じる。
/// </summary>
/// <remarks>
/// 時間の上限を過ぎると <see cref="LdapOutcome.Unavailable"/> を返す。ライブラリの制約で、StartTLS の要求に応答しないサーバーでは、
/// サーバー側が接続を閉じるまで、内部のスレッドと接続が残る。
/// </remarks>
public sealed class NovellLdapAuthenticator : ILdapAuthenticator
{
    private readonly LdapConnectionSettings _settings;
    private readonly X509Certificate2Collection? _customRoots;
    private readonly ILogger _logger;

    /// <summary>設定を確かめ、私的な認証局の証明書を読み込む。設定の誤りは <see cref="ArgumentException"/>。</summary>
    public NovellLdapAuthenticator(LdapConnectionSettings settings, ILogger<NovellLdapAuthenticator>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        _settings = settings;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        if (settings.CaCertificatePath.Length > 0)
        {
            _customRoots = [];
            _customRoots.ImportFromPemFile(settings.CaCertificatePath);
        }
    }

    /// <inheritdoc />
    public async Task<LdapOutcome> AuthenticateAsync(string loginId, string password, CancellationToken cancellationToken)
    {
        // 空のパスワードは検証せず失敗。LDAP によっては、DN 指定の空パスワードのバインドを匿名の成功として扱う。
        if (string.IsNullOrEmpty(loginId) || loginId.Any(char.IsControl) || string.IsNullOrEmpty(password))
        {
            return LdapOutcome.Failed;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_settings.Timeout);
        var token = timeout.Token;
        var step = "接続";
        try
        {
            // Novell の応答待ちは同期で、取り消しを受け取らない。応答しないサーバーで呼び出し側が止まらないよう、別のスレッドで実行して時間の上限で打ち切る。
            return await Task.Run(VerifyAsync, token).WaitAsync(token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // 例外のメッセージには接続先などが含まれ得るため、種類と段階だけを記録する（入力・パスワードは含まれない）。
            _logger.LogWarning("LDAP を検証できませんでした（段階 {Step}、{Kind}）。接続先・TLS 証明書・検索用アカウント・検索の基点を確認してください。",
                step, ex is LdapException le ? $"LDAP 結果コード {le.ResultCode}" : ex.GetType().Name);
            return LdapOutcome.Unavailable;
        }

        async Task<LdapOutcome> VerifyAsync()
        {
            var connectionOptions = new LdapConnectionOptions()
                .ConfigureSslProtocols(SslProtocols.Tls12 | SslProtocols.Tls13)
                .ConfigureRemoteCertificateValidationCallback((_, certificate, chain, errors) =>
                    LdapCertificateValidation.Validate(certificate, chain, errors, _customRoots));
            var implicitTls = _settings.Security == LdapTransportSecurity.Ldaps;
            if (implicitTls)
            {
                connectionOptions.UseSsl();
            }

            // Novell の応答待ちは取り消しを受け取らないため、要求ごとの時間の上限も設定する（応答しないサーバーで止まらないようにする）。
            var milliseconds = Math.Max(1, (int)_settings.Timeout.TotalMilliseconds);
            using var connection = new LdapConnection(connectionOptions) { ConnectionTimeout = milliseconds };
            connection.Constraints = new LdapConstraints { TimeLimit = milliseconds };
            await connection.ConnectAsync(_settings.Host, _settings.Port, token).ConfigureAwait(false);
            if (!implicitTls)
            {
                step = "StartTLS";
                await connection.StartTlsAsync(token).ConfigureAwait(false);
            }

            step = "検索用アカウントのバインド";
            if (_settings.SearchUserDn.Length > 0)
            {
                await connection.BindAsync(LdapConnection.LdapV3, _settings.SearchUserDn, _settings.SearchUserPassword, token).ConfigureAwait(false);
            }

            step = "検索";
            // DN だけを取り、属性は取らない。一意でないときの曖昧な認証を避けるため 2 件まで。
            var constraints = new LdapSearchConstraints { MaxResults = 2, TimeLimit = milliseconds };
            var results = await connection.SearchAsync(_settings.BaseDn, LdapConnection.ScopeSub, LdapFilter.Build(_settings, loginId),
                ["1.1"], false, constraints, token).ConfigureAwait(false);
            var dns = new List<string>();
            var references = 0;
            try
            {
                while (await results.HasMoreAsync(token).ConfigureAwait(false))
                {
                    try
                    {
                        dns.Add((await results.NextAsync(token).ConfigureAwait(false)).Dn);
                    }
                    catch (LdapReferralException)
                    {
                        // 参照（referral）はたどらず読み飛ばす。Active Directory のドメインのルートから検索すると返る。
                        references++;
                    }
                }
            }
            catch (LdapException ex) when (ex.ResultCode == LdapException.SizeLimitExceeded)
            {
                dns.Add("");
                dns.Add("");
            }

            if (dns.Count != 1 || string.IsNullOrEmpty(dns[0]))
            {
                _logger.LogInformation("LDAP の検索で 1 件に特定できませんでした（{Count} 件。たどらなかった参照 {References} 件）。", dns.Count, references);
                return LdapOutcome.Failed;
            }

            step = "利用者のバインド";
            try
            {
                await connection.BindAsync(LdapConnection.LdapV3, dns[0], password, token).ConfigureAwait(false);
            }
            catch (LdapException ex) when (ex.ResultCode is LdapException.InvalidCredentials or LdapException.InappropriateAuthentication
                or LdapException.InvalidDnSyntax or LdapException.NoSuchObject or LdapException.UnwillingToPerform)
            {
                _logger.LogInformation("LDAP の利用者のバインドに失敗しました（結果コード {ResultCode}）。", ex.ResultCode);
                return LdapOutcome.Failed;
            }

            return LdapOutcome.Authenticated;
        }
    }
}
