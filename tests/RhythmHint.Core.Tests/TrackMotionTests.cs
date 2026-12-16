using System.Diagnostics;
using Newtonsoft.Json.Linq;
using RhythmHint.Core;

namespace RhythmHint.Core.Tests;

/// <summary>
/// 轨道预览的动画（TrackMotion，移植自编辑器的 trackfx.js）：按关卡事件算每块砖每一刻的状态和星球位置。
/// 用例逐条照搬 src/RhythmHint.Editor/tests/trackfx.test.cjs。
/// </summary>
public class TrackMotionTests
{
    private const double Tile = TrackMotion.TileLength;

    // 10 块砖排成一条直线，每半秒一块；一拍 0.5 秒
    private static readonly TrackTile[] Path10 = Enumerable.Range(0, 10).Select(i => new TrackTile(i, i * Tile, 0, i * 0.5)).ToArray();

    private static double Spb(double t) => 0.5;

    internal static void Near(double want, double got, string? what = null) =>
        Assert.True(Math.Abs(got - want) < 1e-6, $"{what} {got} ≈ {want}");

    private static TrackMotion Motion(string fx, Func<double, double>? spbAt = null, IReadOnlyList<TrackTile>? path = null) =>
        new(path ?? Path10, JObject.Parse(fx), spbAt ?? Spb);

    [Fact]
    public void EaseEndsAtZeroAndOneAndKnownMidpoints()
    {
        foreach (var name in new[] { "Linear", "InSine", "OutQuad", "InOutCubic", "InExpo", "OutBack", "InElastic", "OutBounce", "InOutCirc", "Flash" })
        {
            Near(0, TrackMotion.Ease(name, 0), name);
            Near(1, TrackMotion.Ease(name, 1), name);
        }

        Near(0.5, TrackMotion.Ease("Linear", 0.5));
        Near(0.75, TrackMotion.Ease("OutQuad", 0.5));
        Near(0.25, TrackMotion.Ease("InQuad", 0.5));
        Near(0.3, TrackMotion.Ease("Unknown", 0.3), "不认识的按线性");
        Near(0.3, TrackMotion.Ease(null, 0.3), "没写的按线性");
        Near(1, TrackMotion.Ease("OutQuad", 7), "超出的先限进 0–1");
    }

    /// <summary>DOTween（EaseManager.Evaluate）的 Elastic 原式，照抄它的 time / duration 写法；默认振幅 1.70158、周期 0（= 时长的 0.3，InOut 0.45）。</summary>
    private static double DotweenElastic(string name, double time, double duration, double amp = 1.70158, double period = 0)
    {
        const double twoPi = 2 * Math.PI;
        double Shift(double p) => amp < 1 ? p / 4 : p / twoPi * Math.Asin(1 / amp);
        if (time == 0)
        {
            return 0;
        }

        if (name == "InOutElastic")
        {
            if ((time /= duration * 0.5) == 2)
            {
                return 1;
            }

            var p2 = period != 0 ? period : duration * (0.3 * 1.5);
            var s2 = Shift(p2);
            if (time < 1)
            {
                time -= 1;
                return -0.5 * (amp * Math.Pow(2, 10 * time) * Math.Sin((time * duration - s2) * twoPi / p2));
            }

            time -= 1;
            return amp * Math.Pow(2, -10 * time) * Math.Sin((time * duration - s2) * twoPi / p2) * 0.5 + 1;
        }

        if ((time /= duration) == 1)
        {
            return 1;
        }

        var p = period != 0 ? period : duration * 0.3;
        var s = Shift(p);
        if (name == "InElastic")
        {
            time -= 1;
            return -(amp * Math.Pow(2, 10 * time) * Math.Sin((time * duration - s) * twoPi / p));
        }

        return amp * Math.Pow(2, -10 * time) * Math.Sin((time * duration - s) * twoPi / p) + 1;
    }

    [Fact]
    public void ElasticUsesDotweenDefaultAmplitudeAndPeriod()
    {
        // Penner 原式振幅是 1，回弹小很多
        foreach (var name in new[] { "InElastic", "OutElastic", "InOutElastic" })
        {
            foreach (var u in new[] { 0.05, 0.1, 0.2, 0.33, 0.5, 0.61, 0.8, 0.95 })
            {
                Near(DotweenElastic(name, u * 2.5, 2.5), TrackMotion.Ease(name, u), $"{name}({u})"); // 时长随便取，结果只看进度
            }
        }

        Assert.True(TrackMotion.Ease("OutElastic", 0.1) > 1.8, "OutElastic 在 0.1 冲到 1.85 左右（Penner 只有 1.25）");
    }

    [Fact]
    public void RelativeTileResolvesThisTileStartEndAndClamps()
    {
        Assert.Equal(5, TrackMotion.ResolveTile(JArray.Parse("""[2, "ThisTile"]"""), 3, 9));
        Assert.Equal(4, TrackMotion.ResolveTile(JArray.Parse("""[4, "Start"]"""), 3, 9));
        Assert.Equal(8, TrackMotion.ResolveTile(JArray.Parse("""[-1, "End"]"""), 3, 9));
        Assert.Equal(9, TrackMotion.ResolveTile(JArray.Parse("""[20, "ThisTile"]"""), 3, 9));
        Assert.Null(TrackMotion.ResolveTile(null, 3, 9));
        Assert.Null(TrackMotion.ResolveTile(JValue.CreateNull(), 3, 9));
        Assert.Equal(1, TrackMotion.ResolveTile(JArray.Parse("""[-2.5, "ThisTile"]"""), 3, 9)); // 同 JS 的 Math.round：-0.5 进到 1，不是取偶
    }

