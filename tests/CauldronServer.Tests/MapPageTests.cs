using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using CauldronServer.Static;

namespace CauldronServer.Tests;

/// <summary>
/// The live map page (GET /map/) builds its rows with createElement and textContent, and is served
/// with a Content-Security-Policy that allows only its own inline style and script (pinned by hash)
/// and the state poll back to this server, plus X-Content-Type-Options: nosniff.
/// </summary>
[Collection("SourceGuard")]
public sealed class MapPageTests
{
    private static readonly string[] MarkupSinks =
    {
        "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "createContextualFragment",
        "DOMParser", "srcdoc", "eval(", "new Function", "setAttribute(",
    };

    [Fact]
    public void The_page_turns_no_string_into_markup()
    {
        var page = MapSpa.Render();
        foreach (var sink in MarkupSinks)
            page.Should().NotContain(sink);

        page.Should().Contain("document.createElement('div')");
        page.Should().Contain("span.textContent = text;");
        page.Should().Contain("textSpan('name', String(p.name || 'Player'))");
        page.Should().Contain("setStatus('err', String(lastError))");
    }

    [Fact]
    public async Task The_page_is_served_with_its_own_csp_and_nosniff()
    {
        await using var h = await HttpAuthGateTests.LiveHarness.StartAsync();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        foreach (var path in new[] { "/map/", "/map", "/map/index.html" })
        {
            using var resp = await http.GetAsync($"http://{IPAddress.Loopback}:{h.Port}{path}");
            resp.StatusCode.Should().Be(HttpStatusCode.OK, path);
            resp.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
            resp.Headers.TryGetValues("X-Content-Type-Options", out var nosniff).Should().BeTrue(path);
            nosniff!.Should().Equal("nosniff");
            resp.Headers.TryGetValues("Content-Security-Policy", out var cspValues).Should().BeTrue(path);
            var csp = cspValues!.Single();
            var body = await resp.Content.ReadAsStringAsync();

            body.Should().NotContain("\r", "a browser hashes the inline text with LF line ends");
            csp.Should().Be(MapSpa.ContentSecurityPolicy);

            var directives = csp.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(d => d.Split(' ', 2))
                .ToDictionary(d => d[0], d => d.Length > 1 ? d[1] : "");
            directives.Keys.Should().BeEquivalentTo(
                new[] { "default-src", "script-src", "style-src", "connect-src", "base-uri", "form-action" },
                "the page loads no image, font, frame or outside script");
            directives["default-src"].Should().Be("'none'");
            directives["connect-src"].Should().Be("'self'");
            directives["base-uri"].Should().Be("'none'");
            directives["form-action"].Should().Be("'none'");
            directives["script-src"].Should().Be(Sha256Source(Inline(body, "script")), "the hash is of the script this reply carries");
            directives["style-src"].Should().Be(Sha256Source(Inline(body, "style")), "the hash is of the style this reply carries");
            csp.Should().NotContain("unsafe").And.NotContain("*").And.NotContain("http").And.NotContain("data:");
        }
    }

    [Fact]
    public void The_hash_is_taken_over_the_one_element_of_its_tag()
    {
        MapSpa.InlineSha256("<p><script>a()</script></p>", "script").Should().Be(Sha256Source("a()"));
        var twice = () => MapSpa.InlineSha256("<script>a()</script><script>b()</script>", "script");
        twice.Should().Throw<InvalidOperationException>();
        var none = () => MapSpa.InlineSha256("<p></p>", "script");
        none.Should().Throw<InvalidOperationException>();
    }

    private static string Inline(string body, string tag)
    {
        var matches = Regex.Matches(body, $"<{tag}>(.*?)</{tag}>", RegexOptions.Singleline);
        matches.Should().HaveCount(1, $"the page carries one inline <{tag}>");
        return matches[0].Groups[1].Value;
    }

    private static string Sha256Source(string text) =>
        "'sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text))) + "'";
}
