using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Ciphera.Pulse.Umbraco;

/// <summary>
/// Builds the Pulse Analytics tag markup.
/// </summary>
/// <remarks>
/// Pure logic: no ASP.NET Core types, no Umbraco services, no DI — a string
/// goes in, a string of HTML comes out. That is deliberate, for two reasons.
///
/// First, it is unit-testable without an ASP.NET Core host, which is more
/// than the same split buys the Drupal module: Drupal's equivalent class
/// still needed a full kernel test to find out what its renderer did with
/// <c>'defer' =&gt; TRUE</c> (a bare <c>defer</c> there; a Docusaurus
/// minifier serialises the same intent as <c>defer="defer"</c> — two
/// platforms, same input, different bytes). A TagHelper's output buffer has
/// no such rendering layer in between: whatever this class returns is what
/// ships, byte for byte, so the one test suite is the proof for both logic
/// and bytes.
///
/// Second, the domain grammar and the URLs are copied from the other Pulse integrations
/// (Drupal, Joomla, TYPO3, Astro) rather than re-derived — two Pulse install
/// surfaces disagreeing about what the tag looks like is a drift bug waiting
/// to happen.
/// </remarks>
public static class TagBuilder
{
    /// <summary>The Pulse tracker.</summary>
    public const string ScriptUrl = "https://js.ciphera.net/script.js";

