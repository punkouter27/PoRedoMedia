using PoRedoMedia.Api.Features.Media;
using SkiaSharp;

namespace PoRedoMedia.Unit;

public sealed class WebcamRepairTests
{
    [Fact]
    public void WebcamRepair_detects_and_repairs_horizontal_grey_glitch_bands_without_touching_clean_frames()
    {
        const int width = 160;
        const int height = 120;
        const int barTop = 52;
        const int barBottom = 59; // 8px solid grey band

        var clean = CreateGradientRgb24(width, height);
        Assert.Empty(WebcamRepair.FindGlitchBands(clean, width, height));
        Assert.False(WebcamRepair.RepairFrameRgb24(clean.ToArray(), clean, width, height));

        // Solid grey frame (e.g., flat wall / blank frame) must not be flagged as a glitch band.
        var solidGrey = new byte[width * height * 3];
        Array.Fill(solidGrey, (byte)128);
        Assert.Empty(WebcamRepair.FindGlitchBands(solidGrey, width, height));

        // Synthetic glitch: inject an 8px neutral grey bar (RGB 128, 128, 128).
        var glitched = clean.ToArray();
        InjectGreyBar(glitched, width, barTop, barBottom);
        var bands = WebcamRepair.FindGlitchBands(glitched, width, height);
        var band = Assert.Single(bands);
        Assert.Equal(barTop - 2, band.Top);
        Assert.Equal(barBottom + 2, band.Bottom);

        // Repair with a clean previous frame restores exact original pixels.
        var fromPrev = glitched.ToArray();
        Assert.True(WebcamRepair.RepairFrameRgb24(fromPrev, clean, width, height));
        Assert.Equal(clean, fromPrev);

        // Repair without a previous frame interpolates vertically and clears the grey bar.
        var interpolated = glitched.ToArray();
        Assert.True(WebcamRepair.RepairFrameRgb24(interpolated, ReadOnlySpan<byte>.Empty, width, height));
        Assert.Empty(WebcamRepair.FindGlitchBands(interpolated, width, height));
        var midPixel = ((barTop + 3) * width + (width / 2)) * 3;
        Assert.True(Math.Abs(interpolated[midPixel] - clean[midPixel]) <= 2);

        // Image repair fixes a glitched PNG and returns a clean PNG untouched.
        var cleanPng = EncodePng(clean, width, height);
        var (cleanOut, cleanRepaired) = WebcamRepair.RepairImage(cleanPng, "image/png");
        Assert.False(cleanRepaired);
        Assert.Same(cleanPng, cleanOut);

        var glitchedPng = EncodePng(glitched, width, height);
        var (fixedPng, pngRepaired) = WebcamRepair.RepairImage(glitchedPng, "image/png");
        Assert.True(pngRepaired);
        using var fixedBitmap = SKBitmap.Decode(fixedPng);
        Assert.NotNull(fixedBitmap);
        var checkPx = fixedBitmap.GetPixel(width / 2, barTop + 3);
        Assert.True(Math.Abs(checkPx.Red - clean[midPixel]) <= 3);

        // Video probe parsing preserves landscape dimensions and swaps portrait rotated clips.
        var landscape = WebcamRepair.ParseVideoProbe("width=1280\nheight=720\nr_frame_rate=30000/1001\n");
        Assert.NotNull(landscape);
        Assert.Equal(1280, landscape.Value.Width);
        Assert.Equal(720, landscape.Value.Height);
        Assert.InRange(landscape.Value.Fps, 29.96, 29.98);

        var portrait = WebcamRepair.ParseVideoProbe("width=1920\nheight=1080\nr_frame_rate=30/1\nrotation=-90\n");
        Assert.NotNull(portrait);
        Assert.Equal(1080, portrait.Value.Width);
        Assert.Equal(1920, portrait.Value.Height);
    }

    private static byte[] CreateGradientRgb24(int width, int height)
    {
        var data = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 3;
                data[i] = (byte)(20 + (x * 200 / width));
                data[i + 1] = (byte)(30 + (y * 190 / height));
                data[i + 2] = (byte)(210 - (x * 160 / width));
            }
        }

        return data;
    }

    private static void InjectGreyBar(byte[] rgb, int width, int top, int bottom)
    {
        var stride = width * 3;
        for (var y = top; y <= bottom; y++)
            Array.Fill(rgb, (byte)128, y * stride, stride);
    }

    private static byte[] EncodePng(byte[] rgb, int width, int height)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        var span = bitmap.GetPixelSpan();
        for (int s = 0, d = 0; s < rgb.Length; s += 3, d += 4)
        {
            span[d] = rgb[s];
            span[d + 1] = rgb[s + 1];
            span[d + 2] = rgb[s + 2];
            span[d + 3] = 255;
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
