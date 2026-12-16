using System.Xml.Serialization;

namespace RhythmHint.Core.Tests;

public class MotionAssessmentTests
{
    private static bool Run(Func<int, double> frame)
    {
        var check = new MotionAssessment();
        for (var i = 0; i < 2000; i++)
        {
            if (check.Sample(frame(i)) is { } result) return result;
        }

        throw new InvalidOperationException("No decision.");
    }

    [Theory]
    [InlineData(300, false)]
    [InlineData(144, false)]
    [InlineData(60, false)]
    [InlineData(45, true)]
    [InlineData(30, true)]
    [InlineData(12, true)]
    public void SustainedFrameRateChoosesMotion(int fps, bool reduced) =>
        Assert.Equal(reduced, Run(_ => 1.0 / fps));

    [Fact]
    public void StartupAndSingleStallDoNotReduceMotion() =>
        Assert.False(Run(i => i < 5 || i == 60 ? 0.4 : 1.0 / 60));

    [Fact]
    public void RepeatedStallsCountEvenAtHighAverageRate() =>
        Assert.True(Run(i => i % 12 == 0 ? 0.045 : 0.006));

    [Fact]
    public void OneSlowWindowNeedsConfirmation() =>
        Assert.False(Run(i => i < 44 ? 1.0 / 30 : 1.0 / 60));

    [Fact]
    public void IgnoreInvalidSamplesAndKeepFinalChoice()
    {
        var check = new MotionAssessment();
        foreach (var t in new[] { double.NaN, double.PositiveInfinity, -1.0, 0.0 }) Assert.Null(check.Sample(t));
        for (var i = 0; i < 60; i++) Assert.Null(check.Sample(1.0 / 60));
        for (var i = 0; i < 200; i++) check.Sample(1.0 / 60);
        for (var i = 0; i < 120; i++) Assert.False(check.Sample(0.1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavedChoiceSurvivesRestartAndManualChanges(bool reduced)
    {
        var settings = new Settings();
        Assert.True(settings.NeedsMotionCheck);
        settings.SelectMotion(reduced);
        var serializer = new XmlSerializer(typeof(Settings));
        using var xml = new MemoryStream();
        serializer.Serialize(xml, settings);
        xml.Position = 0;
        var loaded = (Settings)serializer.Deserialize(xml)!;
        loaded.MigrateDefaults();
        Assert.False(loaded.NeedsMotionCheck);
        Assert.Equal(reduced, loaded.ReduceMotion);
        loaded.SelectMotion(!reduced);
        Assert.False(loaded.NeedsMotionCheck);
        Assert.Equal(!reduced, loaded.ReduceMotion);
        loaded.ResetGeneral();
        Assert.False(loaded.NeedsMotionCheck);
    }

    [Fact]
    public void OldReducedPreferenceIsPreserved()
    {
        var settings = new Settings { ReduceMotion = true };
        Assert.False(settings.NeedsMotionCheck);
    }
}
