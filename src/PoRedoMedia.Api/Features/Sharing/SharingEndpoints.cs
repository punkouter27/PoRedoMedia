using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.Api.Features.Sharing;

public static class SharingEndpoints
{
    public static IEndpointRouteBuilder MapSharing(this IEndpointRouteBuilder app)
    {
        var owner = app.MapGroup("/api/media/{id}/share").RequireAntiforgeryValidation();
        owner.MapGet("/", GetShareAsync);
        owner.MapPost("/", ShareAsync);
        owner.MapDelete("/", StopSharingAsync);

        var bundles = app.MapGroup("/api/share/bundle").RequireAntiforgeryValidation();
        bundles.MapPost("/", CreateBundleAsync);

        // The public side. Each route re-checks the link, so a revoked one stops working at once.
        app.MapGet("/v/{token}", PageAsync).AllowAnonymous();
        app.MapGet("/v/{token}/content", (string token, HttpContext http, ShareLinkStore links, IMediaRepository media, BlobDelivery delivery, CancellationToken ct) =>
            ServeAsync(token, http, links, media, delivery, thumbnail: false, ct)).AllowAnonymous();
        app.MapGet("/v/{token}/thumb", (string token, HttpContext http, ShareLinkStore links, IMediaRepository media, BlobDelivery delivery, CancellationToken ct) =>
            ServeAsync(token, http, links, media, delivery, thumbnail: true, ct)).AllowAnonymous();

        app.MapGet("/b/{token}", BundlePageAsync).AllowAnonymous();
        app.MapGet("/b/{token}/{mediaId:guid}/content", (string token, Guid mediaId, HttpContext http, ShareLinkStore links, IMediaRepository media, BlobDelivery delivery, CancellationToken ct) =>
            ServeBundleItemAsync(token, MediaId.From(mediaId), http, links, media, delivery, thumbnail: false, ct)).AllowAnonymous();
        app.MapGet("/b/{token}/{mediaId:guid}/thumb", (string token, Guid mediaId, HttpContext http, ShareLinkStore links, IMediaRepository media, BlobDelivery delivery, CancellationToken ct) =>
            ServeBundleItemAsync(token, MediaId.From(mediaId), http, links, media, delivery, thumbnail: true, ct)).AllowAnonymous();
        return app;
    }

    private static async Task<Results<Ok<ShareLinkDto>, NotFound>> GetShareAsync(
        MediaId id, ClaimsPrincipal user, HttpContext http, IMediaRepository media, ShareLinkStore links, IConfiguration configuration, CancellationToken ct)
    {
        var item = await media.GetAsync(UserId.From(user), id, ct);
        if (item is not { Status: MediaStatus.Ready, ShareToken: { } token })
            return TypedResults.NotFound();

        var link = await links.GetAsync(token, ct);
        if (link is null)
            return TypedResults.NotFound();

        return TypedResults.Ok(new ShareLinkDto($"{BaseUrl(http, configuration)}/v/{token}", link.Views, link.SharedAt));
    }

    /// <summary>
    /// Returns the item's link, creating it on first use. Sharing twice gives the same link.
    /// </summary>
    private static async Task<Results<Ok<ShareLinkDto>, NotFound>> ShareAsync(
        MediaId id, ClaimsPrincipal user, HttpContext http, IMediaRepository media, ShareLinkStore links, IConfiguration configuration, CancellationToken ct)
    {
        var item = await media.GetAsync(UserId.From(user), id, ct);
        if (item is not { Status: MediaStatus.Ready })
            return TypedResults.NotFound();

        ShareLink? link = null;
        if (item.ShareToken is null)
        {
            item = item with { ShareToken = ShareLinkStore.NewToken() };
            await links.AddAsync(item.ShareToken, item.Owner, item.Id, ct);
            await media.SaveAsync(item, ct);
        }
        else
        {
            link = await links.GetAsync(item.ShareToken, ct);
        }

        return TypedResults.Ok(new ShareLinkDto($"{BaseUrl(http, configuration)}/v/{item.ShareToken}", link?.Views ?? 0, link?.SharedAt ?? DateTimeOffset.UtcNow));
    }

    private static async Task<Results<Ok<ShareBundleDto>, ProblemHttpResult>> CreateBundleAsync(
        ShareBundleRequest request, ClaimsPrincipal user, HttpContext http, IMediaRepository media, ShareLinkStore links, IConfiguration configuration, CancellationToken ct)
    {
        var ids = (request.MediaIds ?? []).Distinct().Take(25).ToArray();
        if (ids.Length == 0)
            return TypedResults.Problem(detail: "Select at least one item to share.", statusCode: StatusCodes.Status400BadRequest);

        var owner = UserId.From(user);
        var owned = new List<MediaId>();
        foreach (var raw in ids)
        {
            var id = MediaId.From(raw);
            if (await media.GetAsync(owner, id, ct) is { Status: MediaStatus.Ready })
                owned.Add(id);
        }
        if (owned.Count == 0)
            return TypedResults.Problem(detail: "None of the selected items could be shared.", statusCode: StatusCodes.Status404NotFound);

        var title = string.IsNullOrWhiteSpace(request.Title) ? $"Shared collection ({owned.Count})" : request.Title.Trim()[..Math.Min(request.Title.Trim().Length, 120)];
        var token = ShareLinkStore.NewToken();
        await links.AddBundleAsync(token, owner, title, owned, ct);
        return TypedResults.Ok(new ShareBundleDto($"{BaseUrl(http, configuration)}/b/{token}", owned.Count, 0));
    }

