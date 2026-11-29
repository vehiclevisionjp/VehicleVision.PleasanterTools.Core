using System.Text;

namespace VehicleVision.PleasanterTools.Core.Web.Tests;

/// <summary>
/// <c>*_FILE</c> の秘密ファイルの読み取りの契約（Issue #142 の案 A）。
/// 置換前の AtomFeed（A）・CalendarFeed（C）・IdentityProvider（IdP）・Questionnaire（Q）の差を、
/// 「どれに揃えたか」が分かる形で固定する。
/// </summary>
public sealed class SecretFilesTests : IDisposable
{
    private const string Prefix = "APPX_";

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "secretfiles-" + Guid.NewGuid().ToString("N"));

    public SecretFilesTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private string Write(string content, string name = "secret")
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    private static IReadOnlyDictionary<string, string?> Read(
        IEnumerable<KeyValuePair<string, string?>> environment, Func<string, bool>? isTarget = null) =>
        SecretFiles.Read(environment, Prefix, isTarget);

    private static KeyValuePair<string, string?>[] Env(params (string Name, string? Value)[] items) =>
        [.. items.Select(i => new KeyValuePair<string, string?>(i.Name, i.Value))];

    private static string Fail(Action action) =>
        Assert.Throws<InvalidOperationException>(action).Message;

    [Fact]
    public void ファイルの中身を設定名で返す()
    {
        var path = Write("s3cret");

        var values = Read(Env(("APPX_KEY_FILE", path)));

        var item = Assert.Single(values);
        Assert.Equal("APPX_KEY", item.Key);
        Assert.Equal("s3cret", item.Value);
    }

    [Theory]
    [InlineData("v\n", "v")]
    [InlineData("v\r\n", "v")]
    public void 末尾の改行は_LF_か_CRLF_を_1_個だけ落とす(string content, string expected)
    {
        var values = Read(Env(("APPX_KEY_FILE", Write(content))));

        Assert.Equal(expected, values["APPX_KEY"]);
    }

    [Theory]
    [InlineData("v\n\n", "v\n")]
    [InlineData("v\r\n\r\n", "v\r\n")]
    [InlineData("v\r", "v\r")]
    [InlineData("v\n\r", "v\n\r")]
    public void 改行を全部は落とさない_C_の旧挙動とは違う(string content, string expected)
    {
        // C は TrimEnd('\r', '\n') で全部落としていた。A・IdP・Q は 1 個だけ。後者に揃えた
        var values = Read(Env(("APPX_KEY_FILE", Write(content))));

        Assert.Equal(expected, values["APPX_KEY"]);
    }

    [Fact]
    public void 複数行の中身は途中の改行を残す()
    {
        const string pem = "-----BEGIN CERTIFICATE-----\nAAAA\nBBBB\n-----END CERTIFICATE-----";

        var values = Read(Env(("APPX_KEY_FILE", Write(pem + "\n"))));

        Assert.Equal(pem, values["APPX_KEY"]);
    }

    [Fact]
    public void 前後の空白は落とさない()
    {
        var values = Read(Env(("APPX_KEY_FILE", Write("  v  \n"))));

        Assert.Equal("  v  ", values["APPX_KEY"]);
    }

    [Fact]
    public void BOM_は値に含めない()
    {
        var path = Path.Combine(_directory, "bom");
        File.WriteAllText(path, "v\n", new UTF8Encoding(true));

        Assert.Equal("v", Read(Env(("APPX_KEY_FILE", path)))["APPX_KEY"]);
    }

    [Theory]
    [InlineData("relative.txt")]
    [InlineData("./relative.txt")]
    [InlineData("../relative.txt")]
    [InlineData("sub/relative.txt")]
    public void 相対パスは拒否する_C_の旧挙動とは違う(string path)
    {
        // C は相対パスも受理していた。A・IdP・Q は拒否。後者に揃えた（相対パスは起動した場所で指す先が変わる）
        var message = Fail(() => Read(Env(("APPX_KEY_FILE", path))));

        Assert.Contains("APPX_KEY_FILE", message);
        Assert.Contains("絶対パス", message);
    }

    [Fact]
    public void 相対パスのファイルが実在しても拒否する()
    {
        var name = "rel-" + Guid.NewGuid().ToString("N");
        var full = Path.Combine(Directory.GetCurrentDirectory(), name);
        File.WriteAllText(full, "v");
        try
        {
            Assert.Contains("絶対パス", Fail(() => Read(Env(("APPX_KEY_FILE", name)))));
        }
        finally
        {
            File.Delete(full);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void ファイル指定が空か空白なら指定なしとして無視する(string? path)
    {
        // A・IdP（空）・C は無視。Q は絶対パスでないとして拒否していた。無視へ揃えた
        Assert.Empty(Read(Env(("APPX_KEY_FILE", path))));
    }

    [Fact]
    public void 直接の値と同時に指定すれば拒否する()
    {
        var path = Write("v");

        var message = Fail(() => Read(Env(("APPX_KEY", "direct"), ("APPX_KEY_FILE", path))));

        Assert.Contains("APPX_KEY", message);
        Assert.Contains("同時に指定できません", message);
        Assert.DoesNotContain("direct", message);
    }

    [Fact]
    public void 直接の値が空文字でも同時指定として拒否する_C_と_IdP_の旧挙動とは違う()
    {
        // A・Q は拒否、C・IdP は「空ならなし」。拒否へ揃えた
        var path = Write("v");

        Assert.Contains("同時に指定できません", Fail(() => Read(Env(("APPX_KEY", ""), ("APPX_KEY_FILE", path)))));
    }

    [Fact]
    public void 直接の値が未設定_null_なら同時指定ではない()
    {
        var values = Read(Env(("APPX_KEY", null), ("APPX_KEY_FILE", Write("v"))));

        Assert.Equal("v", values["APPX_KEY"]);
    }

    [Fact]
    public void ファイル指定が空なら直接の値があっても衝突しない()
    {
        Assert.Empty(Read(Env(("APPX_KEY", "direct"), ("APPX_KEY_FILE", ""))));
    }

    [Fact]
    public void 名前の大文字小文字を区別しない()
    {
        var path = Write("v");

        var values = Read(Env(("appx_key_file", path)));

        Assert.Equal("v", values["APPX_KEY"]);
        Assert.Contains("同時に指定できません", Fail(() => Read(Env(("APPX_KEY", "d"), ("appx_key_file", path)))));
    }

    [Fact]
    public void 接頭辞に一致しない名前は読まない()
    {
        var values = Read(Env(("OTHER_KEY_FILE", "relative-and-bad"), ("APPX", "x"), ("KEY_FILE", "bad")));

        Assert.Empty(values);
    }

    [Fact]
    public void 接頭辞と接尾辞だけの名前は対象にしない()
    {
        Assert.Empty(Read(Env(("APPX__FILE", "bad"), ("APPX_FILE", "bad"))));
        Assert.Equal("v", Read(Env(("APPX_K_FILE", Write("v"))))["APPX_K"]);
    }

    [Fact]
    public void 接頭辞に一致すれば任意の設定名を読む_A_と_Q_と_IdP_の挙動()
    {
        var values = Read(Env(
            ("APPX_ANYTHING_AT_ALL_FILE", Write("a", "a")),
            ("APPX_SECOND_FILE", Write("b", "b"))));

        Assert.Equal("a", values["APPX_ANYTHING_AT_ALL"]);
        Assert.Equal("b", values["APPX_SECOND"]);
    }

    [Fact]
    public void 対象の判定を渡せば既知の名前だけを読む_C_の挙動()
    {
        var known = new HashSet<string>(["APPX_KNOWN"], StringComparer.Ordinal);
        var values = Read(
            Env(("APPX_KNOWN_FILE", Write("a", "a")), ("APPX_UNKNOWN_FILE", "relative-and-bad")),
            known.Contains);

        var item = Assert.Single(values);
        Assert.Equal("APPX_KNOWN", item.Key);
        Assert.Equal("a", item.Value);
    }

    [Fact]
    public void 対象の判定には_FILE_を除いた設定名が渡る()
    {
        var seen = new List<string>();

        Read(Env(("APPX_KEY_FILE", Write("v"))), s =>
        {
            seen.Add(s);
            return true;
        });

        Assert.Equal(["APPX_KEY"], seen);
    }

    [Fact]
    public void 上限ちょうどは受け上限を超えれば拒否する()
    {
        var atLimit = Write(new string('a', SecretFiles.MaximumFileSizeBytes), "limit");
        var over = Write(new string('a', SecretFiles.MaximumFileSizeBytes + 1), "over");

        Assert.Equal(SecretFiles.MaximumFileSizeBytes, Read(Env(("APPX_KEY_FILE", atLimit)))["APPX_KEY"]!.Length);
        var message = Fail(() => Read(Env(("APPX_KEY_FILE", over))));
        Assert.Contains("大きすぎます", message);
        Assert.Contains("64 KiB", message);
        Assert.Contains(over, message);
    }

    [Fact]
    public void 上限は改行を落とす前のバイト数で測る()
    {
        // 末尾に改行があって上限を超えるなら、改行を落とせば上限以内でも拒否（A・IdP・Q と同じ）
        var path = Write(new string('a', SecretFiles.MaximumFileSizeBytes) + "\n");

        Assert.Contains("大きすぎます", Fail(() => Read(Env(("APPX_KEY_FILE", path)))));
    }

    [Fact]
    public void 上限は文字数ではなくバイト数で測る()
    {
        // 「あ」は UTF-8 で 3 バイト。21846 文字 = 65538 バイト
        var path = Write(new string('あ', 21846));

        Assert.Contains("大きすぎます", Fail(() => Read(Env(("APPX_KEY_FILE", path)))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void 空のファイルは起動時に拒否する(string content)
    {
        var path = Write(content);

        var message = Fail(() => Read(Env(("APPX_KEY_FILE", path))));

        Assert.Contains("空です", message);
        Assert.Contains(path, message);
    }

    [Fact]
    public void 改行を落とした後に残る改行だけのファイルは空ではない()
    {
        // "\n\n" → "\n"（1 個だけ落とす）。空とは扱わない（A・IdP・Q と同じ）
        Assert.Equal("\n", Read(Env(("APPX_KEY_FILE", Write("\n\n"))))["APPX_KEY"]);
    }

    [Fact]
    public void 空白だけのファイルは空ではない()
    {
        Assert.Equal("  ", Read(Env(("APPX_KEY_FILE", Write("  "))))["APPX_KEY"]);
    }

    [Fact]
    public void ファイルが無ければ拒否してパスを示す()
    {
        var path = Path.Combine(_directory, "missing");

        var message = Fail(() => Read(Env(("APPX_KEY_FILE", path))));

        Assert.Contains("見つかりません", message);
        Assert.Contains(path, message);
    }

    [Fact]
    public void ディレクトリを指していれば拒否する()
    {
        var message = Fail(() => Read(Env(("APPX_KEY_FILE", _directory))));

        Assert.Contains("見つかりません", message);
    }

    [Fact]
    public void 値は例外のメッセージへ出さない()
    {
        const string secret = "TOP-SECRET-VALUE";
        var path = Write(secret + new string('x', SecretFiles.MaximumFileSizeBytes));

        var message = Fail(() => Read(Env(("APPX_KEY_FILE", path))));

        Assert.DoesNotContain(secret, message);
    }

    [Fact]
    public void 複数の設定を同時に読む()
    {
        var values = Read(Env(
            ("APPX_A_FILE", Write("1", "a")),
            ("APPX_B_FILE", Write("2", "b")),
            ("APPX_C", "direct")));

        Assert.Equal(2, values.Count);
        Assert.Equal("1", values["APPX_A"]);
        Assert.Equal("2", values["APPX_B"]);
    }

    [Fact]
    public void 環境変数から読む()
    {
        const string name = "VVPT_SECRETFILES_TEST_ENV";
        var path = Write("from-env\n");
        Environment.SetEnvironmentVariable(name + "_FILE", path);
        try
        {
            var values = SecretFiles.ReadEnvironment("VVPT_SECRETFILES_TEST_");

            Assert.Equal("from-env", values[name]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name + "_FILE", null);
        }
    }

    [Fact]
    public void 引数の検査()
    {
        Assert.Throws<ArgumentNullException>(() => SecretFiles.Read(null!, Prefix));
        Assert.Throws<ArgumentNullException>(() => SecretFiles.Read([], null!));
        Assert.Throws<ArgumentException>(() => SecretFiles.Read([], ""));
    }
}
