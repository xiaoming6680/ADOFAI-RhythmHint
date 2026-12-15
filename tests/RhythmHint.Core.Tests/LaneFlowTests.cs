using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public class LaneFlowTests
{
    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(144)]
    [InlineData(240)]
    public void AReversalPreservesMotionAndEndsInTheRightPlace(int fps)
    {
        var spring = new SpringSpec(0.4f);
        float at = 0, speed = 0;
        var previous = 950f;
        var turned = false;
        for (var i = 0; i < 2 * fps; i++)
        {
            var t = i / (float)fps;
            spring.Approach(ref at, ref speed, t < 0.15f || t >= 0.34f ? 1 : 0, 1f / fps);
            var flow = new LaneFlow(at);
            var y = flow.Line(75, 950);
            Assert.InRange(y, 75, 950);
            Assert.InRange(Math.Abs(y - previous), 0, 5500f / fps);
            Assert.Equal(1f, flow.Up + flow.Down, 5);
            Assert.InRange(flow.Up, 0, 1);
            if (t >= 0.15f && t < 0.34f && y > previous)
            {
                turned = true;
            }

            previous = y;
        }

        Assert.True(turned);
        Assert.Equal(75f, previous);
    }

    [Fact]
    public void CenterNeverCollapsesOrExtrapolates()
    {
        Assert.Equal(900, new LaneFlow(-0.25f).Line(100, 900));
        Assert.Equal(100, new LaneFlow(1.25f).Line(100, 900));
        var mid = new LaneFlow(0.5f);
        Assert.Equal(500, mid.Line(100, 900));
        Assert.Equal(0.5f, mid.Up, 5);
        Assert.Equal(0.5f, mid.Down, 5);
    }
}
