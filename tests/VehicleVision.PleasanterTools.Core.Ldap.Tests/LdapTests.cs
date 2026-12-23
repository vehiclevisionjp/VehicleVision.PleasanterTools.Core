using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace VehicleVision.PleasanterTools.Core.Ldap.Tests;

public sealed class LdapTests
{
    private static LdapConnectionSettings Settings(int port = 636, string host = "127.0.0.1", string baseDn = "dc=example,dc=test",
        string property = "uid", string pattern = "", string user = "", string password = "", int seconds = 5) => new()
        {
            Host = host,
            Port = port,
            BaseDn = baseDn,
            SearchProperty = property,
            SearchPattern = pattern,
            SearchUserDn = user,
            SearchUserPassword = password,
            Timeout = TimeSpan.FromSeconds(seconds),
        };

    [Theory]
    [InlineData("a*b", "a\\2ab")]
    [InlineData("(x)", "\\28x\\29")]
    [InlineData("dom\\user", "dom\\5cuser")]
    [InlineData("a\0", "a\\00")]
    public void フィルターの特殊文字をエスケープする(string value, string expected) => Assert.Equal(expected, LdapFilter.Escape(value));

    [Fact]
    public void フィルターは属性かパターンで組み立てる()
    {
        Assert.Equal("(uid=a\\2a)", LdapFilter.Build(Settings(), "a*"));
        Assert.Equal("(&(uid=a\\29)(x=1))", LdapFilter.Build(Settings(pattern: "(&(uid={loginId})(x=1))"), "a)"));
    }

    [Theory]
    [InlineData("ldaps://dc.example.test/dc=example,dc=test", 636, LdapTransportSecurity.Ldaps)]
    [InlineData("LDAP://dc.example.test/dc=example,dc=test", 389, LdapTransportSecurity.StartTls)]
    [InlineData("ldap://dc.example.test:1389/dc=example,dc=test", 1389, LdapTransportSecurity.StartTls)]
    public void 検索の基点の書式を解析する(string value, int port, LdapTransportSecurity security) =>
        Assert.Equal(new LdapSearchRoot("dc.example.test", port, security, "dc=example,dc=test"), LdapSearchRoot.TryParse(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://dc.example.test/")]
    [InlineData("ldaps://user:pass@dc.example.test/dc=x")]
    public void 形の違う検索の基点は受け付けない(string? value) => Assert.Null(LdapSearchRoot.TryParse(value));

    [Fact]
    public void 誤った設定は作成できず例外に値を含めない()
    {
        foreach (var settings in new[]
        {
            Settings(host: ""), Settings(port: 0), Settings(baseDn: " "), Settings(property: "uid)(x"),
            Settings(pattern: "(uid=x)"), Settings(user: "cn=secret-user"), Settings(seconds: 0),
        })
        {
            var error = Assert.Throws<ArgumentException>(() => new NovellLdapAuthenticator(settings));
            Assert.DoesNotContain("secret-user", error.Message);
        }
    }

    [Theory]
    [InlineData("", "x")]
    [InlineData("user", "")]
    [InlineData("us\ner", "x")]
    public async Task 空や制御文字の入力は接続せず失敗にする(string loginId, string password)
    {
        // 接続すれば Unavailable になるポート。Failed なら接続していない。
        var ldap = new NovellLdapAuthenticator(Settings(port: 1));
        Assert.Equal(LdapOutcome.Failed, await ldap.AuthenticateAsync(loginId, password, default));
    }

    [Fact]
    public async Task 接続できないときは検証できない扱いにし取り消しは例外にする()
    {
        var ldap = new NovellLdapAuthenticator(Settings(port: 1));
        Assert.Equal(LdapOutcome.Unavailable, await ldap.AuthenticateAsync("user", "x", default));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ldap.AuthenticateAsync("user", "x", canceled.Token));
    }

    [Theory]
    [InlineData(LdapTransportSecurity.StartTls)]
    [InlineData(LdapTransportSecurity.Ldaps)]
    public async Task 応答しないサーバーは時間の上限で検証できない扱いにする(LdapTransportSecurity security)
    {
        // 接続は受けるが何も返さないサーバー。
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var ldap = new NovellLdapAuthenticator(new LdapConnectionSettings
        {
            Host = "127.0.0.1",
            Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            Security = security,
            BaseDn = "dc=example,dc=test",
            Timeout = TimeSpan.FromSeconds(2),
        });
        var result = await ldap.AuthenticateAsync("user", "x", default).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(LdapOutcome.Unavailable, result);
    }

    [Fact]
    public void 証明書は指定したCAのときだけ追加で信頼しホスト名の不一致は許さない()
    {
        using var ca = CreateCa("CN=ca");
        using var other = CreateCa("CN=other");
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=leaf", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var leaf = request.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1), [1, 2, 3, 4]);
        var chainError = SslPolicyErrors.RemoteCertificateChainErrors;

        Assert.True(LdapCertificateValidation.Validate(leaf, null, SslPolicyErrors.None, null));
        Assert.True(LdapCertificateValidation.Validate(leaf, null, chainError, [ca]));
        Assert.False(LdapCertificateValidation.Validate(leaf, null, chainError, [other]));
        Assert.False(LdapCertificateValidation.Validate(leaf, null, chainError, null));
        Assert.False(LdapCertificateValidation.Validate(leaf, null, SslPolicyErrors.RemoteCertificateNameMismatch, [ca]));
        Assert.False(LdapCertificateValidation.Validate(null, null, chainError, [ca]));
    }

    private static X509Certificate2 CreateCa(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
    }
}
