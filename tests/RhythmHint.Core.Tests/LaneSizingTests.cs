using System.Xml.Serialization;
using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public sealed class LaneSizingTests
{
    [Theory]
    [InlineData(4, 272)]
    [InlineData(6, 336)]
    [InlineData(8, 384)]
    public void OldSettingsKeepOriginalGeometry(int keys, int width)
    {
        var xml = new XmlSerializer(typeof(Settings));
        using var input = new StringReader("<Settings><PanelOpacity>0</PanelOpacity></Settings>");
        var s = Assert.IsType<Settings>(xml.Deserialize(input));
        var size = new LaneSizing(s, keys, 1, LaneSizing.LaneBase(keys) * keys, 1920);
        Assert.Equal(width, size.Width);
        Assert.Equal(width / keys, size.LaneWidth);
        Assert.Equal(16, size.HeadHeight);
        Assert.Equal(24, size.BoxHeight);
        Assert.Equal(1, size.HeightRatio);
        Assert.Equal(1, s.LaneDividerOpacity);
        Assert.Equal(0, s.PanelOpacity);
        Assert.Equal(JudgeLinePosition.Hit(952, 1, size.Unit, 0), size.HitFromEdge(952, 1, 0, false, 22 * size.BaseUnit));
    }

    [Theory]
    [InlineData(0.5f, 2.5f)]
    [InlineData(2.5f, 0.5f)]
    [InlineData(1.5f, 1.5f)]
    public void WidthAndThicknessAreIndependent(float width, float thickness)
    {
        var s = new Settings { LaneNoteWidth = width, LaneNoteThickness = thickness, LaneDividerOpacity = 0 };
        var size = new LaneSizing(s, 6, 2, 672, 3840);
        Assert.Equal(672 * width, size.Width);
        Assert.Equal(112 * width, size.LaneWidth);
        Assert.Equal(size.LaneWidth, size.NoteWidth + 2 * size.Inset, 3);
        Assert.Equal(32 * thickness, size.HeadHeight);
        Assert.Equal(size.HeadHeight + 16, size.BoxHeight);
        Assert.Equal(size.BaseUnit * thickness, size.Unit * size.HeightRatio, 4);
        Assert.Equal(JudgeLinePosition.Hit(1904, 2, size.BaseUnit, .2f), size.HitFromEdge(1904, 2, .2f, true, 0));
    }

    [Theory]
    [InlineData(false, LaneLayers.Overlay, 896)]
    [InlineData(true, LaneLayers.Overlay, 1216)]
    [InlineData(false, LaneLayers.Behind, 896)]
    [InlineData(false, LaneLayers.Hybrid, 896)]
    [InlineData(true, LaneLayers.Behind, 1216)]
    [InlineData(true, LaneLayers.Hybrid, 1216)]
    public void LargeNotesLeaveSpaceForGameAndKeys(bool center, int mode, int expected)
    {
        var s = new Settings
        {
            LanesInCenter = center,
            ShrinkGameView = true,
            LaneRenderMode = mode,
            LaneNoteWidth = 2.5f,
            LaneNoteThickness = 2.5f,
        };
        var size = new LaneSizing(s, 8, 2, 768, 1280);
        Assert.Equal(expected, size.Width);
        Assert.True(size.HitFromEdge(824, 2, 0, false, 36) > size.BoxHeight / 2 + 36);
        Assert.True(size.HitFromEdge(824, 2, 0, true, 0) > JudgeLinePosition.CircleRadius * size.VerticalUnit);
        Assert.Equal(1280, new LaneSizing(s, 8, 2, 1400, 1280).Width);
    }

    [Fact]
    public void SizeAndDividerRoundTripWithoutChangingFingering()
    {
        var s = new Settings { PanelOpacity = 0, NoteOpacity = .5f, KeyCount = 6 };
        var key = s.FingeringKey;
        s.LaneNoteWidth = 1.65f;
        s.LaneNoteThickness = 1.25f;
        s.LaneDividerOpacity = 0;
        Assert.Same(key, s.FingeringKey);
        var xml = new XmlSerializer(typeof(Settings));
        using var stream = new MemoryStream();
        xml.Serialize(stream, s);
        stream.Position = 0;
        var restored = Assert.IsType<Settings>(xml.Deserialize(stream));
        restored.Normalize();
        Assert.Equal(1.65f, restored.LaneNoteWidth);
        Assert.Equal(1.25f, restored.LaneNoteThickness);
        Assert.Equal(0, restored.LaneDividerOpacity);
        Assert.Equal(0, restored.PanelOpacity);
        Assert.Equal(.5f, restored.NoteOpacity);
        restored.ResetDisplay();
        Assert.Equal(1, restored.LaneNoteWidth);
        Assert.Equal(1, restored.LaneNoteThickness);
        Assert.Equal(1, restored.LaneDividerOpacity);
    }

    [Fact]
    public void InvalidValuesAreCorrectedOnLoad()
    {
        var s = new Settings { LaneNoteWidth = float.NaN, LaneNoteThickness = 12, LaneDividerOpacity = -1 };
        var changed = s.Normalize();
        Assert.Contains(nameof(Settings.LaneNoteWidth), changed);
        Assert.Contains(nameof(Settings.LaneNoteThickness), changed);
        Assert.Contains(nameof(Settings.LaneDividerOpacity), changed);
        Assert.Equal(1, s.LaneNoteWidth);
        Assert.Equal(2.5f, s.LaneNoteThickness);
        Assert.Equal(0, s.LaneDividerOpacity);
    }
}
