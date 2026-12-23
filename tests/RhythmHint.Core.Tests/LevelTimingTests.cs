using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

/// <summary>
/// 不开游戏从关卡文件算砖块时间（LevelTiming），对照反编译的 scrLevelMaker.CalculateFloorEntryTimes、
/// CalculateSingleFloorAngleLength 和 scnGame.ApplyEventsToFloors 手算期望值。
/// 除倒计时的用例外都写 countdownTicks 为 1，第 1 块的时间只含第 0 块的转角。
/// 120 BPM：一拍（180°）0.5 秒。
/// 转角照游戏用单精度的 π、2π 算，180° 会算成 180.000005° 这样，所以转角只核对到 1e-4 度。
/// </summary>
public class LevelTimingTests
{
    private const double Eps = 1e-6;

    private const double AngleEps = 1e-4;

    private static string Level(string angles, string actions = "", string settings = "\"countdownTicks\": 1") =>
        $$"""
        {
            "angleData": [{{angles}}],
            "settings": { "version": 15, "bpm": 120, "offset": 0, "pitch": 100, {{settings}} },
            "actions": [{{actions}}],
        }
        """;

    private static IReadOnlyList<FloorInfo> Floors(string level)
    {
        var times = LevelTiming.Read(level);
        Assert.NotNull(times);
        return times.Floors;
    }

    [Fact]
    public void StraightLineIsOneBeatPerTile()
    {
        var times = LevelTiming.Read(Level("0, 0, 0, 0"));
        Assert.NotNull(times);
        Assert.Equal(0.5, times.Crotchet, Eps);

        var f = times.Floors;
        Assert.Equal(5, f.Count);
        for (var i = 0; i < f.Count; i++)
        {
            Assert.Equal(i, f[i].SeqId);
            Assert.Equal(i * 0.5, f[i].Time, Eps);
            Assert.Equal(180, f[i].Angle, AngleEps);
            Assert.Equal(1, f[i].Speed, Eps);
            Assert.False(f[i].IsHold);
            Assert.False(f[i].NoPress);
            Assert.Equal(1, f[i].Taps);
        }
    }

    /// <summary>倒计时（默认 4 拍）减一拍算进第 1 块的时间，也算进第 0 块的转角（CalculateFloorAngleLengths）。</summary>
    [Fact]
    public void CountdownCountsTowardTileOne()
    {
        var f = Floors(Level("0, 0", settings: "\"songFilename\": \"a.ogg\""));
        Assert.Equal(0, f[0].Time, Eps);
        Assert.Equal((3 * 0.5) + 0.5, f[1].Time, Eps);
        Assert.Equal((3 * 180) + 180, f[0].Angle, AngleEps);
        Assert.Equal(2.5, f[2].Time, Eps);
    }

    /// <summary>默认顺时针：向右后向上转 90°（半拍），向右后向下转 270°。</summary>
    [Fact]
    public void RightAnglesFollowClockwiseRotation()
    {
        var up = Floors(Level("0, 90, 90"));
        Assert.Equal(90, up[1].Angle, AngleEps);
        Assert.Equal(0.5 + 0.25, up[2].Time, Eps);
        Assert.Equal(180, up[2].Angle, AngleEps);

        var down = Floors(Level("0, 270, 270"));
        Assert.Equal(270, down[1].Angle, AngleEps);
        Assert.Equal(0.5 + 0.75, down[2].Time, Eps);
    }

    /// <summary>发夹弯（掉头）转满一圈：两拍（turnaround）。</summary>
    [Fact]
    public void HairpinIsAFullTurn()
    {
        var f = Floors(Level("0, 180, 180"));
        Assert.Equal(360, f[1].Angle, AngleEps);
        Assert.Equal(0.5 + 1.0, f[2].Time, Eps);
    }

    /// <summary>中旋砖：不用按，转角和时间都是 0，下一块从中旋的方向接着转。</summary>
    [Fact]
    public void MidSpinTakesNoTime()
    {
        var f = Floors(Level("0, 999, 180, 180"));
        Assert.True(f[1].NoPress);
        Assert.Equal(0, f[1].Angle, AngleEps);
        Assert.Equal(0.5, f[1].Time, Eps);
        Assert.Equal(0.5, f[2].Time, Eps);
        Assert.False(f[2].NoPress);
        Assert.Equal(180, f[2].Angle, AngleEps);
        Assert.Equal(1.0, f[3].Time, Eps);
    }

