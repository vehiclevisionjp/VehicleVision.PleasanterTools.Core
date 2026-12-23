using System.Text;
using VehicleVision.PleasanterTools.Core.Security;

namespace VehicleVision.PleasanterTools.Core.Security.Tests;

public sealed class TotpCodeTests
{
    // RFC 6238 付録 B の SHA-1 の鍵（"12345678901234567890"）と、その Base32 表現。
    private static readonly byte[] Key = Encoding.ASCII.GetBytes("12345678901234567890");
    private const string Secret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    [Theory]
    // RFC 6238 付録 B の 8 桁の値の下 6 桁。
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void Rfc6238の試験値と一致する(long unixSeconds, string expected)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        Assert.Equal(expected, TotpCode.Compute(Key, TotpCode.TimeStepOf(now)));
        Assert.Equal(TotpCode.TimeStepOf(now), TotpCode.FindTimeStep(Key, expected, now, 0));
    }

    [Theory]
    [InlineData(-2, 1, false)]
    [InlineData(-1, 1, true)]
    [InlineData(1, 1, true)]
    [InlineData(2, 1, false)]
    [InlineData(1, 0, false)]
    [InlineData(2, 2, true)]
    public void 許容幅の内側だけを通す(int offset, int drift, bool accepted)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1234567890);
        var step = TotpCode.TimeStepOf(now) + offset;
        Assert.Equal(accepted ? step : null, TotpCode.FindTimeStep(Key, TotpCode.Compute(Key, step), now, drift));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    [InlineData("１２３４５６")]
    [InlineData(" 05924")]
    public void 数字6桁でないコードは通さない(string? code)
        => Assert.Null(TotpCode.FindTimeStep(Key, code, DateTimeOffset.FromUnixTimeSeconds(59)));

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void 範囲外の許容幅は例外にする(int drift)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TotpCode.FindTimeStep(Key, "000000", DateTimeOffset.UnixEpoch, drift));
        Assert.Throws<ArgumentOutOfRangeException>(() => TotpCode.AcceptanceEnd(1, drift));
    }

    [Theory]
    [InlineData(Secret)]
    [InlineData("gezdgnbvgy3tqojqgezdgnbvgy3tqojq")]
    [InlineData(" GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ==== ")]
    public void 秘密を読める(string secret) => Assert.Equal(Key, TotpCode.DecodeSecret(secret));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("====")]
    [InlineData("GEZDGNBVGY3TQOJ1")]
    [InlineData("GEZDGNBVGY3TQOJQ0")]
    [InlineData("GEZDGNBVGY3TQOJQG")]
    [InlineData("GEZDGNBVGY3TQOı")]
    [InlineData("GEZDGNBVGY3TQOI")]
    public void 不正な秘密と短い秘密は読まない(string? secret) => Assert.Null(TotpCode.DecodeSecret(secret));

    [Fact]
    public void 秘密の長さの境界()
    {
        Assert.Equal(TotpCode.MinSecretBytes, TotpCode.DecodeSecret(new string('A', 16))?.Length);
        Assert.Equal(TotpCode.MaxSecretBytes, TotpCode.DecodeSecret(new string('A', 256))?.Length);
        Assert.Null(TotpCode.DecodeSecret(new string('A', 258)));
        Assert.Null(TotpCode.DecodeSecret(new string('A', 10_000)));
    }

    [Fact]
    public void 受付の終わりは許容幅の次の枠の始まり()
    {
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(360), TotpCode.AcceptanceEnd(10, 1));
        var code = TotpCode.Compute(Key, 10);
        Assert.NotNull(TotpCode.FindTimeStep(Key, code, DateTimeOffset.FromUnixTimeSeconds(359), 1));
        Assert.Null(TotpCode.FindTimeStep(Key, code, DateTimeOffset.FromUnixTimeSeconds(360), 1));
    }
}
