using Microsoft.JSInterop;
using NSubstitute;
using PoRedoMedia.Client.Services;
using PoRedoMedia.Shared;
using PoRedoMedia.Shared.Enums;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.UnitTests;

public sealed class AppSettingsTests
{
    [Fact]
    public void Settings_default_to_on_and_honor_stored_on_and_off_overrides()
    {
        var store = new Dictionary<string, string?>();
        var js = Substitute.For<IJSInProcessRuntime>();
        js.Invoke<string?>("poMedia.read", Arg.Any<object?[]>())
            .Returns(call => store.GetValueOrDefault((string)call.ArgAt<object?[]>(1)[0]!));

        var settings = new AppSettings(js);

        Assert.True(settings[AppSettings.CostEstimates]);
        Assert.True(settings[AppSettings.VisualEffects]);
        Assert.True(settings[AppSettings.MovieAdvanced]);

        store[AppSettings.CostEstimates.Key] = "off";
        Assert.False(settings[AppSettings.CostEstimates]);

        store[AppSettings.VisualEffects.Key] = "off";
        Assert.False(settings[AppSettings.VisualEffects]);

        store[AppSettings.CostEstimates.Key] = "on";
        Assert.True(settings[AppSettings.CostEstimates]);
    }

    [Fact]
    public void Only_functions_that_describe_the_picture_can_use_the_device()
    {
        foreach (var (functions, mode, expected) in new (MediaFunction[], string?, bool)[]
        {
            ([MediaFunction.Restyle], null, true),
            ([MediaFunction.RapRoast], null, true),
            ([MediaFunction.MemeCaption], null, true),
            ([MediaFunction.MemeCaption], RunOptions.MemeModeText, false),
            ([MediaFunction.PhotoToVideo, MediaFunction.BulkStyles], null, false),
            ([MediaFunction.Memeify], null, false),
        })
        {
            var options = mode is null ? null : new Dictionary<string, string> { [RunOptions.MemeMode] = mode };
            Assert.Equal(expected, AiCatalog.LooksAtPicture(functions, options));
        }
    }
}