    [Fact]
    public void MoveTrackEasesFromTriggerToTargetAndLeavesUnwrittenProperties()
    {
        var fx = Motion("""
            { "actions": [
              { "floor": 2, "eventType": "MoveTrack", "startTile": [0, "ThisTile"], "endTile": [2, "ThisTile"], "duration": 2,
                "positionOffset": [1, null], "opacity": 0, "ease": "Linear" }
            ] }
            """);
        Near(0, fx.State(3, 0.9).Dx, "触发前");
        Near(0.75, fx.State(3, 1.5).Dx, "一半");
        Near(1.5, fx.State(3, 2.5).Dx, "结束后（1 砖 = 1.5）");
        Near(0.5, fx.State(3, 1.5).Alpha);
        Near(0, fx.State(3, 2.5).Dy, "位置 y 写的是 null，不动");
        Near(0, fx.State(5, 2.5).Dx, "范围外的砖不动");
        Assert.Equal((4 * Tile + 1.5, 0.0), fx.TileAt(4, 3));
    }

    [Fact]
    public void LaterMoveTrackContinuesFromTheHalfwayValue()
    {
        var fx = Motion("""
            { "actions": [
              { "floor": 0, "eventType": "MoveTrack", "startTile": [3, "Start"], "endTile": [3, "Start"], "duration": 4, "positionOffset": [2, 0] },
              { "floor": 2, "eventType": "MoveTrack", "startTile": [3, "Start"], "endTile": [3, "Start"], "duration": 0, "positionOffset": [0, 0] }
            ] }
            """);
        Near(0.75, fx.State(3, 0.5).Dx, "第一个缓到四分之一");
        Near(0, fx.State(3, 1.0).Dx, "第二个时长 0：一下子回原位");
    }

    [Fact]
    public void MoveTrackGapScaleFormsRelativeRotationAndAngleOffset()
    {
        var fx = Motion("""
            { "actions": [
              { "floor": 4, "eventType": "PositionTrack", "rotation": 30 },
              { "floor": 1, "eventType": "MoveTrack", "startTile": [0, "ThisTile"], "endTile": [4, "ThisTile"], "gapLength": 1, "duration": 0, "scale": [200, 50] },
              { "floor": 1, "eventType": "MoveTrack", "startTile": [3, "ThisTile"], "endTile": [3, "ThisTile"], "duration": 0, "rotationOffset": 45, "scale": 300,
                "angleOffset": 90 }
            ] }
            """);
        Near(2, fx.State(1, 1).Sx);
        Near(0.5, fx.State(1, 1).Sy);
        Near(1, fx.State(2, 1).Sx, "隔一块：第 2 块不动");
        Near(2, fx.State(3, 1).Sx);
        Near(30, fx.State(4, 0.6).Rot, "PositionTrack 定的角度");
        Near(30, fx.State(4, 0.7).Rot, "延迟 90 度 = 半拍 = 0.25 秒：0.75 秒才触发");
        Near(75, fx.State(4, 0.8).Rot, "旋转 45 度相对原来的 30 度");
        Near(3, fx.State(4, 0.8).Sx);
    }

    [Fact]
    public void TilesAppearBeatsAheadAndDisappearBeatsBehind()
    {
        var fx = Motion("""
            { "settings": { "trackAnimation": "Fade", "beatsAhead": 2, "trackDisappearAnimation": "None" }, "actions": [
              { "floor": 6, "eventType": "AnimateTrack", "trackDisappearAnimation": "Fade", "beatsBehind": 0 }
            ] }
            """);
        // 第 5 块 2.5 秒到：提前 2 拍（1 秒）在 1.5 秒开始出现，动画半拍（0.25 秒）
        Assert.Equal(0, fx.Reveal(5, 1.4).Alpha);
        Assert.True(fx.Gone(5, 1.4));
        Assert.InRange(fx.Reveal(5, 1.6).Alpha, 1e-9, 1 - 1e-9);
        Assert.False(fx.Gone(5, 1.6));
        Assert.Equal(1, fx.Reveal(5, 2).Alpha);
        Assert.Equal(1, fx.Reveal(5, 10).Alpha); // 第 5 块还用关卡设置：不消失
        // 第 6 块起改成经过后马上淡出
        Assert.Equal(1, fx.Reveal(6, 3.0).Alpha);
        Assert.Equal(0, fx.Reveal(6, 3.5).Alpha);
        Assert.True(fx.Gone(6, 3.5));
    }

    [Fact]
    public void EventBeatsUseTileSpeedFromFxBeat()
    {
        // 不用节拍线的 BPM：传进去的 spbAt 是 99，用了就全错
        var fx = Motion("""
            { "beat": [[0, 0.5], [2, 0.25]], "actions": [
              { "floor": 6, "eventType": "MoveTrack", "startTile": [0, "ThisTile"], "endTile": [0, "ThisTile"], "duration": 2, "positionOffset": [2, 0] }
            ] }
            """, _ => 99);
        // 第 6 块在 3 秒，那时一拍 0.25 秒：2 拍 = 0.5 秒
        Near(1.5, fx.State(6, 3.25).Dx, "一半");
        Near(3, fx.State(6, 3.5).Dx, "结束");
        Assert.Equal(0.5, fx.SpbAt(1.9));
        Assert.Equal(0.25, fx.SpbAt(2 - 1e-7)); // 同 trackfx.js：差 1e-6 以内算已到
        Assert.Equal(99, Motion("""{ "beat": [[0, -1], "x"] }""", _ => 99).SpbAt(5)); // fx.beat 没有能用的项：用传进来的
    }

    [Fact]
    public void WithoutEventsTilesStayStillAndVisible()
    {
        var fx = new TrackMotion(Path10, null, Spb);
        Assert.Equal(TileMove.Still, fx.State(3, 5));
        Assert.Equal(new TileMove(0, 0, 0, 1, 1, 1), fx.State(3, 5));
        Assert.Equal(1, fx.Reveal(3, -100).Alpha);
        Assert.False(fx.Gone(3, -100));
        Assert.Equal(10, fx.Count);
    }

