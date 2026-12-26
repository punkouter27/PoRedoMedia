using PoRedoMedia.Movie.Library;
using PoRedoMedia.Movie.Render;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.Api.Features.Movies;

// A movie's clips: their order, their words and voices, and their pictures.
public sealed partial class MovieStudio
{

    /// <summary>One change that needs no service: it is applied, saved and can be undone.</summary>
    /// <returns>Why it could not be made, or null.</returns>
    public string? Apply(OpenMovie open, MovieEdit edit)
    {
        Guid Clip() => edit.ClipId ?? throw new ArgumentException("That change needs a clip.");
        try
        {
            return edit.Op switch
            {
                "rename" => edit.Text?.Trim() is { Length: > 0 } title ? Edit(open, e => EpisodeEditor.Rename(e, title)) : null,
                "number" => edit.Index is >= 1 and <= 999 and var number ? Edit(open, e => EpisodeEditor.SetNumber(e, number)) : "An episode number is 1 to 999.",
                "addClip" or "kind" or "removeVideo" => "Every clip is one of your own videos. To add one, start a new movie with it on the Films step, or put a video on a clip from its Picture tab.",
                "duplicateClip" => Duplicate(open, Clip()),
                "removeClip" => Edit(open, e => EpisodeEditor.RemoveClip(e, Clip())),
                "clipTitle" => edit.Text?.Trim() is { Length: > 0 } title ? Edit(open, e => EpisodeEditor.SetClipTitle(e, Clip(), title)) : null,
                "visualPrompt" => edit.Text?.Trim() is { Length: > 0 } prompt ? Edit(open, e => EpisodeEditor.SetVisualPrompt(e, Clip(), prompt)) : null,
                "reorder" => edit.Order is { } order && order.Length == open.Episode.Clips.Count ? Edit(open, e => EpisodeEditor.Reorder(e, order)) : null,
                "hostVisible" => Edit(open, e => EpisodeEditor.SetHostVisible(e, Clip(), edit.Flag == true)),
                "useTake" => Edit(open, e => EpisodeEditor.UseEarlierTake(e, Clip(), edit.Index ?? 0)),
                "robotView" => Edit(open, e => EpisodeEditor.SetRobotView(e, Clip(), edit.Flag == true)),
                "removeMusic" => Edit(open, e => EpisodeEditor.SetMusic(e, null)),
                "memes" => Edit(open, e => EpisodeEditor.SetMemes(e, Clip(), edit.Flag != false)),
                "dialogue" => EditDialogue(open, Clip(), edit.Text),
                "ownSound" => Edit(open, e => EpisodeEditor.SetOwnSound(e, Clip(), edit.Flag == true)),
                "burnCaptions" => Edit(open, e => EpisodeEditor.SetBurnCaptions(e, edit.Flag == true)),
                "roastVoice" => NormalizeRoastVoice(edit.Text) is { } voice ? Edit(open, e => EpisodeEditor.SetRoastVoice(e, voice)) : "That roast voice is not known.",
                "crudeRoast" => Edit(open, e => EpisodeEditor.SetCrudeRoast(e, edit.Flag == true)),
                "narrator" => Edit(open, e => e with { Clips = [.. e.Clips.Select(c => c with { Narrator = NarratorChoice.Parse(edit.Text) is var n && n != NarratorChoice.Default ? n.Encode() : null })] }),
                "memeMix" => MemeMix.Parse(edit.Text) is { } mix ? Edit(open, e => EpisodeEditor.SetMemeLevels(e, mix.Encode())) : "Those meme levels are not known.",
                "roastContext" => Edit(open, e => EpisodeEditor.SetRoastContext(e, edit.Text)),
                "seriesLook" => UseSeriesLook(open),
                _ => "That change is not known.",
            };
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            return e.Message;
        }
    }

    private string? EditDialogue(OpenMovie open, Guid clipId, string? text)
    {
        var clip = open.Episode.Clips.FirstOrDefault(c => c.Id == clipId);
        if (clip is null) return "This clip is no longer in the movie.";
        var cleaned = (text ?? "").Trim();
        if (cleaned.Length == 0 && !clip.OwnSound)
            return "Dialogue cannot be empty for a narrated clip.";
        return Edit(open, e => EpisodeEditor.SetDialogue(e, clipId, cleaned, stale: false));
    }

    private string? Duplicate(OpenMovie open, Guid clipId)
    {
        if (open.Episode.Clips.FirstOrDefault(c => c.Id == clipId) is not { } clip) return null;
        var copy = EpisodeEditor.Copy(clip);
        // The copy says the same words, so it is given the same recordings and not recorded, and paid for, again.
        EpisodeBuilder.CopyRecordings(clip.Id, copy.Id, open.Folder);
        return Edit(open, e => EpisodeEditor.AddClip(e, clipId, copy));
    }

    private string? UseSeriesLook(OpenMovie open)
    {
        var show = BeatPlan.ShowOf(open.Episode.Structure);
        var kit = SeriesKit.Load(KitFolder(show), show);
        var music = SeriesKit.PathOf(KitFolder(show), kit.Music) is { } track ? Import(track, open.Folder, "music-" + Path.GetFileName(track)) : null;
        return Edit(open, e => EpisodeEditor.UseSeriesLook(e, kit, music));
    }

    /// <summary>True when the movie's look, captions or outro music are no longer the series' own.</summary>
    private bool OffSeriesLook(OpenMovie open)
    {
        var show = BeatPlan.ShowOf(open.Episode.Structure);
        var kit = SeriesKit.Load(KitFolder(show), show);
        return EpisodeEditor.UseSeriesLook(open.Episode, kit, open.Episode.MusicPath) != open.Episode
            || (kit.Music is { } music && SeriesKit.PathOf(KitFolder(show), music) is not null && Path.GetFileName(open.Episode.MusicPath ?? "") != "music-" + music);
    }

    // ---- Pictures ----

    private static string Count(int n, string thing) => n == 1 ? $"1 {thing}" : $"{n} {thing}s";

}
