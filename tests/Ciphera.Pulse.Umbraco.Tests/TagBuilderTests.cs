using Ciphera.Pulse.Umbraco;
using Xunit;

namespace Ciphera.Pulse.Umbraco.Tests;

/// <summary>
/// Pure-logic tests — no ASP.NET Core host, no Umbraco. These assert the
/// exact bytes <see cref="TagBuilder.BuildScriptsHtml"/> returns, the same
/// way the Drupal module's kernel test asserts the exact HTML its renderer
/// produces: the canonical tag is a published shape, and "the render array
/// looked right" is not the same claim as "the bytes on the wire are right".
/// </summary>
public class TagBuilderTests
{
    private const string Core = "https://js.ciphera.net/script.js";

    [Fact]
    public void Domain_only_produces_the_canonical_tag()
    {
        var html = TagBuilder.BuildScriptsHtml("example.com", apiOrigin: "");

        Assert.Equal(
            $"<script defer data-domain=\"example.com\" src=\"{Core}\"></script>",
            html);
    }

    [Fact]
    public void Empty_domain_omits_data_domain_rather_than_emitting_it_blank()
    {
        var html = TagBuilder.BuildScriptsHtml("", apiOrigin: "");

        Assert.Equal($"<script defer src=\"{Core}\"></script>", html);
        Assert.DoesNotContain("data-domain", html);
    }

    [Fact]
    public void Null_domain_behaves_like_empty_domain()
    {
        var html = TagBuilder.BuildScriptsHtml(null, apiOrigin: null);

        Assert.Equal($"<script defer src=\"{Core}\"></script>", html);
    }

    [Fact]
    public void Invalid_domain_is_dropped_never_injected()
    {
        // The exact shape of a saved-XSS attempt: if this ever leaked into
        // the attribute unescaped, the quote would close "data-domain" early
        // and "onload" would become a live attribute on the <script> tag.
        var html = TagBuilder.BuildScriptsHtml("bad\" onload=\"alert(1)", apiOrigin: "");

        Assert.Equal($"<script defer src=\"{Core}\"></script>", html);
        Assert.DoesNotContain("onload", html);
        Assert.DoesNotContain("alert", html);
    }

    [Fact]
    public void Domain_with_scheme_path_and_query_is_normalised()
    {
        var html = TagBuilder.BuildScriptsHtml("HTTPS://Example.COM/path?query=1", apiOrigin: "");

        Assert.Equal(
            $"<script defer data-domain=\"example.com\" src=\"{Core}\"></script>",
            html);
    }

    [Fact]
    public void Domain_and_api_together()
    {
        var html = TagBuilder.BuildScriptsHtml("chosen.dev", apiOrigin: "https://proxy.example.com/");

        Assert.Equal(
            "<script defer data-domain=\"chosen.dev\" data-api=\"https://proxy.example.com\" " +
            $"src=\"{Core}\"></script>",
            html);
    }

    [Fact]
    public void The_obsolete_three_argument_overload_ignores_companion_and_emits_one_tag()
    {
#pragma warning disable CS0618 // Calling the obsolete overload is the point of this test.
        var html = TagBuilder.BuildScriptsHtml("example.com", companion: true, apiOrigin: "https://proxy.example.com/");
#pragma warning restore CS0618

        Assert.Equal(
            "<script defer data-domain=\"example.com\" data-api=\"https://proxy.example.com\" " +
            $"src=\"{Core}\"></script>",
            html);
        Assert.DoesNotContain("script.interactions.js", html);
    }

    [Fact]
    public void Api_origin_trailing_slash_is_stripped()
    {
        var html = TagBuilder.BuildScriptsHtml("", apiOrigin: "https://proxy.example.com/");

        Assert.Contains("data-api=\"https://proxy.example.com\"", html);
        Assert.DoesNotContain("proxy.example.com/\"", html);
    }

    [Fact]
    public void Script_tags_are_never_self_closed()
    {
        // A self-closed <script> is invalid HTML and every browser treats it
        // as an opening tag that swallows the rest of <head> — the same
        // lesson the Drupal TagBuilder documents as '#value' => ''.
        var html = TagBuilder.BuildScriptsHtml("example.com", apiOrigin: "");

        Assert.DoesNotContain("/>", html);
        Assert.Equal(1, CountOccurrences(html, "></script>"));
    }

