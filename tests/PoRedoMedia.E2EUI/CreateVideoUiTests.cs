using System.Diagnostics;
using Microsoft.Playwright;

namespace PoRedoMedia.E2EUI;

public sealed class CreateVideoUiTests : UiTestBase
{
    /// <summary>A short clip with a picture and a tone, three seconds unless asked otherwise, made with the local ffmpeg.</summary>
    internal static async Task<byte[]> ClipAsync(int seconds = 3)
    {
        var path = Path.Combine(Path.GetTempPath(), $"poredomedia-e2e-{Guid.NewGuid():N}.mp4");
        try
        {
            using var ffmpeg = Process.Start(new ProcessStartInfo("ffmpeg",
                $"-y -f lavfi -i testsrc=duration={seconds}:size=320x240:rate=10 -f lavfi -i sine=frequency=440:duration={seconds} -pix_fmt yuv420p -shortest \"{path}\"")
            {
                RedirectStandardError = true,
            })!;
            await ffmpeg.StandardError.ReadToEndAsync();
            await ffmpeg.WaitForExitAsync();
            Assert.Equal(0, ffmpeg.ExitCode);
            return await File.ReadAllBytesAsync(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [LiveServerFact(NeedsFFmpeg = true)]
    public async Task A_video_dropped_on_Create_goes_on_to_Create_Movie_as_a_film()
    {
        var page = await SignedInPageAsync("/");
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Choose a photo" })).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await Assertions.Expect(page.Locator("input[type=file]")).ToHaveAttributeAsync("accept", ".jpg,.jpeg,.png,.webp,.gif");

        // The chooser offers photos, but a video can still be dropped or pasted: it is made into a movie instead.
        await page.SetInputFilesAsync("input[type=file]", new FilePayload { Name = "party.mp4", MimeType = "video/mp4", Buffer = await ClipAsync() });

        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/movie", new() { Timeout = 60_000 });
        await Assertions.Expect(page.Locator(".mv-film")).ToHaveCountAsync(1, new() { Timeout = 30_000 });
        Assert.DoesNotContain("film=", page.Url, StringComparison.Ordinal);
    }
}
