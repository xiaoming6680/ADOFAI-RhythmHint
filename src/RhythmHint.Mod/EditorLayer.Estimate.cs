using System.Collections.Generic;
using RhythmHint.Core;
using UnityEngine;
using static RhythmHint.WindowSkin;

namespace RhythmHint;

/// <summary>
/// 启动时自动更新曲库难度。显示开关只控制界面。游玩和当前选曲可以插到批量任务前面。
/// </summary>
internal sealed partial class EditorLayer
{
    private readonly LibraryEstimator _estimator = new();
    private readonly List<LibraryEstimator.Job> _unestimated = new();
    private IReadOnlyDictionary<string, LevelFileStamp>? _checkedFiles;
    private int _checkedRevision = -1;
    private int _review;
    private bool _autoUpdate;
    private bool _cancelledBatch;
    private float _nextBatch;
    private readonly LibraryEstimator _refreshRating = new();
    private LibEntry? _ratingSelection;
    private bool _ratingTried;
    private string? _selectedKnownKey;
    private float _checkSelectedAt;
    private bool _ratingOnline;
    private bool _backingOff;

    internal void FlushRatings() => _library.FlushStats();

    internal int RatingRevision => _library.StatsRevision;

    // 回放列表按关卡分组。这里只调整分组的显示，绝不把新评级写回录制文件。
    internal LevelDifficulty? LibraryDifficulty(string path)
    {
        var stats = _library.StatsOf(path);
        if (!_library.Current(path, stats) || stats.Tier <= 0) return null;
        return new LevelDifficulty(stats.Tier, Main.Overlay?.Ratings.Get(stats.TufKey));
    }

    // 不开 F9 也在 Update 接收，选曲时不用等批量队列。
    private void TickEstimates(LibEntry? entry)
    {
        var ratings = Main.Overlay?.Ratings;
        var online = ratings?.Client != null;
        var automatic = online;
#if RHYTHMHINT_DEV
        if (AutoShot.Active && AutoShot.RatingFolders == null) automatic = false;
#endif
        if (automatic != _autoUpdate)
        {
            _autoUpdate = automatic;
            _checkedFiles = null;
            _cancelledBatch = false;
            if (automatic) _library.PrimeRatings();
            else if (_estimator.Online) _estimator.Cancel();
        }
        var review = ratings?.Refreshed ?? 0;
        var backingOff = ratings?.Client?.BackingOff == true;
        if (_review != review || online != _ratingOnline || (_backingOff && !backingOff))
        {
            _review = review;
            _nextBatch = 0;
            _ratingTried = false;
        }
        _backingOff = backingOff;
        if (entry != _ratingSelection || online != _ratingOnline)
        {
            if (!online || entry == null || entry.Current || _ratingSelection == null || !SamePath(entry.Path, _ratingSelection.Path))
                ratings?.Select(null);
            _ratingOnline = online;
            _ratingSelection = entry;
            _ratingTried = false;
            _selectedKnownKey = null;
        }
        if (_selectedKnownKey != null && Now >= _checkSelectedAt)
        {
            // 大曲库分批查表。当前选曲的缓存一旦失效即可优先复核，无需等其余批次结束。
            _checkSelectedAt = Now + 1;
            if (ratings?.Known(_selectedKnownKey) != true)
            {
                _selectedKnownKey = null;
                _ratingTried = false;
            }
        }
        if (_estimator.Running)
        {
            _estimator.Poll(StoreEstimate, Now);
            if (!_estimator.Running)
            {
                _library.FlushStats();
                _checkedRevision = -1;
                _unestimated.Clear();
            }
        }
        if (_refreshRating.Running) _refreshRating.Poll(StoreEstimate, Now);
        if (!_library.StatsReady) return;
        if (!_estimator.Running && _library.RatingFiles is { } files &&
            (automatic || (_visible && _page == Page.Library)) &&
            (_checkedFiles != files || Now >= _nextBatch ||
                (_checkedRevision != _library.StatsRevision && !automatic)))
        {
            var includeLocal = _checkedFiles != files || !automatic || _cancelledBatch;
            _checkedFiles = files;
            _checkedRevision = _library.StatsRevision;
            _nextBatch = Now + 65;
            CollectJobs(files, online ? ratings : null, includeLocal);
            if (automatic && !_cancelledBatch && _unestimated.Count > 0) _estimator.Start(_unestimated, ratings);
        }
        if (entry == null || entry.Current || _ratingTried || _refreshRating.Running ||
            !Main.Settings.ShowDifficulty || _library.Stamp(entry.Path) is not { } stamp) return;
        var stats = _library.StatsOf(entry.Path);
        _ratingTried = true;
        if (stats.Current(stamp))
        {
            if (stats.NoHits != null || !online) return;
            if (ratings?.Known(stats.TufKey) == true)
            {
                _selectedKnownKey = stats.TufKey;
                return;
            }
        }
        _refreshRating.Start(new[] { new LibraryEstimator.Job(entry.Path, stats) }, selected: true);
    }

