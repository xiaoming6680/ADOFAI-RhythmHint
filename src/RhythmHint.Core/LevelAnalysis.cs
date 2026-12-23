using System;
using System.Collections.Generic;

namespace RhythmHint.Core;

/// <summary>
/// 最近一张谱的纯计算。传入刚从游戏复制的值列表，交给这里后不再改动。
/// 预排与正式读取可以共用同一份计算；换排法不影响拍线、轨形和谱面指纹。
/// </summary>
public sealed class LevelAnalysis
{
    private readonly List<PathPoint> _rawPath;
    private readonly Lazy<PathAngles.Result> _path;
    private readonly Lazy<BeatMap> _grid;
    private readonly Lazy<string> _chart;
    private readonly DifficultyCache _difficulty = new();

    public LevelAnalysis(List<TileHit> hits, List<PathPoint> rawPath, ChartTempo tempo)
    {
        Hits = hits;
        _rawPath = rawPath;
        Tempo = tempo;
        _path = new Lazy<PathAngles.Result>(() => PathAngles.Normalize(rawPath));
        _grid = new Lazy<BeatMap>(() => BeatGrid.Infer(hits, tempo.Speeds, tempo.Crotchet, tempo.Start, End));
        _chart = new Lazy<string>(() => CustomFingering.ChartPrint(hits));
    }

    public List<TileHit> Hits { get; }
    public ChartTempo Tempo { get; }
    public PathAngles.Result Path => _path.Value;
    public BeatMap Grid => _grid.Value;
    public string Chart => _chart.Value;
    public double End => (Hits.Count == 0 ? 0 : Hits[Hits.Count - 1].Time) + 2;

    public DifficultyEstimate Estimate(double rate)
    {
        // 刚开始预排就换了设置时，两个任务可能共用同一张谱。难度只和砖块、原始音高有关。
        lock (_difficulty) return _difficulty.Estimate(Hits, rate);
    }

    /// <summary>不同谱、相同首尾的原地改谱都可能命中游戏的快速指纹。真正取用前逐项复核，包括旧排法要用的变速点。</summary>
    public bool Matches(List<TileHit> hits, List<PathPoint> rawPath, ChartTempo tempo)
    {
        if (Hits.Count != hits.Count || _rawPath.Count != rawPath.Count ||
            !Tempo.Start.Equals(tempo.Start) || !Tempo.Crotchet.Equals(tempo.Crotchet) ||
            Tempo.Speeds.Count != tempo.Speeds.Count) return false;
        for (var i = 0; i < tempo.Speeds.Count; i++)
            if (!Tempo.Speeds[i].Equals(tempo.Speeds[i])) return false;
        if (!ReferenceEquals(Hits, hits))
            for (var i = 0; i < hits.Count; i++)
                if (Hits[i] != hits[i]) return false;
        for (var i = 0; i < rawPath.Count; i++)
            if (_rawPath[i] != rawPath[i]) return false;
        return true;
    }
}
