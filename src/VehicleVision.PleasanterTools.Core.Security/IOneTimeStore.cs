namespace VehicleVision.PleasanterTools.Core.Security;

/// <summary>1 回だけ使える票（承認・同意・使い捨ての印）の保管先。</summary>
public interface IOneTimeStore
{
    /// <summary>有効な同じ識別子がなければ作って true。識別子は推測できない値にする（呼び出し側の責任）。</summary>
    ValueTask<bool> TryCreateAsync(string id, TimeSpan lifetime, CancellationToken cancellationToken = default);

    /// <summary>有効な票を消費して true。存在しない・期限切れ・消費済みは false。同時に呼んでも成功は 1 回だけ。</summary>
    ValueTask<bool> ConsumeAsync(string id, CancellationToken cancellationToken = default);
}
