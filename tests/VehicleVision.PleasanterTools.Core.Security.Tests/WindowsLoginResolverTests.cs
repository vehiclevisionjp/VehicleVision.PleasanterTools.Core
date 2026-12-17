namespace VehicleVision.PleasanterTools.Core.Security.Tests;

public sealed class WindowsLoginResolverTests
{
    private static WindowsLoginIdentity Id(string? name, string? type = "Negotiate", bool auth = true,
        bool anon = false, bool guest = false) => new(auth, type, name, anon, guest);

    private static readonly WindowsLoginOptions Default = new();

    [Fact]
    public void 認証されていなければ拒否する()
    {
        Assert.Equal("windows_not_authenticated", WindowsLoginResolver.Resolve(Id("D\\a", auth: false), Default).Reason);
        Assert.Equal("windows_not_authenticated", WindowsLoginResolver.Resolve(null, Default).Reason);
    }

    [Theory]
    [InlineData("Negotiate", true)]
    [InlineData("kerberos", true)]
    [InlineData("NTLM", true)]
    [InlineData("ntlm", true)]
    [InlineData("Basic", false)]
    [InlineData("Digest", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void 信頼する認証方式だけを受け付ける(string? type, bool ok)
    {
        var r = WindowsLoginResolver.Resolve(Id("D\\a", type), Default);
        Assert.Equal(ok, r.Succeeded);
        Assert.Equal(ok ? null : "windows_auth_type_not_allowed", r.Reason);
    }

    [Fact]
    public void 信頼する認証方式は差し替えられる()
    {
        var o = new WindowsLoginOptions { TrustedAuthenticationTypes = ["Custom"] };
        Assert.True(WindowsLoginResolver.Resolve(Id("D\\a", "custom"), o).Succeeded);
        Assert.False(WindowsLoginResolver.Resolve(Id("D\\a"), o).Succeeded);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void 匿名とゲストは拒否する(bool anon, bool guest)
    {
        Assert.Equal("windows_anonymous", WindowsLoginResolver.Resolve(Id("D\\a", anon: anon, guest: guest), Default).Reason);
    }

    [Fact]
    public void 認証方式の判定は匿名の判定より先()
    {
        Assert.Equal("windows_auth_type_not_allowed",
            WindowsLoginResolver.Resolve(Id("D\\a", "Basic", anon: true), Default).Reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("D\\")]
    [InlineData("D\\a\u0000b")]
    [InlineData("D\\a\nb")]
    [InlineData("D\\a\tb")]
    public void 名前が空か不正なら拒否する(string? name)
    {
        Assert.Equal("windows_name_empty", WindowsLoginResolver.Resolve(Id(name), Default).Reason);
    }

    [Theory]
    [InlineData(512, true)]
    [InlineData(513, false)]
    public void 名前の長さは512文字まで(int length, bool ok)
    {
        var name = "D\\" + new string('a', length - 2);
        var r = WindowsLoginResolver.Resolve(Id(name), Default);
        Assert.Equal(ok, r.Succeeded);
        Assert.Equal(ok ? null : "windows_name_empty", r.Reason);
    }

    [Theory]
    [InlineData("CORP\\alice", WindowsLoginIdFormat.Exact, "CORP\\alice")]
    [InlineData("CORP\\alice", WindowsLoginIdFormat.AccountName, "alice")]
    [InlineData("alice", WindowsLoginIdFormat.Exact, "alice")]
    [InlineData("alice", WindowsLoginIdFormat.AccountName, "alice")]
    [InlineData("\\alice", WindowsLoginIdFormat.Exact, "\\alice")]
    [InlineData("\\alice", WindowsLoginIdFormat.AccountName, "alice")]
    [InlineData("CORP\\a\\b", WindowsLoginIdFormat.AccountName, "a\\b")]
    public void 変換規則に従ってログイン名を返す(string name, WindowsLoginIdFormat format, string expected)
    {
        var r = WindowsLoginResolver.Resolve(Id(name), new WindowsLoginOptions { LoginIdFormat = format });
        Assert.True(r.Succeeded);
        Assert.Equal(expected, r.LoginId);
        Assert.Null(r.Reason);
    }

    [Theory]
    [InlineData("CORP\\alice", true)]
    [InlineData("corp\\alice", true)]
    [InlineData("OTHER\\alice", false)]
    [InlineData("CORP2\\alice", false)]
    [InlineData("alice", false)]
    [InlineData("\\alice", false)]
    public void 許可ドメインは大文字小文字を区別せず完全一致で見る(string name, bool ok)
    {
        var o = new WindowsLoginOptions { AllowedDomains = ["Corp", "Sub"] };
        var r = WindowsLoginResolver.Resolve(Id(name), o);
        Assert.Equal(ok, r.Succeeded);
        Assert.Equal(ok ? null : "windows_domain_not_allowed", r.Reason);
    }

    [Fact]
    public void ドメインの規則は名前の検査の後()
    {
        var o = new WindowsLoginOptions { AllowedDomains = ["CORP"] };
        Assert.Equal("windows_name_empty", WindowsLoginResolver.Resolve(Id("OTHER\\"), o).Reason);
    }

    [Fact]
    public void 理由に名前を含めない()
    {
        var o = new WindowsLoginOptions { AllowedDomains = ["CORP"] };
        var r = WindowsLoginResolver.Resolve(Id("SECRETDOM\\secretuser"), o);
        Assert.DoesNotContain("secret", r.Reason, StringComparison.OrdinalIgnoreCase);
    }
}
