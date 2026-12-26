using System.Globalization;
using PoRedoMedia.Api.Features.Render;
using PoRedoMedia.Shared.Enums;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.Api.Features.Video;

/// <summary>
/// The video functions as one step, because they end in one render: Meme-ify adds sounds,
/// stickers and text at the right moments, Insult roast adds a spoken track. Whichever are ticked
/// are prepared, then ffmpeg runs once. No subtitles are drawn on the video (removed 2026-11-17).
/// </summary>
/// <remarks>
/// What is learned about a video (frame labels, loudness, speech) is stored with the source and
/// reused, so a second run on the same video does not pay for vision or transcription again.
/// </remarks>
/// <param name="director">Absent when no director model is configured: Meme-ify is then not offered.</param>
/// <param name="roast">Absent when no roast voice can be made here.</param>
/// <param name="vision">Absent when nothing here can look at video frames.</param>
public sealed class VideoStep(
    SourceAudioAnalysis audio, ITranscriptionService transcription, FFmpegRenderService render, FFmpegProcess ffmpeg,
    BlobStorageService blobs, IMediaRepository media, StorageClients storage, ISoundAssetRepository sounds,
    ISemanticMatchingService matching, IConfiguration configuration,
    IHostEnvironment environment, ILogger<VideoStep> logger,
    IDirectorService? director = null, IVideoRoast? roast = null, IAiVisionService? vision = null, IClipVision? clipVision = null, TopicalPulseService? topical = null) : IRunStep
{
    /// <summary>Most frames sampled here from a video that arrived without any.</summary>
    private const int MaxSampledFrames = 40;

    /// <summary>How far below their usual level meme sounds play under a narrator (<see cref="RunOptions.VideoVoiceFirst"/>).</summary>
    internal const double VoiceFirstSoundsUnderDb = 6;

    /// <summary>The shortest stretch a trim may leave.</summary>
    internal const double MinTrimSeconds = 1;

    public IReadOnlySet<MediaFunction> Handles { get; } = Available(director, roast, transcription, configuration, environment);

    /// <summary>
    /// Only what this server can actually do: no director, no Meme-ify.
    /// </summary>
    private static HashSet<MediaFunction> Available(
        IDirectorService? director, IVideoRoast? roast, ITranscriptionService transcription, IConfiguration configuration, IHostEnvironment environment)
    {
        var available = new HashSet<MediaFunction>();
        if (director is not null)
            available.Add(MediaFunction.Memeify);
        if (roast is not null && MediaRoast.Voices(configuration, environment).Count > 0)
            available.Add(MediaFunction.VideoRoast);
        return available;
    }

    public async Task ExecuteAsync(RunContext context, CancellationToken ct)
    {
        var source = context.Source;
        var memeify = context.Has(MediaFunction.Memeify);
        var persona = context.Option(RunOptions.VideoPersona);
        var mix = MixOf(context);

        await context.ReportAsync("Listening to the video");
        var sourceAudio = await audio.GetAsync(source.Id, source.SourcePath, ct);
        var whole = sourceAudio.DurationSeconds > 0 ? sourceAudio.DurationSeconds : source.DurationSeconds ?? 0;
        var (trimStart, trimEnd) = TrimWindow(context.Option(RunOptions.VideoTrimStart), context.Option(RunOptions.VideoTrimEnd), whole);
        var duration = trimEnd - trimStart;
        var trimmed = duration < whole;

        // What is stored about the source is in source time. From here on, every time counts from
        // the trimmed start, which is also how the render sees the video.
        if (trimmed)
            sourceAudio = Trimmed(sourceAudio, trimStart, trimEnd);
        var transcript = Transcript(sourceAudio);
        if (transcript.Count > 0)
            await context.ReportAsync($"Heard {transcript.Count} line(s) of speech. First: \"{transcript[0].Text}\"");

        var labels = memeify || context.Has(MediaFunction.VideoRoast)
            ? [.. (await LabelsAsync(context, ct))
                .Select(l => l with { TimestampSeconds = l.TimestampSeconds - trimStart })
                .Where(l => l.TimestampSeconds >= 0 && l.TimestampSeconds < duration)
                .OrderBy(l => l.TimestampSeconds)]
            : Array.Empty<SceneLabel>();
        if (labels.Length > 0)
            await context.ReportAsync($"Found {labels.Length} moment(s): {string.Join(" · ", labels.Take(6).Select(l => l.Label))}");

        var topicalBrief = topical is null ? null : await topical.GetBriefAsync(ct);
        var userContext = context.Option(RunOptions.VideoRoastContext);
        var callbacks = (context.Option(RunOptions.VideoRoastCallbacks) ?? "")
            .Split(" || ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var bleep = mix.Bleep || context.Option(RunOptions.VideoBleep) == "1";

        var cues = new List<RenderVisualEntry>();
        string? title = null;
        if (memeify)
        {
            (cues, title) = await DirectAsync(context, labels, transcript, sourceAudio, duration, persona, mix, topicalBrief, userContext, ct);
            var directed = cues.Count;
            cues = MemeAmounts.Apply(cues, mix);
            cues = MemeAmounts.Calm(cues, mix.Chaos);
            if (mix.Sounds != MemeMix.Default.Sounds || mix.Pictures != MemeMix.Default.Pictures)
                await context.ReportAsync($"Meme amounts: sounds {MemeMix.AmountNames[mix.Sounds]}, pictures {MemeMix.AmountNames[mix.Pictures]}; {cues.Count(c => c.SoundPath.Length > 0)} of {directed} sound(s) kept");
        }

        var narrated = context.Option(RunOptions.VideoRoastNarrated) == "1";
        var track = context.Has(MediaFunction.VideoRoast) ? await RoastAsync(context, labels, transcript, duration, narrated, topicalBrief, userContext, callbacks, ct) : null;
        if (track is not null)
        {
            cues.AddRange(track.Lines.Select(l => new RenderVisualEntry(
                l.TimestampMs, l.BlobPath, null, null, null, Voice: true, DurationMs: l.DurationMs,
                BleepWindows: bleep ? BuildBleepWindows(l.Text, l.DurationMs) : null)));

            // Meme sounds and jokes take turns on one speaker (see TurnTaking).
            // Over a narrator, a joke is said only in a pause that holds all of it, or left out.
            // "Interrupt" lets the roast cut in over the narrator, who drops under it, so only the meme sounds are waited for.
            // "Make room": the clip runs on past the narration, and a joke with no pause to fit is said there.
            var turns = TurnTaking.Arrange(cues, (long)(duration * 1000),
                narrated && mix.Turns != "interrupt" ? [.. transcript.Select(s => ((long)(s.StartSeconds * 1000), (long)(s.EndSeconds * 1000)))] : null,
                tail: narrated && mix.Turns == "room");
            cues = turns.Cues;
            if (turns.JokesMoved + turns.JokesDropped + turns.SoundsWaited + turns.SoundsLeftOut > 0)
                await context.ReportAsync(
                    $"Taking turns: {turns.JokesMoved} joke(s) waited for {(narrated ? "a pause or " : "")}a meme sound, {turns.SoundsWaited} meme sound(s) waited for a joke"
                    + (turns.SoundsLeftOut > 0 ? $", {turns.SoundsLeftOut} meme sound(s) left out (their captions still show)" : "")
                    + (turns.JokesDropped > 0 ? $", {turns.JokesDropped} joke(s) left out ({(narrated ? "no pause long enough, or " : "")}past the end)" : ""));
            foreach (var turn in cues.Where(c => !string.IsNullOrEmpty(c.SoundPath)))
                await context.ReportAsync(string.Create(CultureInfo.InvariantCulture, $"TURN {turn.TimestampMs / 1000.0:0.0}s–{(turn.TimestampMs + turn.DurationMs) / 1000.0:0.0}s · {(turn.Voice ? "roast" : "meme sound")}"));
        }

        if (mix.Laughs > 0)
        {
            var laughs = (await sounds.LoadAllAsync(ct)).VisibleTo(context.Run.Owner).Where(s => s.ActionVectorTags.Contains(MemeAmounts.LaughTag)).ToList();
            var before = cues.Count;
            cues = MemeAmounts.AddLaughs(cues, mix.Laughs, [.. laughs.Select(s => (s.BlobPath, s.DurationMs))], (long)(duration * 1000));
            await context.ReportAsync(laughs.Count == 0
                ? "No laugh track sounds in the library yet (it fills itself after the app starts), so no laughs were added"
                : $"Laugh track: {cues.Count - before} laugh(s)");
        }

        // Captions all at the top, at the size asked for.
        if (mix.CaptionsTop)
            cues = [.. cues.Select(c => string.IsNullOrWhiteSpace(c.CaptionText) ? c : c with { CaptionPosition = "Top" })];

        // The room made after the narration is only kept for as long as something is said or played in it, so a clip
        // never ends on a frozen, silent frame.
        double? keep = trimmed ? duration : null;
        if (narrated && mix.Turns == "room" && transcript.Count > 0 && RoomUsed(cues, transcript) is var used && used < duration - 0.25)
        {
            keep = used;
            await context.ReportAsync(string.Create(CultureInfo.InvariantCulture, $"Ends at {used:0.0}s, {duration - used:0.0}s of unused room cut"));
        }

        await context.ReportAsync("Rendering");
        var output = new MediaItem
        {
            Owner = source.Owner,
            Id = MediaId.New(),
            Kind = MediaKind.Video,
            Status = MediaStatus.Ready,
            Origin = context.Run.Functions[0].ToString(),
            ParentId = source.Id,
            Title = $"{title ?? string.Join(" + ", context.Run.Functions.Select(FunctionStack.Label))} · {Path.GetFileNameWithoutExtension(source.Title)}",
            ContentType = "video/mp4",
            Extension = ".mp4",
            Text = track is null ? null : string.Join('\n', track.Lines.Select(l => bleep ? RoastService.CensorTextForDisplay(l.Text) : l.Text)),
            CreatedAt = DateTimeOffset.UtcNow,
        };

        // One ffmpeg run for everything that was ticked.
        var seconds = await render.RenderAsync(new RenderJob(
            MediaId: output.Id,
            SourceBlobPath: source.SourcePath,
            OutputBlobPath: output.SourcePath,
            // The loud personas deep-fry the whole picture; that is a Meme-ify look, not a caption or roast one. Chaos
            // overrides it: None and Light never deep-fry, Deep-fried always does.
            AggressiveVisuals: memeify && (mix.Chaos == MemeMix.Max || (mix.Chaos >= 2 && DirectorPrompt.Persona(persona) is "brainrot" or "mlg") || (mix.Chaos >= 3 && DirectorPrompt.Persona(persona) == "roastbattle")),
            Cues: cues,
            AspectRatio: context.Option(RunOptions.VideoAspect),
            TrimStartSeconds: trimStart,
            TrimSeconds: keep,
            SoundsUnderDb: (context.Option(RunOptions.VideoVoiceFirst) == "1" ? VoiceFirstSoundsUnderDb : 0) - MemeMix.VolumeDb[mix.SoundVolume],
            CaptionFontSize: MemeMix.CaptionFontSizes[mix.CaptionSize],
            DramaticSilence: mix.Meanness >= 3,
            BassBoost: mix.Chaos >= 3,
            Bleep: bleep), ct);

        // The roast is stored with the source and replaced by the next one; the result keeps its own copy.
        if (track is not null)
        {
            var extension = Path.GetExtension(track.AudioPath).TrimStart('.');
            await blobs.UploadAsync(
                MediaAnalysisPaths.RoastClip(output.Id.Value, 0, extension), await blobs.ReadAllBytesAsync(track.AudioPath, ct),
                extension == "wav" ? "audio/wav" : "audio/mpeg", ct);
        }

        var size = (await storage.Blob(output.SourcePath).GetPropertiesAsync(cancellationToken: ct)).Value.ContentLength;
        output = output with { SizeBytes = size, DurationSeconds = seconds > 0 ? seconds : duration };
        await media.SaveAsync(output, ct);
        await context.AddOutputAsync(output);
    }

    /// <summary>Breath left after the last sound before a clip that made room for the roast ends.</summary>
    internal const double RoomEndSeconds = 0.5;

    /// <summary>
    /// Where a clip that made room after its narration should end: just after the later of the narrator's last word and
    /// the last sound (a roast line, meme sound or laugh), in seconds.
    /// </summary>
    internal static double RoomUsed(IReadOnlyList<RenderVisualEntry> cues, IReadOnlyList<TranscriptSegmentDto> transcript)
    {
        var lastSound = cues.Where(c => c.SoundPath.Length > 0)
            .Select(c => (c.TimestampMs + (c.DurationMs > 0 ? c.DurationMs : TurnTaking.UnknownMs)) / 1000.0).DefaultIfEmpty(0).Max();
        return Math.Max(transcript.Max(s => s.EndSeconds), lastSound) + RoomEndSeconds;
    }

    /// <summary>The run's <see cref="MemeMix"/>; without one, the mix the crude switch stands for (crude unless "0").</summary>
    internal static MemeMix MixOf(RunContext context)
        => MemeMix.Parse(context.Option(RunOptions.VideoMix)) ?? MemeMix.FromCrude(context.Option(RunOptions.VideoRoastCrude) != "0");

    /// <summary>
    /// The stretch of the source to keep, in seconds. Anything unreadable or out of range falls
    /// back to the nearest valid value, so a bad option trims less rather than failing the run.
    /// </summary>
    internal static (double Start, double End) TrimWindow(string? start, string? end, double duration)
    {
        static double? Parse(string? text) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

        if (duration <= MinTrimSeconds)
            return (0, duration);

        var from = Math.Clamp(Parse(start) ?? 0, 0, duration - MinTrimSeconds);
        return (from, Math.Clamp(Parse(end) ?? duration, from + MinTrimSeconds, duration));
    }

    /// <summary>The source's speech and loudness cut to the kept stretch and counted from its start.</summary>
    private static SourceAudio Trimmed(SourceAudio whole, double from, double to)
    {
        var envelope = whole.Envelope;
        if (envelope is not null)
        {
            var first = Math.Min(envelope.Rms.Length, (int)(from * envelope.FramesPerSecond));
            var last = Math.Clamp((int)(to * envelope.FramesPerSecond), first, envelope.Rms.Length);
            envelope = new AudioEnvelope(envelope.Rms[first..last], envelope.FramesPerSecond);
        }

        return whole with
        {
            Speech = [.. whole.Speech
                .Where(s => s.EndSeconds > from && s.StartSeconds < to)
                .Select(s => new TranscriptSegmentDto(Math.Max(0, s.StartSeconds - from), Math.Min(to, s.EndSeconds) - from, s.Text))],
            Envelope = envelope,
            DurationSeconds = to - from,
        };
    }

    /// <summary>What was said, when speech is available (the director and the roast time their jokes by it); otherwise nothing.</summary>
    private static IReadOnlyList<TranscriptSegmentDto> Transcript(SourceAudio sourceAudio) => sourceAudio.Speech;

    /// <summary>
    /// Labels stored earlier; else the whole clip watched at once, where that is configured; else
    /// vision on the stored frames, which are sampled here when the browser sent none (a clip this
    /// app made, or an upload from another client); else none, and placement goes by time.
    /// </summary>
    private async Task<SceneLabel[]> LabelsAsync(RunContext context, CancellationToken ct)
    {
        var stored = await VisionStore.LoadLabelsAsync(blobs, context.Source.Id, ct);
        if (stored.Length > 0)
            return stored;

        if (clipVision is not null)
        {
            try
            {
                await context.ReportAsync("Watching the whole video");
                var library = (await sounds.LoadAllAsync(ct)).VisibleTo(context.Run.Owner);
                var watched = await clipVision.AnalyseAsync(context.Source, SoundVocabulary.Tags(library), ct);
                if (watched.Length > 0)
                {
                    await VisionStore.SaveLabelsAsync(blobs, context.Source.Id, watched, ct);
                    return watched;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Whole-clip vision failed for {MediaId}; labelling frames instead", context.Source.Id);
            }
        }

        if (vision is null)
        {
            context.AddNote("The video's frames were not analysed, so moments were chosen by time rather than by what happens.");
            return [];
        }

        try
        {
            var frames = await VisionStore.LoadFramesAsync(blobs, context.Source.Id, ct);
            if (frames.Count == 0)
            {
                await context.ReportAsync("Sampling the video");
                frames = await SampleFramesAsync(context.Source, ct);
                if (frames.Count == 0)
                {
                    context.AddNote("The video's frames could not be read, so moments were chosen by time rather than by what happens.");
                    return [];
                }

                await VisionStore.SaveFramesAsync(blobs, context.Source.Id, frames, ct);
            }

            await context.ReportAsync("Watching the video");
            var library = (await sounds.LoadAllAsync(ct)).VisibleTo(context.Run.Owner);
            var labels = await vision.AnalyseAsync(frames, SoundVocabulary.Tags(library), ct);
            await VisionStore.SaveLabelsAsync(blobs, context.Source.Id, labels, ct);
            return labels;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Frame vision failed for {MediaId}", context.Source.Id);
            context.AddNote("The video could not be analysed, so moments were chosen by time rather than by what happens.");
            return [];
        }
    }

    /// <summary>One small JPEG every few seconds, read by ffmpeg straight from storage.</summary>
    private async Task<IReadOnlyList<KeyFrame>> SampleFramesAsync(MediaItem source, CancellationToken ct)
    {
        var directory = Directory.CreateTempSubdirectory("poredomedia-frames-").FullName;
        try
        {
            var every = Math.Max(3, (source.DurationSeconds ?? 0) / MaxSampledFrames);
            var link = storage.CreateReadLink(source.SourcePath, TimeSpan.FromMinutes(10));
            var rate = (1 / every).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
            await ffmpeg.RunAsync(
                $"-v error -i \"{link}\" -vf \"fps={rate},scale=512:-2\" -q:v 6 -frames:v {MaxSampledFrames} \"{Path.Combine(directory, "f%04d.jpg")}\"",
                source.Id, ct);

            var frames = new List<KeyFrame>();
            foreach (var file in Directory.GetFiles(directory, "*.jpg").Order(StringComparer.Ordinal))
                frames.Add(new KeyFrame(every / 2 + frames.Count * every, await File.ReadAllBytesAsync(file, ct), "image/jpeg"));
            return frames;
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Picks the moments, asks the director for a cue at each, and resolves every cue's sound.
    /// </summary>
    private async Task<(List<RenderVisualEntry> Cues, string? Title)> DirectAsync(
        RunContext context, SceneLabel[] labels, IReadOnlyList<TranscriptSegmentDto> transcript, SourceAudio sourceAudio,
        double duration, string? persona, MemeMix mix, string? topicalBrief, string? userContext, CancellationToken ct)
    {
        var library = (await sounds.LoadAllAsync(ct)).VisibleTo(context.Run.Owner);
        if (library.Count == 0)
        {
            context.AddNote("The sound library is still loading (it fills itself after the app starts), so no meme sounds were added. Try again in a few minutes.");
            return ([], null);
        }

        await context.ReportAsync($"Sound library: {library.Count} sound(s)");

        // Max meme sounds places more than usual: more reactions to speech, and no gap over five seconds.
        var dense = mix.Sounds == MemeMix.Max;
        var sceneLabels = PlacementPlanner.SceneLabels(labels, transcript, duration, dense);
        var ranked = matching.GetTopCandidatesBatch(library, [.. sceneLabels.Select(PlacementPlanner.MatchQuery)], topN: 5);
        var plan = PlacementPlanner.Plan(sceneLabels, ranked, library, duration, dense);

        await context.ReportAsync("Directing");
        ScriptEntry[] entries = [];
        string? title = null;
        try
        {
            var directed = await director!.DirectAsync(
                plan.ApprovedLabels, plan.DirectorMenu, context.Source.Id, labels.Length > 0 || transcript.Count > 0,
                new DirectorContext(persona, transcript, ChildIsIt: context.Option(RunOptions.VideoChildIsIt) == "1", Pictures: mix.Pictures, Chaos: mix.Chaos, Fame: mix.Fame, TopicalBrief: topicalBrief, UserContext: userContext), ct);
            (entries, title) = (directed.Entries, directed.Title);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Director failed for {MediaId}", context.Source.Id);
        }

        if (entries.Length == 0 && plan.Decisions.Count > 0)
        {
            // The director gave nothing usable. The moments and sounds are already chosen, so the
            // video still gets its sounds, without the director's captions, effects and stickers.
            context.AddNote("The AI director was unavailable, so sounds were placed without its captions and effects.");
            entries = [.. plan.Decisions.Select((d, i) => new ScriptEntry
            {
                EntryId = EntryId.New(),
                MediaId = context.Source.Id,
                TimestampMs = d.ApprovedTimestampMs,
                SoundId = d.SelectedSound.SoundId,
                SoundName = d.SelectedSound.DisplayName,
                ActionVectorTags = d.SelectedSound.ActionVectorTags,
                SceneDescription = i < plan.ApprovedLabels.Length ? plan.ApprovedLabels[i].Label : string.Empty,
                PlacementType = d.PlacementType,
            })];
        }

        ApplySubjectDefaults(entries, plan.ApprovedLabels);
        ApplyVisionBoxDefaults(entries, ParseVisionBoxes(context.Option(RunOptions.VisionBoxes)));
        entries = [.. entries.OrderBy(e => e.TimestampMs)];
        SnapToAudio(entries, plan.ApprovedLabels, sourceAudio, duration, Impacts(context.Option(RunOptions.VideoImpacts)),
            narrated: context.Option(RunOptions.VideoRoastNarrated) == "1");
        if (PlacementPlanner.NoRepeats(entries, plan.DirectorMenu) is > 0 and var swapped)
            await context.ReportAsync($"{swapped} repeated sound(s) swapped for unused ones, so each sound plays once");

        return (await CuesAsync(context, entries, library), title);
    }

    /// <summary>The script as the renderer takes it, with each cue written to the run's log on the way.</summary>
    private static async Task<List<RenderVisualEntry>> CuesAsync(RunContext context, ScriptEntry[] entries, IReadOnlyList<SoundAsset> library)
    {
        // A cue whose sound has left the library is dropped rather than failing the render.
        var byId = library.ToDictionary(s => s.SoundId);
        var cues = new List<RenderVisualEntry>();
        foreach (var e in entries.Where(e => byId.ContainsKey(e.SoundId)))
        {
            cues.Add(new RenderVisualEntry(
                e.TimestampMs, byId[e.SoundId].BlobPath, e.VisualEffect?.ToString(), e.CaptionText, e.CaptionPosition,
                FFmpegArgs.ResolveOverlayAssetPath(e.OverlayAssetId), e.OverlayX, e.OverlayY, e.OverlayScale,
                DurationMs: byId[e.SoundId].DurationMs));
            await context.ReportAsync(
                string.Create(CultureInfo.InvariantCulture, $"HIT #{cues.Count} · {e.TimestampMs / 1000.0:0.0}s · {e.SoundName}")
                + (string.IsNullOrWhiteSpace(e.CaptionText) ? "" : $" · \"{e.CaptionText}\"")
                + (e.VisualEffect is { } effect && effect != VisualEffectType.None ? $" · {effect}" : "")
                + (string.IsNullOrEmpty(e.OverlayAssetId) ? "" : $" · sticker {e.OverlayAssetId}")
                + (string.IsNullOrWhiteSpace(e.SelectionRationale) ? "" : $" — {e.SelectionRationale}"));
        }

        return cues;
    }

    private static string? BuildBleepWindows(string text, int durationMs)
    {
        if (durationMs <= 0)
            return null;
        var spans = RoastService.ProfanitySpans(text);
        if (spans.Count == 0)
            return null;
        var seconds = durationMs / 1000.0;
        return string.Join(',', spans.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.StartFraction * seconds:0.###}-{Math.Max(s.StartFraction * seconds + 0.12, s.EndFraction * seconds):0.###}")));
    }

    private async Task<RoastTrack?> RoastAsync(
        RunContext context, SceneLabel[] labels, IReadOnlyList<TranscriptSegmentDto> transcript, double duration, bool narrated,
        string? topicalBrief, string? userContext, IReadOnlyList<string> callbacks, CancellationToken ct)
    {
        var voices = MediaRoast.Voices(configuration, environment);
        var voice = voices.FirstOrDefault(v => string.Equals(v, context.Option(RunOptions.VideoRoastVoice), StringComparison.OrdinalIgnoreCase)) ?? voices[0];
        var childIsIt = context.Option(RunOptions.VideoChildIsIt) == "1";
        try
        {
            await context.ReportAsync("Writing the roast");
            var track = await roast!.GenerateAsync(context.Source.Id, voice, labels, transcript, duration, narrated, ct, MixOf(context), childIsIt, topicalBrief, userContext, callbacks);
            if (track is null)
                context.AddNote("Nothing in this video gave the roast anything to work with, so it was left out.");
            foreach (var line in track?.Lines ?? [])
                await context.ReportAsync(string.Create(CultureInfo.InvariantCulture, $"ROAST @ {line.TimestampMs / 1000.0:0.0}s: \"{line.Text}\""));
            return track;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The roast is an extra. Losing it must not lose the video.
            logger.LogWarning(ex, "Roast failed for {MediaId}", context.Source.Id);
            context.AddNote("The roast could not be made, so the video was rendered without it.");
            return null;
        }
    }

    /// <summary>A sticker the director did not position goes on the subject seen nearest that moment.</summary>
    internal static void ApplySubjectDefaults(IEnumerable<ScriptEntry> entries, IReadOnlyList<SceneLabel> labels)
    {
        foreach (var entry in entries)
        {
            if (string.IsNullOrEmpty(entry.OverlayAssetId) || (entry.OverlayX is not null && entry.OverlayY is not null))
                continue;

            var at = entry.TimestampMs / 1000.0;
            var label = labels.Where(l => l.SubjectX is not null && l.SubjectY is not null)
                .OrderBy(l => Math.Abs(l.TimestampSeconds - at))
                .FirstOrDefault(l => Math.Abs(l.TimestampSeconds - at) < 1.5);
            entry.OverlayX ??= label?.SubjectX;
            entry.OverlayY ??= label?.SubjectY;
        }
    }

    private static readonly HashSet<string> HeadStickers = new(StringComparer.OrdinalIgnoreCase)
        { "clown-wig", "laser-eyes", "deal-with-it", "thug-life", "crown" };

    /// <summary>Parses normalized on-device Florence-2 bounding boxes from <see cref="RunOptions.VisionBoxes"/>.</summary>
    internal static IReadOnlyList<VisionBoxDto> ParseVisionBoxes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize(json, WireJson.Default.VisionBoxDtoArray) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Aims any still-unpositioned sticker onto on-device Florence-2 bounding boxes: head/face stickers
    /// prefer detected face/head/person boxes (upper third for hats/eyes), while general stickers aim
    /// at the primary detected subject.
    /// </summary>
    internal static void ApplyVisionBoxDefaults(IEnumerable<ScriptEntry> entries, IReadOnlyList<VisionBoxDto> boxes)
    {
        if (boxes.Count == 0)
            return;

        var faceBox = boxes.FirstOrDefault(b =>
            b.Label.Contains("face", StringComparison.OrdinalIgnoreCase)
            || b.Label.Contains("head", StringComparison.OrdinalIgnoreCase)
            || b.Label.Contains("eye", StringComparison.OrdinalIgnoreCase))
            ?? boxes.FirstOrDefault(b => b.Label.Contains("person", StringComparison.OrdinalIgnoreCase)
                || b.Label.Contains("man", StringComparison.OrdinalIgnoreCase)
                || b.Label.Contains("woman", StringComparison.OrdinalIgnoreCase));
        var primary = boxes.OrderByDescending(b => b.W * b.H).First();
        var influence = new SpatialInfluenceMap();
        influence.ApplyVisionBoxes(boxes, flankSubject: true);
        var generalCount = 0;

        foreach (var entry in entries)
        {
            if (string.IsNullOrEmpty(entry.OverlayAssetId) || (entry.OverlayX is not null && entry.OverlayY is not null))
                continue;

            var isHead = HeadStickers.Contains(entry.OverlayAssetId);
            if (!isHead && generalCount++ > 0)
            {
                // Subsequent general stickers use the 2D Spatial Influence Map so they flank subjects cleanly without stacking.
                var (ix, iy) = influence.PickAndReserve();
                entry.OverlayX ??= ix;
                entry.OverlayY ??= iy;
                continue;
            }

            var target = isHead && faceBox is not null ? faceBox : primary;
            entry.OverlayX ??= Math.Clamp(target.CenterX, 0.05, 0.95);
            // Hats/crowns sit near the top of the head box; eyes sit in the upper third.
            var y = entry.OverlayAssetId is "clown-wig" or "crown"
                ? target.Y + target.H * 0.12
                : entry.OverlayAssetId is "laser-eyes" or "deal-with-it"
                    ? target.Y + target.H * 0.32
                    : target.CenterY;
            entry.OverlayY ??= Math.Clamp(y, 0.05, 0.95);
            influence.Stamp(entry.OverlayX.Value, entry.OverlayY.Value, -0.9f, 0.18f);
        }
    }

    /// <summary>Moves cues onto nearby loud moments in the source's sound. Reactions to speech stay where they are.</summary>
    /// <summary>The film's own moments of sudden action (<see cref="RunOptions.VideoImpacts"/>), as strong onsets; empty when not given.</summary>
    internal static IReadOnlyList<AudioOnset> Impacts(string? option) =>
        [.. (option ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ms => long.TryParse(ms, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : -1)
            .Where(at => at >= 0)
            .Select(at => new AudioOnset(at, ImpactStrength))];

    /// <summary>
    /// How strong a moment of sudden action counts, against a loud hit's rise in dB: as strong as a sharp slam, so the
    /// action wins over most sounds near it.
    /// </summary>
    internal const double ImpactStrength = 15;

    /// <param name="impacts">The film's moments of sudden action. Over a narrator, the clip's loud hits are mostly the
    /// narrator's words, so they count for little against them.</param>
    private static void SnapToAudio(ScriptEntry[] entries, IReadOnlyList<SceneLabel> labels, SourceAudio sourceAudio, double duration,
        IReadOnlyList<AudioOnset> impacts, bool narrated)
    {
        if ((sourceAudio.Envelope is null && impacts.Count == 0) || entries.Length == 0)
            return;

        var hits = sourceAudio.Envelope is null ? [] : CueSnapping.DetectOnsets(sourceAudio.Envelope);
        IReadOnlyList<AudioOnset> onsets = [.. hits.Select(h => narrated && impacts.Count > 0 ? h with { Strength = h.Strength * 0.3 } : h), .. impacts];
        var labelAt = labels.GroupBy(l => (long)Math.Round(l.TimestampSeconds * 1000)).ToDictionary(g => g.Key, g => g.First());
        var snappable = entries
            .Select(e => !(labelAt.TryGetValue(e.TimestampMs, out var l) && l.Label.StartsWith(PlacementPlanner.SpeechLabelPrefix, StringComparison.Ordinal)))
            .ToArray();
        var snapped = CueSnapping.Snap([.. entries.Select(e => e.TimestampMs)], snappable, onsets, (long)(duration * 1000) - 400);
        for (var i = 0; i < entries.Length; i++)
            entries[i].TimestampMs = snapped[i];
    }
}