    [Theory]
    [InlineData("example.com", true)]
    [InlineData("sub.example.com", true)]
    [InlineData("example.co.uk", true)]
    [InlineData("xn--exmple-cua.com", true)] // punycode label shape
    [InlineData("", false)]
    [InlineData("localhost", false)] // no dot — not what the tracker expects
    [InlineData("-example.com", false)] // leading hyphen
    [InlineData("example..com", false)] // empty label
    [InlineData("example.com/", false)] // bare input, not run through NormalizeDomain first
    [InlineData("exa mple.com", false)]
    [InlineData("example.1com", false)] // the TLD label must be letters only
    public void IsValidDomain_matches_the_documented_grammar(string domain, bool expected)
    {
        Assert.Equal(expected, TagBuilder.IsValidDomain(domain));
    }

    [Fact]
    public void NormalizeDomain_keeps_a_leading_www()
    {
        Assert.Equal("www.example.com", TagBuilder.NormalizeDomain("WWW.Example.com"));
    }

    [Fact]
    public void NormalizeDomain_strips_scheme_path_query_fragment_port_and_trailing_dot()
    {
        Assert.Equal("example.com", TagBuilder.NormalizeDomain("https://example.com:8443/some/path?x=1#y"));
        Assert.Equal("example.com", TagBuilder.NormalizeDomain("example.com."));
    }

    [Theory]
    [InlineData("https://analytics.example.com", "https://analytics.example.com")]
    [InlineData("https://analytics.example.com/", "https://analytics.example.com")]
    [InlineData("  HTTPS://Analytics.Example.COM:8443/  ", "https://analytics.example.com:8443")]
    [InlineData("https://192.168.1.10", "https://192.168.1.10")]
    [InlineData("https://localhost:8443", "https://localhost:8443")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void NormalizeServer_accepts_an_https_origin_and_treats_empty_as_Pulse_Cloud(string? input, string expected)
    {
        Assert.Equal(expected, TagBuilder.NormalizeServer(input));
    }

    [Theory]
    [InlineData("http://analytics.example.com")]
    [InlineData("analytics.example.com")]
    [InlineData("ftp://analytics.example.com")]
    [InlineData("https://")]
    [InlineData("https://analytics.example.com/pulse")]
    [InlineData("https://analytics.example.com//")]
    [InlineData("https://analytics.example.com/?a=1")]
    [InlineData("https://analytics.example.com?a=1")]
    [InlineData("https://analytics.example.com#top")]
    [InlineData("https://user@analytics.example.com")]
    [InlineData("https://analytics.example.com:")]
    [InlineData("https://analytics.example.com:0")]
    [InlineData("https://analytics.example.com:65536")]
    [InlineData("https://-bad.example.com")]
    [InlineData("https://analytics..example.com")]
    [InlineData("https://[::1]")]
    [InlineData("https://analytics.example.com\" onload=\"x")]
    [InlineData("https://analytics example.com")]
    public void NormalizeServer_refuses_anything_but_an_https_origin(string input)
    {
        Assert.Null(TagBuilder.NormalizeServer(input));
    }

    [Fact]
    public void An_empty_server_leaves_the_tag_byte_for_byte_as_before()
    {
        Assert.Equal(
            $"<script defer data-domain=\"example.com\" src=\"{Core}\"></script>",
            TagBuilder.BuildScriptsHtml("example.com", "", ""));
        Assert.Equal(
            TagBuilder.BuildScriptsHtml("example.com", apiOrigin: "https://proxy.example.com/"),
            TagBuilder.BuildScriptsHtml("example.com", "https://proxy.example.com/", null));
    }

    [Fact]
    public void A_self_hosted_server_serves_the_script_and_receives_the_events()
    {
        Assert.Equal(
            "<script defer data-domain=\"example.com\" data-api=\"https://analytics.example.com\" " +
            "src=\"https://analytics.example.com/script.js\"></script>",
            TagBuilder.BuildScriptsHtml("example.com", "", "https://analytics.example.com/"));
    }

    [Fact]
    public void The_server_takes_precedence_over_a_custom_api_origin()
    {
        Assert.Equal(
            "<script defer data-domain=\"chosen.dev\" data-api=\"https://analytics.example.com:8443\" " +
            "src=\"https://analytics.example.com:8443/script.js\"></script>",
            TagBuilder.BuildScriptsHtml("chosen.dev", "https://proxy.example.com", "https://analytics.example.com:8443"));
    }

    [Fact]
    public void A_server_that_is_not_an_https_origin_builds_no_tag()
    {
        Assert.Equal(string.Empty, TagBuilder.BuildScriptsHtml("example.com", "", "http://analytics.example.com"));
        Assert.Equal(string.Empty, TagBuilder.BuildScriptsHtml("example.com", "", "https://analytics.example.com/pulse"));
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) != -1)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}
