using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

public class PreviewTileTests
{
    [Fact]
    public void InvisibleTrackKeepsAGuideButRevealAndDisappearStillApply()
    {
        var hidden = TileMove.Still with { Alpha = 0 };
        var color = new Rgba(0.73f, 0.73f, 0.73f, 0.81f);
        var guide = PreviewTile.Resolve(hidden, TileReveal.Shown, color, false);
        Assert.InRange(guide.Alpha * guide.Color.A, 0.3f, 0.5f);
        var half = PreviewTile.Resolve(hidden, TileReveal.Shown with { Alpha = 0.5, Scale = 0.25 }, color, false);
        Assert.Equal(guide.Alpha / 2, half.Alpha);
        Assert.Equal(0.25f, half.Sx);
        Assert.Equal(0, PreviewTile.Resolve(hidden, TileReveal.Hidden, color, false).Alpha);
    }

    [Fact]
    public void MissingScaleAndTransparentPaintAreLegibleOnLightAndDarkBackgrounds()
    {
        var flat = TileMove.Still with { Sy = 0 };
        var day = PreviewTile.Resolve(flat, TileReveal.Shown, Rgba.White, true);
        var night = PreviewTile.Resolve(TileMove.Still, TileReveal.Shown, default, false);
        Assert.Equal(1f, day.Sy);
        Assert.True(day.Color.R < 0.25f && night.Color.R > 0.7f);
        Assert.True(night.Alpha * night.Color.A > 0);
    }

    [Fact]
    public void NormalTrackRetainsColorMirroringAndAnimation()
    {
        var color = new Rgba(0.7f, 0.1f, 0.25f, 0.8f);
        var tile = PreviewTile.Resolve(TileMove.Still with { Sx = -1.25, Alpha = 0.75 },
            TileReveal.Shown with { Alpha = 0.5, Scale = 2 }, color, false);
        Assert.Equal(new PreviewTile(-2.5f, 2, 0.375f, color), tile);
    }
}
