namespace PoRedoMedia.Movie.Render;

/// <summary>The series brand kit and the folder holding its files, for the intro and outro.</summary>
public sealed record Brand(SeriesKit Kit, string Folder)
{
    /// <summary>The channel's name as the intro and outro show it; a stand-in until one is set.</summary>
    public string ChannelName => Kit.ChannelName.Trim() is { Length: > 0 } name ? name : "Your channel";
}

/// <summary>Turns an episode into narration files and a finished video inside the episode folder.</summary>
public sealed partial class EpisodeBuilder(INarrator narrator, FFmpegRunner ffmpeg)
{
    public static readonly IReadOnlyList<string> VideoExtensions = [".mp4", ".mov", ".mkv", ".webm", ".avi"];
    private static readonly ExportPreset Draft = new(640, 360, 30);
    private static readonly TimeSpan ClipsKeptFor = TimeSpan.FromDays(14);

    /// <summary>Name of the folder of finished clips under <see cref="Files.ScratchRoot"/>; it clears itself by age.</summary>
    public const string ClipCacheName = "clips";

    /// <summary>
    /// Finished clip pictures, kept between renders. A clip whose words, picture, strap and size are unchanged is
    /// not encoded again, so a render after one edit redoes one clip. In the temp folder, never the episode folder:
    /// that is usually inside a synced Documents folder, where the sync client locks new files.
    /// </summary>
    public string ClipCacheFolder { get; init; } = Path.Combine(Files.ScratchRoot, ClipCacheName);