    /// <summary>
    /// A registrable hostname. Labels of letters, digits and hyphens, at
    /// least one dot, a letter-only TLD. The value lands inside an HTML
    /// attribute and this shape cannot carry a quote, a space or a bracket —
    /// <see cref="BuildScriptsHtml(string, string, string)"/> HTML-encodes it anyway, so this is the
    /// first of two guards, not the only one, the same relationship Drupal's
    /// TagBuilder has with Drupal's own attribute escaping.
    /// </summary>
    private static readonly Regex DomainPattern = new(
        @"^(?=.{1,253}$)(?!-)[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*\.[a-z]{2,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// The host of a self-hosted server: dot-separated labels of letters,
    /// digits and hyphens. Looser than <see cref="DomainPattern"/> on purpose:
    /// a server may sit on an internal name or an IPv4 address, and it does
    /// not have to be a site registered in Pulse. It still cannot carry a
    /// quote, a space, a bracket or a slash.
    /// </summary>
    private static readonly Regex ServerHostPattern = new(
        @"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ServerOrigin = new(
        @"^https://([^/?#@:\s]+)(?::([0-9]{1,5}))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SchemePrefix = new(@"^[a-z][a-z0-9+.\-]*://", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PathOrQueryOrFragment = new(@"[/?#].*$", RegexOptions.Compiled);
    private static readonly Regex PortSuffix = new(@":.*$", RegexOptions.Compiled);

    /// <summary>
    /// Lower-cases a domain and strips a scheme, path, port and trailing dot.
    /// Keeps "www." — the Pulse site may be registered either way.
    /// </summary>
    public static string NormalizeDomain(string? input)
    {
        var value = (input ?? string.Empty).Trim().ToLowerInvariant();
        value = SchemePrefix.Replace(value, string.Empty);
        value = PathOrQueryOrFragment.Replace(value, string.Empty);
        value = PortSuffix.Replace(value, string.Empty);
        return value.TrimEnd('.');
    }

    /// <summary>Whether a normalised domain is a registrable hostname.</summary>
    public static bool IsValidDomain(string domain) => DomainPattern.IsMatch(domain);

    /// <summary>
    /// Normalises the address of a self-hosted Pulse server (Community
    /// Edition). Accepts an https origin only: the scheme, a host and an
    /// optional port. One trailing slash is dropped, and the scheme and host
    /// are lower-cased, since both are case-insensitive. Anything else (http,
    /// a user name, a path, a query, a fragment, a port outside 1 to 65535)
    /// is refused.
    /// </summary>
    /// <returns>
    /// An empty string when the setting is empty (Pulse Cloud), the origin
    /// when it is valid, or <c>null</c> when it is not a valid https origin.
    /// </returns>
    public static string? NormalizeServer(string? input)
    {
        var value = (input ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return string.Empty;
        }

        if (value.EndsWith('/'))
        {
            value = value[..^1];
        }

        var match = ServerOrigin.Match(value);
        if (!match.Success)
        {
            return null;
        }

        var host = match.Groups[1].Value.ToLowerInvariant();
        if (host.Length > 253 || !ServerHostPattern.IsMatch(host))
        {
            return null;
        }

        var origin = "https://" + host;
        if (match.Groups[2].Success)
        {
            var port = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (port < 1 || port > 65535)
            {
                return null;
            }

            origin += ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return origin;
    }

    /// <summary>
    /// Builds the <c>&lt;script&gt;</c> tag(s) for the given configuration.
    /// </summary>
    /// <param name="domain">
    /// The domain this site is registered under in Pulse, or empty to let
    /// the tracker auto-detect the browser's hostname. An invalid non-empty
    /// domain is dropped rather than injected, and the tag falls back to
    /// auto-detection — the same working install, one attribute short.
    /// </param>
    /// <param name="apiOrigin">A custom API origin, or empty for the default.</param>
    /// <returns>
    /// One <c>&lt;script&gt;</c> element, already HTML-escaped and ready to
    /// write to the response. The tracker loads its interactions script by
    /// itself when the site's settings in Pulse ask for it. Never a self-closing
    /// <c>&lt;script /&gt;</c> — a self-closed script tag is invalid HTML and
    /// browsers treat it as an opening tag that swallows the rest of the
    /// head, the same lesson Drupal's TagBuilder carries as
    /// <c>'#value' =&gt; ''</c>.
    /// </returns>
    public static string BuildScriptsHtml(string? domain, string? apiOrigin)
        => BuildScriptsHtml(domain, apiOrigin, server: string.Empty);

    /// <summary>
    /// Builds the <c>&lt;script&gt;</c> tag, optionally for a self-hosted
    /// Pulse server (Community Edition).
    /// </summary>
    /// <param name="domain">As in the two-argument overload.</param>
    /// <param name="apiOrigin">
    /// A custom API origin, or empty for the default. Not used when
    /// <paramref name="server"/> is set, because that server receives the
    /// events.
    /// </param>
    /// <param name="server">
    /// The address of a self-hosted Pulse server, or empty for Pulse Cloud.
    /// When set, the tag loads <c>&lt;server&gt;/script.js</c> and carries
    /// <c>data-api="&lt;server&gt;"</c>.
    /// </param>
    /// <returns>
    /// One <c>&lt;script&gt;</c> element, or an empty string when
    /// <paramref name="server"/> is not a valid https origin: falling back to
    /// Pulse Cloud would send the visits somewhere the site owner did not
    /// choose. <see cref="PulseAnalyticsOptionsValidator"/> stops the site at
    /// startup before configuration can carry such a value.
    /// </returns>
    public static string BuildScriptsHtml(string? domain, string? apiOrigin, string? server)
    {
        var normalizedServer = NormalizeServer(server);
        if (normalizedServer is null)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();

        sb.Append("<script defer");

        var normalizedDomain = NormalizeDomain(domain);
        if (normalizedDomain.Length > 0 && IsValidDomain(normalizedDomain))
        {
            sb.Append(" data-domain=\"").Append(WebUtility.HtmlEncode(normalizedDomain)).Append('"');
        }

        var api = normalizedServer.Length > 0
            ? normalizedServer
            : (apiOrigin ?? string.Empty).Trim().TrimEnd('/');
        if (api.Length > 0)
        {
            sb.Append(" data-api=\"").Append(WebUtility.HtmlEncode(api)).Append('"');
        }

        var src = normalizedServer.Length > 0 ? normalizedServer + "/script.js" : ScriptUrl;
        sb.Append(" src=\"").Append(WebUtility.HtmlEncode(src)).Append("\"></script>");

        return sb.ToString();
    }

    /// <summary>
    /// The pre-1.1.0 signature. <paramref name="companion"/> is ignored: the
    /// result is the same single tag as the two-argument overload.
    /// </summary>
    [Obsolete("The companion argument has been ignored since 1.1.0: use BuildScriptsHtml(domain, apiOrigin).")]
    public static string BuildScriptsHtml(string? domain, bool companion, string? apiOrigin)
        => BuildScriptsHtml(domain, apiOrigin);
}
