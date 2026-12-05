using PoRedoMedia.Client.Features.Movies;

namespace PoRedoMedia.UnitTests;

/// <summary>The series colour from Radzen's colour picker is kept as #RRGGBB, whatever form the picker answers in.</summary>
public sealed class AccentColourTests
{
    [Fact]
    public void The_picker_answer_becomes_a_hex_colour_or_is_ignored()
    {
        (string? Picked, string? Expected)[] cases =
        [
            ("#22cc88", "#22CC88"),
            ("rgb(34, 204, 136)", "#22CC88"),
            ("rgba(255,212,0,1)", "#FFD400"),
            ("rgb(300, 0, 0)", null),
            ("hsl(10, 50%, 50%)", null),
            ("", null),
            (null, null),
        ];

        foreach (var (picked, expected) in cases)
        {
            var actual = MovieTemplateStep.Hex(picked);
            Assert.True(expected == actual, $"Hex(\"{picked ?? "<null>"}\"): expected {expected ?? "<null>"}, got {actual ?? "<null>"}");
        }
    }
}