    /// <summary>Twirl 从所在的砖起反向：向右后向上逆时针转 270°；之后一直反向。</summary>
    [Fact]
    public void TwirlReversesFromItsTile()
    {
        var f = Floors(Level("0, 90, 90, 0", """{ "floor": 1, "eventType": "Twirl" }"""));
        Assert.Equal(270, f[1].Angle, AngleEps);
        Assert.Equal(0.5 + 0.75, f[2].Time, Eps);
        Assert.Equal(180, f[2].Angle, AngleEps);
        Assert.Equal(90, f[3].Angle, AngleEps); // 向上后向右：顺时针是 270°，反向后 90°
    }

    [Fact]
    public void SetSpeedByBpmStartsAtItsTile()
    {
        var f = Floors(Level("0, 0, 0, 0", """{ "floor": 2, "eventType": "SetSpeed", "speedType": "Bpm", "beatsPerMinute": 240 }"""));
        Assert.Equal(1, f[1].Speed, Eps);
        Assert.Equal(2, f[2].Speed, Eps);
        Assert.Equal(2, f[3].Speed, Eps);
        Assert.Equal(1.0, f[2].Time, Eps);
        Assert.Equal(1.25, f[3].Time, Eps);
        Assert.Equal(180, f[2].Angle, AngleEps); // 转角不随速度变
    }

    [Fact]
    public void SetSpeedByMultiplierChains()
    {
        var f = Floors(Level("0, 0, 0, 0, 0", """
            { "floor": 2, "eventType": "SetSpeed", "speedType": "Multiplier", "bpmMultiplier": 2 },
            { "floor": 3, "eventType": "SetSpeed", "speedType": "Multiplier", "bpmMultiplier": 0.5 },
            """));
        Assert.Equal(2, f[2].Speed, Eps);
        Assert.Equal(1, f[3].Speed, Eps);
        Assert.Equal(1.25, f[3].Time, Eps);
        Assert.Equal(1.75, f[4].Time, Eps);
    }

    /// <summary>
    /// 砖中途变速（angleOffset 90°，120→240 BPM）：这块砖取平均速度，前 90° 0.25 秒 + 后 90° 0.125 秒；
    /// 下一块起是新速度。游戏的 ApplyCoreEventsToFloors 就是这么算的，没有在游戏里实测过。
    /// </summary>
    [Fact]
    public void SetSpeedWithAngleOffsetAveragesTheTile()
    {
        var f = Floors(Level("0, 0, 0, 0", """{ "floor": 2, "eventType": "SetSpeed", "speedType": "Bpm", "beatsPerMinute": 240, "angleOffset": 90 }"""));
        Assert.Equal(0.5 / 0.375, f[2].Speed, Eps);
        Assert.Equal(1.0 + 0.375, f[3].Time, Eps);
        Assert.Equal(2, f[3].Speed, Eps);
    }

    /// <summary>Pause 加 duration 拍，不改转角。</summary>
    [Fact]
    public void PauseAddsBeats()
    {
        var f = Floors(Level("0, 0, 0, 0", """{ "floor": 2, "eventType": "Pause", "duration": 2 }"""));
        Assert.Equal(180, f[2].Angle, AngleEps);
        Assert.Equal(1.0 + 0.5 + 1.0, f[3].Time, Eps);
    }

    /// <summary>长按 n：IsHold，多转 n 圈（每圈两拍）；长按 0 也是长按砖，不加时间。</summary>
    [Fact]
    public void HoldAddsTurns()
    {
        var f = Floors(Level("0, 0, 0, 0", """
            { "floor": 1, "eventType": "Hold", "duration": 0 },
            { "floor": 2, "eventType": "Hold", "duration": 1 },
            """));
        Assert.True(f[1].IsHold);
        Assert.Equal(180, f[1].Angle, AngleEps);
        Assert.Equal(1.0, f[2].Time, Eps);
        Assert.True(f[2].IsHold);
        Assert.Equal(540, f[2].Angle, AngleEps);
        Assert.Equal(1.0 + 0.5 + 1.0, f[3].Time, Eps);
        Assert.False(f[3].IsHold);
    }

    [Fact]
    public void MultitapOnlyItsTile()
    {
        var f = Floors(Level("0, 0, 0", """{ "floor": 2, "eventType": "Multitap", "taps": 2 }"""));
        Assert.Equal(1, f[1].Taps);
        Assert.Equal(2, f[2].Taps);
        Assert.Equal(1, f[3].Taps);
    }