    [Fact]
    public void PlanetInterpolatesBetweenTilesAndFollowsMovedTiles()
    {
        // 谱面自带的镜头（MoveCamera）不用：TrackMotion 没有镜头，只给星球位置
        var fx = Motion("""
            { "actions": [
              { "floor": 0, "eventType": "MoveTrack", "startTile": [3, "Start"], "endTile": [3, "Start"], "duration": 0, "positionOffset": [0, 2] },
              { "floor": 0, "eventType": "MoveCamera", "duration": 0, "relativeTo": "Global", "position": [9, 9], "zoom": 300 }
            ] }
            """);
        var (x, y) = fx.PlayerAt(1.25); // 第 2 块（1.0 秒）和第 3 块（1.5 秒，被往上挪 3）中间
        Near(2.5 * Tile, x);
        Near(1.5, y);
    }

    // ---------- 重复事件（RepeatEvents）、条件事件（SetConditionalEvents） ----------

    private static JObject Hide(int floor, string tile, string? tag)
    {
        var a = new JObject
        {
            ["floor"] = floor,
            ["eventType"] = "MoveTrack",
            ["startTile"] = JArray.Parse(tile),
            ["endTile"] = JArray.Parse(tile),
            ["duration"] = 0,
            ["opacity"] = 0,
        };
        if (tag != null)
        {
            a["eventTag"] = tag;
        }

        return a;
    }

    private static JObject Show(int floor, string tile) => new()
    {
        ["floor"] = floor,
        ["eventType"] = "MoveTrack",
        ["startTile"] = JArray.Parse(tile),
        ["endTile"] = JArray.Parse(tile),
        ["duration"] = 0,
        ["opacity"] = 100,
    };

    private static TrackMotion With(Func<double, double> spbAt, string? beat, params JObject[] actions)
    {
        var fx = new JObject { ["actions"] = new JArray(actions) };
        if (beat != null)
        {
            fx["beat"] = JArray.Parse(beat);
        }

        return new TrackMotion(Path10, fx, spbAt);
    }

    [Fact]
    public void RepeatByFloorReplaysOnEachArrivalWithThisTileFollowing()
    {
        // 工坊 3386617648：身后的砖逐块藏起
        var fx = With(Spb, null,
            JObject.Parse("""
                { "floor": 2, "eventType": "RepeatEvents", "repeatType": "Floor", "repetitions": 1, "floorCount": 3, "interval": 1, "gapLength": 1,
                  "executeOnCurrentFloor": true, "tag": "1" }
                """),
            Hide(2, """[-1, "ThisTile"]""", "1"));
        // 第 k 块 k × 0.5 秒到：本砖（2）一次 + 往后 3 块（3、4、5）各一次，每次藏起身后那块
        foreach (var k in new[] { 2, 3, 4, 5 })
        {
            Near(1, fx.State(k - 1, k * 0.5 - 0.01).Alpha, $"第 {k - 1} 块藏起之前");
            Near(0, fx.State(k - 1, k * 0.5).Alpha, $"星球到第 {k} 块时藏起第 {k - 1} 块");
        }

        Near(1, fx.State(5, 10).Alpha, "只往后重放 floorCount 块");
    }

    [Fact]
    public void RepeatByFloorWithoutFollowingKeepsThisTileAndHonorsGapAndTags()
    {
        var fx = With(Spb, null,
            JObject.Parse("""{ "floor": 1, "eventType": "RepeatEvents", "repeatType": "Floor", "floorCount": 2, "gapLength": 2, "executeOnCurrentFloor": false, "tag": "a b" }"""),
            Hide(1, """[0, "ThisTile"]""", "x b"),
            Show(2, """[1, "Start"]"""),
            Show(4, """[1, "Start"]"""));
        // 本砖 1（0.5 秒）、隔两块的 3（1.5 秒）、5（2.5 秒）各藏一次第 1 块；中间第 2、4 块（1.0、2.0 秒）又显示出来
        foreach (var (t, alpha) in new[] { (0.5, 0.0), (1.0, 1.0), (1.5, 0.0), (2.0, 1.0), (2.5, 0.0), (3.5, 0.0) })
        {
            Near(alpha, fx.State(1, t).Alpha, $"@{t}");
        }

        Near(1, fx.State(3, 2).Alpha, "ThisTile 没跟着挪到第 3 块");
    }

    [Fact]
    public void RepeatByBeatFiresEveryIntervalAtThisTilesSpeed()
    {
        var fx = With(_ => 99, "[[0, 0.5], [2, 0.25]]",
            JObject.Parse("""
                { "floor": 4, "eventType": "RepeatEvents", "repeatType": "Beat", "repetitions": 2, "floorCount": 9, "interval": 3,
                  "executeOnCurrentFloor": true, "tag": "p" }
                """),
            Hide(4, """[0, "Start"]""", "p"),
            Show(5, """[0, "Start"]"""), // 2.5 秒
            Show(7, """[0, "Start"]""")); // 3.5 秒
        // 第 4 块在 2 秒，那时一拍 0.25 秒：2、2.75、3.5 秒各藏一次（同一时刻后写的「显示」排在重放后面）
        foreach (var (t, alpha) in new[] { (2.0, 0.0), (2.5, 1.0), (2.75, 0.0), (3.4, 0.0), (5.0, 1.0) })
        {
            Near(alpha, fx.State(0, t).Alpha, $"@{t}");
        }
    }

