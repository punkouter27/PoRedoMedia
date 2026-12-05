using System.Text.Json;
using PoRedoMedia.Api.Common;
using PoRedoMedia.Api.Features.Render;
using PoRedoMedia.Api.Features.Video;
using PoRedoMedia.Movie.Pictures;
using PoRedoMedia.Shared.Enums;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.Unit;

public sealed class FeatureUpgradesTests
{
    [Fact]
    public void Director_stickers_aim_at_their_boxes_exist_on_disk_and_new_shader_effects_resolve()
    {
        // ApplyVisionBoxDefaults AimsHeadStickersAtFaceAndGeneralStickersAtPrimary.
        {
            var boxes = VideoStep.ParseVisionBoxes("""
                [
                  {"label":"face","x":0.4,"y":0.1,"w":0.2,"h":0.3},
                  {"label":"car","x":0.05,"y":0.5,"w":0.8,"h":0.4}
                ]
                """);
            var sound = SoundId.New();
            var hat = new ScriptEntry { EntryId = EntryId.New(), MediaId = MediaId.New(), SoundId = sound, OverlayAssetId = "crown" };
            var eyes = new ScriptEntry { EntryId = EntryId.New(), MediaId = MediaId.New(), SoundId = sound, OverlayAssetId = "laser-eyes" };
            var pow = new ScriptEntry { EntryId = EntryId.New(), MediaId = MediaId.New(), SoundId = sound, OverlayAssetId = "speech-pow" };
            var pinned = new ScriptEntry { EntryId = EntryId.New(), MediaId = MediaId.New(), SoundId = sound, OverlayAssetId = "skull", OverlayX = 0.2, OverlayY = 0.8 };

            VideoStep.ApplyVisionBoxDefaults([hat, eyes, pow, pinned], boxes);

            Assert.Equal(0.5, hat.OverlayX!.Value, 3);
            Assert.Equal(0.136, hat.OverlayY!.Value, 3);
            Assert.Equal(0.5, eyes.OverlayX!.Value, 3);
            Assert.Equal(0.196, eyes.OverlayY!.Value, 3);
            Assert.Equal(0.45, pow.OverlayX!.Value, 3);
            Assert.Equal(0.7, pow.OverlayY!.Value, 3);
            Assert.Equal(0.2, pinned.OverlayX!.Value, 3);
            Assert.Equal(0.8, pinned.OverlayY!.Value, 3);
        }

        // DirectorStickers AllShippedOverlaysExistOnDisk.
        {
            Assert.True(DirectorScripts.Stickers.Length >= 18);
            foreach (var id in DirectorScripts.Stickers)
                Assert.NotNull(FFmpegArgs.ResolveOverlayAssetPath(id));
            Assert.Null(FFmpegArgs.ResolveOverlayAssetPath("../escape"));
        }

        // ResolveWindowedEffectFilter SupportsNewShaderEffects.
        {
            (VisualEffectType Effect, string ExpectedToken)[] cases =
            [
                (VisualEffectType.Vhs, "rgbashift"),
                (VisualEffectType.ComicHalftone, "unsharp"),
                (VisualEffectType.Crt, "vignette"),
            ];

            foreach (var (effect, expectedToken) in cases)
            {
                var filter = FFmpegArgs.ResolveWindowedEffectFilter(effect.ToString());
                Assert.True(filter is not null, $"{effect}: no filter");
                Assert.True(filter.Contains(expectedToken, StringComparison.Ordinal), $"{effect}: expected \"{expectedToken}\" in \"{filter}\"");
            }
        }
    }

    [Fact]
    public void Stock_payloads_and_wire_json_are_read_and_round_tripped()
    {
        // WikimediaStock ExtractsThumbUrlFromQueryPayload.
        {
            using var doc = JsonDocument.Parse("""
                {"query":{"pages":{"101":{"imageinfo":[{"thumburl":"https://upload.wikimedia.org/wikipedia/commons/thumb/a.jpg","url":"https://upload.wikimedia.org/wikipedia/commons/a.jpg"}]}}}}
                """);

            Assert.Equal("https://upload.wikimedia.org/wikipedia/commons/thumb/a.jpg", WikimediaStock.ExtractImageUrl(doc.RootElement, 0));
            Assert.Null(WikimediaStock.ExtractImageUrl(doc.RootElement, 3));
        }

        // TenorStock ExtractsMediumGifUrl.
        {
            using var doc = JsonDocument.Parse("""
                {"results":[{"media_formats":{"mediumgif":{"url":"https://media.tenor.com/abc/demo.gif"}}}]}
                """);

            Assert.Equal("https://media.tenor.com/abc/demo.gif", TenorStock.ExtractMediaUrl(doc.RootElement, 0));
            Assert.Null(TenorStock.ExtractMediaUrl(doc.RootElement, 2));
        }

        // WireJson RoundTripsVisionBoxesAndLocalDirectorDraft.
        {
            var boxes = new[] { new VisionBoxDto("person", 0.1, 0.2, 0.3, 0.4) };
            var boxJson = JsonSerializer.Serialize(boxes, WireJson.Default.VisionBoxDtoArray);
            var backBoxes = JsonSerializer.Deserialize(boxJson, WireJson.Default.VisionBoxDtoArray);
            Assert.NotNull(backBoxes);
            Assert.Single(backBoxes);
            Assert.Equal("person", backBoxes[0].Label);

            var draft = new LocalDirectorDraftDto("TOP", "BOTTOM", "brainrot", "Instant punchline");
            var draftJson = JsonSerializer.Serialize(draft, WireJson.Default.LocalDirectorDraftDto);
            var backDraft = JsonSerializer.Deserialize(draftJson, WireJson.Default.LocalDirectorDraftDto);
            Assert.Equal(draft, backDraft);
        }
    }
}