    private static async Task<IResult> BundlePageAsync(
        string token, HttpContext http, ShareLinkStore links, IMediaRepository media, IConfiguration configuration, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; img-src * data:; media-src *; style-src 'unsafe-inline'; frame-ancestors 'none'";

        if (await links.GetBundleAsync(token, ct) is { } bundle)
        {
            var items = new List<MediaItem>();
            foreach (var id in bundle.MediaIds)
                if (await media.GetAsync(bundle.Owner, id, ct) is { Status: MediaStatus.Ready } item)
                    items.Add(item);
            if (items.Count > 0)
            {
                await links.CountBundleViewAsync(token, ct);
                return Results.Content(
                    SharePage.RenderBundle(bundle, items, $"{BaseUrl(http, configuration)}/b/{token}", bundle.Views + 1),
                    "text/html; charset=utf-8");
            }
        }

        return Results.Content(SharePage.Shell("Link not available", "<h1>This collection is no longer available</h1><p>It was turned off, or the items were deleted.</p>", ""),
            "text/html; charset=utf-8", statusCode: StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> ServeBundleItemAsync(
        string token, MediaId mediaId, HttpContext http, ShareLinkStore links, IMediaRepository media, BlobDelivery delivery, bool thumbnail, CancellationToken ct)
    {
        if (await links.GetBundleAsync(token, ct) is not { } bundle || !bundle.MediaIds.Contains(mediaId))
            return Results.NotFound();
        if (await media.GetAsync(bundle.Owner, mediaId, ct) is not { Status: MediaStatus.Ready } item)
            return Results.NotFound();
        return await delivery.ServeAsync(http, thumbnail ? MediaBlobPaths.Thumbnail(item.Id) : item.SourcePath, lifetime: BlobDelivery.SharedLinkLifetime, ct: ct);
    }

    private static async Task<Results<NoContent, NotFound>> StopSharingAsync(
        MediaId id, ClaimsPrincipal user, IMediaRepository media, ShareLinkStore links, CancellationToken ct)
    {
        var item = await media.GetAsync(UserId.From(user), id, ct);
        if (item is null)
            return TypedResults.NotFound();

        if (item.ShareToken is not null)
        {
            // The link row goes first: it is what the public routes check.
            await links.RevokeAsync(item.ShareToken, ct);
            await media.SaveAsync(item with { ShareToken = null }, ct);
        }

        return TypedResults.NoContent();
    }

    private static async Task<MediaItem?> SharedItemAsync(string token, ShareLinkStore links, IMediaRepository media, CancellationToken ct) =>
        await links.ResolveAsync(token, ct) is { } link
        && await media.GetAsync(link.Owner, link.Media, ct) is { Status: MediaStatus.Ready } item
        && item.ShareToken == token
            ? item
            : null;

    private static async Task<IResult> ServeAsync(
        string token, HttpContext http, ShareLinkStore links, IMediaRepository media, BlobDelivery delivery, bool thumbnail, CancellationToken ct) =>
        await SharedItemAsync(token, links, media, ct) is { } item
            ? await delivery.ServeAsync(http, thumbnail ? MediaBlobPaths.Thumbnail(item.Id) : item.SourcePath, lifetime: BlobDelivery.SharedLinkLifetime, ct: ct)
            : Results.NotFound();

    /// <summary>The configured public address when there is one: a Host header is the caller's to choose.</summary>
    private static string BaseUrl(HttpContext http, IConfiguration configuration) =>
        configuration[ConfigKeys.AppPublicBaseUrl] is { Length: > 0 } configured
            ? configured.TrimEnd('/')
            : $"{http.Request.Scheme}://{http.Request.Host}";

    private static async Task<IResult> PageAsync(
        string token, HttpContext http, ShareLinkStore links, IMediaRepository media, IConfiguration configuration, CancellationToken ct)
    {
        // Never cached: a revoked link must stop working immediately, including in a shared cache.
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; img-src * data:; media-src *; style-src 'unsafe-inline'; frame-ancestors 'none'";

        if (await SharedItemAsync(token, links, media, ct) is { } item && await links.GetAsync(token, ct) is { } link)
        {
            await links.CountViewAsync(token, ct);
            return Results.Content(
                SharePage.Render(item, $"{BaseUrl(http, configuration)}/v/{token}", link.Views + 1), "text/html; charset=utf-8");
        }

        return Results.Content(SharePage.Shell("Link not available", "<h1>This link is no longer available</h1><p>It was turned off, or the item was deleted.</p>", ""),
            "text/html; charset=utf-8", statusCode: StatusCodes.Status404NotFound);
    }
}
