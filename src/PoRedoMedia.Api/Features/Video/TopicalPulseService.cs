using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PoRedoMedia.Api.Features.Video;

/// <summary>
/// Provides a lightweight, cached daily topical brief (current date + trending headlines) for the
/// meme director and roast writer. Never throws or blocks rendering when offline or in Test mode.
/// </summary>
public sealed partial class TopicalPulseService(
    IHttpClientFactory httpClientFactory,
    IHostEnvironment environment,
    IConfiguration configuration,
    ILogger<TopicalPulseService> logger) : IDisposable
{
    public const string HttpClientName = "topical-pulse";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(6);
    private static readonly string[] FeedUrls =
    [
        "https://news.google.com/rss?hl=en-US&gl=US&ceid=US:en",
        "https://news.google.com/rss/headlines/section/topic/ENTERTAINMENT?hl=en-US&gl=US&ceid=US:en",
    ];

    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _cached;
    private DateTimeOffset _expiresAt;

    public async Task<string> GetBriefAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (_cached is not null && now < _expiresAt)
            return _cached;

        await _gate.WaitAsync(ct);
        try
        {
            now = DateTimeOffset.UtcNow;
            if (_cached is not null && now < _expiresAt)
                return _cached;

            var dateHeader = now.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
            if (MockAi.IsEnabled(configuration, environment))
            {
                _cached = $"Current date: {dateHeader}. Internet-culture pulse: AI hype fatigue, overpriced subscriptions, terminally online podcast takes, algorithm-brain scrolling, corporate jargon.";
                _expiresAt = now.Add(CacheTtl);
                return _cached;
            }

            var headlines = new List<string>();
            var client = httpClientFactory.CreateClient(HttpClientName);
            foreach (var url in FeedUrls)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(4));
                    var xml = await client.GetStringAsync(url, timeout.Token);
                    headlines.AddRange(ParseRssHeadlines(xml, max: 4));
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Topical pulse feed unavailable: {FeedUrl}", url);
                }
            }

            var unique = headlines.Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
            _cached = unique.Count > 0
                ? $"Current date: {dateHeader}. Trending headlines: {string.Join(" | ", unique)}"
                : $"Current date: {dateHeader}. Internet-culture pulse: AI hype fatigue, overpriced subscriptions, influencer outrage cycles, podcast bros, corporate jargon.";
            _expiresAt = now.Add(CacheTtl);
            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }

    public static IReadOnlyList<string> ParseRssHeadlines(string xml, int max = 6)
    {
        if (string.IsNullOrWhiteSpace(xml) || max <= 0)
            return [];

        try
        {
            var doc = XDocument.Parse(xml);
            return [.. doc.Descendants("item")
                .Select(item => item.Element("title")?.Value)
                .Select(CleanHeadline)
                .Where(t => t.Length >= 8)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(max)];
        }
        catch (System.Xml.XmlException)
        {
            return [];
        }
    }

    private static string CleanHeadline(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        var stripped = HtmlTagRegex().Replace(WebUtility.HtmlDecode(raw), " ");
        // Drop trailing " - Publisher" suffix common in Google News RSS titles.
        var dash = stripped.LastIndexOf(" - ", StringComparison.Ordinal);
        if (dash > 15)
            stripped = stripped[..dash];
        var compact = WhitespaceRegex().Replace(stripped, " ").Trim();
        return compact.Length <= 90 ? compact : compact[..87].TrimEnd() + "...";
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    public void Dispose() => _gate.Dispose();
}
