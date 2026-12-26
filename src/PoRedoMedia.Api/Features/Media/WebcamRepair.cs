using System.Diagnostics;
using System.Globalization;
using SkiaSharp;

namespace PoRedoMedia.Api.Features.Media;

/// <summary>
/// Detects and repairs horizontal flat-grey bars (<c>RGB ≈ 128, 128, 128</c>) caused by dropped
/// USB-webcam MJPEG strips in captured photos and recorded videos.
/// </summary>
internal static class WebcamRepair
{
    private const int SampleCount = 24;
    private const int MinGrey = 108;
    private const int MaxGrey = 148;
    private const int MaxChannelDelta = 12;
    private const double MaxAvgHorizontalDiff = 5.0;
    private const int RingingPad = 2;

    /// <summary>
    /// Finds contiguous horizontal grey glitch bands in a packed RGB24 buffer.
    /// Returns merged inclusive <c>(Top, Bottom)</c> row pairs expanded by ±2 px to cover JPEG ringing.
    /// </summary>
    internal static List<(int Top, int Bottom)> FindGlitchBands(ReadOnlySpan<byte> rgb24, int width, int height)
    {
        var result = new List<(int Top, int Bottom)>();
        if (width < 32 || height < 8 || rgb24.Length < width * height * 3)
            return result;

        Span<int> xs = stackalloc int[SampleCount];
        var xStart = (int)(width * 0.06);
        var xSpan = Math.Max(1, (int)(width * 0.88));
        for (var k = 0; k < SampleCount; k++)
            xs[k] = Math.Min(width - 1, xStart + (k * xSpan / (SampleCount - 1)));

        var stride = width * 3;
        var isGlitch = new bool[height];
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * stride;
            var grey = 0;
            var diffSum = 0;
            var prevR = 0;
            for (var k = 0; k < SampleCount; k++)
            {
                var p = rowOffset + (xs[k] * 3);
                var r = rgb24[p];
                var g = rgb24[p + 1];
                var b = rgb24[p + 2];
                if (r >= MinGrey && r <= MaxGrey
                    && Math.Abs(r - g) <= MaxChannelDelta
                    && Math.Abs(g - b) <= MaxChannelDelta)
                {
                    grey++;
                }

                if (k > 0)
                    diffSum += Math.Abs(r - prevR);
                prevR = r;
            }

            if (grey >= SampleCount - 1 && (double)diffSum / (SampleCount - 1) < MaxAvgHorizontalDiff)
                isGlitch[y] = true;
        }

        // Ignore very large grey regions (such as a grey wall) by capping band height.
        var maxBandHeight = Math.Max(48, (int)Math.Round(height * 0.14));
        var row = 0;
        while (row < height)
        {
            if (!isGlitch[row])
            {
                row++;
                continue;
            }

            var top = row;
            while (row < height && isGlitch[row])
                row++;
            var bottom = row - 1;
            var bandHeight = bottom - top + 1;
            if (bandHeight is >= 2 && bandHeight <= maxBandHeight)
            {
                var paddedTop = Math.Max(0, top - RingingPad);
                var paddedBottom = Math.Min(height - 1, bottom + RingingPad);
                if (result.Count > 0 && paddedTop <= result[^1].Bottom + 1)
                    result[^1] = (result[^1].Top, Math.Max(result[^1].Bottom, paddedBottom));
                else
                    result.Add((paddedTop, paddedBottom));
            }
        }

