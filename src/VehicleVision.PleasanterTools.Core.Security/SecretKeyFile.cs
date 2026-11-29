using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VehicleVision.PleasanterTools.Core.Security;

/// <summary>
/// 秘密の鍵を JSON の設定ファイル（<c>Security.local.json</c> など）へ安全に書く・読む・消す。BCL だけで動く。
/// </summary>
/// <remarks>
/// <para>
/// 持つのは<b>ファイルの扱いだけ</b>。鍵を作ってよいか（DB に管理者や署名鍵が無いか・自動生成を許すか）、
/// ファイルの名前と置き場、環境変数の名前はアプリが決め、引数で渡す。ここにアプリ名は無い。
/// </para>
/// <list type="bullet">
/// <item>
/// <description><b>原子的に書く。</b>同じフォルダの一時ファイルへ書いて同期し、置き換える（<see cref="File.Move(string, string, bool)"/>）。
/// 既存のファイルの更新は、途中で落ちても元のファイルが壊れない。
/// ファイルが無いときは、排他的な作成（<see cref="FileMode.CreateNew"/>）で直接作るので、同時に作ろうとした相手を上書きしない
/// （<see cref="File.Move(string, string, bool)"/> の <c>overwrite: false</c> は Unix では同時に両方が成功するため使わない）。
/// 書き込みの途中で失敗したら、作ったファイルを消す。</description>
/// </item>
/// <item>
/// <description><b>権限。</b>Linux・macOS では、一時ファイルを<b>作る時点で</b>所有者だけが読み書きできる（0600）ようにする。
/// 作ってから権限を絞る間の、他のユーザーに読まれる窓が無い。Windows の .NET には、この指定が無い。親フォルダの ACL を引き継ぐので、
/// 鍵を置くフォルダを運用者だけに絞ること。</description>
/// </item>
/// <item>
/// <description><b>既存の鍵を上書きしない。</b>黙って鍵を変えると、暗号化して保管した値が復号できなくなる。
/// 鍵を消すのは <see cref="Remove"/> だけで、明示的に呼ぶ。</description>
/// </item>
/// </list>
/// <para>
/// 既存のファイルへ足すときは JSON を読み直して書き出すので、<b>コメントと元の整形は残らない</b>（他のプロパティの値は残る）。
/// 読み取りと書き込みの間に別のプロセスが同じファイルを直す競合は防がない。起動時の排他などで呼び出し側が直列にすること。
/// </para>
/// <para>例外のメッセージは、コンソールへそのまま出ることがあるので英語で、鍵を含めない。</para>
/// </remarks>
public static class SecretKeyFile
{
    /// <summary>JSON のプロパティ名の既定。4 つのアプリで共通の名前。</summary>
    public const string DefaultPropertyName = "SecretKey";

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>ファイルに鍵があれば、その文字列。ファイルが無い・空・鍵が無い・空文字なら <c>null</c>。</summary>
    /// <exception cref="JsonException">JSON として読めない、オブジェクトでない、鍵が文字列でないとき。</exception>
    public static string? Read(string path, string propertyName = DefaultPropertyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        return ReadValue(Path.GetFullPath(path), Load(Path.GetFullPath(path)), propertyName);
    }

    /// <summary>鍵を書く。フォルダが無ければ作る。</summary>
    /// <exception cref="SecretKeyAlreadyExistsException"><paramref name="mode"/> の条件で書けないとき（既存の鍵・ファイルは変えない）。</exception>
    /// <exception cref="IOException">書けなかったとき。</exception>
    /// <exception cref="UnauthorizedAccessException">権限が無いとき。</exception>
    /// <exception cref="JsonException">既存のファイルが JSON のオブジェクトとして読めないとき。</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> が Base64 の 32 バイトでないとき。</exception>
    public static void Write(string path, string key, string propertyName = DefaultPropertyName,
        SecretKeyFileMode mode = SecretKeyFileMode.AddToExisting)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        _ = SecretProtector.DecodeKey(key);

        var fullPath = Path.GetFullPath(path);
        var existed = File.Exists(fullPath);
        if (existed && mode == SecretKeyFileMode.CreateNew)
        {
            throw new SecretKeyAlreadyExistsException(fullPath,
                $"{fullPath} already exists. It is never overwritten, so the secrets already protected by its key stay readable.");
        }

        // CreateNew は、無いことを前提に排他的に作る。ここで読むと、同時に作った相手の書き込み中のファイルに当たる
        var existing = mode == SecretKeyFileMode.CreateNew ? null : Load(fullPath);
        if (ReadValue(fullPath, existing, propertyName) is not null)
        {
            throw new SecretKeyAlreadyExistsException(fullPath,
                $"{fullPath} already has a \"{propertyName}\". It is not replaced, so the secrets already protected by it stay readable.");
        }

        var root = existing ?? [];
        root[propertyName] = key;
        Replace(fullPath, root, createOnly: !existed);
    }

    /// <summary>
    /// ファイルから鍵だけを消す（他のプロパティは残す）。自動で作った鍵が、DB の既存の暗号化済みの値と合わなかったときに使う。
    /// </summary>
    /// <returns>消したら <c>true</c>。ファイルが無い・鍵が無いなら <c>false</c>。</returns>
    public static bool Remove(string path, string propertyName = DefaultPropertyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        var fullPath = Path.GetFullPath(path);
        var root = Load(fullPath);
        if (root is null || !root.Remove(propertyName))
        {
            return false;
        }

        Replace(fullPath, root, createOnly: false);
        return true;
    }

    private static string? ReadValue(string path, JsonObject? root, string propertyName)
    {
        if (root is null || !root.TryGetPropertyValue(propertyName, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        throw new JsonException($"The \"{propertyName}\" property in {path} is not a string.");
    }

    private static JsonObject? Load(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var text = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return JsonNode.Parse(text, documentOptions: ReadOptions) as JsonObject
            ?? throw new JsonException($"{path} is not a JSON object.");
    }

    private static void Replace(string path, JsonObject root, bool createOnly)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var bytes = new UTF8Encoding(false).GetBytes(root.ToJsonString(WriteOptions) + "\n");

        if (createOnly)
        {
            // 新規は、排他的な作成（CreateNew）そのものが「同時に作った相手を上書きしない」唯一の原子的な手段。
            // File.Move(overwrite: false) は Unix では存在確認と置き換えが別で、同時に作ると両方が成功する（試験で確認）。
            // 書き込みの途中で落ちたら、作った空・途中のファイルを消す
            FileStream stream;
            try
            {
                stream = new FileStream(path, CreateOptions(FileMode.CreateNew));
            }
            catch (IOException) when (File.Exists(path))
            {
                throw new SecretKeyAlreadyExistsException(path,
                    $"{path} was created by another process while writing. It is never overwritten.");
            }

            using (stream)
            {
                try
                {
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }
                catch
                {
                    stream.Dispose();
                    File.Delete(path);
                    throw;
                }
            }

            return;
        }

        // 既存の置き換えは、一時ファイルへ書いて同期し、rename で差し替える（読む側は、古い全体か新しい全体のどちらかを見る）
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, CreateOptions(FileMode.CreateNew)))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 後始末の失敗は、書き込みの結果を変えない
            }
        }
    }

    private static FileStreamOptions CreateOptions(FileMode mode)
    {
        var options = new FileStreamOptions
        {
            Mode = mode,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            // 作る時点で 0600 にする（作ってから絞ると、その間は他のユーザーに読める）
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return options;
    }
}