    [Fact]
    public void RepeatInOldLevelsDefaultsToByBeat()
    {
        // 老谱面没有 repeatType（按拍），也没写 floorCount 和 executeOnCurrentFloor
        var fx = With(Spb, null,
            JObject.Parse("""{ "floor": 0, "eventType": "RepeatEvents", "repetitions": 2, "interval": 2, "tag": "old" }"""),
            Hide(0, """[6, "Start"]""", "old"),
            Show(1, """[6, "Start"]"""),
            Show(3, """[6, "Start"]"""));
        foreach (var (t, alpha) in new[] { (0.0, 0.0), (0.5, 1.0), (1.0, 0.0), (1.5, 1.0), (2.0, 0.0) })
        {
            Near(alpha, fx.State(6, t).Alpha, $"@{t}");
        }
    }

    [Fact]
    public void RepeatOnlyAppliesToSameFloorMatchingTagsAndStopsAtTheLastTile()
    {
        var fx = With(Spb, null,
            JObject.Parse("""{ "floor": 7, "eventType": "RepeatEvents", "repeatType": "Floor", "floorCount": 50, "executeOnCurrentFloor": true, "tag": "t" }"""),
            Hide(7, """[0, "ThisTile"]""", "t"),
            Hide(6, """[0, "ThisTile"]""", "t"), // 别的砖上的：不重复
            Hide(7, """[-3, "ThisTile"]""", "other")); // 标签不对：不重复
        foreach (var i in new[] { 7, 8, 9 })
        {
            Near(0, fx.State(i, 5).Alpha, $"第 {i} 块");
        }

        Near(0, fx.State(6, 5).Alpha, "第 6 块上的事件照常触发一次，只藏第 6 块");
        Near(1, fx.State(5, 5).Alpha, "-3 的那个不跟着重放（第 5 块不受影响）");
        Near(0, fx.State(4, 5).Alpha, "它自己照常触发一次：藏第 4 块");
        Assert.Equal(3 + 1 + 1, fx.Firings.Count); // 按砖重放到最后一块为止
    }

    [Fact]
    public void ConditionalEventsFireOnlyWhenPerfectWouldTriggerThem()
    {
        // 只在失误、失败等判定时触发的不触发，完美时触发的按全程完美在本砖触发一次
        var fx = With(Spb, null,
            JObject.Parse("""{ "floor": 3, "eventType": "SetConditionalEvents", "perfectTag": "good", "hitTag": "NONE", "missTag": "bad", "lossTag": "lose both" }"""),
            Hide(3, """[0, "ThisTile"]""", "good"),
            Hide(3, """[1, "ThisTile"]""", "bad"),
            Hide(3, """[2, "ThisTile"]""", "lose"),
            Hide(3, """[3, "ThisTile"]""", "both good"),
            Hide(4, """[3, "ThisTile"]""", "bad")); // 条件事件在别的砖上：照常触发
        // 第 3 块在 1.5 秒，第 4 块在 2 秒
        Near(0, fx.State(3, 1.5).Alpha, "完美");
        Near(1, fx.State(4, 3).Alpha, "失误");
        Near(1, fx.State(5, 3).Alpha, "失败");
        Near(1, fx.State(6, 1.4).Alpha);
        Near(0, fx.State(6, 1.5).Alpha, "既有完美又有失败的标签：完美时会触发");
        Near(1, fx.State(7, 1.9).Alpha);
        Near(0, fx.State(7, 2).Alpha, "别的砖上的照常触发");
    }

    [Fact]
    public void NearMatchesFilteringEveryTileByFullState()
    {
        // 出现消失窗口、移动、缩放都算进去
        var rand = new Mulberry32(7);
        var near = new List<int>();
        var want = new List<int>();
        for (var round = 0; round < 30; round++)
        {
            var (tiles, level, end) = RandomLevel(rand);
            level["settings"] = new JObject
            {
                ["trackAnimation"] = new[] { "None", "Fade", "Assemble_Far", "Grow" }[round % 4],
                ["beatsAhead"] = 2,
                ["trackDisappearAnimation"] = new[] { "None", "Scatter_Far", "Fade" }[round % 3],
                ["beatsBehind"] = 1,
            };
            var fx = new TrackMotion(tiles, level, t => t > 3 ? 0.5 : 0.4);
            for (var t = -1.0; t <= end + 3; t += 0.37)
            {
                var cx = tiles[(int)(rand.Next() * tiles.Count)].X;
                var cy = rand.Next() * 6 - 3;
                double x0 = cx - 4, x1 = cx + 4, y0 = cy - 2.5, y1 = cy + 2.5, margin = 3;
                want.Clear();
                for (var i = 0; i < tiles.Count; i++)
                {
                    var st = fx.State(i, t);
                    var rv = fx.Reveal(i, t);
                    Assert.Equal(rv.Alpha <= 0, fx.Gone(i, t));
                    if (rv.Alpha <= 0)
                    {
                        continue;
                    }

                    var x = tiles[i].X + st.Dx + rv.Dx;
                    var y = tiles[i].Y + st.Dy + rv.Dy;
                    var m = margin * Math.Max(1, Math.Max(Math.Abs(st.Sx * rv.Scale), Math.Abs(st.Sy * rv.Scale)));
                    if (x >= x0 - m && x <= x1 + m && y >= y0 - m && y <= y1 + m)
                    {
                        want.Add(i);
                    }
                }

                fx.Near(t, x0, y0, x1, y1, margin, near);
                Assert.True(want.SequenceEqual(near), $"第 {round} 关 @{t}：{string.Join(",", near)} ≠ {string.Join(",", want)}");
            }
        }
    }

