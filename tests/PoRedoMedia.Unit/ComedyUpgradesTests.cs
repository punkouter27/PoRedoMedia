using PoRedoMedia.Api.Common;
using PoRedoMedia.Api.Features.Comics;
using PoRedoMedia.Api.Features.Render;
using PoRedoMedia.Api.Features.Video;
using PoRedoMedia.Shared.Enums;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.UnitTests;

/// <summary>Covers comedy upgrades 1, 2, 3, 4, 5, 6, 7 and 9.</summary>
public sealed class ComedyUpgradesTests
{
    [Fact]
    public void TopicalPulse_parses_rss_headlines_and_falls_back_cleanly()
    {
        const string xml = """
            <rss><channel>
              <item><title><![CDATA[<b>AI startup</b> loses $10M to typo - TechNews]]></title></item>
              <item><title>AI startup loses $10M to typo - Duplicate</title></item>
              <item><title>Short</title></item>
              <item><title>Podcast bros discover breathing costs nothing - Daily Satire</title></item>
            </channel></rss>
            """;

        var headlines = TopicalPulseService.ParseRssHeadlines(xml, max: 4);
        Assert.Equal(2, headlines.Count);
        Assert.Equal("AI startup loses $10M to typo", headlines[0]);
        Assert.Equal("Podcast bros discover breathing costs nothing", headlines[1]);
        Assert.Empty(TopicalPulseService.ParseRssHeadlines("<not-xml", max: 4));
    }

