using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public sealed class LaneOcclusionTests
{
    private readonly LaneOcclusion _mask = new();

    public LaneOcclusionTests() => _mask.Begin(0, 0, 600, 800);

    private void Tile(float x, float y, float w, float h, float alpha = 1) =>
        _mask.Add(new[] { (x, y), (x + w, y), (x + w, y + h), (x, y + h) }, 4, alpha);

    private static LaneFootprint Note(float x, float y) => LaneFootprint.Bar(x, y, 90, 20, 4);

    [Fact]
    public void ChordLanesAreIndependentAndAnOldFrameCannotKeepAnOutline()
    {
        Tile(120, 220, 12, 8);
        Assert.Equal(1, _mask.Coverage(Note(100, 220)));
        Assert.Equal(0, _mask.Coverage(Note(200, 220)));
        _mask.Begin(0, 0, 600, 800);
        Assert.Equal(0, _mask.Coverage(Note(100, 220)));
    }

    [Fact]
    public void FullyHiddenAndPartiallyCoveredShapesAreProtected()
    {
        Tile(-50, -10, 900, 100);
        Assert.Equal(1, _mask.Coverage(Note(100, 50)));
        Assert.Equal(1, _mask.Coverage(Note(100, 99)));
        Assert.Equal(1, _mask.Coverage(LaneFootprint.Ball(120, 60, 38, 10)));
        Assert.Equal(1, _mask.Coverage(LaneFootprint.Arrow(210, 50, 60, 70, 270)));
        Assert.Equal(0, _mask.Coverage(Note(100, 100)));
    }

    [Fact]
    public void OverlappingFadingTilesDoNotStackMultipleOutlines()
    {
        Tile(140, 145, 22, 25, 0);
        Assert.Equal(0, _mask.Count);
        Tile(100, 96, 4, 13, .3f);
        Tile(80, 100, 300, 80, .6f);
        Assert.Equal(.6f, _mask.Coverage(Note(110, 100)));
    }

    [Fact]
    public void RotatedAndConcaveTrackCornersLeaveTransparentSpace()
    {
        _mask.Add(new (float, float)[] { (50, 250), (250, 50), (270, 70), (70, 270) }, 4, 1);
        Assert.Equal(0, _mask.Coverage(Note(100, 90)));
        Assert.Equal(1, _mask.Coverage(Note(150, 170)));
        _mask.Add(new (float, float)[] { (300, 300), (490, 300), (490, 340), (340, 340), (340, 490), (300, 490) }, 6, 1);
        Assert.Equal(0, _mask.Coverage(Note(400, 400)));
        Assert.Equal(1, _mask.Coverage(Note(400, 349)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    [InlineData(315)]
    public void StretchedArrowsUseTheSameShapeAsTheTexture(int degrees)
    {
        var arrow = LaneFootprint.Arrow(200, 200, 160, 52, degrees);
        for (var i = -9; i <= 9; i++)
            for (var j = -9; j <= 9; j++)
            {
                var d = ArrowShape.Distance(i * .1, j * .1, degrees);
                if (Math.Abs(d) < .04) continue;
                _mask.Begin(0, 0, 600, 800);
                Tile(200 + i * 8 - .2f, 200 + j * 2.6f - .2f, .4f, .4f);
                Assert.Equal(d > 0 ? 1 : 0, _mask.Coverage(arrow));
            }
    }

    [Fact]
    public void TransparentCornersOfEllipsesAndRoundedBarsDoNotTrigger()
    {
        Tile(55, 90, 1, 1);
        Assert.Equal(0, _mask.Coverage(Note(100, 100)));
        Assert.Equal(0, _mask.Coverage(LaneFootprint.Ball(100, 100, 45, 10)));
        Tile(30, 94, 130, 1);
        Assert.Equal(1, _mask.Coverage(LaneFootprint.Ball(100, 100, 45, 10)));
    }

    [Fact]
    public void HoldBodyAndHeadCanBeOccludedSeparatelyInEitherDirection()
    {
        Tile(60, 330, 100, 15);
        Assert.Equal(1, _mask.Coverage(LaneFootprint.Bar(100, 350, 45, 300, 3)));
        Assert.Equal(0, _mask.Coverage(Note(100, 500)));
        Assert.Equal(0, _mask.Coverage(Note(100, 200)));
    }

    [Fact]
    public void OnlyTheVisibleCameraAreaCanCauseOcclusion()
    {
        _mask.Begin(50, 100, 520, 760);
        Tile(0, 100, 50, 100);
        Tile(0, 775, 480, 30);
        Tile(500, 90, 60, 60);
        Assert.Equal(1, _mask.Count);
        Assert.Equal(0, _mask.Coverage(Note(50, 140)));
        Assert.Equal(0, _mask.Coverage(Note(570, 120)));
        Assert.Equal(1, _mask.Coverage(Note(550, 120)));
    }
}