    /// <summary>
    /// 三颗星球：每块少转 60°，直线是 120°（2/3 拍）。两种写法（数字、枚举名）都认。
    /// 游戏的 GetInverseAnglePerBeatMultiplanet 用的是截断的 3.1415926，照抄后转角差约 1e-6 度，所以这里放宽到 1e-4。
    /// </summary>
    [Theory]
    [InlineData("3")]
    [InlineData("\"ThreePlanets\"")]
    public void ThreePlanetsTurnLess(string planets)
    {
        var f = Floors(Level("0, 0, 0, 0", $$"""{ "floor": 2, "eventType": "MultiPlanet", "planets": {{planets}} }"""));
        Assert.Equal(180, f[1].Angle, AngleEps);
        Assert.Equal(120, f[2].Angle, 1e-4);
        Assert.Equal(1.0 + (0.5 * 2 / 3), f[3].Time, 1e-6);
        Assert.Equal(120, f[3].Angle, 1e-4);
    }

    /// <summary>AutoPlayTiles 从所在的砖起生效，直到关掉。</summary>
    [Fact]
    public void AutoPlayTilesAreNoPress()
    {
        var f = Floors(Level("0, 0, 0, 0, 0", """
            { "floor": 2, "eventType": "AutoPlayTiles", "enabled": true },
            { "floor": 4, "eventType": "AutoPlayTiles", "enabled": "Disabled" },
            """));
        Assert.Equal(new[] { false, false, true, true, false, false }, f.Select(x => x.NoPress));
    }

    [Fact]
    public void InactiveEventsAreSkipped()
    {
        var f = Floors(Level("0, 0, 0", """{ "floor": 1, "eventType": "Pause", "duration": 4, "active": false }"""));
        Assert.Equal(1.0, f[2].Time, Eps);
    }

    /// <summary>pitch 只影响游戏另存的 entryTimePitchAdj，entryTime 不变。</summary>
    [Fact]
    public void PitchDoesNotChangeTimes()
    {
        var level = Level("0, 0, 0").Replace("\"pitch\": 100", "\"pitch\": 200");
        Assert.Equal(1.0, Floors(level)[2].Time, Eps);
    }

    /// <summary>新关卡的 pathData（version ≥ 5）和老关卡（version &lt; 5）：同样的方向字母得出同样的时间。</summary>
    [Theory]
    [InlineData(15)]
    [InlineData(2)]
    public void PathDataMatchesAngleData(int version)
    {
        var level = $$"""{ "pathData": "RRUR", "settings": { "version": {{version}}, "bpm": 120, "countdownTicks": 1 }, "actions": [] }""";
        var path = Floors(level);
        var angles = Floors(Level("0, 0, 90, 0"));
        Assert.Equal(angles.Select(f => Math.Round(f.Time, 6)), path.Select(f => Math.Round(f.Time, 6)));
        Assert.Equal(angles.Select(f => Math.Round(f.Angle, 4)), path.Select(f => Math.Round(f.Angle, 4)));
    }

    /// <summary>
    /// 相对字母：新关卡在上一块的方向上加（MigratePathData：R 后 t 为 60°），老关卡在入角上加（PathIdToRadians）。
    /// 两种规则得出的方向不同（老关卡 R 后 t 是入角顺时针加 60°，指向左上 120°），这里只断言各自照游戏的规则算。
    /// </summary>
    [Fact]
    public void RelativeLettersFollowEachFormat()
    {
        static string Path(int version) => $$"""{ "pathData": "RtR", "settings": { "version": {{version}}, "bpm": 120, "countdownTicks": 1 } }""";
        Assert.Equal(120, Floors(Path(15))[1].Angle, 1e-4); // 方向 0 → 60（右上）：顺时针从左转到右上，120°
        Assert.Equal(60, Floors(Path(2))[1].Angle, 1e-4); // 入角（左）顺时针加 60°：转 60°
    }

    /// <summary>
    /// 掉头的判定按弧度（转角 ≤ 1e-6 弧度或接近 2π）：方向差 3.2e-6 度（约 5.6e-8 弧度）仍是掉头，转满一圈。
    /// 复现 TUF 10218 第 177 块；原来的 AdofaiLevelReader 按度数比 1e-6，当成几乎不转、不花时间。
    /// </summary>
    [Fact]
    public void NearlyExactHairpinIsAFullTurn()
    {
        var f = Floors(Level("90, 180, 0.0000032, 0"));
        Assert.Equal(360, f[2].Angle, AngleEps);
        Assert.Equal(1.0, f[3].Time - f[2].Time, Eps);
    }

