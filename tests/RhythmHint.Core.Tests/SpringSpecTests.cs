using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public class SpringSpecTests
{
    [Theory]
    [InlineData(-0.08f)]
    [InlineData(0f)]
    [InlineData(0.18f)]
    public void SamePositionAndSpeedAtDifferentFrameRates(float bounce)
    {
        var spring = new SpringSpec(0.38f, bounce);
        var expected = 0f;
        var speed = 0f;
        spring.Step(ref expected, ref speed, 1, 0.2f);
        foreach (var fps in new[] { 30, 60, 120, 240, 300 })
        {
            float x = 0, v = 0;
            for (var i = 0; i < fps / 5; i++)
            {
                spring.Step(ref x, ref v, 1, 1f / fps);
            }

            Assert.InRange(Math.Abs(x - expected), 0, 0.00001f);
            Assert.InRange(Math.Abs(v - speed), 0, 0.0001f);
        }
    }

    [Fact]
    public void OverdampingIsSlowerWithoutOvershootAndHasAFiniteLongFrameLimit()
    {
        var soft = new SpringSpec(0.4f, -0.12f);
        var normal = new SpringSpec(0.4f);
        float x = 0, y = 0, vx = 0, vy = 0;
        for (var i = 0; i < 40; ++i)
        {
            soft.Step(ref x, ref vx, 1, 0.01f);
            normal.Step(ref y, ref vy, 1, 0.01f);
            Assert.True(0 < x && x < y && vx > 0);
        }

        soft.Step(ref x, ref vx, 1, 1000);
        Assert.Equal(1, x);
        Assert.Equal(0, vx);
    }

    [Theory]
    [InlineData(-0.10)]
    [InlineData(0)]
    [InlineData(0.18)]
    public void FixedTimelineEndsAtRest(double bounce)
    {
        const double step = 0.00001;
        Assert.InRange(Math.Abs((SpringSpec.Ease(1 - step, bounce) - 1) / step), 0, 0.0001);
    }

    [Fact]
    public void AReversalKeepsMomentumThenSettlesAtTheNewTarget()
    {
        var spring = new SpringSpec(0.38f, 0.18f);
        float x = 0, v = 0;
        spring.Step(ref x, ref v, 1, 0.08f);
        var before = x;
        spring.Step(ref x, ref v, 0, 0.001f);
        Assert.InRange(x, before, before + 0.01f);
        Assert.True(v > 0);
        spring.Step(ref x, ref v, 0, 0.12f);
        Assert.True(v < 0);
        spring.Step(ref x, ref v, 0, 1);
        Assert.InRange(Math.Abs(x), 0, 0.00001f);
    }

    [Fact]
    public void LightBounceIsSmallAndTimedTransitionsFinishExactly()
    {
        var spring = new SpringSpec(0.38f, 0.18f);
        float x = 0, v = 0, peak = 0;
        for (var i = 0; i < 120; i++)
        {
            spring.Step(ref x, ref v, 1, 1f / 120);
            peak = Math.Max(peak, x);
        }

        Assert.InRange(peak, 1.008f, 1.015f);
        Assert.Equal(0, SpringSpec.Ease(-0.1));
        Assert.Equal(1, SpringSpec.Ease(1));
        Assert.Equal(1, SpringSpec.Ease(1.1, 0.18));
        var values = Enumerable.Range(0, 101).Select(i => SpringSpec.Ease(i / 100.0)).ToArray();
        Assert.True(values.Zip(values.Skip(1)).All(pair => pair.First < pair.Second));
    }
}
