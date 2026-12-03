using PoRedoMedia.Api.Features.Video;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.UnitTests.Video;

public sealed class SpatialInfluenceMapTests
{
    [Fact]
    public void SpreadsMultipleStickersAwayFromCaptionBands()
    {
        var map = new SpatialInfluenceMap();
        map.ApplyVisionBoxes([new VisionBoxDto("face", 0.4, 0.3, 0.2, 0.25)], flankSubject: true);

        var first = map.PickAndReserve();
        var second = map.PickAndReserve();

        Assert.InRange(first.Y, 0.12, 0.88);
        Assert.True(Math.Abs(first.X - second.X) > 0.1 || Math.Abs(first.Y - second.Y) > 0.1);
    }
}
