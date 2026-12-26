using System.Globalization;
using System.Text;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.Api.Features.Render;

/// <summary>
/// Every ffmpeg command line the app runs, as pure functions of their inputs — the highest-risk
/// string building in the render path, so it is kept apart from the process and queue plumbing
/// and unit-tested directly.
/// </summary>
internal static partial class FFmpegArgs
{
    /// <summary>The meme captions' usual font size (<see cref="MemeMix.CaptionFontSizes"/> has the others).</summary>
    internal const int CaptionFontSize = 36;

    /// <summary>PCM rate decoded for the envelope. Loudness needs no more; it keeps the decode cheap.</summary>
    internal const int EnvelopeSampleRate = 8000;

    /// <summary>
    /// One decode, two outputs: the speech MP3 (mono 16 kHz at 48 kbps — what speech recognition
    /// uses, ~360 KB a minute, far under the 25 MB transcription upload limit) and raw 8 kHz PCM
    /// for the loudness envelope. The whole source is decoded, not the trim window: the analysis
    /// starts right after upload, before the user has picked a trim, and is shifted later.
    /// </summary>
    internal static string BuildSourceAudioArgs(string sourcePath, string? speechDestinationPath, string pcmPath)
    {
        var sb = new StringBuilder($"-i \"{sourcePath}\"");
        if (!string.IsNullOrWhiteSpace(speechDestinationPath))
            sb.Append(CultureInfo.InvariantCulture, $" -map 0:a:0 -vn -ac 1 -ar 16000 -c:a libmp3lame -b:a 48k -y \"{speechDestinationPath}\"");
        sb.Append(CultureInfo.InvariantCulture, $" -map 0:a:0 -vn -ac 1 -ar {EnvelopeSampleRate} -f s16le -y \"{pcmPath}\"");
        return sb.ToString();
    }