    [Fact]
    public void NearStaysFastAndAllocationFreeOnTwentyThousandMovingTiles()
    {
        // 2 万块砖、整条轨道都在动，每帧只给画面附近的砖算状态
        const int n = 20000;
        var big = Enumerable.Range(0, n).Select(i => new TrackTile(i, i * Tile, 0, i * 0.2)).ToArray();
        var actions = new JArray();
        for (var k = 0; k < 200; k++)
        {
            actions.Add(new JObject
            {
                ["floor"] = k * n / 200,
                ["eventType"] = "MoveTrack",
                ["startTile"] = JArray.Parse("""[0, "Start"]"""),
                ["endTile"] = JArray.Parse("""[0, "End"]"""),
                ["duration"] = 2,
                ["positionOffset"] = new JArray(0, k % 3),
                ["rotationOffset"] = k % 7,
                ["ease"] = "OutSine",
            });
        }

        actions.Add(JObject.Parse($$"""{ "floor": 0, "eventType": "RepeatEvents", "repeatType": "Floor", "floorCount": {{n}}, "executeOnCurrentFloor": true, "tag": "r" }"""));
        actions.Add(JObject.Parse("""
            { "floor": 0, "eventType": "MoveTrack", "startTile": [-2, "ThisTile"], "endTile": [-2, "ThisTile"], "duration": 1, "opacity": 0, "eventTag": "r" }
            """));
        var fx = new TrackMotion(big, new JObject
        {
            ["settings"] = JObject.Parse("""{ "trackAnimation": "Fade", "beatsAhead": 4, "trackDisappearAnimation": "None" }"""),
            ["actions"] = actions,
            ["beat"] = JArray.Parse("[[0, 0.4]]"),
        }, _ => 0.4);

        static double At(int k) => k * 0.2 + 0.05;
        var near = new List<int>(256);
        void Frame(int k) => fx.Near(At(k), k * Tile - 9, -5, k * Tile + 9, 5, 3, near);
        for (var k = 0; k < 50; k++)
        {
            Frame(k * 397); // 预热
        }

        var drawn = 0;
        for (var k = 0; k < 200; k++)
        {
            Frame(k * 97);
            drawn += near.Count;
        }

        Assert.True(drawn / 200.0 < 40, $"每帧留下 {drawn / 200.0} 块");

        // 快不快和逐块全量算位置比（同一台机器、同一时刻，不受测试并行跑满的影响；原来断言绝对的「每帧 4 毫秒内」，并行跑满时偶发超时）。
        // 两边各量 5 轮取最快的一轮，筛砖应不到全量的三分之一（本机平时快 10–20 倍；退化成逐块全量时约等于 1 倍）
        var all = 0.0;
        void Everything(int k)
        {
            var t = At(k);
            for (var i = 0; i < n; i++)
            {
                all += fx.TileAt(i, t).X;
            }
        }

        static double Fastest(Action<int> frame)
        {
            var best = double.MaxValue;
            for (var round = 0; round < 5; round++)
            {
                var watch = Stopwatch.StartNew();
                for (var k = 0; k < 20; k++)
                {
                    frame(k * 97);
                }

                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }

            return best;
        }

        Everything(0); // 预热
        var nearMs = Fastest(Frame);
        var allMs = Fastest(Everything);
        Assert.True(nearMs * 3 < allMs, $"筛砖 {nearMs:F2} ms，全量 {allMs:F2} ms（20 帧）{all:F0}");

        // 每帧调的方法不分配内存
        var sink = 0.0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var k = 0; k < 100; k++)
        {
            var t = At(k * 113);
            fx.Near(t, k * 113 * Tile - 9, -5, k * 113 * Tile + 9, 5, 3, near);
            foreach (var i in near)
            {
                var st = fx.State(i, t);
                var rv = fx.Reveal(i, t);
                var (x, y) = fx.TileAt(i, t);
                sink += st.Rot + rv.Alpha + x + y + (fx.Gone(i, t) ? 1 : 0);
            }

            var (px, py) = fx.PlayerAt(t);
            sink += px + py + fx.SpbAt(t);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.False(double.IsNaN(sink));

        // 重复事件展开成 2 万次：身后第 2 块逐块淡出
        Near(0, fx.State(10000, 10002 * 0.2 + 1).Alpha);
        Near(1, fx.State(10000, 10002 * 0.2 - 0.01).Alpha);
    }

    [Fact]
    public void PositionTrackStacksOnOneTileAndOthersKeepDefaults()
    {
        var fx = Motion("""
            { "actions": [
              { "floor": 3, "eventType": "PositionTrack", "rotation": 30 },
              { "floor": 3, "eventType": "PositionTrack", "scale": [200, null], "opacity": 50 },
              { "floor": 5, "eventType": "PositionTrack", "rotation": -15 }
            ] }
            """);
        Assert.Equal(new TileMove(0, 0, 30, 2, 1, 0.5), fx.State(3, 0));
        Assert.Equal(new TileMove(0, 0, -15, 1, 1, 1), fx.State(5, 0));
        Assert.Equal(TileMove.Still, fx.State(4, 0));
        Assert.Equal(TileMove.Still, fx.State(6, 0)); // C# 的底值是值类型，不存在 JS 那种共享对象被改坏的问题
    }

    // ---------- 和逐砖算法对照 ----------

