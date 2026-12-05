using Microsoft.Extensions.Logging.Abstractions;
using PoRedoMedia.Api.Common;
using PoRedoMedia.Api.Features.MemeCaption;
using SkiaSharp;

namespace PoRedoMedia.UnitTests;

public sealed class MemeRenderingTests
{
    private static byte[] Png(int width, int height)
    {
        using var image = new SKBitmap(width, height);
        image.Erase(new SKColor(20, 40, 160));
        return ImageBytes.ToPng(image);
    }

    private static int WhitePixels(byte[] png, Func<int, int, int, int, bool> inRegion)
    {
        using var image = ImageBytes.Decode(png);
        var pixels = image.Pixels;
        var count = 0;
        for (var y = 0; y < image.Height; y++)
            for (var x = 0; x < image.Width; x++)
                if (inRegion(x, y, image.Width, image.Height) && pixels[y * image.Width + x] is { Red: > 240, Green: > 240, Blue: > 240 })
                    count++;
        return count;
    }

    [Fact]
    public void Captions_are_drawn_white_inside_the_edges_and_blank_text_or_no_image_is_handled()
    {
        // A caption is drawn in white at the top and bottom and the size is kept.
        {
            var meme = MemeGenerator.Generate(Png(800, 600), "when you try to adult", "but you're still a kid at heart");

            Assert.Equal(new SKSizeI(800, 600), ImageBytes.Identify(meme));
            Assert.True(WhitePixels(meme, (_, y, _, h) => y < h * 0.3) > 200, "no text at the top");
            Assert.True(WhitePixels(meme, (_, y, _, h) => y > h * 0.6) > 200, "no text at the bottom");
        }

        // Long text is shrunk and wrapped so none of it touches the left or right edge.
        {
            string[] cases =
            [
                "WHEN YOU TRY TO ADULT BUT YOU ARE STILL VERY MUCH A KID AT HEART AND EVERYONE KNOWS IT",
                "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
            ];

            foreach (var text in cases)
            {
                var meme = MemeGenerator.Generate(Png(800, 600), text, null);

                Assert.True(WhitePixels(meme, (_, _, _, _) => true) > 200, $"nothing was drawn for \"{text}\"");
                var atEdges = WhitePixels(meme, (x, _, w, _) => x < 4 || x >= w - 4);
                Assert.True(atEdges == 0, $"\"{text}\": {atEdges} white pixels touch the left or right edge");
            }
        }

        // Blank text leaves the picture untouched and no image is refused.
        {
            Assert.Equal(0, WhitePixels(MemeGenerator.Generate(Png(200, 200), " ", null), (_, _, _, _) => true));
            Assert.Throws<ArgumentException>(() => MemeGenerator.Generate([], "top", "bottom"));
        }
    }

    [Fact]
    public async Task Templates_are_well_formed_draw_their_lines_and_jpegs_use_one_interleaved_scan()
    {
        // The template library is well formed.
        {
            var templates = new MemeTemplateService(NullLogger<MemeTemplateService>.Instance).GetTemplates();

            Assert.Equal(20, templates.Count);
            Assert.Equal(templates.Count, templates.Select(t => t.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(templates, t =>
            {
                Assert.InRange(t.RequiredZoneCount, 1, t.Zones.Count);
                Assert.All(t.Zones, z => Assert.True(z.X is >= 0 and <= 1 && z.Y is >= 0 and <= 1 && z.MaxWidthRatio is > 0 and <= 1, $"{t.Id}: {z.Label}"));
            });
        }

        // A template draws its lines and refuses too few.
        {
            var service = new MemeTemplateService(NullLogger<MemeTemplateService>.Instance);
            var template = service.GetTemplates().First(t => t.RequiredZoneCount >= 2);
            var lines = template.Zones.Select(z => "some text").ToList();

            var (meme, contentType) = await service.RenderAsync(Png(600, 600), template, lines);

            Assert.Equal("image/png", contentType);
            Assert.True(WhitePixels(meme, (_, _, _, _) => true) > 200);
            await Assert.ThrowsAsync<ArgumentException>(() => service.RenderAsync(Png(600, 600), template, []));
        }

        // Jpegs sent to providers use one interleaved scan.
        // Other decoders misread a JPEG written as one scan per component (Azure OpenAI saw a green
        // smear), so every JPEG this app sends out must carry all three components in a single scan.
        {
            var jpeg = ImageBytes.ForProcessing(Png(3000, 1000));

            var scans = new List<int>();
            for (var i = 0; i < jpeg.Length - 4; i++)
                if (jpeg[i] == 0xFF && jpeg[i + 1] == 0xDA)
                    scans.Add(jpeg[i + 4]);

            Assert.Equal([3], scans);
            Assert.Equal(ImageBytes.MaxEdge, ImageBytes.Identify(jpeg)!.Value.Width);
        }
    }
}
