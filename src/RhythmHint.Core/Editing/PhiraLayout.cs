using System;
using System.Linq;

namespace RhythmHint.Core;

/// <summary>轨道按手序列号索引，速度和高度按 RPE 判定线号索引。与网页 phira.js 同步。</summary>
public sealed class PhiraLayout
{
    public const int LineCount = 24;
    public double[] X = Array.Empty<double>();
    public int[] Lines = Array.Empty<int>();
    public double[] Y = Enumerable.Repeat(-300d, LineCount).ToArray();
    public double[] Speed = Enumerable.Repeat(10d, LineCount).ToArray();

    public static PhiraLayout Default(int keys) => new() { X = Positions(keys, 0), Lines = new int[keys] };

    public static double[] Positions(int keys, int preset)
    {
        if (preset == 0) return keys switch
        {
            4 => new[] { -319.74, -106.58, 106.58, 319.74 },
            6 => new[] { -390.79, -248.68, -106.58, 106.58, 248.68, 390.79 },
            8 => new[] { -532.89, -390.79, -248.68, -106.58, 106.58, 248.68, 390.79, 532.89 },
            _ => Positions(keys, 2),
        };
        if (preset == 1 && keys == 4) return new[] { -248.68, -106.58, 106.58, 248.68 };
        var step = (preset == 1 ? 960d : 1350d) / keys;
        return Enumerable.Range(0, keys).Select(i => Math.Round((i - (keys - 1) * .5) * step, 2, MidpointRounding.AwayFromZero)).ToArray();
    }

    public static int[] Assignments(int keys, int preset) => Enumerable.Range(0, keys)
        .Select(i => preset == 2 ? i : preset == 1 && i >= (keys + 1) / 2 ? 1 : 0).ToArray();

    public enum Error { None, Layout, Position, Line, Height, Speed }

    public (Error Error, int Index) Check(int keys)
    {
        if (X?.Length != keys || Lines?.Length != keys || Y?.Length != LineCount || Speed?.Length != LineCount)
            return (Error.Layout, 0);
        for (var i = 0; i < keys; i++)
        {
            if (!(Math.Abs(X[i]) <= 675)) return (Error.Position, i + 1);
            var line = Lines[i];
            if (line < 0 || line >= LineCount) return (Error.Line, i + 1);
            if (!(Math.Abs(Y[line]) <= 450)) return (Error.Height, line);
            if (!(Speed[line] > 0 && Speed[line] <= 9999)) return (Error.Speed, line);
        }
        return (Error.None, 0);
    }

    public static string? CoverExtension(byte[] data)
    {
        if (data.Length > 24 && data.Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return ".png";
        if (data.Length > 4 && data[0] == 255 && data[1] == 216 && data[2] == 255) return ".jpg";
        return null;
    }
}
