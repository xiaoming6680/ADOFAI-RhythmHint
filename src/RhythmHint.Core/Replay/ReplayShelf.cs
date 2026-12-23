using System;
using System.Collections.Generic;
using System.Linq;

namespace RhythmHint.Core;

/// <summary>回放库里的一关：关卡文件、显示的名字、这一关的每一局（新的在前）、估算难度。</summary>
public sealed class ReplayLevel
{
    public ReplayLevel(string levelPath, string title, IReadOnlyList<ReplaySummary> runs, bool current, int tier)
    {
        LevelPath = levelPath;
        Title = title;
        Runs = runs;
        Current = current;
        Tier = tier;
    }

    public string LevelPath { get; }

    public string Title { get; }

    /// <summary>这一关的每一局，新的在前。</summary>
    public IReadOnlyList<ReplaySummary> Runs { get; }

    /// <summary>就是现在所在的关卡。</summary>
    public bool Current { get; }

    /// <summary>估算难度的档位（1–60）；哪一局都没记、也不在这一关里时为 0。</summary>
    public int Tier { get; }
    public TufRating? Official { get; init; }

    /// <summary>通关过的局里准确率最高的一局；没通关过为 null。</summary>
    public ReplaySummary? BestWon => Runs.Where(r => r.Won).OrderByDescending(r => r.Accuracy).FirstOrDefault();

    /// <summary>死亡的局里打得最远的一局；没有为 null。</summary>
    public ReplaySummary? Farthest => Runs.Where(r => r.Died).OrderByDescending(r => r.EndFloor).FirstOrDefault();
}

/// <summary>回放库的筛选（设置窗口回放页中间一栏）。</summary>
public enum ReplayFilter
{
    All,
    Won,
    Died,
    Kept,
}

/// <summary>回放库的排序。</summary>
public enum ReplaySort
{
    Newest,

    /// <summary>通关的在前，再按准确率从高到低。</summary>
    Accuracy,
}

/// <summary>
/// 设置窗口回放页的数据整理（2026-12-14 回放页重做）：按关卡分组、搜索关卡、筛选和排序每一局。只整理，不读文件。
/// </summary>
public static class ReplayShelf
{
    /// <summary>
    /// 按关卡文件分组（不分大小写）：现在所在的关卡排第一，其余按最近一局的时间，新的在前。
    /// 当前关卡用实际载入的版本。其他关卡优先用已更新的曲库，旧记录本身始终保留录制时的档位和来源。
    /// </summary>
    public static List<ReplayLevel> Group(IEnumerable<ReplaySummary> runs, string currentLevel = "", int currentTier = 0,
        TufRating? currentOfficial = null, Func<string, LevelDifficulty?>? updated = null)
    {
        var levels = new List<ReplayLevel>();
        foreach (var group in runs.GroupBy(r => r.LevelPath, StringComparer.OrdinalIgnoreCase))
        {
            var list = group.OrderByDescending(r => r.RecordedAt).ToList();
            var title = TitleOf(list.Select(r => r.DisplayTitle).FirstOrDefault(t => t.Length > 0) ?? string.Empty, group.Key);
            var current = currentLevel.Length > 0 && string.Equals(group.Key, currentLevel, StringComparison.OrdinalIgnoreCase);
            var live = current && currentTier > 0;
            var fresh = live ? null : updated?.Invoke(group.Key);
            var last = live || fresh.HasValue ? null : list.FirstOrDefault(r => r.Tier > 0);
            levels.Add(new ReplayLevel(group.Key, title, list, current, live ? currentTier : fresh?.Tier ?? last?.Tier ?? 0)
            {
                Official = live ? currentOfficial : fresh?.Official ?? last?.Official,
            });
        }

        return levels.OrderByDescending(l => l.Current).ThenByDescending(l => l.Runs[0].RecordedAt).ToList();
    }

    /// <summary>搜索关卡：按空格分词，每个词都要出现在关卡名或关卡文件名里（不分大小写）。空的查询返回全部。</summary>
    public static List<ReplayLevel> Search(IEnumerable<ReplayLevel> levels, string query)
    {
        var words = query.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries);
        return levels.Where(level => words.All(word =>
            level.Title.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0
            || FileTitle(level.LevelPath).IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
    }

    /// <summary>一关里按筛选留下的局，再按排序排好。</summary>
    public static List<ReplaySummary> Runs(ReplayLevel level, ReplayFilter filter, ReplaySort sort)
    {
        var runs = level.Runs.Where(r => filter switch
        {
            ReplayFilter.Won => r.Won,
            ReplayFilter.Died => r.Died,
            ReplayFilter.Kept => r.Keep,
            _ => true,
        });
        return (sort == ReplaySort.Accuracy
            ? runs.OrderByDescending(r => r.Won).ThenByDescending(r => r.Accuracy).ThenByDescending(r => r.RecordedAt)
            : runs).ToList(); // Runs 本来就是新的在前
    }

    /// <summary>
    /// 只有关卡文件时的名字：关卡文件名（不带扩展名），是 level、main 这类默认名时用所在文件夹的名字（见 <see cref="LevelTitle"/>）；
    /// 游戏自带关卡存的是编号，原样返回。
    /// </summary>
    public static string FileTitle(string levelPath)
    {
        var name = LevelTitle.FromFiles(null, levelPath);
        return name.Length > 0 ? name : levelPath;
    }

    /// <summary>显示用的关卡名：回放记下的标题（<see cref="ReplayRecording.DisplayTitle"/>），空的时候（以前没填曲名的关卡）用 <see cref="FileTitle"/>。</summary>
    public static string TitleOf(string displayTitle, string levelPath)
    {
        if (string.IsNullOrWhiteSpace(displayTitle)) return FileTitle(levelPath);
        if (displayTitle.IndexOfAny(LineBreaks) < 0) return displayTitle;
        // 官谱的本地化标题可能把译名放在第二行，回放列表只给标题留了一行。
        return string.Join(" ", displayTitle.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static readonly char[] LineBreaks = { '\r', '\n', '\t', '\v', '\f', '\u0085', '\u2028', '\u2029' };
}
