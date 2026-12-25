using Microsoft.JSInterop;

namespace PoRedoMedia.Client.Services;

/// <summary>
/// Scripts only one screen uses. The host page (Api/Components/App.razor) loads the ones every page needs; these are
/// fetched the first time their screen asks (<c>window.poLoad</c> in js/browser-actions.js), once each.
/// </summary>
public static class Scripts
{
    /// <summary>Create's roast player.</summary>
    public static readonly string[] RoastStage = ["js/roast-stage.js"];

    /// <summary>Create Movie's keyboard keys.</summary>
    public static readonly string[] Movie = ["js/movie.js"];

    /// <summary>Loads <paramref name="sources"/> in order; a script already loaded is not fetched again.</summary>
    public static async ValueTask LoadAsync(this IJSRuntime js, IReadOnlyList<string> sources)
    {
        foreach (var source in sources)
            await js.InvokeVoidAsync("poLoad", source);
    }
}
