using Bunit;
using Microsoft.Extensions.DependencyInjection;
using PoRedoMedia.Client.Features.Create;
using PoRedoMedia.Shared.Enums;
using PoRedoMedia.Shared.Models;
using Radzen;
using static PoRedoMedia.Shared.Enums.MediaFunction;

namespace PoRedoMedia.UnitTests;

public sealed class FunctionPickerTests
{
    private static IRenderedComponent<FunctionPicker> Render(
        BunitContext ctx, MediaKind kind, MediaFunction[] ticked, MediaFunction[]? available = null, Action<IReadOnlyList<MediaFunction>>? changed = null)
    {
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddRadzenComponents();
        return ctx.Render<FunctionPicker>(p => p
            .Add(x => x.Kind, kind)
            .Add(x => x.Value, ticked)
            .Add(x => x.Available, available ?? Enum.GetValues<MediaFunction>())
            .Add(x => x.ValueChanged, changed ?? (_ => { })));
    }

    // Each tile holds one Radzen checkbox (role="checkbox"); a disabled one says so with aria-disabled.
    private static Dictionary<string, bool> Disabled(IRenderedComponent<FunctionPicker> cut) =>
        cut.FindAll("[data-fn]").ToDictionary(t => t.GetAttribute("data-fn")!,
            t => t.QuerySelector("[role=checkbox]")!.GetAttribute("aria-disabled") == "true");

    [Fact]
    public void Tiles_offer_the_kind_s_functions_and_disable_conflicts_and_unavailable_ones()
    {
        // Only the functions for the media kind are offered.
        {
            using var ctx = new BunitContext();

            Assert.Equal(["Memeify", "VideoRoast"], Disabled(Render(ctx, MediaKind.Video, [])).Keys);
        }

        // Ticking bulk disables the rest and ticking anything else disables bulk.
        {
            using var first = new BunitContext();
            using var second = new BunitContext();

            var withBulk = Disabled(Render(first, MediaKind.Image, [BulkStyles]));
            var withMeme = Disabled(Render(second, MediaKind.Image, [MemeCaption]));

            Assert.Equal(["Restyle", "MemeCaption", "RapRoast", "PhotoToVideo"], withBulk.Where(d => d.Value).Select(d => d.Key));
            Assert.Equal(["BulkStyles"], withMeme.Where(d => d.Value).Select(d => d.Key));
        }

        // A function the server cannot run is disabled and says so.
        {
            using var ctx = new BunitContext();

            var cut = Render(ctx, MediaKind.Image, [], available: [MemeCaption]);

            Assert.Equal(["MemeCaption"], Disabled(cut).Where(d => !d.Value).Select(d => d.Key));
            Assert.Contains("Not available on this server.", cut.Find("[data-fn=Restyle]").TextContent);
        }
    }

    [Fact]
    public async Task Ticking_the_tile_or_its_checkbox_reports_the_selection_once_in_run_order()
    {
        // A tap anywhere on the tile ticks it and reports the selection in run order.
        {
            using var ctx = new BunitContext();
            IReadOnlyList<MediaFunction>? reported = null;
            var cut = Render(ctx, MediaKind.Image, [RapRoast], changed: v => reported = v);

            await cut.Find("[data-fn=Restyle]").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

            Assert.Equal([Restyle, RapRoast], reported);
        }

        // The checkbox itself ticks once and is named after its function.
        {
            using var ctx = new BunitContext();
            var reports = new List<IReadOnlyList<MediaFunction>>();
            var cut = Render(ctx, MediaKind.Image, [RapRoast], changed: reports.Add);

            var box = cut.Find("[data-fn=Restyle] [role=checkbox]");
            Assert.Equal("Restyle", box.GetAttribute("aria-label"));
            await box.ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

            Assert.Equal([[Restyle, RapRoast]], reports);
        }
    }

    [Fact]
    public void Options_that_cannot_run_are_caught_before_a_credit_is_spent()
    {
        (string Mode, string Key, string Value, string? Expected)[] cases =
        [
            ("ai", "", "", null),
            ("text", "", "", "Type the top or the bottom text for the meme."),
            ("text", "MemeCaption.bottom", "hi", null),
            ("template", "", "", "Pick a meme template."),
        ];

        foreach (var (mode, key, value, expected) in cases)
        {
            var options = new Dictionary<string, string> { [RunOptions.MemeMode] = mode };
            if (key.Length > 0)
                options[key] = value;

            var actual = FunctionOptions.Missing([MemeCaption], options);
            Assert.True(expected == actual, $"mode={mode} {key}={value}: expected \"{expected}\", got \"{actual}\"");
        }
    }
}
