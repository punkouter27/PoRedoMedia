using System.Diagnostics.CodeAnalysis;
using Microsoft.JSInterop;

namespace PoRedoMedia.Client.Services;

/// <summary>One of the app's fixed switches, and whether it is on.</summary>
public sealed record AppSetting(string Key, bool On);

/// <summary>
/// User-configurable toggles shown in the header Settings dialog. Each defaults to on and is persisted
/// in this browser's storage so pages can read them synchronously during render.
/// </summary>
public sealed class AppSettings(IJSRuntime js)
{
    public static readonly AppSetting CostEstimates = new("poredomedia:adv:costs", On: true);

    /// <summary>Toggles CSS motion/transitions (browser-actions.js applyFx), which also honours reduced motion.</summary>
    public static readonly AppSetting VisualEffects = new("poredomedia:fx", On: true);

    public static readonly AppSetting MovieAdvanced = new("poredomedia:adv:movie", On: true);

    /// <summary>Raised whenever a setting changes so open pages can re-render immediately.</summary>
    public event Action? Changed;

    // Read straight from the browser's storage: the WASM runtime calls JS in-process, so pages
    // can ask while they render instead of waiting a round trip.
    public bool this[AppSetting setting] => Read(setting.Key) switch
    {
        "on" => true,
        "off" => false,
        _ => setting.On,
    };

    public async Task SetAsync(AppSetting setting, bool on)
    {
        try
        {
            await js.InvokeVoidAsync("poMedia.write", setting.Key, on ? "on" : "off");
            if (setting == VisualEffects)
                await js.InvokeAsync<bool>("poMedia.applyFx");
        }
        catch (JSException)
        {
            // Private browsing / storage disabled: still notify listeners for this render cycle.
        }

        Changed?.Invoke();
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The result is a string, which trimming always keeps.")]
    private string? Read(string key) => js is IJSInProcessRuntime local ? local.Invoke<string?>("poMedia.read", key) : null;
}
