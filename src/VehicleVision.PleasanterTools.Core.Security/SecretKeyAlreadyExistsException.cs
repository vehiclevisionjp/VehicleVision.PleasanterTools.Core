namespace VehicleVision.PleasanterTools.Core.Security;

/// <summary>
/// 鍵ファイルへ書こうとしたが、すでにファイルまたは鍵があって書けなかった。
/// 黙って鍵を変えると、暗号化して保管した値が復号できなくなるため、上書きしない。
/// </summary>
/// <remarks><see cref="IOException"/> の派生なので、保存失敗を <see cref="IOException"/> で受けている呼び出し側にもそのまま届く。</remarks>
public sealed class SecretKeyAlreadyExistsException : IOException
{
    public SecretKeyAlreadyExistsException(string path, string message)
        : base(message)
    {
        Path = path;
    }

    /// <summary>書こうとしたファイルのパス。</summary>
    public string Path { get; }
}
