using System.Text.Json;

namespace VehicleVision.PleasanterTools.Core.Security;

/// <summary>
/// <c>--generate-secret-key</c> の中身。DB や Web サーバーを起動せず、運用者用の秘密鍵を作る。
/// 引数の読み取り（<c>--output</c> や <c>--write</c> の綴り）・既定の置き場・環境変数の確認はアプリが持ち、ここへは結果の値だけを渡す。
/// </summary>
/// <remarks>
/// <b>コンソールへ出す文字列は英語。</b>Azure の Kudu の Debug console では日本語が化ける。
/// <b>ファイルへ保存したときは、鍵を画面・ログへ出さない。</b>
/// </remarks>
public static class SecretKeyCommand
{
    /// <summary>
    /// 鍵を作る。<paramref name="outputPath"/> が <c>null</c> なら標準出力へ 1 行で出す（設定へは運用者が入れる）。
    /// 指定があれば、そのファイルへ <see cref="SecretKeyFile.Write"/> で保存し、鍵は出さない。
    /// </summary>
    /// <returns>
    /// 成功なら <c>true</c>。失敗（既存の鍵・ファイルがある、書けない）は理由を <paramref name="error"/> へ出して <c>false</c>。
    /// 終了コードへの対応（失敗は 1）は呼び出し側が持つ。
    /// </returns>
    public static bool Run(string? outputPath, TextWriter output, TextWriter error,
        string propertyName = SecretKeyFile.DefaultPropertyName,
        SecretKeyFileMode mode = SecretKeyFileMode.CreateNew)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var key = SecretProtector.GenerateKey();
        if (outputPath is null)
        {
            output.WriteLine(key);
            return true;
        }

        try
        {
            SecretKeyFile.Write(outputPath, key, propertyName, mode);
        }
        catch (SecretKeyAlreadyExistsException exception)
        {
            error.WriteLine(exception.Message);
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or JsonException)
        {
            error.WriteLine($"Could not write the secret key file ({exception.GetType().Name}). Check the path and permissions.");
            return false;
        }

        output.WriteLine($"Secret key saved to {Path.GetFullPath(outputPath)}. Keep this file private and back it up. An existing key is never overwritten.");
        return true;
    }
}