    [Fact]
    public void SharedTweensMatchThePerTileAlgorithmOnRandomLevels()
    {
        // 合用缓动后结果和逐砖算法一样：随机关卡逐砖逐时刻对照
        var rand = new Mulberry32(20261119);
        static double SpbAt(double t) => t > 3 ? 0.5 : 0.4;
        for (var round = 0; round < 40; round++)
        {
            var (tiles, level, end) = RandomLevel(rand);
            var fx = new TrackMotion(tiles, level, SpbAt);
            var reference = new PerTileMotion(tiles, fx.Firings);

            // 对照的时刻：均匀撒一遍，再加上每段缓动的开始、结束和中间（同一时刻触发、时长 0 的边界都在这里）
            var times = new HashSet<double>();
            for (var t = -1.0; t <= end + 6; t += 0.13)
            {
                times.Add(t);
            }

            foreach (var w in reference.AllTweens())
            {
                times.Add(w.T0);
                times.Add(w.T1);
                times.Add((w.T0 + w.T1) / 2);
            }

            double worst = 0;
            var where = "";
            void Check(double a, double b, string what)
            {
                var d = Math.Abs(a - b);
                if (!(d <= worst))
                {
                    worst = d;
                    where = $"{what}：{a} ≠ {b}";
                }
            }

            foreach (var t in times)
            {
                for (var i = 0; i < tiles.Count; i++)
                {
                    var got = fx.State(i, t);
                    for (var p = 0; p < 6; p++)
                    {
                        Check(Prop(got, p), reference.Value(i, p, t), $"第 {i} 块属性 {p} @{t}");
                    }

                    var (x, y) = fx.TileAt(i, t);
                    var (rx, ry) = reference.TileAt(i, t);
                    Check(x, rx, $"第 {i} 块位置 x @{t}");
                    Check(y, ry, $"第 {i} 块位置 y @{t}");
                }

                var (px, py) = fx.PlayerAt(t);
                var (qx, qy) = reference.PlayerAt(t);
                Check(px, qx, $"星球 x @{t}");
                Check(py, qy, $"星球 y @{t}");
                Check(fx.State(-1, t).Dx, 0, "路径外的砖");
                Check(fx.State(tiles.Count, t).Alpha, 1, "路径外的砖");
            }

            Assert.True(worst <= 1e-9, $"第 {round} 关差了 {worst}（{where}）");
        }
    }

    private static double Prop(TileMove m, int p) => p switch { 0 => m.Dx, 1 => m.Dy, 2 => m.Rot, 3 => m.Sx, 4 => m.Sy, _ => m.Alpha };

    /// <summary>
    /// 参照实现：合用缓动以前（1.3.1）的逐砖算法，每块砖每个属性各存一份缓动列表。只在这里当对照，产品代码不用它。
    /// 和 trackfx.test.cjs 的 PerTileTrackFx 一样，事件的展开（重复、条件事件）两边共用：读 TrackMotion 展开好的 Firings。
    /// </summary>
    private sealed class PerTileMotion
    {
        private static readonly string[] Keys = { "dx", "dy", "rot", "sx", "sy", "alpha" };
        private readonly IReadOnlyList<TrackTile> _path;
        private readonly Dictionary<int, double[]> _base = new();
        private readonly Dictionary<(int Tile, int Prop), List<(double T0, double T1, double From, double To, string? Ease)>> _tweens = new();

        public PerTileMotion(IReadOnlyList<TrackTile> path, IReadOnlyList<TrackFiring> firings)
        {
            _path = path;
            var last = path.Count - 1;
            foreach (var f in firings.Where(f => (string?)f.Action["eventType"] == "PositionTrack"))
            {
                var b = BaseOf(f.Index);
                var a = f.Action;
                if (Num(a["rotation"]) is { } r)
                {
                    b[2] = r;
                }

                if (Num(a["scale"]) is { } s)
                {
                    b[3] = b[4] = s / 100;
                }
                else if (a["scale"] is JArray xy)
                {
                    if (Num(xy.Count > 0 ? xy[0] : null) is { } x)
                    {
                        b[3] = x / 100;
                    }

                    if (Num(xy.Count > 1 ? xy[1] : null) is { } y)
                    {
                        b[4] = y / 100;
                    }
                }

                if (Num(a["opacity"]) is { } o)
                {
                    b[5] = o / 100;
                }

                _base[f.Index] = b;
            }

            foreach (var (a, index, spb, t0) in firings.Where(f => (string?)f.Action["eventType"] == "MoveTrack").OrderBy(f => f.T0))
            {
                var s = TrackMotion.ResolveTile(a["startTile"], index, last) ?? index;
                var e = TrackMotion.ResolveTile(a["endTile"], index, last) ?? s;
                if (s > e)
                {
                    (s, e) = (e, s);
                }

                var gap = Num(a["gapLength"]) ?? 0;
                var step = (int)Math.Max(1, Math.Floor(gap + 0.5) + 1);
                var t1 = t0 + Math.Max(0, Num(a["duration"]) ?? 0) * spb;
                var targets = new List<(int, double)>();
                if (a["positionOffset"] is JArray po)
                {
                    if (Num(po.Count > 0 ? po[0] : null) is { } x)
                    {
                        targets.Add((0, x * Tile));
                    }

                    if (Num(po.Count > 1 ? po[1] : null) is { } y)
                    {
                        targets.Add((1, y * Tile));
                    }
                }

                var rotation = Num(a["rotationOffset"]);
                if (Num(a["scale"]) is { } both)
                {
                    targets.Add((3, both / 100));
                    targets.Add((4, both / 100));
                }
                else if (a["scale"] is JArray xy)
                {
                    if (Num(xy.Count > 0 ? xy[0] : null) is { } x)
                    {
                        targets.Add((3, x / 100));
                    }

                    if (Num(xy.Count > 1 ? xy[1] : null) is { } y)
                    {
                        targets.Add((4, y / 100));
                    }
                }

                if (Num(a["opacity"]) is { } opacity)
                {
                    targets.Add((5, opacity / 100));
                }

                var ease = a["ease"] is JValue { Type: JTokenType.String } name ? (string?)name : null;
                for (var i = s; i <= e; i += step)
                {
                    foreach (var (prop, to) in targets)
                    {
                        Push(i, prop, t0, t1, to, ease);
                    }

                    if (rotation is { } rot)
                    {
                        Push(i, 2, t0, t1, BaseOf(i)[2] + rot, ease);
                    }
                }
            }
        }

