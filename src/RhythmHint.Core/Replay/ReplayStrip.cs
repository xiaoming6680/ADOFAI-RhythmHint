using System;
using System.Collections.Generic;
using System.Linq;

namespace RhythmHint.Core;

/// <summary>
/// 一次游玩的尝试条：每一次尝试一段，按实际打了多久分宽度，短的也有最小宽度（看得见、点得到）。
/// 回放库的详情和回放控制栏共用；单位由调用方定。
/// </summary>
public sealed class ReplayStrip
{
    private readonly float[] _x;
    private readonly float[] _width;
    private readonly float _gap;

    /// <param name="width">整条多宽。</param>
    /// <param name="gap">两段之间空多少；次数多、放不下时自动变小。</param>
    /// <param name="min">一段最少多宽；次数多、放不下时自动变小。</param>
    public ReplayStrip(ReplaySession session, float width, float gap, float min)
    {
        Session = session;
        Width = width;
        var count = session.Attempts.Count;
        _x = new float[count];
        _width = new float[count];
        width = Math.Max(0, width);
        _gap = count > 1 ? Math.Min(gap, width * 0.25f / count) : 0;
        var room = width - (_gap * (count - 1));
        min = Math.Min(min, room / count);
        var spare = room - (min * count);
        var total = session.Attempts.Sum(a => a.PlaySeconds);
        var x = 0f;
        for (var i = 0; i < count; i++)
        {
            _x[i] = x;
            _width[i] = min + (float)(spare * (total > 0 ? session.Attempts[i].PlaySeconds / total : 1.0 / count));
            x += _width[i] + _gap;
        }
    }

    public ReplaySession Session { get; }

    public float Width { get; }

    /// <summary>第 index 段的左边（从整条的左边算）和宽度。</summary>
    public (float X, float Width) this[int index] => (_x[index], _width[index]);

    /// <summary>x 处是第几段（段与段之间的空隙算离得近的那段）；在整条以外时为 -1。</summary>
    public int At(float x)
    {
        if (x < 0 || x > Width)
        {
            return -1;
        }

        int low = 0, high = _x.Length - 1;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (x < _x[middle] + _width[middle] + (_gap / 2))
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }
}
