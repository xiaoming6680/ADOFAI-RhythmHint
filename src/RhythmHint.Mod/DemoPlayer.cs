using System;
using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;

namespace RhythmHint;

/// <summary>
/// 设置页的演示：循环播放一段内置节奏，所有设置改了立刻能看到效果。
/// <list type="bullet">
/// <item>主菜单 / 选关界面有音乐时，演示跟着菜单音乐的拍子走（用游戏自己的歌曲进度和 BPM），
/// 音符落到判定线时应正好踩在拍子上，可以直接检查校准</item>
/// <item>没有音乐时用内置 160 BPM，仅播放画面</item>
/// </list>
/// </summary>
internal sealed class DemoPlayer
{
    private const int Loops = 3;
    private const double FallbackBpm = 160;

    private readonly SmoothSongClock _smooth = new();
    private DemoChart _demo = DemoChart.Build(FallbackBpm);
    private double[] _tileTimes = Array.Empty<double>();
    private double _builtBpm = double.NaN; // 演示谱按哪个 BPM（取到 0.001）和哪组排键设置排的，两样都没变就不重排
    private string _builtKey = string.Empty;
    private int _builtKeys;
    private FingeringStyle? _builtStyle;
    private List<TileHit> _tiles = new();
    private List<BeatLine> _beats = new();
    private int _tier;
    private bool _running;
    private List<PlannedNote>? _builtNotes;
    private bool _followingMusic;
    private double _startDsp;

    /// <summary>当前是否跟着主菜单音乐（日志和状态显示用）。</summary>
    public Message Mode => _followingMusic
        ? Lang.M("跟随菜单音乐，{0:0.#} BPM", 60 / _demo.SecondsPerBeat)
        : Lang.M("内置节拍，{0:0} BPM", FallbackBpm);

    /// <summary><see cref="Mode"/> 取决于这两样：每帧比它们，变了才拼 Mode（见 Overlay.ReportScreen）。</summary>
    public bool FollowingMusic => _followingMusic;

    public double SecondsPerBeat => _demo.SecondsPerBeat;

    /// <param name="sampleJudgments">出示例判定（设置窗口在外观页时）。</param>
    public void Tick(OverlayFrame frame, Settings settings, bool sampleJudgments)
    {
        var music = TryMenuMusic(out var songPos, out var bpm, out var pitch);
        if (!_running || music != _followingMusic)
        {
            _running = true;
            _followingMusic = music;
            _startDsp = AudioSettings.dspTime + 0.1;
            if (ReferenceEquals(_builtNotes, frame.Notes))
            {
                // 同一菜单再次打开 F8，保留预热过的排键和长按下标。切换过关卡则必须重新装入。
                frame.Rewind();
                frame.Caption = Caption(music, music ? bpm : FallbackBpm);
            }
        }

        var tempo = music ? bpm : FallbackBpm;
        var notes = PrepareNotes(settings, tempo);
        if (!ReferenceEquals(notes, frame.Notes))
        {
            frame.Load(notes, _tiles, _beats, _demo.LoopSeconds * Loops, _builtKeys);
            frame.DemoTier = _tier;
            frame.Bpm = (float)tempo;
            frame.Caption = Caption(music, tempo);
        }

        // 菜单音乐的进度和音频时钟都是隔一段才动一下，画面用摊平后的时间（见 SmoothSongClock）
        double songNow;
        if (music)
        {
            songNow = _smooth.Advance(songPos, Time.unscaledTimeAsDouble, pitch, running: true);
        }
        else
        {
            // 无菜单音乐时只借用音频时钟计时。滑块重排和音符过线都不产生声音。
            var audioNow = AudioSettings.dspTime - _startDsp;
            songNow = _smooth.Advance(audioNow, Time.unscaledTimeAsDouble, 1, running: true);
        }

        // 永远显示三份演示里的中间一份，前后都有音符，循环无缝；第 0 拍对齐歌曲的第 0 拍
        var loop = _demo.LoopSeconds;
        var shown = loop + (((songNow % loop) + loop) % loop);
        frame.Now = shown + (settings.VisualOffsetMs / 1000.0);
        frame.EndTime = shown + loop;
        frame.TrackHits(CountReached(frame.Now));
        frame.RealBpm = (float)RealBpm.At(frame.Notes, frame.NextNote, music ? pitch : 1);
        if (sampleJudgments)
        {
            AddSampleJudgments(frame, settings);
        }
    }

    /// <summary>演示里每块砖都按得准，判定是编出来的（<see cref="JudgmentRules.DemoAt"/>），只为让玩家看到判定提示的样子。</summary>
    private static void AddSampleJudgments(OverlayFrame frame, Settings settings)
    {
        foreach (var note in frame.Passed)
        {
            var judgment = JudgmentRules.DemoAt(note.TileIndex);
            if (GameJudgments.Shows(judgment, settings))
            {
                frame.Judgments.Add(note.Lanes.Keys, judgment, Time.unscaledTime, GameJudgments.MinGap(frame.Keys));
            }
        }
    }

