using System.Text;
using BetterRusted.Admin.Http;
using NUnit.Framework;

namespace BetterRusted.Tests;

public class HttpParserTests
{
    private static Task<HttpRequest?> Read(string raw, HttpLimits? limits = null) =>
        new HttpRequestReader(new MemoryStream(Encoding.ASCII.GetBytes(raw)), limits ?? new HttpLimits()).ReadAsync(CancellationToken.None);

    [Test]
    public async Task ParsesRequestLineHeadersQueryAndBody()
    {
        var r = (await Read("POST /api/players?q=a%20b&page=2 HTTP/1.1\r\nHost: x\r\nContent-Type: application/json\r\nContent-Length: 7\r\n\r\n{\"a\":1}"))!;
        Assert.That(r.Method, Is.EqualTo("POST"));
        Assert.That(r.Path, Is.EqualTo("/api/players"));
        Assert.That(r.Query["q"], Is.EqualTo("a b"));
        Assert.That(r.Query["page"], Is.EqualTo("2"));
        Assert.That(r.Header("content-type"), Is.EqualTo("application/json"));
        Assert.That(Encoding.UTF8.GetString(r.Body), Is.EqualTo("{\"a\":1}"));
    }

    [Test]
    public async Task PipelinedRequestsAreReadInOrder()
    {
        var reader = new HttpRequestReader(new MemoryStream(Encoding.ASCII.GetBytes("GET /a HTTP/1.1\r\nHost: x\r\n\r\nGET /b HTTP/1.1\r\nHost: x\r\n\r\n")), new HttpLimits());
        Assert.That((await reader.ReadAsync(CancellationToken.None))!.Path, Is.EqualTo("/a"));
        Assert.That((await reader.ReadAsync(CancellationToken.None))!.Path, Is.EqualTo("/b"));
        Assert.That(await reader.ReadAsync(CancellationToken.None), Is.Null);
    }

    [TestCase("GET /../etc/passwd HTTP/1.1\r\nHost: x\r\n\r\n", 400)]
    [TestCase("GET /%2e%2e/app.js HTTP/1.1\r\nHost: x\r\n\r\n", 400)]
    [TestCase("POST /a HTTP/1.1\r\nHost: x\r\nTransfer-Encoding: chunked\r\n\r\n", 501)]
    [TestCase("POST /a HTTP/1.1\r\nHost: x\r\nContent-Length: 1\r\nContent-Length: 2\r\n\r\nab", 400)]
    [TestCase("GET /a HTTP/1.1\r\nHost: x\r\nHost: y\r\n\r\n", 400)]
    [TestCase("BREW /a HTTP/1.1\r\nHost: x\r\n\r\n", 400)]
    public void MalformedOrDangerousRequestsAreRejected(string raw, int status)
    {
        var ex = Assert.ThrowsAsync<HttpParseException>(new Func<Task>(() => Read(raw)));
        Assert.That(ex!.Status, Is.EqualTo(status));
    }

    [Test]
    public void OversizedBodiesAreRejected()
    {
        var limits = new HttpLimits { MaxBody = 10 };
        var ex = Assert.ThrowsAsync<HttpParseException>(new Func<Task>(() => Read("POST /a HTTP/1.1\r\nHost: x\r\nContent-Length: 11\r\n\r\n01234567890", limits)));
        Assert.That(ex!.Status, Is.EqualTo(413));
    }

    [Test]
    public void QueryParsingDecodesPlusAndPercent()
    {
        var q = HttpRequestReader.ParseQuery("a=1+2&b=%3Cx%3E&c");
        Assert.That(q["a"], Is.EqualTo("1 2"));
        Assert.That(q["b"], Is.EqualTo("<x>"));
        Assert.That(q["c"], Is.EqualTo(""));
    }
}
