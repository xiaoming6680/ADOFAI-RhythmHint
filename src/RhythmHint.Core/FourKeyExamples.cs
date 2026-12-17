using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>用指页的五个乐句，逐句调用正式 4K 排键。按换手间隔等比缩放，演示时还原原速。</summary>
public static class FourKeyExamples
{
    public static List<PlannedNote>[] Plan(Settings settings)
    {
        var options = settings.ToFingering(4);
        var scale = options.ResetWindow / .130;
        TileHit Hit(int ms, int taps = 1, int hold = 0) => new(0, ms * scale / 1000, hold * scale / 1000, 180, taps);
        List<PlannedNote> Phrase(params TileHit[] hits)
        {
            for (var i = 0; i < hits.Length; i++) hits[i] = hits[i] with { TileIndex = i + 1 };
            return NotePlanner.Plan(hits, options);
        }

        return new[]
        {
            // 一、二、三音各成一句，让交替最短长度的三档有可比的落点。
            Phrase(Hit(0), Hit(240), Hit(340), Hit(580), Hit(680), Hit(780)),
            // 四下交替，紧接左右手各一组轮指。
            Phrase(Hit(0), Hit(100), Hit(200), Hit(300), Hit(400), Hit(450), Hit(500), Hit(550)),
            // 两组连续的三连音加末尾回拍。
            Phrase(Hit(0), Hit(42), Hit(84), Hit(168), Hit(210), Hit(252), Hit(336)),
            // 三次双押之间各插两个单音。
            Phrase(Hit(0, 2), Hit(86), Hit(172), Hit(258, 2), Hit(344), Hit(430), Hit(516, 2)),
            // 两个长按先后按下，穿插单音和快打，结束后再接双押。
            Phrase(Hit(0, hold: 260), Hit(100, hold: 340), Hit(330), Hit(450), Hit(500), Hit(600), Hit(700, 2)),
        };
    }
}