    public void Stop() => _running = false;

    /// <summary>主菜单 / 选关界面正在放音乐时，读游戏的歌曲进度和 BPM。</summary>
    private static bool TryMenuMusic(out double songPosition, out double bpm, out double pitch)
    {
        songPosition = 0;
        bpm = 0;
        pitch = 1;
        var conductor = ADOBase.conductor;
        // BPM 不是正的有限数（不该发生）时用内置节拍
        if (conductor == null || conductor.song == null || !conductor.song.isPlaying || !(conductor.bpm > 0) || float.IsInfinity(conductor.bpm))
        {
            return false;
        }

        songPosition = conductor.songposition_minusi;
        bpm = conductor.bpm;
        pitch = conductor.song.pitch;
        return true;
    }

    /// <summary>
    /// 自动选键数时演示按几键播（设置窗口「键数」那一组里点的预览，默认 4K）；手动选的时候按选的键数。不存进设置文件。
    /// </summary>
    public static int PreviewKeys { get; set; } = 4;

    /// <summary>演示按几键播。</summary>
    public static int DemoKeys(Settings settings) => settings.AutoKeyCount ? PreviewKeys : KeyCountChooser.Manual(settings.KeyCount).Keys;

    /// <summary>离屏预画可能早于菜单音乐，等音乐就绪再准备相应的谱。不提前启动时钟或替换当前画面。</summary>
    public bool PrepareMenu(Settings settings)
    {
        if (!TryMenuMusic(out _, out var bpm, out _)) return false;
        PrepareNotes(settings, bpm);
        return true;
    }

    /// <summary>BPM、排键参数或键数变了就重排演示谱，改完立刻能看到新键位。</summary>
    private List<PlannedNote> PrepareNotes(Settings settings, double bpm)
    {
        // 每帧调用：先比 BPM 和排键设置的指纹（设置没变时是同一个字符串），都没变就不重排，也不拼字符串
        var rounded = Math.Round(bpm, 3, MidpointRounding.AwayFromZero);
        var key = settings.FingeringKey;
        var keys = DemoKeys(settings);
        if (!rounded.Equals(_builtBpm) || keys != _builtKeys || _builtStyle != settings.ClassicStyle)
        {
            // 拖换手间隔时仍要逐格演示，但这段谱本身、拍线和难度都没变。
            _builtNotes = null;
            _builtBpm = double.NaN;
            _demo = DemoChart.BuildForSettings(bpm, keys, settings.ClassicStyle);
            _tiles = DemoChart.Repeat(_demo, Loops);
            _tileTimes = new double[_tiles.Count];
            for (var i = 0; i < _tiles.Count; i++) _tileTimes[i] = _tiles[i].Time;
            _beats = BeatGrid.Build(new[] { (0.0, _demo.SecondsPerBeat) }, 0, _demo.LoopSeconds * Loops);
            _tier = DifficultyEstimator.Estimate(_tiles).Tier;
            _builtBpm = rounded;
            _builtKeys = keys;
            _builtStyle = settings.ClassicStyle;
        }

        if (_builtNotes == null || key != _builtKey)
        {
            _builtNotes = PlanDemo(_demo, _tiles, _beats, settings, keys);
            _builtKey = key;
        }

        return _builtNotes;
    }

    /// <summary>按现在的排法排演示谱（设置窗口、引导动画共用）。旧排法参考演示的拍线，时间分组开了强弱拍时参考演示的转角。</summary>
    internal static List<PlannedNote> PlanDemo(DemoChart demo, List<TileHit> tiles, List<BeatLine> beats, Settings settings, int keys)
    {
        var options = settings.ToFingering(keys, demo.SecondsPerBeat);
        if (options.Classic != null)
        {
            return ClassicPlans.Plan(tiles, options, new Core.Classic.FingeringRhythm(0, new[] { (0.0, demo.SecondsPerBeat) }, Beats: beats));
        }

        return NotePlanner.Plan(tiles, options, keys == Lanes.Count && options.Accent != AccentStrength.Off ? demo.PreviewRhythm(tiles) : null);
    }

    internal static Message Caption(bool following, double bpm) => following
        ? Lang.M("正在播放演示，跟随当前音乐（{0:0.#} BPM）。每轮前 4 拍逐拍出现音符，音符到达判定线时应与节拍一致，如有偏差，请调整「画面偏移」。", bpm)
        : Lang.M("正在播放 {0:0} BPM 的静音演示。", bpm);

    /// <summary>已经到达判定线的砖块数（演示里每块砖都「准时被按到」）。</summary>
    private int CountReached(double now)
    {
        var i = Array.BinarySearch(_tileTimes, now);
        return i >= 0 ? i + 1 : ~i;
    }
}