        public IEnumerable<(double T0, double T1, double From, double To, string? Ease)> AllTweens() => _tweens.Values.SelectMany(l => l);

        private double[] BaseOf(int i) => _base.TryGetValue(i, out var b) ? (double[])b.Clone() : new double[] { 0, 0, 0, 1, 1, 1 };

        private void Push(int i, int prop, double t0, double t1, double to, string? ease)
        {
            if (!_tweens.TryGetValue((i, prop), out var list))
            {
                _tweens[(i, prop)] = list = new();
            }

            list.Add((t0, t1, Value(i, prop, t0), to, ease));
        }

        public double Value(int i, int prop, double t)
        {
            if (!_tweens.TryGetValue((i, prop), out var list) || list.Count == 0 || list[0].T0 > t)
            {
                return BaseOf(i)[prop];
            }

            int lo = 0, hi = list.Count - 1;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) >> 1;
                if (list[mid].T0 <= t)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            var w = list[lo];
            return t >= w.T1 ? w.To : w.From + (w.To - w.From) * TrackMotion.Ease(w.Ease, (t - w.T0) / (w.T1 - w.T0));
        }

        public (double X, double Y) TileAt(int i, double t) => (_path[i].X + Value(i, 0, t), _path[i].Y + Value(i, 1, t));

        public (double X, double Y) PlayerAt(double t)
        {
            var last = _path.Count - 1;
            int lo = 0, hi = last;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) >> 1;
                if (_path[mid].Time <= t)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            var i = Math.Min(lo, Math.Max(0, last - 1));
            var j = Math.Min(i + 1, last);
            var a = TileAt(i, t);
            var b = TileAt(j, t);
            var span = _path[j].Time - _path[i].Time;
            var f = span > 0 ? Math.Max(0, Math.Min(1, (t - _path[i].Time) / span)) : 1;
            return (a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
        }

        private static double? Num(JToken? v) =>
            v is JValue { Type: JTokenType.Integer or JTokenType.Float } n && (double)n is var d && !double.IsNaN(d) && !double.IsInfinity(d) ? d : null;
    }

    /// <summary>固定种子的伪随机数（mulberry32，同 trackfx.test.cjs），每次跑出来一样。</summary>
    private sealed class Mulberry32(uint seed)
    {
        private uint _seed = seed;

        public double Next()
        {
            _seed += 0x6D2B79F5;
            var t = (_seed ^ (_seed >> 15)) * (1 | _seed);
            t = (t + ((t ^ (t >> 7)) * (61 | t))) ^ t;
            return (t ^ (t >> 14)) / 4294967296.0;
        }

        public int Int(int lo, int hi) => lo + (int)Math.Floor(Next() * (hi - lo + 1));

        public T Pick<T>(params T[] list) => list[Int(0, list.Length - 1)];

        public bool Chance(double p) => Next() < p;
    }

    /// <summary>随机一关：砖块、几块砖上扎堆的 MoveTrack（相同触发时刻、重叠、先后）和 PositionTrack，还有重复事件、条件事件。</summary>
    private static (List<TrackTile> Path, JObject Fx, double End) RandomLevel(Mulberry32 rand)
    {
        var n = rand.Int(2, 60);
        var time = 0.0;
        var path = new List<TrackTile>();
        for (var i = 0; i < n; i++)
        {
            path.Add(new TrackTile(i, i * Tile + rand.Int(-2, 2), rand.Int(-3, 3), time));
            time += rand.Pick(0, 0.1, 0.25, 0.5, 0.5, 1); // 0：中旋那种同一时刻的两块砖
        }

        var hot = Enumerable.Range(0, rand.Int(1, 5)).Select(_ => rand.Int(0, n - 1)).ToArray(); // 事件扎堆的几块砖
        int Floor() => rand.Chance(0.05) ? n + 3 : rand.Chance(0.7) ? rand.Pick(hot) : rand.Int(0, n - 1); // 偶尔是路径外的砖
        JToken? Ref() => rand.Chance(0.85) ? new JArray(rand.Int(-4, 6), rand.Pick("ThisTile", "Start", "End")) : null;
        JToken Scale() => rand.Chance(0.5)
            ? new JValue(rand.Pick(0, 50, 100, 250))
            : new JArray(new JValue(rand.Pick<int?>(null, 25, 100, 300)), new JValue(rand.Pick<int?>(null, 10, 150)));
        void Maybe(JObject a, string key, double p, Func<JToken?> make)
        {
            if (rand.Chance(p) && make() is { } value)
            {
                a[key] = value;
            }
        }

        var actions = new List<JObject>();
        for (var k = rand.Int(0, 8); k > 0; k--)
        {
            var a = new JObject { ["floor"] = Floor(), ["eventType"] = "PositionTrack", ["positionOffset"] = new JArray(1, 0) };
            Maybe(a, "rotation", 0.5, () => rand.Pick(-45, 0, 30, 90));
            Maybe(a, "scale", 0.4, Scale);
            Maybe(a, "opacity", 0.4, () => rand.Pick(0, 40, 100));
            actions.Add(a);
        }

        for (var k = rand.Int(0, 25); k > 0; k--)
        {
            var a = new JObject { ["floor"] = Floor(), ["eventType"] = "MoveTrack" };
            if (Ref() is { } start)
            {
                a["startTile"] = start;
            }

            if (Ref() is { } endTile)
            {
                a["endTile"] = endTile;
            }

            Maybe(a, "gapLength", 0.5, () => rand.Int(0, 3));
            if (rand.Pick<double?>(0, 0, 0.5, 1, 2, 4, null) is { } duration)
            {
                a["duration"] = duration;
            }

            Maybe(a, "angleOffset", 0.5, () => rand.Pick(-180, -90, -45, 0, 30, 90, 360));
            Maybe(a, "positionOffset", 0.6, () => new JArray(new JValue(rand.Pick<double?>(null, -1, 0, 0.5, 2)), new JValue(rand.Pick<int?>(null, -2, 0, 1))));
            Maybe(a, "rotationOffset", 0.4, () => rand.Pick(-90, -30, 15, 45, 180));
            Maybe(a, "scale", 0.4, Scale);
            Maybe(a, "opacity", 0.4, () => rand.Pick(0, 10, 50, 100, 120));
            if (rand.Pick<string?>("Linear", "OutSine", "InOutQuad", "OutBack", "InElastic", "OutBounce", "Flash", null) is { } ease)
            {
                a["ease"] = ease;
            }

            Maybe(a, "eventTag", 0.4, () => rand.Pick("r1", "r2", "r1 r2", "c", "x"));
            actions.Add(a);
        }

        // 重复事件、条件事件：两边共用同一套展开，对照的是展开以后的合用缓动
        for (var k = rand.Int(0, 3); k > 0; k--)
        {
            var a = new JObject
            {
                ["floor"] = rand.Pick(hot),
                ["eventType"] = "RepeatEvents",
                ["repetitions"] = rand.Int(0, 4),
                ["floorCount"] = rand.Int(0, 5),
                ["interval"] = rand.Pick(0.5, 1, 2, 0),
                ["executeOnCurrentFloor"] = rand.Chance(0.5),
                ["tag"] = rand.Pick("r1", "r2", "r1 r2"),
            };
            if (rand.Pick<string?>("Beat", "Floor", null) is { } type)
            {
                a["repeatType"] = type;
            }

            Maybe(a, "gapLength", 0.6, () => rand.Int(1, 3));
            actions.Add(a);
        }

        if (rand.Chance(0.3))
        {
            actions.Add(new JObject
            {
                ["floor"] = rand.Pick(hot),
                ["eventType"] = "SetConditionalEvents",
                ["perfectTag"] = rand.Pick("c", "NONE"),
                ["missTag"] = rand.Pick("c", "r1", "NONE"),
            });
        }

        actions.Add(new JObject { ["floor"] = Floor(), ["eventType"] = "AnimateTrack", ["trackAnimation"] = "Fade" });
        actions.Add(new JObject { ["floor"] = 0, ["eventType"] = "MoveCamera", ["duration"] = 1 });
        for (var k = actions.Count - 1; k > 0; k--) // 打乱：同一时刻的事件先后不定
        {
            var j = rand.Int(0, k);
            (actions[k], actions[j]) = (actions[j], actions[k]);
        }

        var fx = new JObject { ["actions"] = new JArray(actions) };
        if (rand.Chance(0.5))
        {
            fx["beat"] = new JArray(new JArray(0, 0.5), new JArray(time / 2, 0.25));
        }

        return (path, fx, time);
    }
}

