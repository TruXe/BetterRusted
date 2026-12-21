using System.Text;
using BetterRusted.Admin.Api;
using BetterRusted.Admin.Auth;
using BetterRusted.Admin.Http;
using BetterRusted.Admin.Live;
using BetterRusted.Config;
using BetterRusted.Data;
using BetterRusted.Data.Infrastructure;
using BetterRusted.Plugins;
using NUnit.Framework;

namespace BetterRusted.Tests;

public class SecurityTests
{
    [Test]
    public void FixedTimeEqualsComparesExactly()
    {
        Assert.That(AdminAuth.FixedTimeEquals("abc", "abc"), Is.True);
        Assert.That(AdminAuth.FixedTimeEquals("abc", "abd"), Is.False);
        Assert.That(AdminAuth.FixedTimeEquals("abc", "abcd"), Is.False);
        Assert.That(AdminAuth.FixedTimeEquals(null, "abc"), Is.False);
        Assert.That(AdminAuth.FixedTimeEquals("", ""), Is.True);
    }

    [Test]
    public void TokensAreRandomAndOnlyTheirHashIsStored()
    {
        var a = AdminAuth.NewToken();
        var b = AdminAuth.NewToken();
        Assert.That(a, Is.Not.EqualTo(b));
        Assert.That(a.Length, Is.EqualTo(43));
        Assert.That(AdminAuth.HashToken(a).Length, Is.EqualTo(32));
        Assert.That(Encoding.UTF8.GetString(AdminAuth.HashToken(a)), Does.Not.Contain(a));
        Assert.That(AdminAuth.NewCsrfToken(), Does.Match("^[0-9a-f]{64}$"));
    }

    [Test]
    public void SessionCookieIsHttpOnlyAndStrict()
    {
        var plain = AdminAuth.SessionCookie("t", false);
        Assert.That(plain, Does.Contain("HttpOnly").And.Contain("SameSite=Strict").And.Not.Contain("Secure"));
        Assert.That(AdminAuth.SessionCookie("t", true), Does.EndWith("; Secure"));
        Assert.That(AdminAuth.ClearCookie(false), Does.Contain("Max-Age=0"));
    }