    /// <summary>
    /// The sticker's PNG on disk, or null when the id is not one of the stickers that ship. The id
    /// becomes part of a file path, so only a whitelisted one is ever combined into it.
    /// </summary>
    internal static string? ResolveOverlayAssetPath(string? overlayAssetId)
    {
        if (!DirectorScripts.Stickers.Contains(overlayAssetId))
            return null;

        var fileName = overlayAssetId + ".png";
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "overlays", fileName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The whole render command: inputs, the -filter_complex, and the encode settings.
    /// Audio: keeps the original video audio and layers each meme sound on top (adelay + amix),
    /// with a limiter to prevent clipping.
    /// Video: chains the base look and the meme text, then applies each cue's windowed visual effect and
    /// sticker overlay as a separate pass so they only affect their own time range.
    /// </summary>
    internal static string BuildFFmpegArgs(
        string sourcePath,
        IReadOnlyList<RenderVisualEntry> entries,
        string outputPath,
        bool aggressiveVisuals,
        double sourceDurationSeconds,
        bool sourceHasAudio,
        string? aspectRatio = null,
        double trimStartSeconds = 0,
        double sourceVolume = 0.85,
        int captionFontSize = CaptionFontSize,
        bool dramaticSilence = false,
        bool bassBoost = false)
    {
        var sb = new StringBuilder();

        // Input 0: source video. A trim seeks the input, so every time in the filter graph already
        // counts from the trimmed start; the -t further down ends it.
        if (trimStartSeconds > 0)
            sb.Append(CultureInfo.InvariantCulture, $"-ss {trimStartSeconds:0.###} ");
        sb.Append(CultureInfo.InvariantCulture, $"-i \"{sourcePath}\"");

        // Inputs 1..N: sound files. A cue without one (a caption or sticker whose sound waited or
        // was muted, see TurnTaking) only shows.
        var audible = entries.Where(e => !string.IsNullOrEmpty(e.SoundPath)).ToList();
        foreach (var entry in audible)
            sb.Append(CultureInfo.InvariantCulture, $" -i \"{entry.SoundPath}\"");

        // Overlay inputs (distinct file paths to avoid duplicate inputs)
        var overlayEntries = entries.Where(e => !string.IsNullOrEmpty(e.OverlayPath)).ToList();
        var distinctOverlays = overlayEntries.Select(e => e.OverlayPath!).Distinct().ToList();
        var overlayInputMap = new Dictionary<string, int>();
        for (var i = 0; i < distinctOverlays.Count; i++)
        {
            var inputIndex = audible.Count + 1 + i;
            overlayInputMap[distinctOverlays[i]] = inputIndex;
            sb.Append(CultureInfo.InvariantCulture, $" -i \"{distinctOverlays[i]}\"");
        }

        var videoChain = BuildVideoFilterChain(entries, aggressiveVisuals, aspectRatio, captionFontSize);
        var hasBaseVideoFilters = !string.IsNullOrWhiteSpace(videoChain);

        // Cue-scoped visual effects. Each is applied on a full-size branch that is overlaid back
        // only inside its cue's window — see the note on BuildVideoFilterChain.
        var effectCues = entries.Where(e => ResolveWindowedEffectFilter(e.VisualEffect) is not null).ToList();
        var hasAdvancedVideo = effectCues.Count > 0 || overlayEntries.Count > 0;
        var hasVideoFilters = hasBaseVideoFilters || hasAdvancedVideo;

        var buildAudioMix = audible.Count > 0;

        if (hasVideoFilters || buildAudioMix)
        {
            var fc = new StringBuilder();

            if (hasVideoFilters)
            {
                if (hasAdvancedVideo)
                {
                    var currentLabel = "v0";
                    if (hasBaseVideoFilters)
                        fc.Append(CultureInfo.InvariantCulture, $"[0:v]{videoChain}[{currentLabel}]");
                    else
                        fc.Append(CultureInfo.InvariantCulture, $"[0:v]null[{currentLabel}]");

                    var step = 0;
                    foreach (var cue in effectCues)
                    {
                        var nextLabel = $"v{step + 1}";
                        var effectFilter = ResolveWindowedEffectFilter(cue.VisualEffect)!;
                        var startSec = (cue.TimestampMs / 1000.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                        var endSec = (cue.TimestampMs / 1000.0 + EffectWindowSeconds).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

                        // Both branches stay full-size, so the effect frame lays straight over the
                        // base at 0,0 and only while the window is open.
                        fc.Append(CultureInfo.InvariantCulture, $";[{currentLabel}]split[vb{step}][vz{step}];[vz{step}]{effectFilter}[vzs{step}];[vb{step}][vzs{step}]overlay=enable='between(t\\,{startSec}\\,{endSec})'[{nextLabel}]");
                        currentLabel = nextLabel;
                        step++;
                    }

                    foreach (var ovl in overlayEntries)
                    {
                        var nextLabel = $"v{step + 1}";
                        var inputIdx = overlayInputMap[ovl.OverlayPath!];
                        var ox = (ovl.OverlayX ?? 0.5).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                        var oy = (ovl.OverlayY ?? 0.3).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                        var startSec = (ovl.TimestampMs / 1000.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                        var endSec = (ovl.TimestampMs / 1000.0 + 2.5).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

                        if (ovl.OverlayScale.HasValue && Math.Abs(ovl.OverlayScale.Value - 1.0) > 0.05)
                        {
                            var scaleStr = ovl.OverlayScale.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                            fc.Append(CultureInfo.InvariantCulture, $";[{inputIdx}:v]scale=iw*{scaleStr}:-1[ovs{step}];[{currentLabel}][ovs{step}]overlay=x='min(max(0,W*{ox}-w/2),W-w)':y='min(max(0,H*{oy}-h/2),H-h)':enable='between(t\\,{startSec}\\,{endSec})'[{nextLabel}]");
                        }
                        else
                        {
                            fc.Append(CultureInfo.InvariantCulture, $";[{currentLabel}][{inputIdx}:v]overlay=x='min(max(0,W*{ox}-w/2),W-w)':y='min(max(0,H*{oy}-h/2),H-h)':enable='between(t\\,{startSec}\\,{endSec})'[{nextLabel}]");
                        }
                        currentLabel = nextLabel;
                        step++;
                    }

                    fc.Append(CultureInfo.InvariantCulture, $";[{currentLabel}]null[vout]");
                }
                else
                {
                    fc.Append(CultureInfo.InvariantCulture, $"[0:v]{videoChain}[vout]");
                }
            }

            if (buildAudioMix)
            {
                // Meme sounds and roast lines take turns (see TurnTaking) and each arrives with the
                // gain that brings it to one loudness target, so neither drowns the other. Only the
                // source's own audio ducks while a joke is said.
                var voices = Enumerable.Range(0, audible.Count).Where(i => audible[i].Voice).ToList();

                // Original audio sits slightly under the meme sounds so the effects cut through; a narrated movie
                // clip keeps it at full level instead, and its meme sounds come in lower (RenderJob.SoundsUnderDb).
                if (sourceHasAudio)
                {
                    if (fc.Length > 0)
                        fc.Append(';');
                    var silenceExpr = dramaticSilence ? BuildSilenceEnable(audible, voices) : null;
                    if (silenceExpr is not null)
                        fc.Append(CultureInfo.InvariantCulture, $"[0:a]volume={sourceVolume:0.##},volume=0:enable='{silenceExpr}'[aorig]");
                    else
                        fc.Append(CultureInfo.InvariantCulture, $"[0:a]volume={sourceVolume:0.##}[aorig]");
                }

                var bleepSpans = new List<(double Start, double End)>();
                for (var i = 0; i < audible.Count; i++)
                {
                    var delayMs = audible[i].TimestampMs;
                    var gain = audible[i].GainDb is { } db ? string.Create(CultureInfo.InvariantCulture, $",volume={db:0.##}dB") : string.Empty;
                    var bass = bassBoost && !audible[i].Voice ? ",bass=g=9:f=90" : string.Empty;
                    var localBleeps = audible[i].Voice ? ParseBleepWindows(audible[i].BleepWindows) : [];
                    var mute = localBleeps.Count > 0
                        ? $",volume=0:enable='{string.Join('+', localBleeps.Select(b => string.Create(CultureInfo.InvariantCulture, $"between(t\\,{b.Start:0.###}\\,{b.End:0.###})")))}'"
                        : string.Empty;
                    foreach (var (s, e) in localBleeps)
                        bleepSpans.Add((delayMs / 1000.0 + s, delayMs / 1000.0 + e));

                    if (fc.Length > 0)
                        fc.Append(';');
                    fc.Append(CultureInfo.InvariantCulture, $"[{i + 1}:a]{(mute.Length > 0 ? mute[1..] + "," : "")}adelay={delayMs}|{delayMs}{gain}{bass}[a{i}]");
                }

                var sounds = Enumerable.Range(0, audible.Count).Where(i => !audible[i].Voice).Select(i => $"[a{i}]").ToList();
                var labels = new List<string>();
                if (voices.Count > 0 && sourceHasAudio)
                {
                    // The voices become one bus: one copy is heard, the other keys the compressor
                    // on the source. apad keeps the key running to the end — sidechaincompress stops
                    // at its shorter input, which cut the source off after the last joke.
                    fc.Append(CultureInfo.InvariantCulture, $";{string.Concat(voices.Select(i => $"[a{i}]"))}amix=inputs={voices.Count}:normalize=0:duration=longest,asplit[vox][voxdry]");
                    fc.Append(";[voxdry]apad[voxkey];[aorig][voxkey]sidechaincompress=threshold=0.015:ratio=12:attack=15:release=400[ducked]");
                    labels.Add("[ducked]");
                    labels.AddRange(sounds);
                    labels.Add("[vox]");
                }
                else
                {
                    if (sourceHasAudio)
                        labels.Add("[aorig]");
                    labels.AddRange(Enumerable.Range(0, audible.Count).Select(i => $"[a{i}]"));
                }

                if (bleepSpans.Count > 0)
                {
                    var totalDur = sourceDurationSeconds > 0 ? sourceDurationSeconds : bleepSpans.Max(b => b.End) + 0.5;
                    var bleepExpr = string.Join('+', bleepSpans.Select(b => string.Create(CultureInfo.InvariantCulture, $"between(t\\,{b.Start:0.###}\\,{b.End:0.###})")));
                    fc.Append(CultureInfo.InvariantCulture, $";aevalsrc=0.35*sin(2*PI*1000*t):d={totalDur:0.###},volume=enable='{bleepExpr}'[bleep]");
                    labels.Add("[bleep]");
                }

                var mixInputs = string.Concat(labels);
                // normalize=0 keeps each source at full level; alimiter tames the clipping that
                // summing the original track with overlapping sounds would otherwise cause.
                fc.Append(CultureInfo.InvariantCulture, $";{mixInputs}amix=inputs={labels.Count}:normalize=0:duration=longest,alimiter=limit=0.95[aout]");
            }

            sb.Append(CultureInfo.InvariantCulture, $" -filter_complex \"{fc}\"");
        }

        // Map outputs
        sb.Append(hasVideoFilters ? " -map \"[vout]\"" : " -map 0:v");
        if (buildAudioMix)
            sb.Append(" -map \"[aout]\"");
        else if (sourceHasAudio)
            sb.Append(" -map 0:a");   // no meme sounds — keep the original audio untouched
        else
            sb.Append(" -an");

        // Encoding settings: H.264 video + AAC audio. 'veryfast' trades a little size for a large
        // speedup — important on the constrained B1 host where slower presets stall the render.
        sb.Append(" -c:v libx264 -preset veryfast -crf 23");
        if (buildAudioMix || sourceHasAudio)
            // -ac 2 forces stereo output. Without it amix produces the same channel count as the
            // first input (often 5.1 from phone videos) and Chromium silently fails to decode the
            // audio track, so the resulting MP4 has zero sound when played in <video>.
            sb.Append(" -c:a aac -b:a 192k -ac 2");
        // Cap the output to the source video's duration.
        if (sourceDurationSeconds > 0)
            sb.Append(CultureInfo.InvariantCulture, $" -t {sourceDurationSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}");
        sb.Append(" -movflags +faststart");
        sb.Append(CultureInfo.InvariantCulture, $" -y \"{outputPath}\"");

        return sb.ToString();
    }

    /// <summary>
    /// Builds the base video filter chain. Always downscales to ≤720p so heavy 1080p/4K phone clips
    /// encode in reasonable time on constrained hosts. Aggressive visuals (a run-wide opt-in)
    /// enable deep-fry EQ + unsharp. Aspect ratio 9:16 adds vertical framing. The meme text (each cue's
    /// punchline) is drawn with drawtext; no subtitles of what is said are drawn.
    /// </summary>
    // Cue-level visual effects deliberately do NOT belong here. This chain is comma-joined with no
    // per-filter time bounds, so an effect attached to one cue would apply to the whole video, and
    // scale has no timeline support so it could not be time-gated even if it did. Cue effects go
    // through ResolveWindowedEffectFilter + the split/overlay pass in BuildFFmpegArgs instead.
    internal static string BuildVideoFilterChain(
        IReadOnlyList<RenderVisualEntry> sounds,
        bool aggressiveVisuals,
        string? aspectRatio = null,
        int captionFontSize = CaptionFontSize)
    {
        var filters = new List<string>();

        if (string.Equals(aspectRatio, "9:16", StringComparison.OrdinalIgnoreCase))
        {
            // Vertical 9:16 framing: scale down to fit inside 720x1280 then pad with black bars
            filters.Add("scale=720:1280:force_original_aspect_ratio=decrease,pad=720:1280:(ow-iw)/2:(oh-ih)/2:black");
        }
        else if (string.Equals(aspectRatio, "1:1", StringComparison.OrdinalIgnoreCase))
        {
            // Square 1:1 framing: scale down to fit inside 720x720 then pad
            filters.Add("scale=720:720:force_original_aspect_ratio=decrease,pad=720:720:(ow-iw)/2:(oh-ih)/2:black");
        }
        else
        {
            // Default: Cap height at 720 (never upscale) before any other filter.
            // -2 keeps width even (libx264 needs it) and preserves the aspect ratio.
            filters.Add("scale=-2:min(720\\,ih)");
        }

        if (aggressiveVisuals)
        {
            // Deep-fry: saturate + sharpen
            filters.Add("eq=saturation=3:contrast=1.5:brightness=0.05");
            filters.Add("unsharp=5:5:1.5:5:5:0.0");
        }

        // Add text captions / meme punchline overlays, satirical breaking-news chyrons, HUD badges, and WASTED banners.
        var fontArg = ResolveFontArg();
        foreach (var s in sounds)
        {
            var startSec = (s.TimestampMs / 1000.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            var endSec = (s.TimestampMs / 1000.0 + EffectWindowSeconds).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            var enable = $"between(t\\,{startSec}\\,{endSec})";

            if (string.Equals(s.VisualEffect, "Wasted", StringComparison.OrdinalIgnoreCase))
            {
                var wastedSize = Math.Max(48, captionFontSize * 2);
                filters.Add($"drawbox=x=0:y=ih*0.38:w=iw:h=ih*0.24:color=black@0.65:t=fill:enable='{enable}'");
                filters.Add($"drawtext=text='WASTED':expansion=none{fontArg}:fontsize={wastedSize}:fontcolor=#E52020:borderw=4:bordercolor=black:x=(w-text_w)/2:y=(h-text_h)/2:enable='{enable}'");
            }

            if (string.IsNullOrWhiteSpace(s.CaptionText)) continue;
            var sanitized = SanitizeForDrawtext(s.CaptionText.Trim().ToUpperInvariant());
            var pos = s.CaptionPosition?.ToLowerInvariant();
            if (pos == "chyron")
            {
                var chyronSize = Math.Max(22, (int)(captionFontSize * 0.72));
                var badgeSize = Math.Max(16, (int)(captionFontSize * 0.48));
                filters.Add($"drawbox=x=0:y=ih-96:w=iw:h=68:color=0x111111@0.9:t=fill:enable='{enable}'");
                filters.Add($"drawbox=x=24:y=ih-128:w=190:h=34:color=0xCC1111@0.96:t=fill:enable='{enable}'");
                filters.Add($"drawtext=text='BREAKING NEWS':expansion=none{fontArg}:fontsize={badgeSize}:fontcolor=white:x=36:y=h-120:enable='{enable}'");
                filters.Add($"drawtext=text='{sanitized}':expansion=none{fontArg}:fontsize={chyronSize}:fontcolor=white:x=28:y=h-76:enable='{enable}'");
            }
            else if (pos == "hud")
            {
                var hudSize = Math.Max(20, (int)(captionFontSize * 0.68));
                filters.Add($"drawbox=x=iw-300:y=28:w=276:h=52:color=0x0B0F14@0.85:t=fill:enable='{enable}'");
                filters.Add($"drawbox=x=iw-300:y=28:w=276:h=52:color=0x22EE88@0.95:t=3:enable='{enable}'");
                filters.Add($"drawtext=text='{sanitized}':expansion=none{fontArg}:fontsize={hudSize}:fontcolor=#22EE88:x=w-286:y=42:enable='{enable}'");
            }
            else
            {
                var yPos = pos switch
                {
                    "top" => "40",
                    "center" => "(h-text_h)/2",
                    _ => "h-text_h-50"
                };
                filters.Add($"drawtext=text='{sanitized}':expansion=none{fontArg}:fontsize={captionFontSize}:fontcolor=white:borderw={Math.Max(2, captionFontSize / 12)}:bordercolor=black:x=(w-text_w)/2:y={yPos}:enable='{enable}'");
            }
        }

        return string.Join(',', filters);
    }

    /// <summary>
    /// How long a cue's visual effect covers, starting at the cue timestamp. Matches the caption
    /// window so the punch and its text appear together.
    /// </summary>
    internal const double EffectWindowSeconds = 2.5;

    /// <summary>
    /// Maps a cue's visual effect to the filter applied on its windowed branch, or null when the
    /// effect is not a windowed video effect — None, and Overlay, which the sticker path handles.
    /// Each returned filter must keep the frame size unchanged, because the windowed pass overlays
    /// it back onto the base frame at 0,0.
    /// </summary>
    internal static string? ResolveWindowedEffectFilter(string? visualEffect)
        => visualEffect?.ToLowerInvariant() switch
        {
            "deepfry" => "eq=saturation=3:contrast=1.5:brightness=0.05,unsharp=5:5:1.5:5:5:0.0",
            "motionblur" => "tblend=all_mode=average",
            // Scaled up, then cut back to the frame's own size around its middle, so the branch stays full size for the
            // overlay. Only inside the cue's window, unlike the retired SnapZoom, which cropped the whole video.
            "zoom" => "scale=trunc(iw*1.3/2)*2:trunc(ih*1.3/2)*2,crop=trunc(iw/1.3/2)*2:trunc(ih/1.3/2)*2",
            "vhs" => "rgbashift=rh=-4:bh=4,noise=alls=18:allf=t+u,eq=saturation=1.4:contrast=1.15",
            "comichalftone" => "eq=contrast=1.7:saturation=1.8,unsharp=5:5:2.0:5:5:0.0",
            "crt" => "vignette=PI/4,eq=contrast=1.25:saturation=1.2,noise=alls=8:allf=t",
            "freezeframe" => "hue=s=0,eq=contrast=1.2,scale=trunc(iw*1.15/2)*2:trunc(ih*1.15/2)*2,crop=trunc(iw/1.15/2)*2:trunc(ih/1.15/2)*2",
            "rageshake" => "eq=contrast=1.35:saturation=2.4,colorbalance=rs=0.45:gs=-0.2:bs=-0.2,crop=iw-16:ih-16:8+8*sin(t*55):8+8*cos(t*47),scale=iw+16:ih+16",
            "wasted" => "hue=s=0,eq=contrast=1.35:brightness=-0.06,vignette=PI/3",
            _ => null
        };

    private static string? BuildSilenceEnable(IReadOnlyList<RenderVisualEntry> audible, IReadOnlyList<int> voices)
    {
        if (voices.Count == 0)
            return null;
        var windows = new List<string>();
        foreach (var idx in voices)
        {
            var start = audible[idx].TimestampMs / 1000.0;
            if (start < 0.2)
                continue;
            var dropStart = Math.Max(0, start - 0.4);
            windows.Add(string.Create(CultureInfo.InvariantCulture, $"between(t\\,{dropStart:0.###}\\,{start:0.###})"));
        }
        return windows.Count > 0 ? string.Join('+', windows) : null;
    }

    internal static IReadOnlyList<(double Start, double End)> ParseBleepWindows(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        var list = new List<(double, double)>();
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('-', StringSplitOptions.TrimEntries);
            if (pair.Length == 2
                && double.TryParse(pair[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var s)
                && double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var e)
                && e > s && s >= 0)
                list.Add((s, e));
        }
        return list;
    }

    /// <summary>A GIF covers the opening of the video only: longer ones run to tens of megabytes.</summary>
    internal const int GifSeconds = 8;

    /// <summary>One pass: 12 frames a second, 480 wide, on a 128-colour palette made from the clip itself.</summary>
    internal static string GifArgs(string source, string output) =>
        $"-v error -t {GifSeconds} -i \"{source}\" -filter_complex \"fps=12,scale=480:-2:flags=lanczos,split[a][b];[a]palettegen=max_colors=128[p];[b][p]paletteuse=dither=bayer\" -loop 0 -y \"{output}\"";

    /// <summary>
    /// The output frame for each social aspect. 720 on the short side: what the feeds show anyway,
    /// and what one render slot on the hosting plan encodes in about real time.
    /// </summary>
    internal static (int Width, int Height)? SocialFrame(string? aspect) => aspect switch
    {
        SocialExport.Vertical => (720, 1280),
        SocialExport.Square => (720, 720),
        SocialExport.Wide => (1280, 720),
        _ => null,
    };

    /// <summary>
    /// The video re-framed to <paramref name="aspect"/> without cropping anything away: the whole
    /// picture sits centred on a blurred, darkened, zoomed copy of itself that fills the frame, the
    /// look the feeds use for footage of the wrong shape. Sound is kept when there is any.
    /// Null for an aspect that is not offered.
    /// </summary>
    internal static string? SocialArgs(string source, string output, string? aspect)
    {
        if (SocialFrame(aspect) is not var (w, h))
            return null;

        return $"-v error -i \"{source}\" -filter_complex \""
            + $"[0:v]split[a][b];"
            + $"[a]scale={w}:{h}:force_original_aspect_ratio=increase,crop={w}:{h},boxblur=20:2,eq=brightness=-0.08[bg];"
            + $"[b]scale={w}:{h}:force_original_aspect_ratio=decrease:force_divisible_by=2[fg];"
            + $"[bg][fg]overlay=(W-w)/2:(H-h)/2,setsar=1,format=yuv420p[v]\""
            + $" -map \"[v]\" -map 0:a? -c:v libx264 -preset veryfast -crf 23 -c:a aac -b:a 128k -movflags +faststart -y \"{output}\"";
    }

    internal static string SanitizeForDrawtext(string text)
    {
        // drawtext wraps the text in single quotes, so a literal apostrophe inside the caption
        // closes the string early (regression: "THAT DIDN'T HIT" became "THAT DIDN" + "T HIT'…" and
        // FFmpeg errored with EINVAL). Within a single-quoted arg FFmpeg does not honour the
        // C-style backslash escape sequence, so we drop apostrophes entirely. Colon is escaped
        // because it's the option delimiter, percent to avoid format-string expansion, and
        // backslash doubled because the drawtext option parser still treats it specially.
        // Double quotes are dropped too: the whole filter graph travels inside one double-quoted
        // process argument, so a quote in a caption ended that argument and the rest of the
        // caption was read as ffmpeg options (an extra output file, for one).
        // ponytail: every command line is still one string. ProcessStartInfo.ArgumentList would
        // remove this quoting layer altogether, at the cost of rewriting each builder here.
        return text
            .Replace("\\", "\\\\")
            .Replace("'", string.Empty)
            .Replace("\"", string.Empty)
            .Replace(":", @"\:")
            .Replace("%", @"\%")
            .Replace("\n", " ")
            .Replace("\r", "");
    }

    private static string ResolveFontArg()
    {
        if (OperatingSystem.IsWindows() && File.Exists(@"C:\Windows\Fonts\impact.ttf"))
            return ":fontfile='C\\:/Windows/Fonts/impact.ttf'";
        if (OperatingSystem.IsWindows() && File.Exists(@"C:\Windows\Fonts\arial.ttf"))
            return ":fontfile='C\\:/Windows/Fonts/arial.ttf'";
        if (File.Exists(FFmpegProcess.SystemFontPath))
            return $":fontfile='{FFmpegProcess.SystemFontPath}'";
        if (File.Exists(FFmpegProcess.BundledFontPath))
            return $":fontfile='{FFmpegProcess.BundledFontPath.Replace('\\', '/').Replace(":", "\\:")}'";
        return string.Empty;
    }
}