/// <summary>建时间线要快：断言的是实际耗时，单独跑（见 <see cref="TimingTests"/>）。原来和别的测试并行，CPU 跑满时单独只要 0.1 秒的也会超过 0.3 秒。</summary>
[Collection(nameof(TimingTests))]
public class TrackMotionTimingTests
{
    [Fact]
    public void ManyWholeTrackMovesBuildQuicklyInLittleMemory()
    {
        // 特效多的谱：1 万块砖、300 个整轨移动事件，建时间线不卡、不占大内存
        const int n = 10000;
        var big = Enumerable.Range(0, n).Select(i => new TrackTile(i, i * TrackMotion.TileLength, 0, i * 0.2)).ToArray();
        var actions = new JArray();
        for (var k = 0; k < 300; k++)
        {
            actions.Add(new JObject
            {
                ["floor"] = k * n / 300,
                ["eventType"] = "MoveTrack",
                ["startTile"] = JArray.Parse("""[0, "Start"]"""),
                ["endTile"] = JArray.Parse("""[0, "End"]"""),
                ["duration"] = 1,
                ["positionOffset"] = new JArray(0, k % 2),
                ["opacity"] = k % 2 == 1 ? 100 : 60,
                ["ease"] = "OutSine",
            });
        }

        var level = new JObject { ["actions"] = actions, ["beat"] = JArray.Parse("[[0, 0.4]]") };
        var heap = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        var fx = new TrackMotion(big, level, _ => 0.4);
        var ms = watch.Elapsed.TotalMilliseconds;
        var mb = (GC.GetAllocatedBytesForCurrentThread() - heap) / 1048576.0;
        Assert.True(ms < 300, $"构建用了 {ms:F0} ms");
        Assert.True(mb < 100, $"构建分配了 {mb:F0} MB");

        // 第 150 个事件（第 5000 块，1000 秒）把 y 从 1.5 缓回 0、透明度缓到 60%，0.4 秒；整条轨道都跟着动
        foreach (var i in new[] { 0, 7, 5000, n - 1 })
        {
            TrackMotionTests.Near(1.5 * (1 - TrackMotion.Ease("OutSine", 0.75)), fx.State(i, 1000.3).Dy, $"第 {i} 块 y");
            TrackMotionTests.Near(1 - 0.4 * TrackMotion.Ease("OutSine", 0.75), fx.State(i, 1000.3).Alpha, $"第 {i} 块透明度");
        }

        // 每帧对所有砖取一次状态：二分查找，不随事件数变慢
        var frame = Stopwatch.StartNew();
        var sum = 0.0;
        for (var i = 0; i < n; i++)
        {
            sum += fx.State(i, 1000.3).Dy;
        }

        Assert.True(frame.Elapsed.TotalMilliseconds < 100, $"一帧取状态用了 {frame.Elapsed.TotalMilliseconds:F0} ms");
        Assert.False(double.IsNaN(sum));
    }
}
