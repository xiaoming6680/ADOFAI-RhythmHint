using System.Xml.Serialization;
using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public sealed class LaneLayersTests
{
    [Theory]
    [InlineData(LaneLayers.Overlay)]
    [InlineData(LaneLayers.Behind)]
    [InlineData(LaneLayers.Hybrid)]
    public void SidePanelsStayInFrontAndRememberTheCenterMode(int mode)
    {
        var s = new Settings { LanesInCenter = true, LaneRenderMode = mode };
        Assert.Equal(mode, s.ActiveLaneRenderMode);
        s.LanesInCenter = false;
        foreach (var right in new[] { false, true })
        {
            s.LanesOnRight = right;
            s.Normalize();
            Assert.Equal(LaneLayers.Overlay, s.ActiveLaneRenderMode);
            Assert.Equal(mode, s.LaneRenderMode);
        }

        s.LanesInCenter = true;
        Assert.Equal(mode, s.ActiveLaneRenderMode);
    }

    [Theory]
    [InlineData(LaneLayers.Overlay, false)]
    [InlineData(LaneLayers.Behind, true)]
    [InlineData(LaneLayers.Hybrid, true)]
    public void ModeSurvivesSavingWithoutChangingFingering(int mode, bool inScene)
    {
        var settings = new Settings { KeyCount = 6, LanesInCenter = true, PanelOpacity = .5f };
        var key = settings.FingeringKey;
        settings.LaneRenderMode = mode;
        Assert.Same(key, settings.FingeringKey);
        var xml = new XmlSerializer(typeof(Settings));
        using var stream = new MemoryStream();
        xml.Serialize(stream, settings);
        stream.Position = 0;
        var restored = Assert.IsType<Settings>(xml.Deserialize(stream));
        Assert.DoesNotContain(nameof(Settings.LaneRenderMode), restored.Normalize());
        Assert.Equal(mode, restored.LaneRenderMode);
        Assert.Equal(inScene, LaneLayers.InScene(restored.LaneRenderMode));
        Assert.True(restored.LanesInCenter);
        Assert.Equal(.5f, restored.PanelOpacity);
        restored.ResetDisplay();
        Assert.Equal(LaneLayers.Overlay, restored.LaneRenderMode);
        Assert.Equal(6, restored.KeyCount);
    }

    [Fact]
    public void OldAndUnrecognizedSettingsKeepTheForeground()
    {
        using var file = new StringReader("<Settings><ShowLanes>true</ShowLanes></Settings>");
        var settings = Assert.IsType<Settings>(new XmlSerializer(typeof(Settings)).Deserialize(file));
        Assert.Equal(LaneLayers.Overlay, settings.LaneRenderMode);
        foreach (var invalid in new[] { -1, 3, int.MaxValue })
        {
            settings.LaneRenderMode = invalid;
            Assert.False(LaneLayers.InScene(invalid));
            Assert.Contains(nameof(Settings.LaneRenderMode), settings.Normalize());
            Assert.Equal(LaneLayers.Overlay, settings.LaneRenderMode);
        }
    }

    [Theory]
    [InlineData(.75, 1)]
    [InlineData(.410, 1)]
    [InlineData(.150, 1)]
    [InlineData(.125, 1)]
    [InlineData(.100, 1)]
    [InlineData(0, 1)]
    [InlineData(-.075, .5f)]
    [InlineData(-.150, 0)]
    [InlineData(-1, 0)]
    public void OnlyOcclusionTriggersOutlinesAndTheyExpireWithTheNote(double seconds, float opacity)
    {
        Assert.Equal(0, LaneLayers.Outline(seconds, 0));
        Assert.Equal(opacity, LaneLayers.Outline(seconds, 1), 5);
        Assert.Equal(opacity * .25f, LaneLayers.Outline(seconds, .25f), 5);
    }

    [Theory]
    [InlineData(0, 384, 113.78f, 1806.22f, 114, 384)]
    [InlineData(1536, 384, 113.78f, 1806.22f, 0, 270)]
    [InlineData(792, 336, 113.78f, 1806.22f, 0, 336)]
    [InlineData(0, 120, 150, 1770, 120, 120)]
    [InlineData(1800, 120, 150, 1770, 0, 0)]
    [InlineData(-40, 384, 0, 1920, 0, 384)]
    [InlineData(1660, 384, 0, 1920, 0, 384)]
    public void OnlyFillThePartOfThePanelInTheBlackBars(float panel, float width, float left, float right, float start, float end) =>
        Assert.Equal((start, end), LaneLayers.CameraSpan(panel, width, left, right, 1920));

    [Theory]
    [InlineData(-10, 40, 0, 30, .25f, 1)]
    [InlineData(70, 40, 70, 100, 0, .75f)]
    [InlineData(-50, 200, 0, 100, .25f, .75f)]
    [InlineData(.25f, 16, .25f, 16.25f, 0, 1)]
    public void ClipDoesNotStretchOrSnapANote(float start, float size, float x0, float x1, float u0, float u1)
    {
        Assert.True(LaneLayers.Clip(start, size, 100, out var left, out var right, out var u, out var v));
        Assert.Equal((x0, x1, u0, u1), (left, right, u, v));
    }

    [Theory]
    [InlineData(-5, 5)]
    [InlineData(100, 10)]
    [InlineData(0, 0)]
    [InlineData(90, -1)]
    [InlineData(float.NaN, 5)]
    [InlineData(0, float.PositiveInfinity)]
    public void SkipQuadsOutsideThePanel(float start, float size) =>
        Assert.False(LaneLayers.Clip(start, size, 100, out _, out _, out _, out _));
}
