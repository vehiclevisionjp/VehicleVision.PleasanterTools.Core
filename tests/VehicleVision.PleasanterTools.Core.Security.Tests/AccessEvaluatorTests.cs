namespace VehicleVision.PleasanterTools.Core.Security.Tests;

public sealed class AccessEvaluatorTests
{
    private static AccessRule R(long[]? t = null, long[]? d = null, long[]? g = null, long[]? u = null) =>
        new() { Tenants = t ?? [], Depts = d ?? [], Groups = g ?? [], Users = u ?? [] };

    private static AccessDecision Run(AccessRule allow, AccessRule deny, long tenant = 1, long user = 10,
        long dept = 0, long[]? groups = null) =>
        AccessEvaluator.Evaluate(new AccessRules { Allow = allow, Deny = deny }, tenant, user, dept, groups ?? []);

    [Fact]
    public void 規則が全て空なら通す()
    {
        var d = Run(R(), R());
        Assert.True(d.Allowed);
        Assert.Null(d.Reason);
    }

    [Fact]
    public void 空の規則はグループを与えても通す()
    {
        Assert.True(Run(R(), R(), groups: [1, 2]).Allowed);
    }

    [Theory]
    [InlineData("tenant")]
    [InlineData("dept")]
    [InlineData("group")]
    [InlineData("user")]
    public void 拒否のどの種別に当てはまっても拒否する(string kind)
    {
        var deny = kind switch
        {
            "tenant" => R(t: [1]),
            "dept" => R(d: [5]),
            "group" => R(g: [7]),
            _ => R(u: [10]),
        };
        var d = Run(R(), deny, dept: 5, groups: [7]);
        Assert.False(d.Allowed);
        Assert.Equal(AccessEvaluator.DeniedReason, d.Reason);
    }

    [Fact]
    public void 拒否は許可に勝つ()
    {
        var d = Run(R(u: [10]), R(t: [1]));
        Assert.False(d.Allowed);
        Assert.Equal("access_denied_by_rule", d.Reason);
    }

    [Fact]
    public void 拒否のみで当てはまらなければ通す()
    {
        Assert.True(Run(R(), R(u: [99], t: [2], d: [3], g: [4]), dept: 5, groups: [6]).Allowed);
    }

    [Theory]
    [InlineData("tenant", true)]
    [InlineData("dept", true)]
    [InlineData("group", true)]
    [InlineData("user", true)]
    [InlineData("none", false)]
    public void 許可があればどれかに当てはまる人だけ通す(string kind, bool expected)
    {
        var allow = kind switch
        {
            "tenant" => R(t: [1]),
            "dept" => R(d: [5]),
            "group" => R(g: [7]),
            "user" => R(u: [10]),
            _ => R(t: [2], d: [6], g: [8], u: [11]),
        };
        var d = Run(allow, R(), dept: 5, groups: [7]);
        Assert.Equal(expected, d.Allowed);
        Assert.Equal(expected ? null : "access_not_in_allow_list", d.Reason);
    }

    [Fact]
    public void 許可は種別をまたいだどれか1つで通る()
    {
        Assert.True(Run(R(t: [2], u: [10]), R()).Allowed);
        Assert.False(Run(R(t: [2], u: [11]), R()).Allowed);
    }

    [Fact]
    public void 部署は完全一致で階層を見ない()
    {
        Assert.False(Run(R(d: [5]), R(), dept: 50).Allowed);
        Assert.False(Run(R(d: [5]), R(), dept: 4).Allowed);
        Assert.True(Run(R(d: [5]), R(), dept: 5).Allowed);
    }

    [Fact]
    public void 部署が無い0は部署の規則に当てはまらない()
    {
        Assert.False(Run(R(d: [0]), R(), dept: 0).Allowed);
        Assert.True(Run(R(), R(d: [0]), dept: 0).Allowed);
    }

    [Fact]
    public void グループは1つでも所属すれば当てはまる()
    {
        Assert.True(Run(R(g: [1, 2, 3]), R(), groups: [9, 3]).Allowed);
        Assert.False(Run(R(g: [1, 2, 3]), R(), groups: [9]).Allowed);
        Assert.False(Run(R(g: [1, 2, 3]), R(), groups: []).Allowed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void 部署のIDが0以下なら部署なしとして部署の規則に当てはまらない(long dept)
    {
        // 許可の部署に 0 以下を書いても、部署なしの利用者は当てはまらない（Wrapper と同じ。SessionLink は 0 だけを除いていた）
        Assert.False(Run(R(d: [dept]), R(), dept: dept).Allowed);
        Assert.True(Run(R(), R(d: [dept]), dept: dept).Allowed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void 境界のIDも完全一致で扱う(long id)
    {
        Assert.True(Run(R(u: [id]), R(), user: id).Allowed);
        Assert.False(Run(R(t: [id]), R(), tenant: 1).Allowed);
        Assert.False(Run(R(), R(t: [id]), tenant: id).Allowed);
    }

    [Fact]
    public void グループが要るのは指定があるときだけ()
    {
        Assert.False(new AccessRules().NeedsGroups);
        Assert.True(new AccessRules { Allow = R(g: [1]) }.NeedsGroups);
        Assert.True(new AccessRules { Deny = R(g: [1]) }.NeedsGroups);
        Assert.False(new AccessRules { Allow = R(u: [1]) }.NeedsGroups);
    }

    [Fact]
    public void nullは受け付けない()
    {
        Assert.Throws<ArgumentNullException>(() => AccessEvaluator.Evaluate(null!, 1, 1, 0, []));
        Assert.Throws<ArgumentNullException>(() => AccessEvaluator.Evaluate(new AccessRules(), 1, 1, 0, null!));
    }
}
