using System;
using System.Collections.Generic;
using System.Linq;

namespace RhythmHint.Core;

/// <summary>老关卡的两种特殊处理：version &lt; 5 的 pathData 逐字母建砖；9–16 版关卡读文件时迁移 Pause、FreeRoam 的时长。</summary>
public static partial class LevelTiming
{
    /// <summary>老关卡 pathData 里算砖的字母（scrLevelMaker.InstantiateStringFloors）；别的字母是修饰，不算砖。</summary>
    private const string OldTileLetters = "UDLRQEZCthTFGByjHJMN!56789qWVYAxop";

    /// <summary>老关卡绝对方向字母的出角（弧度，上为 0、顺时针为正）；同 FloorHelper.PathIdToRadiansCommon，双精度。</summary>
    private static readonly Dictionary<char, double> OldExits = new()
    {
        ['R'] = Math.PI / 2.0,
        ['U'] = 0.0,
        ['L'] = 4.71238898038469,
        ['D'] = Math.PI,
        ['Q'] = 5.497787143782138,
        ['E'] = Math.PI / 4.0,
        ['Z'] = 3.9269908169872414,
        ['C'] = Math.PI * 3.0 / 4.0,
        ['T'] = Math.PI / 6.0,
        ['B'] = Math.PI * 5.0 / 6.0,
        ['F'] = 3.6651914291880923,
        ['G'] = 5.759586531581287,
        ['J'] = Math.PI / 3.0,
        ['M'] = Math.PI * 2.0 / 3.0,
        ['N'] = 4.1887902047863905,
        ['H'] = 5.235987755982989,
        ['p'] = Math.PI * 5.0 / 12.0,
        ['o'] = Math.PI / 12.0,
        ['q'] = 6.021385919380437,
        ['W'] = 4.974188368183839,
        ['x'] = 4.4505895925855405,
        ['V'] = 3.4033920413889427,
        ['Y'] = Math.PI * 11.0 / 12.0,
        ['A'] = 1.8325957145940461,
    };

    /// <summary>
    /// 老关卡相对字母：在入角上加多少弧度（FloorHelper.PathIdToRadians）。t、y 的单精度 π / 3 照抄；
    /// 老关卡建砖时旋转方向恒为顺时针（InstantiateStringFloors 里改方向的分支永远走不到），所以 t 加、y 减。
    /// </summary>
    private static readonly Dictionary<char, double> OldDeltas = new()
    {
        ['t'] = (float)Math.PI / 3f,
        ['h'] = 2.094395160675049,
        ['y'] = -((float)Math.PI / 3f),
        ['j'] = -2.094395160675049,
        ['5'] = 1.8849555253982544,
        ['6'] = -1.8849555253982544,
        ['7'] = 2.243994951248169,
        ['8'] = -2.243994951248169,
        ['9'] = 3.665191411972046,
    };

    /// <summary>
    /// scrLevelMaker.InstantiateStringFloors：老关卡逐字母取出角，相对字母按入角加减（scrMisc.incrementAngle，按单精度 2π 取模），
    /// 中旋的出角是单精度的入角。迁移用的逐字符方向同 LevelData.Decode：FloorHelper.TryGetPathInDegrees，认不出的字母得 0。
    /// </summary>
    private static Path BuildOld(string pathData)
    {
        var tiles = new List<Tile> { new() { Entry = BuildEntry } };
        var angles = new List<double>();
        foreach (var c in pathData)
        {
            if (OldTileLetters.IndexOf(c) < 0)
            {
                continue;
            }

            var current = tiles[tiles.Count - 1];
            current.MidSpin = c == '!';
            current.Exit = current.MidSpin ? (float)current.Entry
                : OldExits.TryGetValue(c, out var absolute) ? absolute
                : Mod(current.Entry + OldDeltas[c], FloatTau);
            tiles.Add(new Tile { Entry = (current.Exit + FloatPi) % FloatTau });
            angles.Add(current.MidSpin ? 999 : Mod(90 - (current.Exit * 180 / Math.PI), 360));
        }

        Close(tiles);
        var migration = pathData.Select(c => PathDegrees.TryGetValue(c, out var degrees) ? degrees : 0f).ToArray();
        return new Path(tiles, angles, migration);
    }

    /// <summary>LevelData.Decode 里迁移用的精简砖块（MinimizedFloorData）。</summary>
    private sealed class MinimizedFloor
    {
        public double Entry;
        public double Exit;
        public bool Ccw;
        public bool MidSpin;
        public bool Turnaround;
        public int Planets = 2;
        public int Hold = -1;
    }

