using System.Net;
using System.Text;
using PoRedoMedia.Api.Common;
using PoRedoMedia.Api.Features.Comics;
using PoRedoMedia.Api.Features.Sharing;
using PoRedoMedia.Movie.Library;
using PoRedoMedia.Movie.Render;
using PoRedoMedia.Movie.Voice;
using PoRedoMedia.Shared;
using PoRedoMedia.Shared.Enums;
using PoRedoMedia.Shared.Models;
using PoRedoMedia.Shared.Validation;

namespace PoRedoMedia.UnitTests;

/// <summary>Unit tests covering features 1, 2, 3, 4, 6 and 10.</summary>
public sealed class FeatureBatchTests
{
    [Fact]
    public void SubtitleWriter_formats_srt_and_vtt_with_chunking_and_fallback_spread()
    {
        TimedCaptionSegment[] segments =
        [
            new(
                TimeSpan.FromSeconds(2),
                [
                    new WordTiming("Hello", TimeSpan.Zero, TimeSpan.FromMilliseconds(400)),
                    new WordTiming("world!", TimeSpan.FromMilliseconds(450), TimeSpan.FromMilliseconds(450)),
                    new WordTiming("Second", TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(400)),
                    new WordTiming("line", TimeSpan.FromMilliseconds(1450), TimeSpan.FromMilliseconds(400)),
                ],
                "",
                TimeSpan.FromSeconds(3)),
            new(TimeSpan.FromSeconds(6), [], "Fallback spoken text", TimeSpan.FromSeconds(2)),
        ];

        var srt = SubtitleWriter.BuildSrt(segments);
        Assert.Contains("1\r\n00:00:02,000 --> 00:00:02,900\r\nHello world!", srt.Replace("\n", "\r\n", StringComparison.Ordinal).Replace("\r\r\n", "\r\n", StringComparison.Ordinal));
        Assert.Contains("00:00:03,000 --> 00:00:03,850", srt);
        Assert.Contains("Fallback spoken text", srt);

        var vtt = SubtitleWriter.BuildVtt(segments);
        Assert.StartsWith("WEBVTT", vtt);
        Assert.Contains("00:00:02.000 --> 00:00:02.900", vtt);
        Assert.Contains("Fallback spoken text", vtt);
    }

    [Fact]
    public void AssStrap_renders_burned_captions_alongside_strap_and_escapes_override_braces()
    {
        var ass = AssStrap.Build(
            "#22CC88",
            portrait: true,
            strap: "Intro",
            captions: [new WordTiming("Watch {this}\\now", TimeSpan.Zero, TimeSpan.FromSeconds(1))],
            clipDuration: TimeSpan.FromSeconds(2));

        Assert.Contains("Style: Strap,", ass);
        Assert.Contains("Style: Caption,", ass);
        Assert.Contains("INTRO", ass);
        Assert.Contains("Caption,,0,0,0,,Watch thisnow", ass);
        Assert.DoesNotContain("{this}", ass);
    }

    [Fact]
    public void AssStrap_omits_caption_style_when_no_captions_provided()
    {
        var ass = AssStrap.Build("#FFD400", portrait: false, strap: "Setup");
        Assert.Contains("Style: Strap,", ass);
        Assert.DoesNotContain("Style: Caption,", ass);
    }

    [Fact]
    public void EpisodeEditor_toggles_own_sound_burn_captions_and_dialogue()
    {
        var clip = new Clip(
            Guid.NewGuid(),
            "Clip 1",
            Tier.B,
            new Dictionary<Tier, TierScript> { [Tier.B] = new("Original words", "", "none") },
            new VisualSpec(VisualKind.UserVideo, KindLocked: true, UserVideoPath: "clip.mp4"),
            HostVisible: false);
        var episode = new Episode("Demo", "Topic", [clip], MixSeed: 1);

        episode = EpisodeEditor.SetOwnSound(episode, clip.Id, true);
        Assert.True(episode.Clips[0].OwnSound);

        episode = EpisodeEditor.SetBurnCaptions(episode, true);
        Assert.True(episode.Captions.BurnCaptions);

        episode = EpisodeEditor.SetDialogue(episode, clip.Id, "Edited narration", stale: false);
        Assert.Equal("Edited narration", episode.Clips[0].Active.Dialogue);
    }

    [Fact]
    public void MovieLessonRequestValidator_validates_film_trim_bounds()
    {
        var validator = new MovieLessonRequestValidator();
        var limits = new MovieLimits(MaxFilms: 10, MaxTopicLength: 500);
        MovieLessonRequest Make(double? start, double? end) =>
            new("General", "Movie", "Topic", "", 1, [new MovieFilmDto(Guid.NewGuid(), "", false, start, end)]);

        Assert.True(validator.Validate(Make(null, null), limits).IsValid);
        Assert.True(validator.Validate(Make(2, 15), limits).IsValid);
        Assert.False(validator.Validate(Make(-1, 10), limits).IsValid);
        Assert.False(validator.Validate(Make(10, 5), limits).IsValid);
        Assert.False(validator.Validate(Make(1, 2), limits).IsValid);
        Assert.False(validator.Validate(Make(0, 130), limits).IsValid);
    }

