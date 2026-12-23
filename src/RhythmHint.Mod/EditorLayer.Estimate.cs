using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 曲库顶部的「估算全部难度」（见 <see cref="LibraryEstimator"/>）：只在显示估算难度、还有没估算的关卡时出现；
/// 点了以后变成进度条「已估算 12 / 38」，右边一个叉可取消；算完后进度条淡出、按钮恢复。估算照常标「试验性」（列表里的难度图标本来就跟着估算难度开关）。
/// </summary>
internal sealed partial class EditorLayer
{
    private readonly LibraryEstimator _estimator = new();
    private readonly List<string> _unestimated = new();
    private IReadOnlyList<LibraryLevel>? _estimateLevels;
    private int _estimateRevision = -1;
    private readonly LibraryEstimator _refreshRating = new();
    private LibraryLevel? _ratingSelection;
    private float _ratingSince;
    private bool _ratingTried;
    private bool _ratingOnline;

    // 进度按钮在窄屏、文件夹多时会隐藏，结果要在 Update 收取。旧估算只在停留选曲后后台刷新一首。
    private void TickEstimates(LibraryLevel? level)
    {
        var online = Main.Settings.PreferTuf && Main.Settings.ShowDifficulty;
        if (level != _ratingSelection || online != _ratingOnline)
        {
            Main.Overlay?.Ratings.Select(null);
            _ratingOnline = online;
            _ratingSelection = level;
            _ratingSince = Now;
            _ratingTried = false;
        }
        if (_estimator.Running) _estimator.Poll(StoreEstimate, Now);
        if (_refreshRating.Running) _refreshRating.Poll(StoreEstimate, Now);
        if (level == null || _ratingTried || !Main.Settings.ShowDifficulty || !_library.StatsReady ||
            _estimator.Running || _refreshRating.Running || Now - _ratingSince < 0.75f) return;
        var stats = _library.StatsOf(level.Path);
        _ratingTried = true;
        if (stats.Current(level) && stats.NoHits != null) return;
        if (online)
        {
            // 当前关卡按游戏实际载入的砖核对。其他条目停留后才读谱，滑过列表不联网。
            if (_currentEntry != null && SamePath(level.Path, _currentEntry.Path)) return;
            if (stats.Current(level) && Main.Overlay?.Ratings.Known(stats.TufKey) == true) return;
        }
        else if (stats.Current(level) || (stats.Tier <= 0 && stats.NoHits == null)) return;
        _refreshRating.Start(new[] { level.Path }, selected: true);
    }

    private void StoreEstimate(string path, LevelStats stats, TufChart? chart)
    {
        // 计算期间换了谱面或游戏刚读到精确值，丢掉过期的后台结果。
        var level = _library.Find(path);
        if (level != null)
        {
            if (!stats.Current(level)) return;
            if (chart != null && _ratingOnline && level == _ratingSelection && (_currentEntry == null || !SamePath(path, _currentEntry.Path)))
                Main.Overlay?.Ratings.Select(chart);
            var previous = _library.StatsOf(path);
            if (previous.Current(level))
            {
                if (chart == null || stats.TufKey == previous.TufKey) return;
                stats = previous with { TufKey = stats.TufKey };
            }
        }
        _library.Remember(path, stats);
    }

    private void RememberRating(string path, LevelSnapshot snapshot)
    {
        // 原生编辑器的内存谱可能尚未保存，不能把它的评级挂到硬盘上的旧版本。
        if (ADOBase.isLevelEditor) return;
        var level = _library.Find(path);
        var hits = snapshot.Hits;
        var seconds = hits.Count > 0 ? System.Math.Round(hits[hits.Count - 1].Time, 1) : 0;
        _library.Remember(path, new LevelStats(snapshot.Estimate, seconds, hits.Count)
        {
            Rated = level != null && snapshot.Estimate > 0 ? new LevelFileStamp(level.Modified.Ticks, level.Size) : null,
            TufKey = snapshot.RatingChart?.ReadyKey,
        });
    }

    private void EstimateAll(Rect at)
    {
        if (!Main.Settings.ShowDifficulty)
        {
            return;
        }

        var cy = at.center.y;
        if (_estimator.Running || Now - _estimator.FinishedAt < 1.2f)
        {
            // 进度条：完成后停 0.8 秒再淡出
            var a = _estimator.Running ? 1 : 1 - Mathf.Clamp01((Now - _estimator.FinishedAt - 0.8f) / 0.4f);
            var saved = Alpha;
            Alpha = saved * a;
            var label = Lang.T("已估算 {0} / {1}", _estimator.Done, _estimator.Total);
            var lw = Measure(label, 13).x;
            var r = new Rect(at.x, cy - 18, 160 + lw + 60, 36);
            Fill(r, With(Color.white, 0.05f), 12);
            var bar = new Rect(r.x + 14, cy - 2, 140, 4);
            Fill(bar, With(Color.white, 0.1f), 2);
            var k = _estimator.Total > 0 ? (float)_estimator.Done / _estimator.Total : 1;
            var shown = Motion.Reduced ? k : Motion.Animate("ed:estbar", k, Motion.Feedback);
            Fill(new Rect(bar.x, bar.y, bar.width * shown, bar.height), Ok, 2);
            Label(new Rect(bar.xMax + 12, r.y, lw + 4, r.height), label, 13, Text2);
            if (_estimator.Running)
            {
                var x = new Rect(r.xMax - 34, cy - 12, 24, 24);
                var h = _ui.Hover("estx", x);
                Icon(x.center, 13, "close", Mix(Text3, Danger, h));
                _ui.KeyTip("estx", x, Lang.T("取消估算"));
                if (_ui.Click(x))
                {
                    _estimator.Cancel();
                }
            }

            Alpha = saved;
            return;
        }

        if (_estimateLevels != _library.Levels || _estimateRevision != _library.StatsRevision)
        {
            _estimateRevision = _library.StatsRevision;
            _estimateLevels = _library.Levels;
            _unestimated.Clear();
            foreach (var level in _estimateLevels)
            {
                if (!_library.StatsOf(level.Path).Current(level)) _unestimated.Add(level.Path);
            }
        }

        if (_unestimated.Count == 0)
        {
            return;
        }

        var text = Lang.T("估算全部难度");
        var w = Measure(text, 14).x + 52;
        var b = new Rect(at.x, cy - 20, w, 40);
        var hover = _ui.Hover("estall", b);
        var clicked = _ui.Click(b, out var pressed);
        var body = pressed ? new Rect(b.x, b.y + 1, b.width, b.height) : b;
        Fill(body, With(Color.white, 0.06f * hover), 12);
        Icon(new Vector2(body.x + 21, body.center.y), 16, "gauge", Mix(Text2, Text, hover));
        Label(new Rect(body.x + 38, body.y, w - 38, body.height), text, 14, Mix(Text2, Text, hover));
        _ui.KeyTip("estall", b, Lang.T("在后台估算 {0} 首尚未估算的关卡，可照常浏览和编辑", _unestimated.Count));
        if (clicked)
        {
            _estimator.Start(_unestimated);
        }
    }
}