    private void CollectJobs(IReadOnlyDictionary<string, LevelFileStamp> files, TufRatings? ratings, bool includeLocal)
    {
        _unestimated.Clear();
        foreach (var file in files)
        {
            var stats = _library.StatsOf(file.Key);
            // 文件读不出或无法生成指纹时，等下次扫目录再试，避免每分钟反复解析坏谱。
            if (!stats.Current(file.Value))
            {
                if (!includeLocal) continue;
                stats = default;
            }
            else if (ratings == null || stats.NoHits != null ||
                (stats.TufKey == null ? !includeLocal : _backingOff || ratings.Known(stats.TufKey))) continue;
            _unestimated.Add(new LibraryEstimator.Job(file.Key, stats, _library.Priority(file.Key, file.Value)));
        }
    }

    private void StoreEstimate(string path, LevelStats stats, TufChart? chart)
    {
        // 计算期间换了谱面或游戏刚读到精确值，丢掉过期的后台结果。
        if (!_library.Current(path, stats)) return;
        if (chart != null && _ratingOnline && _ratingSelection is { Current: false } selected && SamePath(path, selected.Path))
            Main.Overlay?.Ratings.Select(chart);
        var previous = _library.StatsOf(path);
        if (_library.Current(path, previous))
        {
            if (stats.TufKey == null || stats.TufKey == previous.TufKey || previous.NoHits != null) return;
            if (_currentEntry is { } current && SamePath(path, current.Path) &&
                _entrySnapshot?.RatingChart?.ReadyKey is { } live && previous.TufKey == live) return;
            stats = previous with { TufKey = stats.TufKey };
        }
        _library.Remember(path, stats, batch: _estimator.Running);
    }

    private void RememberRating(string path, LevelSnapshot snapshot)
    {
        // 原生编辑器的内存谱可能尚未保存，不能把它的评级挂到硬盘上的旧版本。
        if (ADOBase.isLevelEditor) return;
        var hits = snapshot.Hits;
        var seconds = hits.Count > 0 ? System.Math.Round(hits[hits.Count - 1].Time, 1) : 0;
        _library.Remember(path, new LevelStats(snapshot.Estimate, seconds, hits.Count)
        {
            Rated = snapshot.Estimate > 0 ? _library.Stamp(path) : null,
            TufKey = snapshot.RatingChart?.ReadyKey,
        });
    }

    private string UpdateLabel => _ratingOnline ? Lang.T("更新难度") : Lang.T("估算全部难度");
    private string ProgressLabel(int done) => _estimator.Online ? Lang.T("已检查 {0} / {1}", done, _estimator.Total)
        : Lang.T("已估算 {0} / {1}", done, _estimator.Total);