    [Fact]
    public void DirectorPrompt_exposes_all_18_stickers_new_personas_effects_chyrons_and_topical_context()
    {
        foreach (var sticker in DirectorScripts.Stickers)
            Assert.Contains(sticker, DirectorPrompt.SystemPrompt, StringComparison.Ordinal);

        foreach (var persona in new[] { "roastbattle", "tabloid", "podbro", "commentsection" })
        {
            Assert.Equal(persona, DirectorPrompt.Persona(persona));
            Assert.Contains(persona, DirectorPrompt.SystemPrompt, StringComparison.Ordinal);
        }

        Assert.Contains("FreezeFrame", DirectorPrompt.SystemPrompt, StringComparison.Ordinal);
        Assert.Contains("RageShake", DirectorPrompt.SystemPrompt, StringComparison.Ordinal);
        Assert.Contains("Wasted", DirectorPrompt.SystemPrompt, StringComparison.Ordinal);
        Assert.Contains("Chyron", DirectorPrompt.SystemPrompt, StringComparison.Ordinal);
        Assert.Contains("Hud", DirectorPrompt.SystemPrompt, StringComparison.Ordinal);

        var userPrompt = DirectorPrompt.BuildUserPrompt(
            [new SceneLabel(1.0, "man drops laptop")],
            "[0] Bruh",
            hasRealVisionData: true,
            "tabloid",
            [],
            topicalBrief: "December 2026 | AI hype",
            userContext: "Dave's crypto bags");
        Assert.Contains("Topical pulse", userPrompt, StringComparison.Ordinal);
        Assert.Contains("December 2026 | AI hype", userPrompt, StringComparison.Ordinal);
        Assert.Contains("Dave's crypto bags", userPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public void RoastService_applies_satire_personas_cliche_banlist_and_bleep_spans()
    {
        Assert.Contains("Comedy Central", RoastService.PromptFor(MemeMix.Default with { Style = "roastbattle" }));
        Assert.Contains("The Onion", RoastService.PromptFor(MemeMix.Default with { Style = "tabloid" }));
        Assert.Contains("alpha-podcast", RoastService.PromptFor(MemeMix.Default with { Style = "podbro" }));
        Assert.Contains("Reddit / TikTok", RoastService.PromptFor(MemeMix.Default with { Style = "commentsection" }));
        Assert.Contains("Banned clichés", RoastService.PromptFor(MemeMix.Default));
        Assert.Contains("AI cliché", RoastService.RubricFor(MemeMix.Default));
        Assert.Contains("AI cliché", RoastService.CriticTask(MemeMix.Default));

        Assert.True(RoastService.ContainsCliche("What a plot twist nobody saw coming"));
        Assert.False(RoastService.ContainsCliche("He swung like a broken ceiling fan"));

        Assert.Equal("That [BLEEP] plan went to [BLEEP] fast", RoastService.CensorTextForDisplay("That fucking plan went to shit fast"));
        var spans = RoastService.ProfanitySpans("That fucking plan went to shit fast");
        Assert.Equal(2, spans.Count);
        Assert.True(spans[0].EndFraction > spans[0].StartFraction);
        Assert.True(spans[1].StartFraction > spans[0].EndFraction);
    }

    [Fact]
    public void FFmpegArgs_renders_viral_effects_chyrons_hud_and_comedic_audio()
    {
        Assert.NotNull(FFmpegArgs.ResolveWindowedEffectFilter(nameof(VisualEffectType.FreezeFrame)));
        Assert.NotNull(FFmpegArgs.ResolveWindowedEffectFilter(nameof(VisualEffectType.RageShake)));
        Assert.NotNull(FFmpegArgs.ResolveWindowedEffectFilter(nameof(VisualEffectType.Wasted)));

        var chain = FFmpegArgs.BuildVideoFilterChain(
            [
                new(1000, "/s.mp3", "Wasted", "LOCAL MAN FAILS", "Chyron"),
                new(4000, "/s2.mp3", null, "DIGNITY: 0%", "Hud"),
            ],
            aggressiveVisuals: false);
        Assert.Contains("BREAKING NEWS", chain, StringComparison.Ordinal);
        Assert.Contains("WASTED", chain, StringComparison.Ordinal);
        Assert.Contains("drawbox=", chain, StringComparison.Ordinal);
        Assert.Contains("DIGNITY\\: 0\\%", chain, StringComparison.Ordinal);

        var args = FFmpegArgs.BuildFFmpegArgs(
            "/in.mp4",
            [
                new(1000, "/boom.mp3", null, null, null, DurationMs: 500),
                new(3000, "/roast.mp3", null, null, null, Voice: true, DurationMs: 2000, BleepWindows: "0.5-0.8"),
            ],
            "/out.mp4",
            aggressiveVisuals: false,
            sourceDurationSeconds: 10,
            sourceHasAudio: true,
            dramaticSilence: true,
            bassBoost: true);
        Assert.Contains("volume=0:enable='between(t\\,2.6\\,3)'", args, StringComparison.Ordinal);
        Assert.Contains("bass=g=9:f=90", args, StringComparison.Ordinal);
        Assert.Contains("aevalsrc=0.35*sin(2*PI*1000*t)", args, StringComparison.Ordinal);
    }

    [Fact]
    public void MemeMix_encodes_and_parses_bleep_and_new_satire_styles()
    {
        var bleeped = MemeMix.Default with { Style = "roastbattle", Bleep = true, Meanness = 4, Swearing = 4 };
        var encoded = bleeped.Encode();
        Assert.EndsWith("|1", encoded, StringComparison.Ordinal);
        Assert.Equal(bleeped, MemeMix.Parse(encoded));

        var legacy = MemeMix.Default with { Style = "tabloid", Bleep = false };
        Assert.DoesNotContain("|1", legacy.Encode()[Math.Max(0, legacy.Encode().Length - 2)..], StringComparison.Ordinal);
        Assert.Equal(legacy, MemeMix.Parse(legacy.Encode()));

        foreach (var id in new[] { "roastbattle", "tabloid", "podbro", "commentsection" })
            Assert.Contains(MemeMix.Styles, s => s.Id == id);
    }

    [Fact]
    public void ComicOptions_supports_all_new_satire_personas()
    {
        foreach (var id in new[] { "roastbattle", "tabloid", "podbro", "commentsection" })
        {
            var opts = ComicOptions.Default with { Mix = MemeMix.Default with { Style = id } };
            Assert.False(string.IsNullOrWhiteSpace(opts.Tone));
        }
    }
}
