using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;

namespace VehicleVision.PleasanterTools.Core.Web.Tests;

public sealed class PleasanterCookieSessionVerifierTests
{
    private const string CookieName = ".AspNetCore.Cookies";
    private static readonly Uri BaseUrl = new("https://pleasanter.example.test/app/");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task 分割Cookieと信頼済みIPで本人だけに問い合わせる()
    {
        var handler = Respond(HttpStatusCode.OK,
            """{"StatusCode":"200","Response":{"TotalCount":"1","Data":[{"UserId":"42","LoginId":"user"}]}}""");
        var verifier = Create(handler);
        var result = await verifier.VerifyAsync(BaseUrl, new StringValues(
            [".AspNetCore.Cookies=chunks-2; .AspNetCore.CookiesC1=a%2Bb=", ".AspNetCore.CookiesC2=b; other=private"]),
            CookieName, Timeout, IPAddress.Parse("2001:db8::4"));

        Assert.Equal(new PleasanterCookieSessionResult(PleasanterSessionStatus.Authenticated, 42, "user"), result);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri(BaseUrl, "api/users/get"), request.RequestUri);
        Assert.Equal(".AspNetCore.Cookies=chunks-2; .AspNetCore.CookiesC1=a%2Bb=; .AspNetCore.CookiesC2=b",
            Assert.Single(request.Headers.GetValues("Cookie")));
        Assert.Equal("2001:db8::4", Assert.Single(request.Headers.GetValues("X-Forwarded-For")));
        Assert.DoesNotContain("ApiKey", Assert.Single(handler.Bodies), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, PleasanterSessionStatus.Unauthenticated)]
    [InlineData(HttpStatusCode.Forbidden, PleasanterSessionStatus.ApiUnavailable)]
    [InlineData(HttpStatusCode.Found, PleasanterSessionStatus.UpstreamError)]
    public async Task 失敗時にAPIキーや転送先への問い合わせを行わない(
        HttpStatusCode status, PleasanterSessionStatus expected)
    {
        var handler = Respond(status, "{}");
        var result = await Create(handler).VerifyAsync(BaseUrl,
            new StringValues(".AspNetCore.Cookies=session"), CookieName, Timeout);

        Assert.Equal(expected, result.Status);
        var request = Assert.Single(handler.Requests);
        Assert.False(request.Headers.Contains("X-Forwarded-For"));
        Assert.Equal(new Uri(BaseUrl, "api/users/get"), request.RequestUri);
    }

    [Theory]
    [InlineData("""{"StatusCode":200,"Response":{"TotalCount":2,"Data":[{"UserId":42,"LoginId":"user"}]}}""")]
    [InlineData("""{"StatusCode":200,"Response":{"TotalCount":1,"Data":[{"TenantId":0,"UserId":42,"LoginId":"user"}]}}""")]
    [InlineData("""{"StatusCode":200,"Response":{"TotalCount":1,"Data":[{"UserId":42}]}}""")]
    public async Task 本人を一意に読めなければ認証しない(string payload)
    {
        var result = await Create(Respond(HttpStatusCode.OK, payload)).VerifyAsync(
            BaseUrl, new StringValues(".AspNetCore.Cookies=session"), CookieName, Timeout);

        Assert.Equal(PleasanterSessionStatus.UpstreamError, result.Status);
    }

    [Fact]
    public void Cookie専用の登録にAPIキー接続設定は不要()
    {
        var services = new ServiceCollection();
        services.AddPleasanterCookieSessionVerifier();
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<PleasanterCookieSessionVerifier>());
        Assert.Null(provider.GetService<IPleasanterApiConnectionSource>());
    }

    [Fact]
    public void 不正なCookieと上限を超えたCookieは転送しない()
    {
        Assert.Null(PleasanterCookieSessionVerifier.SelectCookieHeader(
            ".AspNetCore.Cookies=a,b; .AspNetCore.CookiesCevil=other; OtherCookie=valid", CookieName));
        Assert.Null(PleasanterCookieSessionVerifier.SelectCookieHeader(
            CookieName + "=" + new string('a', 8192), CookieName));
    }

    private static FakeHttpMessageHandler Respond(HttpStatusCode status, string body) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        }));

    private static PleasanterCookieSessionVerifier Create(FakeHttpMessageHandler handler) =>
        new(new SingleHttpClientFactory(handler), NullLogger<PleasanterCookieSessionVerifier>.Instance);
}