    /// <summary>
    /// 方向写成 −900、−1080 这类大角度时仍按掉头算（出角乘法按双精度，见 LevelTiming.ExitOf）。
    /// 复现 TUF 11741 第 106 块：按单精度乘会差出约 2e-6 弧度，转角变成 0。
    /// </summary>
    [Fact]
    public void HairpinWithLargeAnglesIsAFullTurn()
    {
        var f = Floors(Level("0, -900, 0, 0"));
        Assert.Equal(360, f[1].Angle, AngleEps);
        Assert.Equal(360, f[2].Angle, AngleEps);
        Assert.Equal(1.0, f[3].Time - f[2].Time, Eps);
    }

    /// <summary>angleData 里的 null 按 0 读（RDEditorUtils.DecodeFloatArray 的 Convert.ToSingle(null)），不沿用上一块的方向。</summary>
    [Fact]
    public void NullAngleIsZero()
    {
        var withNull = Floors(Level("0, 90, null, 90"));
        var withZero = Floors(Level("0, 90, 0, 90"));
        Assert.Equal(withZero.Select(f => Math.Round(f.Time, 9)), withNull.Select(f => Math.Round(f.Time, 9)));
        Assert.Equal(0, LevelTiming.Read(Level("0, 90, null, 90"))!.Angles[2]);
    }

    /// <summary>同时有 pathData 和 angleData 时用 pathData（LevelData.Decode 先看 pathData）。</summary>
    [Fact]
    public void PathDataWinsOverAngleData()
    {
        var level = """{ "pathData": "RRUR", "angleData": [0, 0, 0, 0], "settings": { "version": 15, "bpm": 120, "countdownTicks": 1 } }""";
        Assert.Equal(90, Floors(level)[2].Angle, AngleEps);
    }

    /// <summary>
    /// 9–16 版关卡读文件时迁移 Pause（LevelData.Decode）：掉头砖上的暂停，按游戏的精简砖块判定，
    /// 方向 0 → 180 的掉头（转角算出来约 1e-7）10–16 版减一拍、9 版加一拍；17 版起不迁移。
    /// 方向 180 → 0 的掉头转角算出来约 2π − 1e-7，同时满足「掉头」和「转满一圈」，不改。
    /// </summary>
    [Theory]
    [InlineData(13, "0, 180, 180", 1.0 + 0.5)]
    [InlineData(9, "0, 180, 180", 1.0 + 1.5)]
    [InlineData(17, "0, 180, 180", 1.0 + 1.0)]
    [InlineData(13, "180, 0, 0", 1.0 + 1.0)]
    public void LegacyPauseOnHairpinIsMigrated(int version, string angles, double seconds)
    {
        var level = Level(angles, """{ "floor": 1, "eventType": "Pause", "duration": 2 }""").Replace("\"version\": 15", $"\"version\": {version}");
        var f = Floors(level);
        Assert.Equal(360, f[1].Angle, AngleEps);
        Assert.Equal(seconds, f[2].Time - f[1].Time, Eps);
    }

    /// <summary>
    /// 9–16 版 FreeRoam 的小数拍数挪到同一块砖的暂停上（LevelData.Decode）：2.5 拍 → 自由移动 2 拍（直线转角一拍，额外 max(1, 2 − 1) = 1 拍）+ 暂停 0.5 拍。
    /// 17 版起不迁移，duration 取整数部分。
    /// </summary>
    [Theory]
    [InlineData(13, 0.5 + 0.5 + 0.25)]
    [InlineData(17, 0.5 + 0.5)]
    public void LegacyFreeRoamFractionMovesToPause(int version, double seconds)
    {
        var level = Level("0, 0, 0", """{ "floor": 1, "eventType": "FreeRoam", "duration": 2.5 }""").Replace("\"version\": 15", $"\"version\": {version}");
        var times = LevelTiming.Read(level);
        Assert.NotNull(times);
        Assert.Equal(seconds, times.Floors[2].Time - times.Floors[1].Time, Eps);
        Assert.Contains("FreeRoam", times.Approximated);
    }

    /// <summary>老谱 actions 里两个事件之间漏了逗号（工坊 2512741996、2939169081）：修补后照常读出，不再整关读不出来。</summary>
    [Fact]
    public void RepairsMissingCommaBetweenEvents()
    {
        var level = Level("0, 0, 0, 0", """
            { "floor": 1, "eventType": "Twirl" }
            { "floor": 2, "eventType": "SetSpeed", "speedType": "Bpm", "beatsPerMinute": 240 }
            """);
        Assert.Equal(2, Floors(level)[2].Speed, Eps);
    }

