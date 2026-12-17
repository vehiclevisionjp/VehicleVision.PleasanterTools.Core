namespace VehicleVision.PleasanterTools.Core.Security;

/// <summary>許可または拒否の対象（テナント・部署・グループ・利用者の ID の一覧）。</summary>
public sealed record AccessRule
{
    public IReadOnlyList<long> Tenants { get; init; } = [];
    public IReadOnlyList<long> Depts { get; init; } = [];
    public IReadOnlyList<long> Groups { get; init; } = [];
    public IReadOnlyList<long> Users { get; init; } = [];

    /// <summary>1 つも指定がない。</summary>
    public bool IsEmpty => Tenants.Count == 0 && Depts.Count == 0 && Groups.Count == 0 && Users.Count == 0;

    /// <summary>グループの指定がある（判定にグループの所属が要る）。</summary>
    public bool UsesGroups => Groups.Count > 0;
}

/// <summary>許可の一覧と拒否の一覧。</summary>
public sealed record AccessRules
{
    public AccessRule Allow { get; init; } = new();
    public AccessRule Deny { get; init; } = new();

    /// <summary>許可・拒否のどちらにも指定がない（評価せず通す）。</summary>
    public bool IsEmpty => Allow.IsEmpty && Deny.IsEmpty;

    /// <summary>判定にグループの所属が要るか。要らなければ、所属の取得を省ける。</summary>
    public bool NeedsGroups => Allow.UsesGroups || Deny.UsesGroups;
}

/// <summary>判定の結果。<see cref="Reason"/> は監査用の固定の理由で、利用者には見せない。通すときは <c>null</c>。</summary>
public sealed record AccessDecision(bool Allowed, string? Reason)
{
    public static AccessDecision Permit { get; } = new(true, null);
}

/// <summary>
/// 許可・拒否の一覧で、利用を許すかを判定する（通信も保存もしない純粋な評価器）。
/// 規則が全て空なら通す／<b>拒否のどれかに当てはまれば拒否（拒否が許可に勝つ）</b>／
/// 許可に 1 つでも指定があれば、どれかに当てはまる人だけ通す／許可が空なら拒否以外は通す。部署は完全一致（階層なし）。
/// </summary>
public static class AccessEvaluator
{
    public const string DeniedReason = "access_denied_by_rule";
    public const string NotAllowedReason = "access_not_in_allow_list";

    /// <param name="deptId">利用者の部署。無いときは 0（0 以下は「部署なし」として、部署の規則に当てはまらない）。</param>
    /// <param name="groupIds">利用者が所属するグループ（何を含めるかは呼び出し側が決める）。</param>
    public static AccessDecision Evaluate(AccessRules rules, long tenantId, long userId, long deptId,
        IReadOnlyCollection<long> groupIds)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(groupIds);
        if (rules.IsEmpty)
        {
            return AccessDecision.Permit;
        }

        if (Matches(rules.Deny, tenantId, userId, deptId, groupIds))
        {
            return new AccessDecision(false, DeniedReason);
        }

        if (!rules.Allow.IsEmpty && !Matches(rules.Allow, tenantId, userId, deptId, groupIds))
        {
            return new AccessDecision(false, NotAllowedReason);
        }

        return AccessDecision.Permit;
    }

    private static bool Matches(AccessRule rule, long tenantId, long userId, long deptId,
        IReadOnlyCollection<long> groupIds)
    {
        if (rule.Tenants.Contains(tenantId) || rule.Users.Contains(userId))
        {
            return true;
        }

        if (deptId > 0 && rule.Depts.Contains(deptId))
        {
            return true;
        }

        return rule.Groups.Count > 0 && groupIds.Any(rule.Groups.Contains);
    }
}
