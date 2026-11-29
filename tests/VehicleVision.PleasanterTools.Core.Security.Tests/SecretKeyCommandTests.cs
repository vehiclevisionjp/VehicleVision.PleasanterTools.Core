namespace VehicleVision.PleasanterTools.Core.Security.Tests;

public sealed class SecretKeyCommandTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "vvpt-secretcmd-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void 出力先なしは鍵を1行で標準出力へ出す()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        Assert.True(SecretKeyCommand.Run(null, output, error));

        var line = output.ToString().TrimEnd();
        Assert.Equal(32, SecretProtector.DecodeKey(line).Length);
        Assert.Equal("", error.ToString());
    }

    [Fact]
    public void ファイルへ保存したとき鍵を画面へ出さない()
    {
        var path = Path.Combine(directory, "Security.local.json");
        var output = new StringWriter();

        Assert.True(SecretKeyCommand.Run(path, output, new StringWriter()));

        var key = SecretKeyFile.Read(path)!;
        Assert.DoesNotContain(key, output.ToString(), StringComparison.Ordinal);
        Assert.Contains("saved", output.ToString(), StringComparison.Ordinal);
        Assert.All(output.ToString(), c => Assert.True(c < 128));
    }

    [Fact]
    public void すでにあるファイルは失敗として英語で伝え上書きしない()
    {
        var path = Path.Combine(directory, "Security.local.json");
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, "{ \"Other\": 1 }");
        var error = new StringWriter();

        Assert.False(SecretKeyCommand.Run(path, new StringWriter(), error));

        Assert.Contains("already exists", error.ToString(), StringComparison.Ordinal);
        Assert.Equal("{ \"Other\": 1 }", File.ReadAllText(path));
    }

    [Fact]
    public void AddToExistingでは他の設定へ足し鍵があれば失敗する()
    {
        var path = Path.Combine(directory, "Security.local.json");
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, "{ \"Other\": 1 }");

        Assert.True(SecretKeyCommand.Run(path, new StringWriter(), new StringWriter(), mode: SecretKeyFileMode.AddToExisting));
        Assert.NotNull(SecretKeyFile.Read(path));

        var error = new StringWriter();
        Assert.False(SecretKeyCommand.Run(path, new StringWriter(), error, mode: SecretKeyFileMode.AddToExisting));
        Assert.Contains("already has", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void 書けないパスは失敗として英語で伝える()
    {
        Directory.CreateDirectory(directory);
        var error = new StringWriter();

        // フォルダを指すパスは書けない
        Assert.False(SecretKeyCommand.Run(directory, new StringWriter(), error));

        Assert.NotEqual("", error.ToString());
        Assert.All(error.ToString(), c => Assert.True(c < 128));
    }
}