    /// <summary>
    /// Narration, pictures and imported footage in the episode folder that no clip uses any more: recordings of
    /// earlier wording, replaced pictures. Narration for every depth a clip has is kept.
    /// </summary>
    public IReadOnlyList<string> UnusedMedia(Episode episode, string folder)
    {
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var clip in episode.Clips)
        {
            foreach (var script in clip.Scripts.Values)
            {
                var audio = AudioPath(clip, script.Dialogue, folder);
                kept.Add(audio);
                kept.Add(Path.ChangeExtension(audio, ".words.json"));
                if (UnderPath(clip, audio) is { } under) kept.Add(under); // the voice laid over its film's own sound
            }
            foreach (var path in clip.AllMedia())
            {
                kept.Add(Path.GetFullPath(path, folder));
                kept.Add(Path.GetFullPath(Clip.PosterFor(path), folder)); // the frame that stands for footage on its card
                kept.Add(Path.GetFullPath(Clip.HeardFor(path), folder)); // what is said in the owner's film
            }
        }
        if (episode.MusicPath is { } music)
            kept.Add(Path.GetFullPath(music, folder));
        return [.. new[] { "audio", "images", "imports" }
            .Select(name => Path.Combine(folder, name))
            .Where(Directory.Exists)
            .SelectMany(Directory.GetFiles)
            .Where(file => !kept.Contains(file))];
    }

    public Task<TimeSpan> ProbeDurationAsync(string path, CancellationToken ct) => ffmpeg.ProbeDurationAsync(path, ct);

    /// <summary>Saves one frame of a video beside it, to stand for the footage on its card and as the episode's thumbnail.</summary>
    /// <returns>The picture's path.</returns>
    public async Task<string> PosterAsync(string videoPath, CancellationToken ct)
    {
        var poster = Clip.PosterFor(videoPath);
        // From the middle: past any fade up from black, and for an animation after it has begun to build.
        var length = await ffmpeg.ProbeDurationAsync(videoPath, ct);
        await ffmpeg.RunAsync(EpisodeFFmpegArgs.Still(videoPath, length / 2, 640, poster), Path.GetDirectoryName(Path.GetFullPath(videoPath))!, null, null, ct);
        return poster;
    }

    /// <summary>
    /// A stretch of a film, labelled in the corner, as a film of its own with its sound: the replay (slowed by <paramref name="slowdown"/>) of a movie's best moment. Kept until the film changes.
    /// </summary>
    /// <returns>The cut's path: <paramref name="output"/>.</returns>
    public async Task<string> MomentAsync(string film, TimeSpan start, TimeSpan length, string label, double slowdown, string output, CancellationToken ct)
    {
        if (File.Exists(output)) return output;
        var work = Files.NewScratchFolder("moment");
        try
        {
            CopyTitleFont(work);
            await File.WriteAllTextAsync(Path.Combine(work, "label.txt"), label, ct);
            var partial = Path.Combine(work, "moment.mp4");
            await ffmpeg.RunAsync(EpisodeFFmpegArgs.Moment(film, await HasSoundAsync(film, ct), start, length, "label.txt", slowdown, partial), work, length * Math.Max(1, slowdown), null, ct);
            Files.EnsureFolderFor(output);
            File.Move(partial, output, overwrite: true);
            return output;
        }
        finally
        {
            DeleteScratch(work);
        }
    }

    /// <summary>
    /// The narration spread across <paramref name="film"/> with pauses after its sentences, for the roast to answer in
    /// (see <see cref="Pauses"/>); the narration as it is when there is too little spare time or nowhere to break.
    /// </summary>
    public async Task<Narration> PausedAsync(Narration narration, TimeSpan film, CancellationToken ct)
    {
        var pauses = Pauses.Plan(narration.Words, narration.Duration, film);
        if (pauses.Count == 0) return narration;
        var output = Path.ChangeExtension(narration.AudioPath, FormattableString.Invariant($".paused{(long)film.TotalMilliseconds}.wav"));
        if (!File.Exists(output))
        {
            var scratch = Files.NewScratchFile(".wav");
            await ffmpeg.RunAsync(Pauses.Args(narration.AudioPath, pauses, film, scratch), Path.GetDirectoryName(scratch)!, film, null, ct);
            File.Move(scratch, output, overwrite: true);
        }
        return new Narration(output, WavInfo.Duration(output), Pauses.Shift(narration.Words, pauses));
    }

    /// <summary>The seconds into a film of its most sudden actions (see <see cref="Motion"/>); empty when none stand out.</summary>
    public async Task<IReadOnlyList<double>> ImpactsAsync(string film, CancellationToken ct)
    {
        var work = Files.NewScratchFolder("motion");
        try
        {
            await ffmpeg.RunAsync(Motion.Args(film, "scores.txt"), work, null, null, ct);
            var scores = Path.Combine(work, "scores.txt");
            return File.Exists(scores) ? Motion.Peaks(Motion.Read(await File.ReadAllTextAsync(scores, ct))) : [];
        }
        finally
        {
            DeleteScratch(work);
        }
    }

    /// <returns>Path of the finished video in the episode's export folder.</returns>
    /// <param name="brand">The series kit, for the intro and outro; null, or a kit with no channel name, for neither.</param>
    public async Task<string> ExportAsync(Episode episode, string folder, ExportPreset preset, Brand? brand, IProgress<RenderProgress>? progress, CancellationToken ct)
    {
        // Numbered, so the series' videos sort in order wherever they are put.
        var number = episode.Number > 0 ? $"{episode.Number:00}-" : "";
        var output = Path.Combine(folder, "export", $"{number}{ProjectStore.Slug(episode.Title)}-{preset.Height}p{preset.Fps}.mp4");
        var (marks, end, captions) = await RenderAsync(episode, folder, preset, straps: true, brand, output, progress, ct);

        // Beside the video, ready to upload with it: chapter list, cover picture, and SRT/VTT subtitles. A chapter to each
        // beat, as the finished timeline has them, and the intro and outro; one too short for YouTube joins its
        // neighbour, and too few chapters for YouTube means no list, so none is left from an earlier render.
        var name = Path.ChangeExtension(output, null);
        var chapters = PublishPack.Chapters(marks.Select(m => (m.Start, m.Clip >= 0 ? episode.Clips[m.Clip].Beat ?? m.Title : m.Title)), end);
        // All in one beat (a kids' highlights reel is) leaves too few chapters: then a chapter to each clip, by its title.
        if (chapters.Length == 0)
            chapters = PublishPack.Chapters(marks.Select(m => (m.Start, m.Title)), end);
        if (chapters.Length > 0)
            await File.WriteAllTextAsync(name + ".chapters.txt", chapters, ct);
        else
            File.Delete(name + ".chapters.txt");

        var srt = SubtitleWriter.BuildSrt(captions);
        if (srt.Length > 0)
        {
            await File.WriteAllTextAsync(name + ".srt", srt, ct);
            await File.WriteAllTextAsync(name + ".vtt", SubtitleWriter.BuildVtt(captions), ct);
        }
        else
        {
            File.Delete(name + ".srt");
            File.Delete(name + ".vtt");
        }
        if (episode.Cover() is { } cover)
        {
            var thumbnail = Files.NewScratchFile(".png");
            File.Copy(cover, thumbnail);
            Files.ReplaceInUse(thumbnail, name + ".thumbnail.png"); // may be showing on the page too
        }
        return output;
    }

    /// <summary>
    /// One clip on its own, small and with its sound, to watch from its card. Drawn exactly as the quick preview
    /// draws it, so after a preview every clip plays at once; before one, only the clip asked for is drawn. Records the
    /// clip's voice first when that wording has not been recorded.
    /// </summary>
    /// <returns>The video's path, in the clip cache.</returns>
    public async Task<string> ClipPreviewAsync(Episode episode, string folder, int index, Brand? brand, CancellationToken ct)
    {
        var narration = await NarrateClipAsync(episode.Clips[index], folder, ct);
        // The picture runs its slot in the preview: the crossfade into the next sound shortens every clip but the very last.
        var last = index == episode.Clips.Count - 1 && Bookends(brand) is null;
        var slot = new Slot(TimeSpan.Zero, last ? narration.Duration : narration.Duration - EpisodeFFmpegArgs.AudioCrossfade);
        var work = Files.NewScratchFolder("clip");
        var cache = new MediaCache(ClipCacheFolder);
        try
        {
            CopyTitleFont(work);
            var picture = (await DrawClipsAsync(episode, _ => slot, Draft, false, brand, [index], work, cache, null, ct, _ => narration))[index]!;
            return await cache.GetOrCreateAsync(["clip with its sound", picture, narration.AudioPath], ".mp4", scratch =>
                ffmpeg.RunAsync(EpisodeFFmpegArgs.Mux(picture, narration.AudioPath, scratch), work, null, null, ct));
        }
        finally
        {
            DeleteScratch(work);
        }
    }

    /// <summary>The kit when it names a channel, which is what an intro, an outro or a channel bar needs; null otherwise.</summary>
    private static Brand? Bookends(Brand? brand) => brand is { Kit.ChannelName: var channel } && channel.Trim().Length > 0 ? brand : null;

    private static void DeleteScratch(string work)
    {
        try
        {
            Directory.Delete(work, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Leftover scratch in the temp folder is harmless, and swept at the next launch; it must not turn finished work into an error.
        }
    }

    private async Task<(IReadOnlyList<ClipMark> Marks, TimeSpan End, IReadOnlyList<TimedCaptionSegment> Captions)> RenderAsync(
        Episode episode, string folder, ExportPreset preset, bool straps, Brand? brand, string output, IProgress<RenderProgress>? progress, CancellationToken ct)
    {
        // The job has three stages. Their shares of the bar are rough but fixed, so it only ever moves forward.
        const double VoiceShare = 0.10, DrawShare = 0.80; // drawing is nearly all of the work now; the join only copies
        var count = episode.Clips.Count;
        var narrations = new List<Narration>(count);
        for (var i = 0; i < count; i++)
        {
            progress?.Report(new RenderProgress($"Recording the voice for clip {i + 1} of {count} · {episode.Clips[i].Title}", VoiceShare * i / count));
            narrations.Add(await NarrateClipAsync(episode.Clips[i], folder, ct));
        }
        // Scratch files live in the temp folder too, for the same reason the finished clips do.
        var work = Files.NewScratchFolder("render");
        var partial = Path.Combine(work, "master.mp4");
        Files.EnsureFolderFor(output);
        ForgetOldClips();
        var cache = new MediaCache(ClipCacheFolder);
        try
        {
            // The series intro and outro are slots of their own at the two ends, each with its own sound, so the
            // timeline, the join and the levelling treat them like clips. A kit that names no channel has no bookends.
            var ends = Bookends(brand);
            var first = ends is null ? 0 : 1;
            List<Narration> sounds = ends is null ? [.. narrations]
                : [await BookendSoundAsync(true, ends, null, work, cache, ct), .. narrations, await BookendSoundAsync(false, ends, episode.MusicPath, work, cache, ct)];
            var slots = EpisodeFFmpegArgs.Timeline([.. sounds.Select(n => n.Duration)]);

            CopyTitleFont(work);
            var pictures = await DrawClipsAsync(episode, i => slots[i + first], preset, straps, brand, [.. Enumerable.Range(0, count)], work, cache,
                (activity, fraction, clips) => progress?.Report(new RenderProgress(activity, VoiceShare + DrawShare * fraction, clips)), ct, i => narrations[i]);

            // The bookends' pictures run exactly their slots, which the crossfade into the next clip shortens a little.
            List<string> joined = ends is null ? [.. pictures.OfType<string>()]
                : [await BookendPictureAsync(true, ends, episode, preset, slots[0].VideoLength, work, cache, ct), .. pictures.OfType<string>(),
                    await BookendPictureAsync(false, ends, episode, preset, slots[^1].VideoLength, work, cache, ct)];
            await File.WriteAllTextAsync(Path.Combine(work, "clips.txt"), EpisodeFFmpegArgs.ClipList(joined), ct);
            var total = slots[^1].Start + slots[^1].VideoLength;
            const string Joining = "Joining the clips and levelling the sound";
            var joinProgress = progress is null ? null : new Relay<double>(p => progress.Report(new RenderProgress(Joining, VoiceShare + DrawShare + (1 - VoiceShare - DrawShare) * p)));
            // A rush of air carries the viewer into each new beat (or every cut, for a movie made of films), loudest on
            // the cut. The first clip has the intro's sting instead.
            List<TimeSpan> cuts = [.. Enumerable.Range(1, Math.Max(0, count - 1))
                .Where(i => episode.EveryCut || NewScene(episode, i) || episode.Clips[i].Beat is { } beat && beat != episode.Clips[i - 1].Beat)
                .Select(i => slots[i + first].Start)];
            if (cuts.Count > 0)
                await File.WriteAllBytesAsync(Path.Combine(work, "whoosh.wav"), Synth.Whoosh(), ct);
            // The music bed runs under the clips alone: from the first clip's start to the last clip's end.
            (TimeSpan, TimeSpan)? bedSpan = episode.BedPath is { } bed && File.Exists(bed) && count > 0
                ? (slots[first].Start, slots[count - 1 + first].Start + slots[count - 1 + first].VideoLength) : null;
            await ffmpeg.RunAsync(EpisodeFFmpegArgs.Join("clips.txt", [.. sounds.Select(n => n.AudioPath)], partial, cuts.Count > 0 ? "whoosh.wav" : null, cuts,
                bedSpan is null ? null : episode.BedPath, bedSpan), work, total, joinProgress, ct);

            Files.ReplaceInUse(partial, output); // the last copy may be playing in the preview
            progress?.Report(new RenderProgress("Done", 1));
            var marks = narrations.Select((n, i) => new ClipMark(episode.Clips[i].Title, slots[i + first].Start, n.AudioPath, Clip: i)).ToList();
            if (ends is not null)
            {
                marks.Insert(0, new ClipMark("Intro", TimeSpan.Zero, sounds[0].AudioPath, Bookend: true));
                marks.Add(new ClipMark("Outro", slots[^1].Start, sounds[^1].AudioPath, Bookend: true));
            }
            var captions = narrations.Select((n, i) => new TimedCaptionSegment(slots[i + first].Start, n.Words, episode.Clips[i].Active.Dialogue, slots[i + first].VideoLength)).ToList();
            return (marks, total, captions);
        }
        finally
        {
            DeleteScratch(work);
        }
    }

    /// <summary>
    /// Encodes the finished picture of each clip asked for (straps and fades included), several at a time, through
    /// the clip cache. A join then only copies them, so the slow work is spread across the processor's cores and
    /// nothing is encoded twice.
    /// </summary>
    /// <param name="straps">Name each beat with a strap as it starts (the finished video; not the quick preview or teasers).</param>
    /// <param name="slotOf">The slot each clip fills on the timeline, by its place in the episode.</param>
    /// <param name="which">The places of the clips to draw; the others are left null.</param>
    /// <param name="report">Told how the drawing is going: in words, how far through it is (0 to 1), and how far each clip has got.</param>
    private async Task<string?[]> DrawClipsAsync(Episode episode, Func<int, Slot> slotOf, ExportPreset preset, bool straps,
        Brand? brand, IReadOnlyList<int> which, string work, MediaCache cache, Action<string, double, double[]>? report, CancellationToken ct,
        Func<int, Narration>? narrationOf = null)
    {
        var count = episode.Clips.Count;
        var pictures = new string?[count];
        var done = new double[count];      // how far each clip has got, 0 to 1
        var inHand = new SortedSet<int>();
        var gate = new object();
        void ReportDrawing()
        {
            // Called under the lock, so reports leave in order and the bar never steps backwards.
            var finished = done.Count(d => d >= 1);
            var names = inHand.Count == 0 ? "" : " · working on: " + string.Join(", ", inHand.Select(i => episode.Clips[i].Title));
            report?.Invoke($"Drawing clips · {finished} of {which.Count} done{names}", done.Sum() / Math.Max(1, which.Count), [.. done]);
        }
        lock (gate) ReportDrawing();

        var workers = Math.Clamp(Environment.ProcessorCount / 3, 1, 4);
        await Parallel.ForEachAsync(which, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = ct }, async (i, token) =>
        {
            var (clip, slot) = (episode.Clips[i], slotOf(i));
            var (source, input) = PictureFor(clip);
            var panels = PanelsFor(clip);
            // Whatever decides how the clip looks, besides the command line itself: the text and the files it reads.
            var made = new List<string>(panels.Count > 1 ? panels.Select(Stamp) : source == ClipSource.TitleCard ? [clip.Title] : [Stamp(input)]);
            if (source == ClipSource.TitleCard)
            {
                input = $"title_{i:00}.txt"; // read by name from the working folder, which avoids filter-path escaping
                await File.WriteAllTextAsync(Path.Combine(work, input), clip.Title, token);
            }
            // The owner's film through the robot's eyes, with the beat and the clip's title in its readout.
            RobotEye? eye = null;
            if (clip.RobotView && clip.Visual.UserVideoPath is not null && source == ClipSource.Video)
            {
                var label = clip.Beat is { } named ? $"{named.ToUpperInvariant()} · {clip.Title}" : clip.Title;
                eye = new RobotEye($"eye_{i:00}.txt", Fault: clip.Beat == "Fail");
                await File.WriteAllTextAsync(Path.Combine(work, eye.LabelFile), label, token);
                made.Add(label);
            }
            // The first clip of each beat (but the very first, which the intro carries in) opens with a streak of light,
            // and names the beat with a strap on frosted glass, so the viewer sees where the episode has got to.
            var newBeat = clip.Beat is { } beat && (i == 0 || episode.Clips[i - 1].Beat != beat) ? beat : null;
            var polish = new Polish(brand?.Kit.Captions.AccentColor ?? new CaptionStyle().AccentColor, brand?.Kit.Grain == true, NewBeat: (newBeat is not null || episode.EveryCut || NewScene(episode, i)) && i > 0);
            // Burn-in captions share the ASS pass with the beat strap when enabled; the frosted glass only sits behind a beat strap.
            var burnCaptions = episode.Captions.BurnCaptions;
            var narration = burnCaptions ? narrationOf?.Invoke(i) : null;
            string? strapFile = null;
            if (straps && (newBeat is not null || burnCaptions))
            {
                strapFile = $"strap_{i:00}.ass"; // timed from the start of this clip
                var text = AssStrap.Build(polish.Accent, preset.Portrait, newBeat,
                    burnCaptions ? narration?.Words ?? [] : null,
                    burnCaptions ? clip.Active.Dialogue : null,
                    slot.VideoLength);
                await File.WriteAllTextAsync(Path.Combine(work, strapFile), text, token);
                made.Add(text);
                if (newBeat is not null)
                    polish = polish with { Strap = newBeat };
            }
            // The camera move comes from the clip itself, so a clip keeps its move when the order changes.
            IReadOnlyList<string> Args(string to) =>
                panels.Count == 2 && clip.Visual.Kind == VisualKind.Parallax ? EpisodeFFmpegArgs.ParallaxVideo(panels[0], panels[1], slot.VideoLength, preset, to, strapFile, polish)
                : panels.Count > 1 ? EpisodeFFmpegArgs.PanelsVideo(panels, slot.VideoLength, preset, to, strapFile, polish)
                : EpisodeFFmpegArgs.ClipVideo(source, input, slot.VideoLength, preset, to, strapFile, clip.Id.ToByteArray()[0] % 4, eye, polish);
            // The scratch files are named for the clip's place in the order; that is taken out so a moved clip is still found.
            var command = string.Join('\n', Args("clip.mp4")).Replace($"_{i:00}.", "_.");

            lock (gate) { inHand.Add(i); ReportDrawing(); }
            pictures[i] = await cache.GetOrCreateAsync([command, .. made], ".mp4", scratch =>
                ffmpeg.RunAsync(Args(scratch), work, slot.VideoLength, new Relay<double>(p => { lock (gate) { done[i] = Math.Min(p, 0.99); ReportDrawing(); } }), token));
            lock (gate) { done[i] = 1; inHand.Remove(i); ReportDrawing(); }
        });
        return pictures;
    }

    /// <summary>
    /// The clip at <paramref name="index"/> opens a new scene (see <see cref="Clip.Scene"/>): the cut into it gets the
    /// rush of air and the streak of light, where a cut within a scene is a hard cut.
    /// </summary>
    public static bool NewScene(Episode episode, int index) =>
        index > 0 && episode.Clips[index].Scene is { } scene && episode.Clips[index - 1].Scene is { } before && scene != before;

    /// <summary>A file's identity for the clip cache: replacing or editing it makes the clip that reads it draw again.</summary>
    private static string Stamp(string path)
    {
        var file = new FileInfo(path);
        return FormattableString.Invariant($"{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}");
    }

    // ponytail: finished clips are dropped by age alone, so a clip unchanged for two weeks is encoded once more.
    // Track last use if that ever matters.
    private void ForgetOldClips()
    {
        try
        {
            foreach (var file in new DirectoryInfo(ClipCacheFolder).EnumerateFiles().Where(f => DateTime.UtcNow - f.LastWriteTimeUtc > ClipsKeptFor))
                file.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing kept yet, or a clip still in use by another render: either way there is nothing to do.
        }
    }

    /// <summary>Uses the clip's footage or generated media when the file exists; otherwise a title card.</summary>
    private static (ClipSource Source, string Input) PictureFor(Clip clip)
    {
        var path = clip.Visual.Kind == VisualKind.TitleCard ? null : clip.Visual.UserVideoPath ?? clip.Visual.MediaPaths?.FirstOrDefault();
        if (path is null || !File.Exists(path))
            return (ClipSource.TitleCard, "");
        var isVideo = VideoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        // Generated footage is a few seconds long and repeats under the narration; an animation is made to length,
        // and the narration is fitted to the user's own footage, so those hold their last frame for any shortfall.
        return (!isVideo ? ClipSource.Image : clip.Visual.Kind == VisualKind.AiVideo ? ClipSource.Loop : ClipSource.Video, Path.GetFullPath(path));
    }

    /// <summary>The pictures of a panel sequence or a layered picture that are on disk; fewer than two means the clip is drawn from one picture.</summary>
    private static List<string> PanelsFor(Clip clip) =>
        clip.Visual.Kind is VisualKind.MultiPanel or VisualKind.Parallax
            ? [.. (clip.Visual.MediaPaths ?? []).Where(p => File.Exists(p) && !VideoExtensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)).Select(Path.GetFullPath)]
            : [];
}
