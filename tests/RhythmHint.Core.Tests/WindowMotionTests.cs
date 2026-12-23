using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public class WindowMotionTests
{
    private static WindowMotion Dialog() => new(new SpringSpec(0.34f, 0.16f), new SpringSpec(0.22f));

    [Theory]
    [InlineData(590)]
    [InlineData(1180)]
    [InlineData(1573.3334f)]
    [InlineData(2360)]
    public void CenteredZoomReusesSubpixelSizesAndKeepsTheSpring(float pixels)
    {
        Assert.Equal(1, WindowMotion.AlignCenteredZoom(1, pixels));
        Assert.Equal(1, WindowMotion.AlignCenteredZoom(1.00003147f, pixels));
        Assert.Equal(1, WindowMotion.AlignCenteredZoom(0.99999f, pixels));
        Assert.True(WindowMotion.AlignCenteredZoom(1.002f, pixels) > 1);
        var motion = new WindowMotion(new SpringSpec(0.36f, 0.16f), new SpringSpec(0.24f), 0.20f, 0.17f);
        var sizes = new HashSet<float>();
        var raw = new HashSet<float>();
        for (var i = 0; i < 480; ++i)
        {
            motion.Advance(i, 1f / 320, i < 48 || i is >= 65 and < 290, false);
            var original = 0.9f + (motion.Position * 0.1f);
            var zoom = WindowMotion.AlignCenteredZoom(original, pixels);
            Assert.InRange(Math.Abs(zoom - original) * pixels / 2, 0, 0.1252f);
            raw.Add(original);
            sizes.Add(zoom);
        }

        Assert.True(sizes.Count < raw.Count);
    }

    [Fact]
    public void ReversingKeepsPositionAndVelocityAndDoesNotAdvanceTwice()
    {
        var dialog = Dialog();
        for (var i = 0; i < 10; ++i)
        {
            dialog.Advance(i, 0.008f, true, false);
        }

        var (p, v, a) = (dialog.Position, dialog.Velocity, dialog.Opacity);
        Assert.True(p > 0 && p < a && v > 0);
        dialog.Advance(9, 0.008f, false, false);
        Assert.Equal((p, v, a), (dialog.Position, dialog.Velocity, dialog.Opacity));

        dialog.Advance(10, 0.001f, false, false);
        Assert.True(dialog.Position > p && dialog.Velocity > 0);
        dialog.Advance(11, 0.025f, false, false);
        Assert.True(dialog.Velocity < 0 && dialog.Drawing);
        var prior = dialog.Position;
        dialog.Advance(12, 0.001f, true, false);
        Assert.True(dialog.Position < prior && dialog.Velocity < 0);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(144)]
    [InlineData(300)]
    public void RapidTogglesSettleAndReleaseTheClosingView(int fps)
    {
        var sheet = Dialog();
        var dt = 1f / fps;
        for (var i = 0; i < 3 * fps; i++)
        {
            sheet.Advance(i, dt, i >= fps || (i * 12 / fps) % 2 == 0, false);
            Assert.InRange(sheet.Opacity, 0, 1);
            Assert.InRange(sheet.Dim, 0, 1);
            Assert.InRange(sheet.Position, -0.02f, 1.02f);
        }

        Assert.Equal((1f, 1f, 1f), (sheet.Position, sheet.Opacity, sheet.Dim));
        sheet.Advance(3 * fps, dt, false, false);
        Assert.True(sheet.Drawing);
        for (var i = 1; i <= fps / 3; i++)
        {
            sheet.Advance((3 * fps) + i, dt, false, false);
        }

        Assert.False(sheet.Drawing);
        Assert.Equal((0f, 0f, 0f, 0f), (sheet.Position, sheet.Velocity, sheet.Opacity, sheet.Dim));
    }

    [Fact]
    public void ReducedMotionNeverSlidesAndCanReverseDuringTheFade()
    {
        var w = Dialog();
        w.Advance(1, 0.03f, true, true);
        Assert.Equal(1f, w.Position);
        Assert.InRange(w.Opacity, 0.1f, 0.9f);
        w.Advance(2, 0.01f, false, true);
        Assert.Equal(0f, w.Position);
        Assert.True(w.Drawing && w.Velocity == 0);
        w.Advance(3, 0.01f, true, true);
        Assert.Equal(1f, w.Position);
        Assert.True(w.Opacity > 0);
        w.Snap(false);
        Assert.False(w.Drawing);
    }

    [Fact]
    public void ReleaseSpeedIsFrameIndependentBoundedAndGoesAwayWhenHeld()
    {
        foreach (var fps in new[] { 30, 120, 300 })
        {
            var drag = new DragVelocity();
            drag.Begin(0, 0);
            for (var i = 1; i <= fps; i++)
            {
                drag.Sample(i * 120f / fps, i / (double)fps);
            }

            Assert.InRange(drag.Release(1.01, 500), 119.98f, 120.02f);
            Assert.Equal(70f, drag.Release(1.01, 70));
            Assert.Equal(0f, drag.Release(1.1, 500));
            drag.Sample(10, 1.1);
            Assert.Equal(-70f, drag.Release(1.1, 70));
        }
    }
}
