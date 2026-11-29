namespace VehicleVision.PleasanterTools.Core.Security;

/// <summary><see cref="SecretKeyFile.Write"/> が、すでにあるファイルをどう扱うか。どちらも、既存の鍵は上書きしない。</summary>
public enum SecretKeyFileMode
{
    /// <summary>ファイルが無いときだけ作る。あれば <see cref="SecretKeyAlreadyExistsException"/>（他の設定も壊さない）。</summary>
    CreateNew,

    /// <summary>ファイルがあれば他のプロパティを残して鍵だけを足す。鍵がすでにあれば <see cref="SecretKeyAlreadyExistsException"/>。</summary>
    AddToExisting,
}