    [Test]
    public void RateLimiterBlocksAfterTenFailuresAndExpires()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var limiter = new LoginRateLimiter(clock: () => now);
        for (var i = 0; i < 9; i++)
        {
            Assert.That(limiter.RecordFailure("1.2.3.4"), Is.False);
        }
        Assert.That(limiter.IsBlocked("1.2.3.4"), Is.False);
        Assert.That(limiter.RecordFailure("1.2.3.4"), Is.True);
        Assert.That(limiter.IsBlocked("1.2.3.4"), Is.True);
        Assert.That(limiter.IsBlocked("5.6.7.8"), Is.False);
        now = now.AddMinutes(16);
        Assert.That(limiter.IsBlocked("1.2.3.4"), Is.False);
    }

    [Test]
    public void FailuresOutsideTheWindowDoNotCount()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var limiter = new LoginRateLimiter(clock: () => now);
        for (var i = 0; i < 9; i++)
        {
            limiter.RecordFailure("ip");
        }
        now = now.AddMinutes(20);
        Assert.That(limiter.RecordFailure("ip"), Is.False);
    }

    [Test]
    public void PasswordsAreHashedWithBcryptAndVerified()
    {
        var hash = BRPasswordHasher.Hash("Correct-Horse-Battery-9");
        Assert.That(hash, Does.StartWith("$2"));
        Assert.That(hash, Does.Not.Contain("Correct-Horse"));
        Assert.That(BRPasswordHasher.Verify("Correct-Horse-Battery-9", hash), Is.True);
        Assert.That(BRPasswordHasher.Verify("correct-horse-battery-9", hash), Is.False);
        Assert.That(BRPasswordHasher.Verify("x", "not a hash"), Is.False);
        Assert.That(BRPasswordHasher.NeedsRehash(hash), Is.False);
    }

    [TestCase("short", false)]
    [TestCase("admin", false)]
    [TestCase("my-password-123", false)]
    [TestCase("aaaaaaaaaaaaaaaa", false)]
    [TestCase("operator-account", false)]
    [TestCase("Correct-Horse-Battery-9", true)]
    public void PasswordPolicy(string password, bool ok)
    {
        Assert.That(BRPasswordHasher.CheckPolicy(password, "operator-account") == null, Is.EqualTo(ok));
    }

    private static HttpRequest Parse(string raw)
    {
        var reader = new HttpRequestReader(new MemoryStream(Encoding.ASCII.GetBytes(raw)), new HttpLimits());
        return reader.ReadAsync(CancellationToken.None).GetAwaiter().GetResult()!;
    }

    private static (ApiRouter Router, AdminServices Services) BuildRouter()
    {
        var data = new BRDataLayer(new FrameworkConfig());
        var auth = new AdminAuth(data.Admins, new LoginRateLimiter());
        var sse = new SseHub(auth);
        var services = new AdminServices(data, auth, sse, new MetricsSampler(data, 3600), new FrameworkConfig(), false);
        var router = new ApiRouter(auth, data.History, data.Database, false);
        AuthEndpoints.Map(router, services);
        PlayerEndpoints.Map(router, services);
        ServerEndpoints.Map(router, services);
        return (router, services);
    }

    [Test]
    public void OriginCheckRejectsCrossSiteRequests()
    {
        var (router, _) = BuildRouter();
        Assert.That(router.OriginAllowed(Parse("POST /api/x HTTP/1.1\r\nHost: panel:8777\r\nOrigin: http://panel:8777\r\nContent-Length: 0\r\n\r\n")), Is.True);
        Assert.That(router.OriginAllowed(Parse("POST /api/x HTTP/1.1\r\nHost: panel:8777\r\nOrigin: http://evil.example\r\nContent-Length: 0\r\n\r\n")), Is.False);
        Assert.That(router.OriginAllowed(Parse("POST /api/x HTTP/1.1\r\nHost: panel:8777\r\nOrigin: null\r\nContent-Length: 0\r\n\r\n")), Is.False);
        Assert.That(router.OriginAllowed(Parse("POST /api/x HTTP/1.1\r\nHost: panel:8777\r\nReferer: http://evil.example/page\r\nContent-Length: 0\r\n\r\n")), Is.False);
        Assert.That(router.OriginAllowed(Parse("POST /api/x HTTP/1.1\r\nHost: panel:8777\r\nOrigin: https://panel:8777\r\nContent-Length: 0\r\n\r\n")), Is.False);
    }

    [Test]
    public void EveryStateChangingRouteRequiresARoleAndIsAudited()
    {
        var (router, _) = BuildRouter();
        var publicMutations = new[] { "/api/auth/login" };
        foreach (var r in router.Routes.Where(r => r.Method != "GET"))
        {
            if (publicMutations.Contains(r.Pattern))
            {
                continue;
            }
            Assert.That(r.MinRole, Is.Not.Null, r.Method + " " + r.Pattern + " has no role");
            Assert.That(r.AuditAction, Is.Not.Null.And.Not.Empty, r.Method + " " + r.Pattern + " is not audited");
        }
        Assert.That(router.Routes.Count(r => r.MinRole == null), Is.EqualTo(2), "only session and login are public");
    }

    [Test]
    public void OnlyOwnersManageAdminsAndSettings()
    {
        var (router, _) = BuildRouter();
        foreach (var r in router.Routes.Where(r => r.Pattern.StartsWith("/api/admins") || (r.Pattern == "/api/settings" && r.Method == "PUT")))
        {
            Assert.That(r.MinRole, Is.EqualTo(BRAdminRole.Owner), r.Method + " " + r.Pattern);
        }
    }

    [Test]
    public async Task ProtectedRoutesFailClosedWhileTheDatabaseIsOffline()
    {
        var (router, _) = BuildRouter();
        var res = await router.HandleAsync(Parse("GET /api/dashboard HTTP/1.1\r\nHost: x\r\n\r\n"));
        Assert.That(res.Status, Is.EqualTo(503));
        var mutate = await router.HandleAsync(Parse("POST /api/players/1/kick HTTP/1.1\r\nHost: x\r\nContent-Length: 2\r\n\r\n{}"));
        Assert.That(mutate.Status, Is.EqualTo(503));
    }

    [Test]
    public void MutationsMustDeclareAnAuditAction()
    {
        var (router, _) = BuildRouter();
        Assert.That(new Action(() => { router.Mutate("POST", "/api/x", BRAdminRole.Admin, "", _ => Task.FromResult<object?>(null)); }), Throws.ArgumentException);
        Assert.That(new Action(() => { router.Mutate("GET", "/api/x", BRAdminRole.Admin, "x", _ => Task.FromResult<object?>(null)); }), Throws.ArgumentException);
    }

    [Test]
    public void ResponsesCarrySecurityHeaders()
    {
        var header = Encoding.ASCII.GetString(HttpResponse.Json(200, null).HeaderBytes(true, false));
        Assert.That(header, Does.Contain("Content-Security-Policy: default-src 'self'; script-src 'self'"));
        Assert.That(header, Does.Contain("X-Content-Type-Options: nosniff"));
        Assert.That(header, Does.Contain("X-Frame-Options: DENY"));
        var injected = HttpResponse.Json(200, null).With("X-Test", "a\r\nSet-Cookie: x=y");
        Assert.That(new Action(() => { injected.HeaderBytes(true, false); }), Throws.InvalidOperationException);
    }

    [Test]
    public void FrontendUsesNoUnsafeDomSinks()
    {
        var js = ReadAsset("app.js");
        Assert.That(js, Does.Not.Contain("innerHTML"));
        Assert.That(js, Does.Not.Contain("outerHTML"));
        Assert.That(js, Does.Not.Contain("insertAdjacentHTML"));
        Assert.That(js, Does.Not.Contain("eval("));
        Assert.That(js, Does.Not.Contain("new Function"));
        Assert.That(js, Does.Not.Contain("document.write"));
        var html = ReadAsset("index.html");
        Assert.That(html, Does.Not.Contain("<script>"));
        Assert.That(html, Does.Not.Contain("style="));
        Assert.That(html, Does.Not.Contain("http://").And.Not.Contain("https://"));
    }

    private static string ReadAsset(string name)
    {
        var asm = typeof(ApiRouter).Assembly;
        using var s = asm.GetManifestResourceStream("BetterRusted.wwwroot." + name)!;
        return new StreamReader(s).ReadToEnd();
    }
}