    /// <summary>播放倍率（pitch / 100）、每块砖的方向一起带出来，离线排键对照和难度校准用。</summary>
    [Fact]
    public void ReportsPlaybackRateAndAngles()
    {
        var times = LevelTiming.Read(Level("0, 90, 999, 180").Replace("\"pitch\": 100", "\"pitch\": 150"));
        Assert.NotNull(times);
        Assert.Equal(1.5, times.PlaybackRate, Eps);
        Assert.Equal(new double[] { 0, 90, 999, 180 }, times.Angles);
        Assert.Empty(times.Approximated);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{ "angleData": [0, 0] }""")]
    [InlineData("""{ "angleData": [], "settings": { "bpm": 120 } }""")]
    [InlineData("""{ "angleData": [0, 0], "settings": { "bpm": 0 } }""")]
    [InlineData("""{ "angleData": [0, 0], "settings": { "bpm": 120 }, "actions": [ { "floor": 1, ] }""")]
    public void UnreadableLevelsAreNull(string text) => Assert.Null(LevelTiming.Read(text));

    [Fact]
    public void VisualActionsAreStreamedWithoutBuildingAnObjectTreeForTheWholeSong()
    {
        const string decoration = """{"floor":0,"eventType":"MoveTrack","position":[0,5],"color":"ffabcd","extra":{"eventType":"Pause","floor":2,"duration":4},"tag":"braces } ], // "},""";
        const string speed = """{"beatsPerMinute":240,"floor":1,"eventType":"SetSpeed"}""";
        var plain = Floors(Level("0,0,0,0", speed));
        var level = Level("0,0,0,0", string.Concat(Enumerable.Repeat(decoration, 5000)) + speed);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var actual = Floors(level);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(plain.ToArray(), actual.ToArray());
        // 只限制一个线程分配的托管字节，不测耗时。旧版为每个视觉事件构造多层 JToken，超过文本长度的 20 倍。
        Assert.True(bytes < 12L * level.Length, $"Allocated {bytes} bytes for {level.Length} characters");
    }

    [Fact]
    public void TimingReaderRespectsNamesAtTheEndOfObjectsAndSkipsNestedArrays()
    {
        var text = Level("0,0,0,0", """
            [{"floor":1,"eventType":"Pause","duration":9}],null,
            {"eventType":"MoveCamera","floor":1,"unknown":[{"floor":1,"eventType":"Twirl"}]},
            {"floor":1,"eventType":"Pause","duration":14,"active":false},
            {"duration":2, /* comment */ "floor":"2","eventType":"Pause"},
            {"floor":2,"eventType":"SetSpeed","eventType":"MoveTrack","beatsPerMinute":30}
            """);
        Assert.Equal(Floors(Level("0,0,0,0", """{"floor":2,"eventType":"Pause","duration":2}""")).ToArray(), Floors(text).ToArray());
    }

    [Fact]
    public void ToleratesCommentsAndTrailingCommas()
    {
        var level = """
            {
                // 注释
                "angleData": [0, 0, 0, ],
                "settings": { "bpm": 120, "countdownTicks": 1, /* 注释 */ },
                "actions": [ { "floor": 1, "eventType": "Pause", "duration": 1, }, ],
            }
            """;
        Assert.Equal(1.5, Floors(level)[2].Time, Eps);
    }

    /// <summary>端到端：LevelTiming → FloorHits.From → DifficultyEstimator.Estimate 能跑通，转角核对用得上。</summary>
    [Fact]
    public void EstimatesDifficulty()
    {
        // 200 BPM，200 块：直线和直角交替，夹一段变速、长按、中旋
        var angles = string.Join(", ", Enumerable.Range(0, 200).Select(i => i % 50 == 25 ? "999" : (i % 4 < 2 ? "0" : "90")));
        var level = $$"""
            {
                "angleData": [{{angles}}],
                "settings": { "version": 15, "bpm": 200, "countdownTicks": 4 },
                "actions": [
                    { "floor": 60, "eventType": "SetSpeed", "speedType": "Multiplier", "bpmMultiplier": 2 },
                    { "floor": 120, "eventType": "SetSpeed", "speedType": "Bpm", "beatsPerMinute": 200 },
                    { "floor": 150, "eventType": "Hold", "duration": 1 },
                ]
            }
            """;
        var times = LevelTiming.Read(level);
        Assert.NotNull(times);

        Assert.Equal(AngleSource.Exit, FloorHits.CheckAngles(times.Floors, times.Crotchet).Source);
        var hits = FloorHits.From(times.Floors, times.Crotchet);
        Assert.True(hits.Count > 150);
        var estimate = DifficultyEstimator.Estimate(hits);
        Assert.True(estimate.Tier > 0);
    }
}
