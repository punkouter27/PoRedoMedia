namespace PoRedoMedia.Api.Features.Render;

/// <summary>One render: the source, where the output goes, and the cues to lay over it.</summary>
/// <param name="TrimStartSeconds">Where in the source the result starts. Cue times count from here.</param>
/// <param name="TrimSeconds">How much of the source is kept from there; null = to the end.</param>
/// <param name="SoundsUnderDb">
/// How far below their usual level the meme sounds play, with the source at its full level: for a source whose own sound
/// is a narrator to be heard over them (a Create Movie clip). 0 = the usual mix; below 0 plays them louder than usual.
/// </param>
/// <param name="CaptionFontSize">The meme captions' font size.</param>
/// <param name="DramaticSilence">When true, drops source audio to silence for 0.4s right before roast punchlines.</param>
/// <param name="BassBoost">When true, applies heavy bass boost to meme sound effects.</param>
/// <param name="Bleep">When true, TV-bleeps profanity inside roast voice clips.</param>
public sealed record RenderJob(
    MediaId MediaId,
    string SourceBlobPath,
    string OutputBlobPath,
    bool AggressiveVisuals,
    IReadOnlyList<RenderVisualEntry> Cues,
    string? AspectRatio = null,
    double TrimStartSeconds = 0,
    double? TrimSeconds = null,
    double SoundsUnderDb = 0,
    int CaptionFontSize = 36,
    bool DramaticSilence = false,
    bool BassBoost = false,
    bool Bleep = false);

/// <summary>A cue as the renderer sees it: its sound, and the look around it.</summary>
/// <param name="SoundPath">
/// The sound's blob path in a <see cref="RenderJob"/>; the downloaded file's local path by the
/// time the cue reaches <see cref="FFmpegArgs"/>.
/// </param>
/// <param name="OverlayPath">Local path of the sticker image, when the cue has one that ships.</param>
/// <param name="Voice">A roast line, not a meme sound: the source audio ducks under it.</param>
/// <param name="DurationMs">How long the sound plays; 0 = unknown. Meme sounds and roast lines take turns by it.</param>
/// <param name="GainDb">
/// The gain that brings this clip to the shared loudness target, so meme sounds and roast lines
/// play at the same level. Measured by the renderer; null = left as it is.
/// </param>
/// <param name="BleepWindows">Comma-separated local start-end second ranges inside a voice clip to mute and replace with a 1 kHz bleep tone.</param>
public readonly record struct RenderVisualEntry(
    long TimestampMs,
    string SoundPath,
    string? VisualEffect,
    string? CaptionText,
    string? CaptionPosition,
    string? OverlayPath = null,
    double? OverlayX = null,
    double? OverlayY = null,
    double? OverlayScale = null,
    bool Voice = false,
    int DurationMs = 0,
    double? GainDb = null,
    string? BleepWindows = null);
