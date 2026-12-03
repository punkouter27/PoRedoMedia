using System.Text.Json.Serialization;
using PoRedoMedia.Client.Services.LocalAi;
using PoRedoMedia.Shared;
using PoRedoMedia.Shared.Enums;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.Client.Services;

/// <summary>
/// What this browser has learned of the user's taste, kept between visits like the other remembered things (UiStore):
/// which functions they tend to run next on Create (<see cref="MarkovTastePredictor"/>), and the meme mix they make
/// movies with (<see cref="BehavioralTasteModel"/>), so Create Movie's sliders start there. Nothing leaves the browser,
/// and a browser that refuses storage just starts from nothing each visit.
/// </summary>
public sealed class TasteService(UiStore store)
{
    public const string Key = "poredomedia:taste";

    /// <summary>How sure the next-run guess must be before Create offers it.</summary>
    private const float SuggestAt = 0.5f;

    private const int HistoryKept = 100;

    private MarkovTastePredictor _next = new();
    private BehavioralTasteModel _mix = new();
    private List<string> _history = [];
    private Task? _loaded;

    /// <summary>Seen enough movies made for its mix to stand in for the usual one.</summary>
    public bool KnowsMix => _mix.Observations >= 2;

    public Task LoadAsync() => _loaded ??= LoadCoreAsync();

    private async Task LoadCoreAsync()
    {
        if (await store.ReadAsync(Key, TasteJson.Default.TasteState) is { } saved)
        {
            _history = [.. saved.History.TakeLast(HistoryKept)];
            _mix = new BehavioralTasteModel(saved.Mix);
            foreach (var run in _history)
                _next.Observe(run);
        }
    }

    /// <summary>A run was started with these functions: the next guess builds on it.</summary>
    public async Task RecordRunAsync(IReadOnlyList<MediaFunction> functions)
    {
        await LoadAsync();
        var run = KeyOf(functions);
        _next.Observe(run);
        _history.Add(run);
        if (_history.Count > HistoryKept)
            _history.RemoveRange(0, _history.Count - HistoryKept);
        await SaveAsync();
    }

    /// <summary>
    /// The functions the user most likely wants next, when the guess is sure enough and every one of them can run on
    /// <paramref name="kind"/> here; otherwise null.
    /// </summary>
    public IReadOnlyList<MediaFunction>? SuggestNext(MediaKind kind, IReadOnlyCollection<MediaFunction> available)
    {
        var (run, confidence) = _next.PredictNext();
        if (run is null || confidence < SuggestAt || FunctionsOf(run) is not { Count: > 0 } functions)
            return null;

        var valid = FunctionStack.For(kind);
        return functions.All(f => valid.Contains(f) && available.Contains(f)) ? functions : null;
    }

    /// <summary>The mix a movie's sliders start from: the learned one once there is enough to go on, else <paramref name="usual"/>.</summary>
    public async Task<MemeMix> MixForAsync(MemeMix usual)
    {
        await LoadAsync();
        return KnowsMix ? _mix.Recommend(usual) : usual;
    }

    /// <summary>A movie was made with this mix: the next one starts a little closer to it.</summary>
    public async Task RecordMixAsync(MemeMix used)
    {
        await LoadAsync();
        _mix.RecordFeedback(used, reward: 1f);
        await SaveAsync();
    }

    private async Task SaveAsync()
    {
        try
        {
            await store.WriteAsync(Key, new TasteState(_history, _mix.Weights), TasteJson.Default.TasteState);
        }
        catch (Microsoft.JSInterop.JSException)
        {
            // Storage refused: the taste lasts for this visit only.
        }
    }

    /// <summary>A run's functions as one word for the chain, in run order: "MemeCaption+RapRoast".</summary>
    public static string KeyOf(IEnumerable<MediaFunction> functions) => string.Join('+', FunctionStack.InRunOrder([.. functions]));

    public static IReadOnlyList<MediaFunction>? FunctionsOf(string key)
    {
        var functions = new List<MediaFunction>();
        foreach (var part in key.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Enum.TryParse<MediaFunction>(part, out var function))
                return null;
            functions.Add(function);
        }

        return functions;
    }
}

/// <summary>What <see cref="TasteService"/> keeps in the browser.</summary>
/// <param name="History">The runs started, oldest first, as <see cref="TasteService.KeyOf"/> names them.</param>
/// <param name="Mix">What the meme mixes of the movies made have taught.</param>
public sealed record TasteState(List<string> History, TasteWeights Mix);

[JsonSerializable(typeof(TasteState))]
internal sealed partial class TasteJson : JsonSerializerContext;