    [Fact]
    public void RunOptions_exposes_rap_roast_and_create_controls_compatibly()
    {
        Assert.Equal("RapRoast.intensity", RunOptions.RoastIntensity);
        Assert.Equal("RapRoast.explicit", RunOptions.RoastExplicit);
        Assert.Equal("RapRoast.style", RunOptions.RoastStyle);

        var missingText = FunctionStack.MissingOption(
            [MediaFunction.MemeCaption],
            new Dictionary<string, string> { [RunOptions.MemeMode] = RunOptions.MemeModeText });
        Assert.NotNull(missingText);

        var okText = FunctionStack.MissingOption(
            [MediaFunction.MemeCaption],
            new Dictionary<string, string> { [RunOptions.MemeMode] = RunOptions.MemeModeText, [RunOptions.MemeTop] = "HELLO" });
        Assert.Null(okText);

        Assert.Null(FunctionStack.MissingOption(
            [MediaFunction.Restyle],
            new Dictionary<string, string> { [RunOptions.RestyleStyle] = StyleRecipeCatalog.All[0].Id }));
        Assert.NotNull(FunctionStack.MissingOption(
            [MediaFunction.Restyle],
            new Dictionary<string, string> { [RunOptions.RestyleStyle] = "does-not-exist" }));
    }

    [Fact]
    public void ComicStudio_FromDto_maps_and_clamps_edited_script()
    {
        var dto = new ComicScriptDto(
            new string('T', 100),
            "Noir comic",
            "jazz",
            [new ComicCharacterDto("Maya", "Red coat", "nova")],
            [
                new ComicPanelDto("Coffee shop", "Later", [new ComicLineDto("Maya", "Still waiting.", "dry")], "ding", true, "Classic Maya", false),
                new ComicPanelDto("Hallway", "", [new ComicLineDto("Sam", "On my way.", "rushed")], "", false, "", false),
                new ComicPanelDto("Street", "The end", [new ComicLineDto("Maya", "Sure you are.", "sarcastic")], "", false, "", true),
            ]);

        var script = ComicStudio.FromDto(dto, "Maya: Hi\nSam: Hello", ComicOptions.Default);
        Assert.Equal(60, script.Title.Length);
        Assert.Equal(3, script.Panels.Count);
        Assert.Equal("Maya", script.Characters[0].Name);
        Assert.Equal("Red coat", script.Characters[0].Look);
        Assert.Equal("Still waiting.", script.Panels[0].Lines[0].Text);
    }

    [Fact]
    public async Task YouTube_SignInPage_requests_offline_access_and_RefreshAsync_sends_refresh_token()
    {
        string? capturedBody = null;
        var yt = new YouTube("client-id", "client-secret", async (req, ct) =>
        {
            capturedBody = req.Content is null ? null : await req.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"access_token":"fresh-access","expires_in":3600}""", Encoding.UTF8, "application/json"),
            };
        });

        var uri = yt.SignInPage("https://example.com/cb", "state1", "chal1", delete: false, offline: true);
        Assert.Contains("access_type=offline", uri.Query);
        Assert.Contains("prompt=consent", uri.Query);

        var tokens = await yt.RefreshAsync("saved-refresh", CancellationToken.None);
        Assert.Equal("fresh-access", tokens.AccessToken);
        Assert.Equal("saved-refresh", tokens.RefreshToken);
        Assert.NotNull(capturedBody);
        Assert.Contains("grant_type=refresh_token", capturedBody);
        Assert.Contains("refresh_token=saved-refresh", capturedBody);
    }

    [Fact]
    public void SharePage_RenderBundle_escapes_titles_renders_media_urls_and_shows_views()
    {
        var owner = new UserId("user-1");
        var imgId = MediaId.New();
        var vidId = MediaId.New();
        var bundle = new ShareBundle("abcDEF123456", owner, "Trip <2026>", [imgId, vidId], DateTimeOffset.UtcNow, 4);
        var items = new List<MediaItem>
        {
            new()
            {
                Owner = owner, Id = imgId, Kind = MediaKind.Image, Status = MediaStatus.Ready, Origin = "Upload",
                Title = "Beach <Photo>", ContentType = "image/jpeg", Extension = ".jpg", SizeBytes = 100, CreatedAt = DateTimeOffset.UtcNow,
            },
            new()
            {
                Owner = owner, Id = vidId, Kind = MediaKind.Video, Status = MediaStatus.Ready, Origin = "Comic",
                Title = "Clip", ContentType = "video/mp4", Extension = ".mp4", SizeBytes = 200, Text = "Transcript <ok>", CreatedAt = DateTimeOffset.UtcNow,
            },
        };

        var html = SharePage.RenderBundle(bundle, items, "https://example.com/b/abcDEF123456", views: 5);
        Assert.Contains("Trip &lt;2026&gt;", html);
        Assert.Contains("Beach &lt;Photo&gt;", html);
        Assert.Contains("Transcript &lt;ok&gt;", html);
        Assert.Contains($"https://example.com/b/abcDEF123456/{imgId}/content", html);
        Assert.Contains($"https://example.com/b/abcDEF123456/{vidId}/thumb", html);
        Assert.Contains("5 views", html);
    }

    [Fact]
    public async Task MovieStudio_Edit_rejects_empty_dialogue_on_narrated_clip()
    {
        var clip = new Clip(
            Guid.NewGuid(), "Clip", Tier.B,
            new Dictionary<Tier, TierScript> { [Tier.B] = new("Hello", "", "none") },
            new VisualSpec(VisualKind.UserVideo, KindLocked: true, UserVideoPath: "clip.mp4"),
            HostVisible: false);
        var episode = new Episode("Demo", "Topic", [clip], MixSeed: 1);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            EpisodeEditor.EditDialogueAsync(episode, clip.Id, "   ", new PoRedoMedia.Movie.Script.MockScriptWriter(), CancellationToken.None));
    }

    [Fact]
    public void PublishPackage_defines_subtitle_entry_names()
    {
        Assert.Equal("subtitles.srt", PublishPackage.SubtitlesSrt);
        Assert.Equal("subtitles.vtt", PublishPackage.SubtitlesVtt);
    }
}
