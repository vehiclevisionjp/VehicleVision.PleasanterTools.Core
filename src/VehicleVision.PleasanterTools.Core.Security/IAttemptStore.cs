namespace VehicleVision.PleasanterTools.Core.Security;

/// <summary>固定窓の試行回数の保管先。窓は、その鍵の最初の試行から始まる。</summary>
/// <remarks>保管できないときは例外を投げる。呼び出し側は、例外のとき認証を通さない。</remarks>
public interface IAttemptStore
{
    /// <summary>
    /// 窓の中の回数が <paramref name="limit"/> 未満なら 1 増やして true。上限なら増やさずに false。判定と加算は原子的に行う。
    /// </summary>
    ValueTask<bool> TryAcquireAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken = default);

    /// <summary>1 回分だけ戻す。0 未満にはしない。窓の終わりは変えない。</summary>
    ValueTask ReleaseAsync(string key, CancellationToken cancellationToken = default);
}
