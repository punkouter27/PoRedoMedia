using PoRedoMedia.Api.Common;
using PoRedoMedia.Api.Features.Movies;
using PoRedoMedia.Api.Features.Render;
using PoRedoMedia.Api.Features.Video;
using PoRedoMedia.Movie.Library;
using PoRedoMedia.Movie.Pictures;
using PoRedoMedia.Movie.Render;
using PoRedoMedia.Movie.Script;
using PoRedoMedia.Movie.Voice;
using PoRedoMedia.Shared.Enums;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.UnitTests;

/// <summary>
/// The movie engine as it was changed on its way here from PoAutoRobo: the General series, picture models that are
/// not GPT-image, and the ids and files the web is allowed to ask for. The engine's own behaviour is tested where it
/// came from.
/// </summary>
public sealed class MovieEngineTests
{
    [Fact]
    public async Task Series_shapes_stand_in_scripts_models_and_movie_ids_follow_the_engine_rules()
    {
        // Each series has its own shapes and a shape says which series it is.
        {
            foreach (var show in Enum.GetValues<Show>())
            {
                Assert.NotEmpty(BeatPlan.Structures(show));
                Assert.All(BeatPlan.Structures(show), structure => Assert.Equal(show, BeatPlan.ShowOf(structure)));
                Assert.Equal(show, BeatPlan.ShowOf(SeriesKit.StarterFor(show).Structure));
            }

            // A movie about anything opens and closes with pictures, and its films go in the middle.
            Assert.Equal([("Opening", false), ("Highlights", true), ("Closing", false)], BeatPlan.Beats(BeatStructure.Movie).Select(b => (b.Name, b.ForFootage)));
            // Saved movies name their shape and series, so the ones that were there first keep their places.
            Assert.Equal((0, 4, 0, 1), ((int)BeatStructure.Story, (int)BeatStructure.Highlights, (int)Show.Robot, (int)Show.Kids));
        }

        // The general series is told nothing about the robot or the boy.
        {
            var kinds = Visuals.Kinds;
            string[] prompts =
            [
                ScriptSchemas.OutlineSystem(kinds, Show.General), ScriptSchemas.ClipSystem(Show.General), ScriptSchemas.TierSystem(Show.General),
                ScriptSchemas.ReviseSystem(Show.General), ScriptSchemas.WatchSystem(Show.General), ScriptSchemas.RewriteSystem(Show.General),
                ScriptSchemas.ShotsSystem(Show.General), ScriptSchemas.PublishSystem(Show.General),
            ];
            Assert.All(prompts, prompt =>
            {
                Assert.DoesNotContain("R1", prompt);
                Assert.DoesNotContain("robot", prompt, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("little boy", prompt);
            });
            // Nobody presents a general movie on screen, and no picture is made of the people in it.
            Assert.Contains("Set \"host\" to false for every clip", prompts[0]);
            Assert.Contains("Never describe a picture of the people in the topic", prompts[0]);
            // The presets are as they were.
            Assert.Contains("Unitree R1", ScriptSchemas.OutlineSystem(kinds, Show.Robot));
            var kids = ScriptSchemas.OutlineSystem(kinds, Show.Kids);
            Assert.Contains("Never describe a picture of the little", kids);
            // The owner wants the child called "it": no prompt of the kids' series names a boy.
            Assert.Contains("call the child \"the little one\" or \"it\"", kids);
            Assert.All([kids, ScriptSchemas.ClipSystem(Show.Kids), ScriptSchemas.WatchSystem(Show.Kids), ScriptSchemas.PublishSystem(Show.Kids), ScriptSchemas.ShotsSystem(Show.Kids)],
                prompt => Assert.DoesNotContain("little boy", prompt));
        }

        // A stand in script for a general movie follows its beats and names no robot.
        {
            var episode = await new MockScriptWriter().WriteEpisodeAsync(new Lesson("Our weekend building the treehouse", "", BeatStructure.Movie, []), [], EpisodeLength.Standard, default);

            Assert.Equal(["Opening", "Highlights", "Closing"], episode.Clips.Select(c => c.Beat).Distinct());
            Assert.All(episode.Clips, clip =>
            {
                Assert.False(clip.HostVisible);
                Assert.DoesNotContain("R1", clip.Title + clip.Active.Dialogue);
                Assert.NotEqual("", clip.Active.Dialogue.Trim());
            });
        }

        // Only gpt image draws drafts and see through pictures and other models cost what the host says.
        {
            Assert.True(ImageModels.HasQuality("gpt-image-1-mini") && ImageModels.HasTransparency("gpt-image-1-mini"));
            foreach (var model in new[] { "gemini-2.5-flash-image", "FLUX.1-Kontext-pro", "mock" })
                Assert.False(ImageModels.HasQuality(model) || ImageModels.HasTransparency(model));

            var before = CostEstimate.HostPicturePrice;
            try
            {
                CostEstimate.HostPicturePrice = 0.039m;
                Assert.Equal(0.039m, CostEstimate.PriceOf("gemini-2.5-flash-image"));
                Assert.Equal(CostEstimate.MiniPicturePrice, CostEstimate.PriceOf("gpt-image-1-mini")); // the list price it has always had
            }
            finally
            {
                CostEstimate.HostPicturePrice = before;
            }
        }

        // A movie id is a folder name the engine made and nothing else.
        {
            foreach (var id in new[] { "01-our-weekend", "episode", "a-2", ProjectStore.Slug("Ünïcode & Spaces!") })
                Assert.True(MovieStudio.IsId(id), id);
            foreach (var id in new[] { "", "..", "../x", "a/b", @"a\b", "Upper", "a b", "a.json", new string('a', 81), null })
                Assert.False(MovieStudio.IsId(id), id);

            // What may be sent as a kit's or a movie's picture or sound goes by its type alone.
            Assert.Null(MovieStudio.Accepts("logo", "mine.PNG"));
            Assert.Null(MovieStudio.Accepts("music", "tune.mp3"));
            Assert.NotNull(MovieStudio.Accepts("logo", "tune.mp3"));
            Assert.NotNull(MovieStudio.Accepts("music", "run.exe"));
            Assert.NotNull(MovieStudio.Accepts("sting", "playlist.m3u8"));
        }
    }

    [Fact]
    public void Clips_are_meme_ified_heckled_in_the_pauses_and_strapped_and_deleting_asks_only_when_needed()
    {
        // Every clip is meme ified as it plays with a roast.
        {
            HashSet<MediaFunction> everything = [MediaFunction.Memeify, MediaFunction.VideoRoast];
            Assert.Equal([MediaFunction.Memeify, MediaFunction.VideoRoast], MovieStudio.MemeRun(Show.General, everything, narrated: false).Functions);
            Assert.Equal([MediaFunction.Memeify, MediaFunction.VideoRoast], MovieStudio.MemeRun(Show.Robot, everything, narrated: true).Functions);
            // Kids' clips get the spoken roast by default too, kept clean, in the sitcom persona with the child as "it".
            var kids = MovieStudio.MemeRun(Show.Kids, everything, narrated: true);
            Assert.Equal([MediaFunction.Memeify, MediaFunction.VideoRoast], kids.Functions);
            Assert.Equal("0", kids.Options[RunOptions.VideoRoastCrude]);
            Assert.Equal([MediaFunction.Memeify], MovieStudio.MemeRun(Show.Kids, everything, narrated: true, roastVoice: "Off").Functions);
            Assert.Equal("sitcom", kids.Options[RunOptions.VideoPersona]);
            Assert.Equal("1", kids.Options[RunOptions.VideoVoiceFirst]); // the narrator stays on top of the meme sounds, kids' clips too
            Assert.False(kids.Options.ContainsKey("Video.keepBottomClear")); // no captions are burned in later, so meme text goes where directed
            Assert.Equal("1", kids.Options[RunOptions.VideoChildIsIt]); // the child is "it" in the meme text too
            Assert.False(MovieStudio.MemeRun(Show.General, everything, narrated: true).Options.ContainsKey(RunOptions.VideoChildIsIt));

            var kidsRapCrude = MovieStudio.MemeRun(Show.Kids, everything, narrated: true, roastVoice: "Rap", mix: MemeMix.Kids);
            Assert.Equal([MediaFunction.Memeify, MediaFunction.VideoRoast], kidsRapCrude.Functions);
            Assert.Equal(MediaRoast.Rap, kidsRapCrude.Options[RunOptions.VideoRoastVoice]);
            Assert.Equal("1", kidsRapCrude.Options[RunOptions.VideoRoastCrude]);
            Assert.Equal("sitcom", kidsRapCrude.Options[RunOptions.VideoPersona]);
            Assert.Equal("1", kidsRapCrude.Options[RunOptions.VideoChildIsIt]);

            Assert.Equal([MediaFunction.Memeify], MovieStudio.MemeRun(Show.General, everything, narrated: true, roastVoice: "Off").Functions);
            Assert.Equal("0", MovieStudio.MemeRun(Show.General, everything, narrated: false, roastVoice: "Comic", mix: MemeMix.Default).Options[RunOptions.VideoRoastCrude]);
            // The sliders travel as five digits; no roast lines means no roast.
            Assert.Equal(MemeMix.Kids, MemeMix.Parse(kidsRapCrude.Options[RunOptions.VideoMix]));
            // A chosen style wins over the series' own.
            Assert.Equal("anime", MovieStudio.MemeRun(Show.Kids, everything, narrated: true, mix: MemeMix.Kids with { Style = "anime" }).Options[RunOptions.VideoPersona]);
            Assert.Equal([MediaFunction.Memeify], MovieStudio.MemeRun(Show.General, everything, narrated: true, mix: MemeMix.Default with { Jokes = 0 }).Functions);
            // A server with no roast voice still meme-ifies.
            Assert.Equal([MediaFunction.Memeify], MovieStudio.MemeRun(Show.General, new HashSet<MediaFunction> { MediaFunction.Memeify }, narrated: true).Functions);

            // What Meme-ify is handed is the clip as it plays: an AI video repeated, or a film held on its last frame, for
            // exactly as long as its voice-over, with that voice-over as its sound.
            var narration = new Narration("voice.wav", TimeSpan.FromSeconds(12.5), []);
            var ai = MovieStudio.VoicedClip("ai.mp4", loop: true, narration, "out.mp4");
            Assert.Equal(["-y", "-stream_loop", "-1", "-i", "ai.mp4", "-i", "voice.wav"], ai.Take(7));
            Assert.Equal("12.5", ai[ai.ToList().IndexOf("-t") + 1]);
            Assert.Contains(ai, a => a.Contains("tpad=stop_mode=clone:stop_duration=12.5"));
            Assert.Equal(["-map", "[v]", "-map", "1:a"], ai.SkipWhile(a => a != "-map").Take(4));
            Assert.Equal(["-y", "-i", "film.mp4"], MovieStudio.VoicedClip("film.mp4", loop: false, narration, "out.mp4").Take(3));
            // "Make room": the picture holds four seconds past the voice, whose sound is padded to match.
            var held = MovieStudio.VoicedClip("film.mp4", loop: false, narration, "out.mp4", holdSeconds: 4);
            Assert.Equal("16.5", held[held.ToList().IndexOf("-t") + 1]);
            Assert.Contains(held, a => a.EndsWith(";[1:a]apad[a]", StringComparison.Ordinal));
            Assert.Equal(["-map", "[v]", "-map", "[a]"], held.SkipWhile(a => a != "-map").Take(4));

            // The movie hands over what is said in it, in lines (a sentence, or twelve words at most), so Meme-ify times its jokes after them without paying to hear it.
            var words = Durations.SplitWords("Here we go. The ladder slips! Then we climb up to the very top of the brand new treehouse together")
                .Select((w, i) => new WordTiming(w, TimeSpan.FromSeconds(i * 0.4), TimeSpan.FromSeconds(0.3))).ToList();
            var narrated = new Clip(Guid.NewGuid(), "Up", Tier.B, new Dictionary<Tier, TierScript> { [Tier.B] = new("x", "x", "none") }, new VisualSpec(VisualKind.UserVideo), false);
            var lines = MovieStudio.Known(narrated, "film.mp4", narration with { Words = words })!;
            Assert.Equal(["Here we go.", "The ladder slips!", "Then we climb up to the very top of the brand new", "treehouse together"], lines.Select(l => l.Text));
            Assert.Equal((0.0, 1.1), (lines[0].StartSeconds, Math.Round(lines[0].EndSeconds, 1)));
            // A film that keeps its own sound and was never listened to has only guessed times: those are not handed over.
            Assert.Null(MovieStudio.Known(narrated with { OwnSound = true }, Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4"), narration with { Words = words }));

            // Each clip under two minutes, the whole movie up to ten, films two minutes with the Library's slack.
            Assert.Equal((122, 600, 122), ((int)Durations.MaxClip.TotalSeconds, (int)Durations.MaxMovie.TotalSeconds, (int)Conformance.MaxFootage.TotalSeconds));
        }

        // Over a narrator the roast heckles in the pauses and never cuts into a line.
        {
            // A narrated clip asks the roast to answer the narrator; one that keeps its own sound does not.
            HashSet<MediaFunction> everything = [MediaFunction.Memeify, MediaFunction.VideoRoast];
            Assert.Equal("1", MovieStudio.MemeRun(Show.General, everything, narrated: true).Options[RunOptions.VideoRoastNarrated]);
            Assert.False(MovieStudio.MemeRun(Show.General, everything, narrated: false).Options.ContainsKey(RunOptions.VideoRoastNarrated));

            static RenderVisualEntry Joke(long at, int ms) => new(at, "joke.mp3", null, null, null, Voice: true, DurationMs: ms);
            static RenderVisualEntry Sound(long at, int ms) => new(at, "boom.mp3", null, null, null, DurationMs: ms);
            // The narrator speaks 0–4 s and 6–9 s. A joke due at 2 s waits for 4 s and ends before 6 s. One due in the 4–6 s
            // pause has to wait behind the first, and then no longer fits before the next line, so it waits for 9 s too.
            (long, long)[] narrator = [(0, 4000), (6000, 9000)];
            var arranged = TurnTaking.Arrange([Joke(2000, 1500), Joke(4800, 1000), Sound(500, 800)], 12_000, narrator);
            Assert.Equal([4200L, 9200L], arranged.Cues.Where(c => c.Voice).Select(c => c.TimestampMs));
            Assert.Equal(500, arranged.Cues.Single(c => !c.Voice).TimestampMs);
            // With no meme sounds to share with, a joke still waits for the line; one pushed past the end is left out.
            var alone = TurnTaking.Arrange([Joke(7000, 2000), Joke(1000, 1000)], 10_000, [(6000, 9500), (0, 500)]);
            Assert.Equal([1000L], alone.Cues.Select(c => c.TimestampMs));
            Assert.Equal((0, 1), (alone.JokesMoved, alone.JokesDropped));
            // A joke said at the end of a line (where the roast puts its answers) that would run into the next one goes after
            // that line instead. A second one moved into the same pause waits behind the first, finds no room before the
            // video ends, and is left out rather than said over the narrator.
            (long Start, long End)[] story = [(0, 3000), (4000, 6000), (9000, 11_000)];
            var heckles = TurnTaking.Arrange([Joke(3000, 2000), Joke(6000, 1000)], 12_000, story);
            Assert.Equal([6200L], heckles.Cues.Select(c => c.TimestampMs));
            Assert.Equal((2, 1), (heckles.JokesMoved, heckles.JokesDropped));
            // The narrator never speaks during a joke, in either case above.
            Assert.All(arranged.Cues.Where(c => c.Voice), j => Assert.DoesNotContain(narrator, l => l.Item1 < j.TimestampMs + j.DurationMs && l.Item2 > j.TimestampMs));
            Assert.All(heckles.Cues, j => Assert.DoesNotContain(story, l => l.Start < j.TimestampMs + j.DurationMs && l.End > j.TimestampMs));
            // Narration with only short breaths in it (words spread evenly leave none) has no room for a 4-second joke.
            Assert.Null(TurnTaking.Pause(0, 0, 4000, [(0, 1000), (1500, 2500), (3000, 4000), (4500, 5500), (6000, 7000), (7500, 9000)], 9500));
            // Without a narrator, nothing changes from before.
            Assert.Equal([2000L, 4800L], TurnTaking.Arrange([Joke(2000, 1500), Joke(4800, 1000)], 12_000).Cues.Select(c => c.TimestampMs));
        }

        // Only the beats strap is drawn over a clip with a font that is there and the sign in page is googles own.
        {
            // FFmpeg is handed the font by file, from the working folder: a server has none installed to look up by name.
            var args = EpisodeFFmpegArgs.ClipVideo(ClipSource.Image, "picture.png", TimeSpan.FromSeconds(5), ExportPreset.Hd30, "out.mp4", "strap.ass");
            Assert.Contains(args, arg => arg.Contains("ass=strap.ass:fontsdir=."));
            Assert.DoesNotContain(EpisodeFFmpegArgs.ClipVideo(ClipSource.Image, "picture.png", TimeSpan.FromSeconds(5), ExportPreset.Hd30, "out.mp4"), arg => arg.Contains("ass="));
            // The strap file holds the beat's name and nothing else: no captions of what is said (removed 2026-11-17).
            var strap = AssStrap.Build("#FF5CA8", portrait: false, "Fail");
            Assert.Single(strap.Split('\n'), line => line.StartsWith("Dialogue:", StringComparison.Ordinal));
            Assert.Contains("FAIL", strap);
            Assert.DoesNotContain("Style: Default", strap);
            Assert.Equal(OperatingSystem.IsWindows() ? "Segoe UI" : Fonts.FallbackFamily, Fonts.Family("Segoe UI"));

            var youTube = new YouTube("client id", "secret", (_, _) => throw new InvalidOperationException("nothing is sent to build a link"));
            var (verifier, challenge) = YouTube.NewProof();
            var page = youTube.SignInPage("https://example.test/api/movies/youtube/callback", "state-1", challenge);
            Assert.Equal("accounts.google.com", page.Host);
            Assert.Contains("client_id=client%20id", page.Query);
            Assert.Contains("redirect_uri=https%3A%2F%2Fexample.test%2Fapi%2Fmovies%2Fyoutube%2Fcallback", page.Query);
            Assert.Contains($"code_challenge={challenge}", page.Query);
            Assert.DoesNotContain(verifier, page.Query); // the secret half of the proof stays here
            Assert.DoesNotContain("secret", page.Query);
        }

        // Deleting asks google for more only when a video is to go and any of its links names it.
        {
            var youTube = new YouTube("client id", "secret", (_, _) => throw new InvalidOperationException("nothing is sent to build a link"));
            var (_, challenge) = YouTube.NewProof();
            const string redirect = "https://example.test/api/movies/youtube/callback";
            Assert.DoesNotContain("force-ssl", youTube.SignInPage(redirect, "s", challenge).Query);
            Assert.Contains("youtube.upload%20https%3A%2F%2Fwww.googleapis.com%2Fauth%2Fyoutube.force-ssl", youTube.SignInPage(redirect, "s", challenge, delete: true).Query);

            using var delete = YouTube.DeleteRequest("token", "dQw4w9WgXcQ");
            Assert.Equal(HttpMethod.Delete, delete.Method);
            Assert.Equal("https://www.googleapis.com/youtube/v3/videos?id=dQw4w9WgXcQ", delete.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer token", delete.Headers.Authorization!.ToString());

            foreach (var link in new[]
            {
                "dQw4w9WgXcQ", " https://youtu.be/dQw4w9WgXcQ ", "https://youtu.be/dQw4w9WgXcQ?si=abc", "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
                "https://www.youtube.com/watch?feature=share&v=dQw4w9WgXcQ&t=3", "https://youtube.com/shorts/dQw4w9WgXcQ",
                "https://studio.youtube.com/video/dQw4w9WgXcQ/edit", "https://m.youtube.com/live/dQw4w9WgXcQ",
            })
                Assert.Equal("dQw4w9WgXcQ", YouTubeLinks.VideoId(link));
            foreach (var link in new[] { "", "hello", "https://www.youtube.com/@UnitreeR1EDU", "https://studio.youtube.com/channel/UCe7V4npVXQSkvdy_uFV2Xw/videos", "https://example.com/dQw4w9WgXcQ" })
                Assert.Null(YouTubeLinks.VideoId(link));
        }
    }
}