        return result;
    }

    /// <summary>
    /// Repairs detected glitch bands in place inside an RGB24 frame.
    /// Copies matching rows from <paramref name="previousCleanFrame"/> when supplied;
    /// otherwise interpolates vertically between the neighboring clean rows.
    /// </summary>
    internal static bool RepairFrameRgb24(Span<byte> frame, ReadOnlySpan<byte> previousCleanFrame, int width, int height)
    {
        var bands = FindGlitchBands(frame, width, height);
        if (bands.Count == 0)
            return false;

        var stride = width * 3;
        var hasPrevious = previousCleanFrame.Length >= stride * height;
        foreach (var (top, bottom) in bands)
        {
            if (hasPrevious)
            {
                var start = top * stride;
                var length = (bottom - top + 1) * stride;
                previousCleanFrame.Slice(start, length).CopyTo(frame.Slice(start, length));
                continue;
            }

            var srcTop = top > 0 ? top - 1 : Math.Min(height - 1, bottom + 1);
            var srcBot = bottom < height - 1 ? bottom + 1 : Math.Max(0, top - 1);
            var topOff = srcTop * stride;
            var botOff = srcBot * stride;
            var span = (bottom - top) + 2;
            for (var y = top; y <= bottom; y++)
            {
                var t = top > 0 && bottom < height - 1
                    ? (y - top + 1) / (double)span
                    : top == 0 ? 1.0 : 0.0;
                var inv = 1.0 - t;
                var rowOff = y * stride;
                for (var x = 0; x < stride; x++)
                    frame[rowOff + x] = (byte)Math.Clamp(Math.Round((frame[topOff + x] * inv) + (frame[botOff + x] * t)), 0, 255);
            }
        }

        return true;
    }

    /// <summary>
    /// Repairs horizontal grey glitch bands in a still image. Returns the original bytes untouched
    /// when no glitch band is detected or when decoding fails.
    /// </summary>
    internal static (byte[] Bytes, bool Repaired) RepairImage(byte[] imageBytes, string contentType)
    {
        if (imageBytes.Length == 0)
            return (imageBytes, false);

        using var decoded = SKBitmap.Decode(imageBytes);
        if (decoded is null || decoded.Width < 32 || decoded.Height < 8)
            return (imageBytes, false);

        var width = decoded.Width;
        var height = decoded.Height;
        using var rgba = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        if (!decoded.CopyTo(rgba, SKColorType.Rgba8888))
        {
            using var canvas = new SKCanvas(rgba);
            using var sourceImage = SKImage.FromBitmap(decoded);
            canvas.DrawImage(sourceImage, 0, 0, SKSamplingOptions.Default);
        }

        var rgbaSpan = rgba.GetPixelSpan();
        var rgb = new byte[width * height * 3];
        for (int s = 0, d = 0; d < rgb.Length; s += 4, d += 3)
        {
            rgb[d] = rgbaSpan[s];
            rgb[d + 1] = rgbaSpan[s + 1];
            rgb[d + 2] = rgbaSpan[s + 2];
        }

        if (!RepairFrameRgb24(rgb, ReadOnlySpan<byte>.Empty, width, height))
            return (imageBytes, false);

        for (int s = 0, d = 0; d < rgb.Length; s += 4, d += 3)
        {
            rgbaSpan[s] = rgb[d];
            rgbaSpan[s + 1] = rgb[d + 1];
            rgbaSpan[s + 2] = rgb[d + 2];
        }

        var format = contentType.ToLowerInvariant() switch
        {
            "image/png" => SKEncodedImageFormat.Png,
            "image/webp" => SKEncodedImageFormat.Webp,
            _ => SKEncodedImageFormat.Jpeg,
        };
        var quality = format == SKEncodedImageFormat.Png ? 100 : 92;
        using var image = SKImage.FromBitmap(rgba);
        using var encoded = image.Encode(format, quality);
        return encoded is null ? (imageBytes, false) : (encoded.ToArray(), true);
    }

    internal readonly record struct VideoProbe(int Width, int Height, double Fps);

    /// <summary>
    /// Parses <c>ffprobe -of default=noprint_wrappers=1</c> stream metadata, swapping width and height
    /// for 90°/270° rotated videos so dimensions match FFmpeg's auto-rotated rawvideo frames.
    /// </summary>
    internal static VideoProbe? ParseVideoProbe(string? probeOutput)
    {
        if (string.IsNullOrWhiteSpace(probeOutput))
            return null;

        int width = 0, height = 0;
        var fps = 30.0;
        var hasRotation = false;
        var rotation = 0.0;

        foreach (var rawLine in probeOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = rawLine.IndexOf('=');
            if (eq <= 0 || eq >= rawLine.Length - 1)
                continue;

            var key = rawLine[..eq].Trim();
            var value = rawLine[(eq + 1)..].Trim();
            switch (key)
            {
                case "width":
                    _ = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out width);
                    break;
                case "height":
                    _ = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out height);
                    break;
                case "r_frame_rate":
                    fps = ParseFrameRate(value);
                    break;
                case "TAG:rotate":
                case "rotate":
                case "rotation":
                    if (!hasRotation && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedRotation))
                    {
                        rotation = parsedRotation;
                        hasRotation = true;
                    }
                    break;
            }
        }

        if (hasRotation && Math.Abs((int)Math.Round(rotation) % 360) is 90 or 270)
            (width, height) = (height, width);

        return width < 32 || height < 8 ? null : new VideoProbe(width, height, fps);
    }

    /// <summary>
    /// Streams video frames through ffmpeg, repairs any frame containing horizontal grey glitch bars
    /// from the last clean frame (or vertical interpolation), and encodes to H.264/AAC MP4.
    /// Runs a fast downscaled pre-check first and returns <c>(false, 0)</c> when no frames need repair.
    /// </summary>
    internal static async Task<(bool Repaired, int GlitchedFrames)> RepairVideoAsync(
        FFmpegProcess ffmpeg, string inputPath, string outputPath, CancellationToken ct)
    {
        var probeOutput = await ffmpeg.ProbeAsync(
            ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height,r_frame_rate:stream_tags=rotate:stream_side_data=rotation", "-of", "default=noprint_wrappers=1", inputPath],
            ct);
        if (ParseVideoProbe(probeOutput) is not { } probe)
            return (false, 0);

        if (!await ContainsGlitchAsync(ffmpeg, inputPath, probe, ct))
            return (false, 0);

        var width = probe.Width;
        var height = probe.Height;
        var fpsText = probe.Fps.ToString("0.###", CultureInfo.InvariantCulture);

        var decoderPsi = ffmpeg.BuildPsi("ffmpeg",
        [
            "-v", "error",
            "-fflags", "+genpts+discardcorrupt",
            "-err_detect", "ignore_err",
            "-i", inputPath,
            "-f", "rawvideo",
            "-pix_fmt", "rgb24",
            "-",
        ]);
        decoderPsi.RedirectStandardError = true;

        var encoderPsi = ffmpeg.BuildPsi("ffmpeg",
        [
            "-v", "error",
            "-y",
            "-f", "rawvideo",
            "-pix_fmt", "rgb24",
            "-s", $"{width}x{height}",
            "-r", fpsText,
            "-i", "-",
            "-i", inputPath,
            "-map", "0:v:0",
            "-map", "1:a?",
            "-c:v", "libx264",
            "-preset", "veryfast",
            "-crf", "19",
            "-pix_fmt", "yuv420p",
            "-c:a", "aac",
            "-b:a", "160k",
            "-movflags", "+faststart",
            outputPath,
        ]);
        encoderPsi.RedirectStandardInput = true;
        encoderPsi.RedirectStandardError = true;

        using var decoder = new Process { StartInfo = decoderPsi };
        using var encoder = new Process { StartInfo = encoderPsi };

        decoder.Start();
        encoder.Start();

        var decoderErrTask = decoder.StandardError.ReadToEndAsync(ct);
        var encoderErrTask = encoder.StandardError.ReadToEndAsync(ct);

        var frameSize = width * height * 3;
        var frame = new byte[frameSize];
        var previousClean = new byte[frameSize];
        var hasPrevious = false;
        var glitchedFrames = 0;

        try
        {
            var decOut = decoder.StandardOutput.BaseStream;
            var encIn = encoder.StandardInput.BaseStream;

            while (await ReadFullFrameAsync(decOut, frame, ct))
            {
                var repaired = RepairFrameRgb24(frame, hasPrevious ? previousClean : ReadOnlySpan<byte>.Empty, width, height);
                if (repaired)
                {
                    glitchedFrames++;
                }
                else
                {
                    Buffer.BlockCopy(frame, 0, previousClean, 0, frameSize);
                    hasPrevious = true;
                }

                await encIn.WriteAsync(frame, ct);
            }

            encIn.Close();
            await decoder.WaitForExitAsync(ct);
            await encoder.WaitForExitAsync(ct);

            var decoderErr = await decoderErrTask;
            var encoderErr = await encoderErrTask;
            if (decoder.ExitCode != 0 || encoder.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"FFmpeg webcam repair failed (decoder={decoder.ExitCode}, encoder={encoder.ExitCode}): " +
                    $"{FFmpegProcess.WithoutSignatures(decoderErr)} {FFmpegProcess.WithoutSignatures(encoderErr)}".Trim());
            }
        }
        catch
        {
            SafeKill(decoder);
            SafeKill(encoder);
            throw;
        }

        if (glitchedFrames == 0)
        {
            try { File.Delete(outputPath); } catch (IOException) { }
            return (false, 0);
        }

        return (true, glitchedFrames);
    }

    private static async Task<bool> ContainsGlitchAsync(
        FFmpegProcess ffmpeg, string inputPath, VideoProbe probe, CancellationToken ct)
    {
        var scanWidth = Math.Min(probe.Width, 320);
        var scanHeight = probe.Height;
        var decoderPsi = ffmpeg.BuildPsi("ffmpeg",
        [
            "-v", "error",
            "-fflags", "+genpts+discardcorrupt",
            "-err_detect", "ignore_err",
            "-i", inputPath,
            "-vf", $"scale={scanWidth}:{scanHeight}:flags=fast_bilinear",
            "-f", "rawvideo",
            "-pix_fmt", "rgb24",
            "-",
        ]);
        decoderPsi.RedirectStandardError = true;

        using var decoder = new Process { StartInfo = decoderPsi };
        decoder.Start();
        var errTask = decoder.StandardError.ReadToEndAsync(ct);

        var frame = new byte[scanWidth * scanHeight * 3];
        try
        {
            var decOut = decoder.StandardOutput.BaseStream;
            while (await ReadFullFrameAsync(decOut, frame, ct))
            {
                if (FindGlitchBands(frame, scanWidth, scanHeight).Count > 0)
                {
                    SafeKill(decoder);
                    try { await decoder.WaitForExitAsync(CancellationToken.None); } catch (InvalidOperationException) { }
                    try { await errTask; } catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
                    return true;
                }
            }

            await decoder.WaitForExitAsync(ct);
            var err = await errTask;
            if (decoder.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"FFmpeg webcam glitch scan failed (exit={decoder.ExitCode}): {FFmpegProcess.WithoutSignatures(err)}".Trim());
            }

            return false;
        }
        catch
        {
            SafeKill(decoder);
            throw;
        }
    }

    private static async Task<bool> ReadFullFrameAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (read == 0)
                return false;
            total += read;
        }

        return true;
    }

    private static double ParseFrameRate(string raw)
    {
        var text = raw.Trim();
        var slash = text.IndexOf('/');
        if (slash > 0
            && double.TryParse(text[..slash], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            && double.TryParse(text[(slash + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var den)
            && den > 0)
        {
            return Math.Clamp(num / den, 1.0, 120.0);
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0
            ? Math.Clamp(value, 1.0, 120.0)
            : 30.0;
    }

    private static void SafeKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
    }
}
