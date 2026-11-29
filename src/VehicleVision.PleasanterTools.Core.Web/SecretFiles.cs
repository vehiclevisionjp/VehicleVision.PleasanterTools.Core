namespace VehicleVision.PleasanterTools.Core.Web;

/// <summary>
/// <c>{接頭辞}X_FILE=/run/secrets/x</c> の形で、<c>{接頭辞}X</c> の値を<b>ファイルから読む</b>
/// （Docker secrets・Kubernetes の Secret のマウントなど）。値が環境変数に載らない
/// （<c>docker inspect</c> や <c>/proc/…/environ</c> に出ない）。
/// </summary>
/// <remarks>
/// <para>
/// AtomFeed・IdentityProvider・Questionnaire が別々に持っていた <c>*_FILE</c> の読み取りのうち、
/// <b>3 アプリが一致していた受理条件</b>（Issue #142 の案 A）を 1 つにした。
/// アプリ名・接頭辞・対象の一覧は持たず、<b>呼び出し側が引数で渡す</b>。
/// JSON の合成・別名・設定の優先順位は、アプリに残す（このクラスは「環境変数の写し」を返すだけ）。
/// </para>
/// <list type="bullet">
/// <item><b>絶対パスだけ</b>を受ける（相対パスは、起動した場所で指す先が変わる）</item>
/// <item>末尾の改行（<c>\n</c> か <c>\r\n</c> を <b>1 つだけ</b>）を落とす。複数行（証明書の PEM など）はそのまま読める</item>
/// <item><b>64 KiB を超えるファイルは受けない</b>（秘密ではなく、別のファイルを指している）</item>
/// <item>ファイルが無い・読めない・空（改行を落とした後に 0 文字）のときは<b>起動時に落とす</b>
///   （黙って未設定で動くと、鍵の自動生成などが働いて気付けない）</item>
/// <item><c>X</c> と <c>X_FILE</c> の<b>両方があれば落とす</b>（どちらが効くか分からない）。<b><c>X</c> が空文字でも「ある」として落とす</b></item>
/// <item><c>X_FILE</c> の値が<b>空・空白だけなら、指定なしとして無視する</b></item>
/// <item><b>値は例外のメッセージへ出さない。</b>名前とパスだけを出す</item>
/// <item>環境変数の名前は<b>大文字小文字を区別しない</b>（Windows に合わせる）</item>
/// </list>
/// <para>
/// <b>読むのは 1 度だけ</b>（呼んだ時点の内容。変えたら再起動）。
/// 戻り値は、環境変数と同じ強さの層（<c>AddInMemoryCollection</c>）として積むのが想定。
/// </para>
/// </remarks>
public static class SecretFiles
{
    /// <summary>ファイル指定を表す環境変数の接尾辞。</summary>
    public const string FileSuffix = "_FILE";

    /// <summary>秘密のファイルに許す最大の大きさ（バイト）。証明書（PEM）が入る大きさ。</summary>
    public const int MaximumFileSizeBytes = 64 * 1024;

    /// <summary>現在のプロセスの環境変数から、<c>*_FILE</c> の指すファイルを読む。</summary>
    /// <param name="prefix">対象の環境変数の接頭辞（例: アプリ名＋<c>_</c>）。空は不可。</param>
    /// <param name="isTarget">
    /// 設定名（<c>_FILE</c> を除いた名前）を受け、対象なら <see langword="true"/>。
    /// <see langword="null"/> なら接頭辞に一致するものすべて。既知の名前だけを対象にするアプリが使う。
    /// </param>
    /// <returns>設定名 → ファイルの内容（名前は大文字小文字を区別しない）。</returns>
    /// <exception cref="InvalidOperationException">受理条件に当たらないとき。</exception>
    public static IReadOnlyDictionary<string, string?> ReadEnvironment(
        string prefix, Func<string, bool>? isTarget = null)
    {
        var snapshot = new List<KeyValuePair<string, string?>>();
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name)
            {
                snapshot.Add(new KeyValuePair<string, string?>(name, entry.Value as string));
            }
        }

        return Read(snapshot, prefix, isTarget);
    }

    /// <summary>与えた環境変数（名前 → 値）から、<c>*_FILE</c> の指すファイルを読む。</summary>
    /// <param name="environment">環境変数。</param>
    /// <param name="prefix">対象の環境変数の接頭辞。空は不可。</param>
    /// <param name="isTarget"><see cref="ReadEnvironment"/> を参照。</param>
    /// <returns>設定名 → ファイルの内容（名前は大文字小文字を区別しない）。</returns>
    /// <exception cref="InvalidOperationException">受理条件に当たらないとき。</exception>
    public static IReadOnlyDictionary<string, string?> Read(
        IEnumerable<KeyValuePair<string, string?>> environment,
        string prefix,
        Func<string, bool>? isTarget = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentException.ThrowIfNullOrEmpty(prefix);

        // Windows の環境変数は大文字小文字を区別しないので、名前の比較も揃える
        var all = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in environment)
        {
            all[name] = value;
        }

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path) in all)
        {
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith(FileSuffix, StringComparison.OrdinalIgnoreCase)
                || name.Length <= prefix.Length + FileSuffix.Length)
            {
                continue;
            }

            var setting = name[..^FileSuffix.Length];
            if (isTarget is not null && !isTarget(setting))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (all.TryGetValue(setting, out var direct) && direct is not null)
            {
                throw new InvalidOperationException(
                    $"環境変数 '{setting}' と '{name}' は同時に指定できません。どちらか一方にしてください。");
            }

            values[setting] = ReadFile(name, path);
        }

        return values;
    }

    private static string ReadFile(string name, string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException($"環境変数 '{name}' には絶対パスを指定してください。");
        }

        string value;
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                throw new InvalidOperationException($"環境変数 '{name}' のファイルが見つかりません: {path}");
            }

            if (file.Length > MaximumFileSizeBytes)
            {
                throw new InvalidOperationException(
                    $"環境変数 '{name}' のファイルが大きすぎます（上限 {MaximumFileSizeBytes / 1024} KiB）: {path}");
            }

            value = File.ReadAllText(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 内側の例外は残すが、メッセージへは出さない（出すのは名前とパスだけ。値は例外が持たない）
            throw new InvalidOperationException($"環境変数 '{name}' のファイルを読み取れません: {path}", exception);
        }

        // 末尾の改行を 1 つだけ落とす（echo やエディタが付ける）
        if (value.EndsWith("\r\n", StringComparison.Ordinal))
        {
            value = value[..^2];
        }
        else if (value.EndsWith('\n'))
        {
            value = value[..^1];
        }

        return value.Length == 0
            ? throw new InvalidOperationException($"環境変数 '{name}' のファイルは空です: {path}")
            : value;
    }
}
