using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.Client.Services.LocalAi;

/// <summary>
/// Online taste model for Meme-ify's mix, in the browser. Learns from what the user does with what a mix made (pinning it
/// is positive, unpinning or deleting it negative; Services/TasteService) by small moving-average steps, and recommends
/// Roast, Memes and Chaos levels from them.
/// </summary>
public sealed class BehavioralTasteModel
{
    public BehavioralTasteModel()
    {
    }

    /// <summary>A model that carries on from <paramref name="saved"/>, as <see cref="Weights"/> gave it.</summary>
    public BehavioralTasteModel(TasteWeights saved)
    {
        _roastBias = Math.Clamp(saved.Roast, 0f, MemeMix.Max);
        _memeBias = Math.Clamp(saved.Memes, 0f, MemeMix.Max);
        _chaosBias = Math.Clamp(saved.Chaos, 0f, MemeMix.Max);
        _observations = Math.Max(0, saved.Observations);
    }

    private float _roastBias = 1.5f;
    private float _memeBias = 2.0f;
    private float _chaosBias = 1.5f;
    private int _observations;

    public int Observations => _observations;

    /// <summary>What the model has learned so far, to keep between visits.</summary>
    public TasteWeights Weights => new(_roastBias, _memeBias, _chaosBias, _observations);

    /// <summary>Updates weights from a user interaction on a generated output.</summary>
    public void RecordFeedback(MemeMix usedMix, float reward)
    {
        var r = Math.Clamp(reward, -1f, 1f);
        const float lr = 0.25f;
        _roastBias = Math.Clamp(_roastBias + lr * r * (usedMix.RoastLevel - _roastBias), 0f, MemeMix.Max);
        _memeBias = Math.Clamp(_memeBias + lr * r * (usedMix.MemeLevel - _memeBias), 0f, MemeMix.Max);
        _chaosBias = Math.Clamp(_chaosBias + lr * r * (usedMix.Chaos - _chaosBias), 0f, MemeMix.Max);
        _observations++;
    }

    /// <summary>Recommends a personalized <see cref="MemeMix"/>; falls back to <paramref name="baseline"/> when cold.</summary>
    public MemeMix Recommend(MemeMix baseline)
    {
        if (_observations < 2)
            return baseline;

        return baseline
            .WithRoast((int)MathF.Round(_roastBias))
            .WithMemes((int)MathF.Round(_memeBias)) with
        {
            Chaos = (int)MathF.Round(_chaosBias),
        };
    }
}

/// <summary>The learned leanings of <see cref="BehavioralTasteModel"/>: Roast, Memes and Chaos levels (0 to MemeMix.Max), and how many signals made them.</summary>
public sealed record TasteWeights(float Roast, float Memes, float Chaos, int Observations);
