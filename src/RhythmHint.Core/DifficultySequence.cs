using System;
using System.Collections.Generic;
using System.Linq;

namespace RhythmHint.Core;

/// <summary>追加短时按键负荷、成串速度、节奏可预测性和音型重复度，顺序对应嵌入的模型。</summary>
internal static class DifficultySequence
{
    internal static readonly string[] Extra = {
        "span20_4", "span20_8", "span20_16", "span20_32",
        "load30_80", "load30_130", "load30_300", "load30_500",
        "cond_1", "cond_2", "cond_4", "reg_8", "same8_4", "same8_8", "change8_1",
        "width_25", "width_40", "order_40", "width_65",
        "read2q0_2", "read2q0_4", "read4q0_2", "read4q0_4"
    };

    public static double[]? Measure(double[] t, DifficultyFeatures original)
    {
        // 已按关卡音高换算、排好序。小于 20 个点不在校准范围内，沿用旧模型。
        if (t.Length < 20 || !Finite(t[0]) || !Finite(t[t.Length - 1]) ||
            !(t[t.Length - 1] > t[0]) || t[t.Length - 1] - t[0] >= 1099511627776.0)
        {
            return null;
        }

        var f = new List<double>(38);
        f.AddRange(original.Values);
        // 每个窗口只读自己写入的前 count 项。所有尺度复用本次估算的缓冲区，
        // 不为每个尺度重新分配整首谱大小的数组，也不跨谱保留大数组。
        var samples = new double[t.Length];
        var q = new int[t.Length];
        // 同样的总密度，短串爆发和长串持续的难度不同。
        foreach (int count in new[] { 4, 8, 16, 32 })
        {
            int k = Math.Min(t.Length - 1, count);
            for (int i = 0; i < t.Length - k; i++) samples[i] = k / (t[i + k] - t[i] + 0.03);
            f.Add(LogTop(samples, t.Length - k, 20));
        }
        foreach (int ms in new[] { 80, 130, 300, 500 })
        {
            for (int i = 0, j = 0; i < t.Length; i++)
            {
                while (j < t.Length && t[j] <= t[i] + ms / 1000.0) j++;
                samples[i] = j - i;
            }
            f.Add(LogTop(samples, t.Length, 30));
        }
        // H(ABCD)-H(ABC) 近似已知前三个间隔后，下一个间隔有多难猜。
        foreach (int k in new[] { 1, 2, 4, 8 })
        {
            int count = t.Length - k;
            for (int i = 0; i < count; i++) samples[i] = Math.Max(.001, (t[i + k] - t[i]) / k);
            Bins(samples, q, count, 4, .007);
            if (k < 8)
            {
                f.Add(Entropy(q, count, 4) - Entropy(q, count, 3));
                continue;
            }
            f.Add(Entropy(q, count, 2) - Entropy(q, count, 1));
            foreach (int lag in new[] { 4, 8 })
            {
                int same = 0;
                for (int j = lag; j < count; j++) if (q[j] == q[j - lag]) same++;
                f.Add((double)same / (count - lag));
            }
            double change = 0;
            for (int i = 8; i < count; i++)
                change += Math.Min(1, Math.Abs(Math.Log(samples[i] / samples[i - 8]))) / (samples[i] + samples[i - 8] + .035);
            f.Add(Math.Log(1 + change / (count - 8)));
        }
        // 三种成串间隔分别统计，避免只靠一个固定分界来区分伪多押和轮指。
        foreach (int ms in new[] { 25, 40, 65 })
        {
            int start = 0, count = 0;
            for (int j = 1; j < t.Length; j++)
            {
                if (t[j] - t[j - 1] < ms / 1000.0) continue;
                if (ms == 40) q[count] = Bin(t[j] - t[start], 4, .01);
                samples[count++] = j - start;
                start = j;
            }
            samples[count] = t.Length - start;
            f.Add(LogTop(samples, count + 1, 25));
            if (ms == 40)
            {
                var shapes = new HashSet<int>();
                for (int i = 0; i + 3 <= count; i++) shapes.Add(Word(q, i, 3));
                f.Add(Math.Log(1 + shapes.Count));
            }
        }
        var prefix = new double[t.Length];
        foreach (int resolution in new[] { 2, 4 })
        {
            for (int i = 0; i < t.Length - 1; i++) q[i] = Bin(t[i + 1] - t[i], resolution, .008);
            foreach (int size in new[] { 2, 4 }) f.Add(Novelty(t, q, size, prefix, samples));
        }
        if (f.Count != 15 + Extra.Length || !f.All(Finite)) return null;
        return f.ToArray();
    }

    private static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
    private static int Bin(double dt, int resolution, double min) =>
        (int)Math.Round(Math.Log(Math.Max(min, Math.Min(dt, 1))) / Math.Log(2) * resolution) + 32;

    private static void Bins(double[] dt, int[] q, int count, int resolution, double min)
    {
        for (int i = 0; i < count; i++) q[i] = Bin(dt[i], resolution, min);
    }

    private static int Word(int[] q, int start, int size)
    {
        int word = 0;
        for (int j = 0; j < size; j++) word = word * 64 + q[start + j];
        return word;
    }

    private static double Entropy(int[] q, int count, int size)
    {
        int words = count - size + 1;
        var counts = new Dictionary<int, int>();
        for (int i = 0; i < words; i++)
        {
            int word = Word(q, i, size);
            counts[word] = counts.TryGetValue(word, out int v) ? v + 1 : 1;
        }
        double h = 0;
        foreach (int n in counts.Values)
        {
            double p = (double)n / words;
            h -= p * Math.Log(p);
        }
        return h;
    }

    // 同一音型再次出现得越快，权重越小。首次出现或距上次至少五秒给满权重。
    private static double Novelty(double[] t, int[] q, int size, double[] prefix, double[] score)
    {
        var last = new Dictionary<int, double>();
        int count = t.Length - size; // t.Length - 1 个相邻间隔
        for (int i = 0; i < count; i++)
        {
            int word = Word(q, i, size);
            double dt = last.TryGetValue(word, out double before) ? t[i] - before : 5;
            prefix[i + 1] = prefix[i] + Math.Min(1, Math.Log(1 + 4 * dt) / Math.Log(21));
            last[word] = t[i];
        }
        for (int i = 0, j = 0; i < count; i++)
        {
            while (j < count && t[j] < t[i] + 4) j++;
            score[i] = (prefix[j] - prefix[i]) / 4;
        }
        return LogTop(score, count, 50);
    }

    private static double LogTop(double[] values, int count, int k)
    {
        // 只保留最大的 k 项，不把整首谱的窗口全部排序。k 最大为 50。
        int m = Math.Min(k, count);
        Array.Sort(values, 0, m);
        for (int i = m; i < count; i++)
        {
            var value = values[i];
            if (value <= values[0])
            {
                continue;
            }

            int j = 1;
            while (j < m && value > values[j])
            {
                values[j - 1] = values[j];
                j++;
            }

            values[j - 1] = value;
        }

        double sum = 0;
        for (int i = m - 1; i >= 0; i--)
        {
            sum += values[i];
        }

        return Math.Log(1 + sum / m);
    }
}
