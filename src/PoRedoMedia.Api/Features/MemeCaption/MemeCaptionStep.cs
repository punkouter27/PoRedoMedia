using PoRedoMedia.Api.Common.Ai;
using PoRedoMedia.Shared.Enums;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.Api.Features.MemeCaption;

/// <summary>
/// Puts meme text on the current image. The text comes from the AI (it looks at the picture,
/// then writes a caption) or from the user.
/// </summary>
public sealed class MemeCaptionStep(
    IVisionService vision, ICaptionWriter writer,
    BlobStorageService blobs, MediaOutputs outputs, AiReadStore reads) : IRunStep
{
    public IReadOnlySet<MediaFunction> Handles { get; } = new HashSet<MediaFunction> { MediaFunction.MemeCaption };

    public async Task ExecuteAsync(RunContext context, CancellationToken ct)
    {
        var image = ImageBytes.ForProcessing(await blobs.ReadAllBytesAsync(context.Current.SourcePath, ct));

        byte[] meme;
        switch (context.Option(RunOptions.MemeMode))
        {
            case RunOptions.MemeModeText:
                var (top, bottom) = (context.Option(RunOptions.MemeTop), context.Option(RunOptions.MemeBottom));
                if (top is null && bottom is null)
                    throw new RunStepException("Type the top or the bottom text.");
                meme = MemeGenerator.Generate(image, top, bottom);
                break;

            default:
                await context.ReportAsync("Looking at the picture");
                var seen = await vision.SeeAsync(context, image, ct, reads);
                if (seen.FallbackReason is not null)
                    context.AddNote(seen.FallbackReason);
                await context.ReportAsync("Writing the caption");
                var caption = await writer.WriteAsync(seen.Description, seen.Tags, ct);
                meme = MemeGenerator.Generate(image, caption.Top, caption.Bottom);
                break;
        }

        var item = await outputs.SaveAsync(context.Current, MediaFunction.MemeCaption, MediaKind.Image, meme, "image/png", ".png", ct);
        await context.AddOutputAsync(item, becomesCurrent: true);
    }
}
