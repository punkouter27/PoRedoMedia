using PoRedoMedia.Shared.Enums;

namespace PoRedoMedia.Shared.Models;

/// <summary>One item in a user's gallery. <c>Url</c> and <c>ThumbUrl</c> are app routes that redirect to storage.</summary>
public sealed record MediaDto(
    Guid Id,
    MediaKind Kind,
    string Title,
    string Origin,
    Guid? ParentId,
    string ContentType,
    long SizeBytes,
    double? DurationSeconds,
    bool Pinned,
    bool Shared,
    DateTimeOffset CreatedAt,
    string Url,
    string ThumbUrl,
    string? Text = null,
    string? Detail = null,
    string? Summary = null);

public sealed record UploadRequest(string FileName, long SizeBytes);

/// <summary>Where to PUT the file. The link is valid for one blob and expires.</summary>
public sealed record UploadTicket(Guid Id, string UploadUrl, DateTimeOffset ExpiresAt);

public sealed record MediaUpdateRequest(string? Title, bool? Pinned);

/// <summary>
/// How much storage the caller takes, measured: Library blobs plus Create Movie files (<c>MovieBytes</c>, already in
/// <c>UsedBytes</c>), against their allowance. Uploads past it are refused.
/// </summary>
public sealed record StorageUsageDto(long UsedBytes, long LimitBytes, int Items, long MovieBytes = 0)
{
    public long LeftBytes => Math.Max(0, LimitBytes - UsedBytes);
}

/// <summary>What Delete all did: items gone, and items kept because a run was still using them.</summary>
public sealed record DeleteAllResult(int Deleted, int Kept);

/// <summary>Frames sampled from a video in the browser, as image data URLs, with each frame's time in seconds.</summary>
public sealed record FrameUploadRequest(List<string> Frames, List<double>? Timestamps = null);

public sealed record FramesResult(int FramesStored, int MomentsFound);

/// <summary>The public address of a shared item, with its view count and when it was shared.</summary>
public sealed record ShareLinkDto(string Url, int Views = 0, DateTimeOffset? SharedAt = null);

/// <summary>Creates one public share link covering multiple Library items.</summary>
public sealed record ShareBundleRequest(Guid[] MediaIds, string? Title = null);

/// <summary>The public address of a shared bundle of Library items.</summary>
public sealed record ShareBundleDto(string Url, int Count, int Views = 0);

