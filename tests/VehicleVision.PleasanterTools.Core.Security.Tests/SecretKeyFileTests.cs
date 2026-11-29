using System.Text.Json;

namespace VehicleVision.PleasanterTools.Core.Security.Tests;

public sealed class SecretKeyFileTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "vvpt-secretkey-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private string PathOf(string name = "Security.local.json") => Path.Combine(directory, name);

    [Fact]
    public void 無いフォルダごと作り鍵を読み戻せる()
    {
        var key = SecretProtector.GenerateKey();
        var path = Path.Combine(directory, "nested", "Security.local.json");

        SecretKeyFile.Write(path, key);

        Assert.Equal(key, SecretKeyFile.Read(path));
        Assert.Equal(key, JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("SecretKey").GetString());
    }

    [Fact]
    public void 書いたあとに一時ファイルが残らない()
    {
        SecretKeyFile.Write(PathOf(), SecretProtector.GenerateKey());

        Assert.Equal([PathOf()], Directory.GetFiles(directory));
    }

    [Fact]
    public void 文字コードはBOMなしのUTF8で日本語を逐語で残す()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(PathOf(), "{ \"Name\": \"日本語\" }");

        SecretKeyFile.Write(PathOf(), SecretProtector.GenerateKey());

        var bytes = File.ReadAllBytes(PathOf());
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Contains("日本語", File.ReadAllText(PathOf()), StringComparison.Ordinal);
    }

    [Fact]
    public void 既存のファイルへは他のプロパティを残して足す()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(PathOf(), "{ // コメント\n \"Other\": 5, \"Nested\": { \"A\": true },\n}");
        var key = SecretProtector.GenerateKey();

        SecretKeyFile.Write(PathOf(), key);

        var root = JsonDocument.Parse(File.ReadAllText(PathOf())).RootElement;
        Assert.Equal(key, root.GetProperty("SecretKey").GetString());
        Assert.Equal(5, root.GetProperty("Other").GetInt32());
        Assert.True(root.GetProperty("Nested").GetProperty("A").GetBoolean());
    }

    [Fact]
    public void 空のファイルや空文字の鍵は無いものとして書ける()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(PathOf(), "  ");
        SecretKeyFile.Write(PathOf(), SecretProtector.GenerateKey());

        File.WriteAllText(PathOf("b.json"), "{ \"SecretKey\": \"\" }");
        var key = SecretProtector.GenerateKey();
        SecretKeyFile.Write(PathOf("b.json"), key);

        Assert.Equal(key, SecretKeyFile.Read(PathOf("b.json")));
    }

    [Fact]
    public void 既存の鍵は上書きせずファイルも変えない()
    {
        var first = SecretProtector.GenerateKey();
        SecretKeyFile.Write(PathOf(), first);
        var before = File.ReadAllBytes(PathOf());

        var exception = Assert.Throws<SecretKeyAlreadyExistsException>(
            () => SecretKeyFile.Write(PathOf(), SecretProtector.GenerateKey()));

        Assert.Equal(Path.GetFullPath(PathOf()), exception.Path);
        Assert.Equal(before, File.ReadAllBytes(PathOf()));
        Assert.DoesNotContain(first, exception.Message, StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(directory));
    }

    [Fact]
    public void CreateNewは既存のファイルを他の設定だけでも上書きしない()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(PathOf(), "{ \"Other\": 1 }");

        Assert.Throws<SecretKeyAlreadyExistsException>(
            () => SecretKeyFile.Write(PathOf(), SecretProtector.GenerateKey(), mode: SecretKeyFileMode.CreateNew));

        Assert.Equal("{ \"Other\": 1 }", File.ReadAllText(PathOf()));
    }

    [Fact]
    public void プロパティ名は引数で変えられる()
    {
        var key = SecretProtector.GenerateKey();

        SecretKeyFile.Write(PathOf(), key, "MyKey");

        Assert.Equal(key, SecretKeyFile.Read(PathOf(), "MyKey"));
        Assert.Null(SecretKeyFile.Read(PathOf()));
    }

    [Fact]
    public void 読めないJSONや鍵が文字列でないファイルは触らず例外にする()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(PathOf(), "{ broken");
        Assert.ThrowsAny<JsonException>(() => SecretKeyFile.Write(PathOf(), SecretProtector.GenerateKey()));
        Assert.Equal("{ broken", File.ReadAllText(PathOf()));

        File.WriteAllText(PathOf("n.json"), "{ \"SecretKey\": 12 }");
        Assert.Throws<JsonException>(() => SecretKeyFile.Read(PathOf("n.json")));
        Assert.Throws<JsonException>(() => SecretKeyFile.Write(PathOf("n.json"), SecretProtector.GenerateKey()));

        File.WriteAllText(PathOf("a.json"), "[1]");
        Assert.Throws<JsonException>(() => SecretKeyFile.Read(PathOf("a.json")));
    }

    [Fact]
    public void 鍵が32バイトのBase64でなければ何も書かない()
    {
        Assert.Throws<ArgumentException>(() => SecretKeyFile.Write(PathOf(), "not-base64!"));
        Assert.Throws<ArgumentException>(() => SecretKeyFile.Write(PathOf(), Convert.ToBase64String(new byte[16])));

        Assert.False(File.Exists(PathOf()));
    }

    [Fact]
    public void Removeは鍵だけを消して他を残す()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(PathOf(), "{ \"Other\": 1 }");
        SecretKeyFile.Write(PathOf(), SecretProtector.GenerateKey());

        Assert.True(SecretKeyFile.Remove(PathOf()));

        Assert.Null(SecretKeyFile.Read(PathOf()));
        Assert.Equal(1, JsonDocument.Parse(File.ReadAllText(PathOf())).RootElement.GetProperty("Other").GetInt32());
        Assert.False(SecretKeyFile.Remove(PathOf()));
        Assert.False(SecretKeyFile.Remove(PathOf("none.json")));
    }

    [Fact]
    public void 開けないファイルは変えず一時ファイルも残さない()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(PathOf(), "{ \"Other\": 1 }");
        using var locked = new FileStream(PathOf(), FileMode.Open, FileAccess.Read, FileShare.None);

        // どちらの OS も、開いて独占されたファイルは読めず（Linux は FileShare.None を助言ロックにする）IOException になる
        Assert.ThrowsAny<IOException>(() => SecretKeyFile.Remove(PathOf()));
        Assert.Single(Directory.GetFiles(directory));
    }

    [Fact]
    public async Task 同時に作ろうとしても勝つのは1つで残りは上書きしない()
    {
        var keys = Enumerable.Range(0, 8).Select(_ => SecretProtector.GenerateKey()).ToArray();
        var results = await Task.WhenAll(keys.Select(key => Task.Run(() =>
        {
            try
            {
                SecretKeyFile.Write(PathOf(), key, mode: SecretKeyFileMode.CreateNew);
                return true;
            }
            catch (SecretKeyAlreadyExistsException)
            {
                return false;
            }
        })));

        Assert.Single(results, true);
        var winner = keys[Array.IndexOf(results, true)];
        Assert.Equal(winner, SecretKeyFile.Read(PathOf()));
        Assert.Single(Directory.GetFiles(directory));
    }

    [Fact]
    public void 作ったファイルは所有者だけが読み書きできる_Unixのみ()
    {
        if (OperatingSystem.IsWindows())
        {
            // Windows の .NET には、ファイルの作成時に権限を指定する API が無い（UnixFileMode は Unix 専用）。
            // 親フォルダの ACL を引き継ぐ。Linux の CI（ubuntu）で検証する。
            return;
        }

        SecretKeyFile.Write(PathOf(), SecretProtector.GenerateKey());
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(PathOf()));

        // 緩い権限の既存ファイルへ足しても、置き換え後は 0600 になる
        File.WriteAllText(PathOf("loose.json"), "{ \"Other\": 1 }");
        File.SetUnixFileMode(PathOf("loose.json"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        SecretKeyFile.Write(PathOf("loose.json"), SecretProtector.GenerateKey());
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(PathOf("loose.json")));
    }
}
