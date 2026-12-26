using System.Text.Encodings.Web;
using PoRedoMedia.Shared.Enums;

namespace PoRedoMedia.Api.Features.Sharing;

/// <summary>The public page a share link opens.</summary>
internal static class SharePage
{
    /// <summary>A self-contained page: link previewers and visitors never load the app itself.</summary>
    public static string Render(MediaItem item, string url, int views)
    {
        var encode = HtmlEncoder.Default;
        var title = encode.Encode(item.Title);
        var body = item.Kind switch
        {
            MediaKind.Image => $"""<img src="{url}/content" alt="{title}">""",
            MediaKind.Video => $"""<video src="{url}/content" poster="{url}/thumb" controls playsinline preload="metadata"></video>""",
            _ => $"""<audio src="{url}/content" controls></audio>""",
        };
        if (item.Text is not null)
            body += $"<pre>{encode.Encode(item.Text)}</pre>";

        body += $"<p>{views} {(views == 1 ? "view" : "views")}</p>";

        var preview = item.Kind == MediaKind.Audio ? "" : $"""<meta property="og:image" content="{url}/{(item.Kind == MediaKind.Image ? "content" : "thumb")}">""";
        if (item.Kind == MediaKind.Video)
            preview += $"""<meta property="og:video" content="{url}/content"><meta property="og:video:type" content="video/mp4">""";

        return Shell(
            title, $"<h1>{title}</h1>{body}",
            $"""<meta property="og:title" content="{title}"><meta property="og:url" content="{url}"><meta property="og:site_name" content="PoRedoMedia">{preview}""");
    }

    public static string RenderBundle(ShareBundle bundle, IReadOnlyList<MediaItem> items, string url, int views)
    {
        var encode = HtmlEncoder.Default;
        var title = encode.Encode(bundle.Title);
        var cards = new System.Text.StringBuilder();
        foreach (var item in items)
        {
            var itemTitle = encode.Encode(item.Title);
            var mediaHtml = item.Kind switch
            {
                MediaKind.Image => $"""<img src="{url}/{item.Id}/content" alt="{itemTitle}" loading="lazy">""",
                MediaKind.Video => $"""<video src="{url}/{item.Id}/content" poster="{url}/{item.Id}/thumb" controls playsinline preload="metadata"></video>""",
                _ => $"""<audio src="{url}/{item.Id}/content" controls></audio>""",
            };
            var textHtml = item.Text is not null ? $"<pre>{encode.Encode(item.Text)}</pre>" : "";
            cards.Append(System.Globalization.CultureInfo.InvariantCulture, $"""<article class="card"><h2>{itemTitle}</h2>{mediaHtml}{textHtml}</article>""");
        }
        var body = $"<h1>{title}</h1><p>{items.Count} {(items.Count == 1 ? "item" : "items")} · {views} {(views == 1 ? "view" : "views")}</p><div class=\"grid\">{cards}</div>";
        var firstVisual = items.FirstOrDefault(i => i.Kind != MediaKind.Audio);
        var preview = firstVisual is null ? "" : $"""<meta property="og:image" content="{url}/{firstVisual.Id}/{(firstVisual.Kind == MediaKind.Image ? "content" : "thumb")}">""";
        return Shell(
            title, body,
            $"""<meta property="og:title" content="{title}"><meta property="og:url" content="{url}"><meta property="og:site_name" content="PoRedoMedia">{preview}""");
    }

    public static string Shell(string title, string body, string head) => $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex">
        <title>{{title}} · PoRedoMedia</title>
        {{head}}
        <style>
        body { margin: 0; padding: 1.5rem 1rem; background: #f4f5f7; color: #16181d; font: 16px/1.5 system-ui, sans-serif; }
        main { max-width: 960px; margin: 0 auto; }
        h1 { font-size: 1.4rem; overflow-wrap: anywhere; }
        h2 { font-size: 1.05rem; margin: 0 0 .5rem; overflow-wrap: anywhere; }
        .grid { display: grid; gap: 1rem; grid-template-columns: repeat(auto-fit, minmax(280px, 1fr)); }
        .card { background: #fff; border-radius: 8px; padding: .9rem; box-shadow: 0 1px 4px rgba(0,0,0,.08); }
        img, video { max-width: 100%; max-height: 80vh; border-radius: 6px; background: #e3e6eb; }
        audio { width: 100%; }
        pre { white-space: pre-wrap; font: inherit; }
        footer { margin-top: 2rem; color: #4b5563; }
        </style>
        </head>
        <body><main>{{body}}<footer>Made with PoRedoMedia</footer></main></body>
        </html>
        """;
}
