namespace VehicleVision.PleasanterTools.Core.Web.Tests;

/// <summary>再認証の証拠が、ToString でパスワードとパスキーの応答を漏らさないことの試験。</summary>
public sealed class PasskeyReauthenticationTests
{
    [Fact]
    public void ToString_値があるときは中身を出さず伏せ字にする()
    {
        var text = new PasskeyReauthentication("secret-password-value", "{\"assertion\":\"secret-assertion-value\"}").ToString();

        Assert.DoesNotContain("secret-password-value", text);
        Assert.DoesNotContain("secret-assertion-value", text);
        Assert.Contains("Password = ***", text);
        Assert.Contains("AssertionJson = ***", text);
    }

    [Fact]
    public void ToString_nullのときはnullと示す()
    {
        var text = new PasskeyReauthentication().ToString();

        Assert.Contains("Password = <null>", text);
        Assert.Contains("AssertionJson = <null>", text);
    }

    [Fact]
    public void ToString_ExternallyVerifiedの値は出す()
    {
        Assert.Contains("ExternallyVerified = True", new PasskeyReauthentication(ExternallyVerified: true).ToString());
        Assert.Contains("ExternallyVerified = False", new PasskeyReauthentication().ToString());
    }
}
