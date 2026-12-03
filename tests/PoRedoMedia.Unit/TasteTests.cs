using PoRedoMedia.Client.Services;
using PoRedoMedia.Client.Services.LocalAi;
using PoRedoMedia.Shared.Enums;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.UnitTests;

public sealed class TasteTests
{
    [Fact]
    public void Markov_predicts_the_run_that_usually_follows()
    {
        var markov = new MarkovTastePredictor();
        foreach (var run in new[] { "MemeCaption", "RapRoast", "Memeify", "MemeCaption", "RapRoast" })
            markov.Observe(run);

        var (next, confidence) = markov.PredictNext();

        Assert.Equal("Memeify", next);
        Assert.True(confidence >= 0.9f);
    }

    [Fact]
    public void Pinned_mixes_pull_the_recommendation_toward_them_and_survive_a_reload()
    {
        var taste = new BehavioralTasteModel();
        var wild = MemeMix.Default.WithRoast(MemeMix.Max).WithMemes(MemeMix.Max) with { Chaos = MemeMix.Max };
        for (var i = 0; i < 8; i++)
            taste.RecordFeedback(wild, reward: 1f);

        var reloaded = new BehavioralTasteModel(taste.Weights);
        var recommended = reloaded.Recommend(MemeMix.Default);

        Assert.Equal(taste.Weights, reloaded.Weights);
        Assert.True(recommended.RoastLevel >= 3 && recommended.MemeLevel >= 3, $"got roast {recommended.RoastLevel}, memes {recommended.MemeLevel}");
    }

    [Fact]
    public void A_cold_model_keeps_the_usual_mix()
    {
        var usual = MemeMix.FromCrude(true);

        Assert.Equal(usual, new BehavioralTasteModel().Recommend(usual));
    }

    [Fact]
    public void Run_keys_round_trip_in_run_order_and_reject_unknown_functions()
    {
        var key = TasteService.KeyOf([MediaFunction.Memeify, MediaFunction.MemeCaption]);

        Assert.Equal(TasteService.KeyOf([MediaFunction.MemeCaption, MediaFunction.Memeify]), key);
        Assert.Equal([MediaFunction.MemeCaption, MediaFunction.Memeify], TasteService.FunctionsOf(key)!.Order());
        Assert.Null(TasteService.FunctionsOf("MemeCaption+NoSuchThing"));
    }
}
