namespace VehicleVision.PleasanterTools.Core.Security;

/// <summary>使用済みの TOTP の時間枠の保管先。</summary>
/// <remarks>保管できないときは例外を投げる。呼び出し側は、例外のときコードを通さない。</remarks>
public interface ITotpStepStore
{
    /// <summary>
    /// <paramref name="timeStep"/> が、この鍵で最後に記録した枠より大きいときだけ記録して true（判定と記録は原子的に行う）。
    /// 同じ枠と古い枠は、コードの再利用として false。
    /// </summary>
    /// <param name="key">利用者ごとの鍵。秘密やコードを含めない。</param>
    /// <param name="timeStep"><see cref="TotpCode.FindTimeStep"/> が返した枠。</param>
    /// <param name="expires">記録を消してよい時刻（<see cref="TotpCode.AcceptanceEnd"/>）。</param>
    /// <param name="cancellationToken">取り消し。</param>
    ValueTask<bool> TryAdvanceAsync(string key, long timeStep, DateTimeOffset expires, CancellationToken cancellationToken = default);
}