    /// <summary>
    /// LevelData.Decode：9–16 版关卡读文件时改一次 Pause、FreeRoam 的 duration（直接改事件，后面照常分到砖上）。
    /// 先按文件里的方向和 Twirl、MultiPlanet、Hold 建一份精简砖块，照 CalculateSingleFloorAngleLength 判定掉头砖（turnaround）；
    /// 事件的砖号减一才是它起作用的那块（游戏原样如此，第 0 块上的这三种事件不算），长按一旦出现就沿用到后面每一块。
    /// - Pause：9 版掉头砖加一拍；10–16 版「掉头」和「按单精度算转角正好差 2π」只成立一个时，掉头砖减一拍、另一种加一拍，不小于 0。
    /// - FreeRoam：duration 的小数部分挪到同一块砖的第一个 Pause 上（没有就在事件最后补一个），自己取整。
    /// 遍历顺序同文件里的事件顺序（"active": false 的也算），同一块砖的 Pause 可能先迁移再加上小数，也可能反过来，照抄。
    /// </summary>
    private static void MigrateLegacyDurations(List<TimingEvent> events, float[] angles, int version)
    {
        if (!events.Exists(e => e.Kind is "Pause" or "FreeRoam")) return;
        var count = angles.Length;
        var pauses = new Dictionary<int, TimingEvent>();
        var twirls = new HashSet<int>();
        var planets = new Dictionary<int, int>();
        var holds = new Dictionary<int, int>();
        foreach (var e in events)
        {
            var at = e.Floor - 1;
            switch (e.Kind)
            {
                case "Pause":
                    if (!pauses.ContainsKey(e.Floor)) pauses.Add(e.Floor, e);
                    break;
                case "Twirl":
                    if (!twirls.Add(at))
                    {
                        twirls.Remove(at);
                    }

                    break;
                case "MultiPlanet" when e.Planets.HasValue:
                    planets[at] = e.Planets.Value;
                    break;
                case "Hold":
                    holds[at] = count > at ? (int)e.DurationOrZero : -1;
                    break;
            }
        }

        var floors = new List<MinimizedFloor>(count + 1) { new() { Entry = BuildEntry } };
        var current = floors[0];
        var ccw = false;
        var planetCount = 2;
        var holdLength = -1;
        for (var i = 0; i < count; i++)
        {
            var angle = angles[i];
            current.Exit = angle != 999f ? ExitOf(angle) : (float)current.Entry;
            ccw ^= twirls.Contains(i);
            planetCount = planets.TryGetValue(i, out var p) ? p : planetCount;
            holdLength = holds.TryGetValue(i, out var h) ? h : holdLength;
            var next = new MinimizedFloor
            {
                Entry = (current.Exit + FloatPi) % FloatTau,
                Ccw = ccw,
                Planets = planetCount,
                Hold = holdLength,
            };
            current.MidSpin |= angle == 999f;
            floors.Add(next);
            current = next;
        }

        for (var j = 0; j < floors.Count; j++)
        {
            var floor = floors[j];
            double sign = floor.Ccw ? -1 : 1;
            var shift = floor.MidSpin ? 0 : InverseAnglePerBeat(floor.Planets) * sign;
            if (floors[Math.Max(0, j - 1)].MidSpin && floor.Planets > 2)
            {
                shift -= (FloatTau + InverseAnglePerBeat(floor.Planets)) * sign;
            }

            var moved = Math.Abs(GetAngleMoved(floor.Entry + shift, floor.Exit + (floor.MidSpin ? shift : 0), !floor.Ccw));
            floor.Turnaround = !floor.MidSpin && (moved <= 1E-06 || moved >= 6.283184482025146);
        }

        var added = new List<TimingEvent>();
        foreach (var e in events)
        {
            var index = e.Floor;
            switch (e.Kind)
            {
                case "Pause" when !double.IsNaN(e.Duration):
                    var pause = (float)e.Duration;
                    var floor = floors[index];
                    if (version == 9)
                    {
                        if (floor.Turnaround)
                        {
                            e.Duration = pause + 1f;
                        }

                        break;
                    }

                    var fullTurn = Math.Abs(GetAngleMoved(floor.Entry, floor.Exit, !floor.Ccw) - FloatTau) < 0.0001;
                    if (floor.Turnaround ^ fullTurn)
                    {
                        e.Duration = Math.Max(0f, pause + (floor.Turnaround ? -1f : 1f));
                    }

                    break;
                case "FreeRoam" when !double.IsNaN(e.Duration):
                    var duration = (float)e.Duration;
                    var fraction = duration % 1f;
                    if (fraction != 0f)
                    {
                        // 只查原事件里最早的 Pause，不把后补的事件混进去。
                        if (!pauses.TryGetValue(index, out var existing))
                        {
                            added.Add(new TimingEvent
                            {
                                Floor = index,
                                Kind = "Pause",
                                Duration = fraction,
                                Active = e.Active,
                            });
                        }
                        else if (!double.IsNaN(existing.Duration))
                        {
                            existing.Duration = (float)existing.Duration + fraction;
                        }
                    }

                    e.Duration = Math.Max(0, (int)Math.Round(duration - fraction));
                    break;
            }
        }

        events.AddRange(added);
    }
}
