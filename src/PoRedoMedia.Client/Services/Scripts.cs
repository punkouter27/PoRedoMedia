using Microsoft.JSInterop;

namespace PoRedoMedia.Client.Services;

/// <summary>
/// Scripts only one screen uses. The host page (Api/Components/App.razor) loads the ones every page needs; these are
/// fetched the first time their screen asks (<c>window.poLoad</c> in js/browser-actions.js), once each.
/// </summary>
public static class Scripts
{
    /// <summary>Create's roast player: the stage and the concert lights it drives.</summary>
    public static readonly string[] RoastStage = ["js/fx/concert.js", "js/roast-stage.js"];

    /// <summary>A run's progress: the step reactor, and the morph from source to result (which dissolves on weak GPUs).</summary>
    public static readonly string[] RunProgress = ["js/fx/reactor.js", "js/fx/dissolve.js", "js/fx/morph.js"];

    /// <summary>Create Movie's keyboard keys.</summary>
    public static readonly string[] Movie = ["js/movie.js"];

    /// <summary>The Library preview's live effects.</summary>
    public static readonly string[] MediaShaders = ["js/fx/media-shaders.js"];

    /// <summary>Loads <paramref name="sources"/> in order; a script already loaded is not fetched again.</summary>
    public static async ValueTask LoadAsync(this IJSRuntime js, IReadOnlyList<string> sources)
    {
        foreach (var source in sources)
            await js.InvokeVoidAsync("poLoad", source);
    }
}