    private float EstimateWidth()
    {
        if (!Main.Settings.ShowDifficulty) return 0;
        // 按完成时的字数预留位置，进度数字增加时不要把鼠标下的标签挤走。
        if (_estimator.Running || Now - _estimator.FinishedAt < 1.2f)
            return Measure(ProgressLabel(_estimator.Total), 13).x + 222;
        return _unestimated.Count == 0 || !_library.StatsReady ? 0 : Measure(UpdateLabel, 14).x + 52;
    }

    private void EstimateAll(Rect at)
    {
        if (at.width <= 0) return;

        var cy = at.center.y;
        if (_estimator.Running || Now - _estimator.FinishedAt < 1.2f)
        {
            // 进度条：完成后停 0.8 秒再淡出
            var a = _estimator.Running ? 1 : 1 - Mathf.Clamp01((Now - _estimator.FinishedAt - 0.8f) / 0.4f);
            var saved = Alpha;
            Alpha = saved * a;
            var label = ProgressLabel(_estimator.Done);
            if (Measure(label, 13).x > at.width - 54) label = $"{_estimator.Done} / {_estimator.Total}";
            var r = new Rect(at.x, cy - 18, at.width, 36);
            Fill(r, With(Color.white, 0.05f), 12);
            var start = r.x + 14;
            var barWidth = Mathf.Min(140, at.width - Measure(ProgressLabel(_estimator.Total), 13).x - 78);
            if (barWidth >= 40)
            {
                var bar = new Rect(start, cy - 2, barWidth, 4);
                Fill(bar, With(Color.white, 0.1f), 2);
                var k = _estimator.Total > 0 ? (float)_estimator.Done / _estimator.Total : 1;
                var shown = Motion.Reduced ? k : Motion.Animate("ed:estbar", k, Motion.Feedback);
                Fill(new Rect(bar.x, bar.y, bar.width * shown, bar.height), Ok, 2);
                start = bar.xMax + 12;
            }
            Label(new Rect(start, r.y, r.xMax - start - 36, r.height), label, 13, Text2);
            if (_estimator.Running)
            {
                var x = new Rect(r.xMax - 34, cy - 12, 24, 24);
#if RHYTHMHINT_DEV
                using var cancelInput = AutoShot.TabInput(-3, x);
#endif
                var h = _ui.Hover("estx", x);
                Icon(x.center, 13, "close", Mix(Text3, Danger, h));
                _ui.KeyTip("estx", x, _estimator.Online ? Lang.T("取消批量更新") : Lang.T("取消估算"));
                if (_ui.Click(x))
                {
                    _cancelledBatch = true;
                    _nextBatch = 0;
                    _estimator.Cancel();
                }
            }

            Alpha = saved;
            return;
        }

        var w = at.width;
        var text = UpdateLabel;
        var b = new Rect(at.x, cy - 20, w, 40);
#if RHYTHMHINT_DEV
        using var retryInput = AutoShot.TabInput(-4, b);
#endif
        var hover = _ui.Hover("estall", b);
        var clicked = _ui.Click(b, out var pressed);
        var body = pressed ? new Rect(b.x, b.y + 1, b.width, b.height) : b;
        Fill(body, With(Color.white, 0.06f * hover), 12);
        if (Measure(text, 14).x <= w - 48)
        {
            Icon(new Vector2(body.x + 21, body.center.y), 16, "gauge", Mix(Text2, Text, hover));
            Label(new Rect(body.x + 38, body.y, w - 38, body.height), text, 14, Mix(Text2, Text, hover));
        }
        else Label(body, Ellipsize(text, 14, w - 8), 14, Mix(Text2, Text, hover), anchor: TextAnchor.MiddleCenter);
        _ui.KeyTip("estall", b, _ratingOnline ? Lang.T("后台检查 {0} 首的 TUF 评级，未匹配时使用估算", _unestimated.Count)
            : Lang.T("在后台估算 {0} 首尚未估算的关卡，可照常浏览和编辑", _unestimated.Count));
        if (clicked)
        {
            _cancelledBatch = false;
            _estimator.Start(_unestimated, Main.Overlay?.Ratings);
        }
    }
}
