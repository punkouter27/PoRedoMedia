using PoRedoMedia.Shared.Enums;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.Client.Features.Library;

/// <summary>
/// Where a Library item goes to be worked on: a photo to Create, a video to Create Movie (which narrates, meme-ifies and
/// roasts films; Create takes photos only since 2026-12-03).
/// </summary>
public static class SourceLink
{
    public static string For(MediaDto media) => media.Kind == MediaKind.Video ? $"movie?film={media.Id}" : $"?source={media.Id}";

    public static string Label(MediaDto media) => media.Kind == MediaKind.Video ? "Make a movie" : "Use as source";

    public static string Icon(MediaDto media) => media.Kind == MediaKind.Video ? "movie" : "play_arrow";
}
