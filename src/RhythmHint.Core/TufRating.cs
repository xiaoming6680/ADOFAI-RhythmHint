using System;

namespace RhythmHint.Core;

/// <summary>已核对谱面的 TUF 评级。网站的 difficulty.id 和 sortOrder 都不能当作 1–60 档位。</summary>
public sealed record TufRating
{
    private TufRating(int id, string code, int low, int high)
    {
        LevelId = id;
        Code = code;
        Low = low;
        High = high;
        Range = low == high ? string.Empty : DifficultyTiers.Name(low) + "~" + DifficultyTiers.Name(high);
        Name = Range.Length > 0 ? $"{code} ({Range})" : code;
    }

    public int LevelId { get; }
    public string Code { get; }
    public string Name { get; }
    public string Range { get; }
    public int Low { get; }
    public int High { get; }
    public bool HasIcon => Low == High && Code != "P0";

    /// <summary>仅供自动选键。区间内沿用本地估值，显示、记录仍用官方区间。</summary>
    public int TierFor(int estimate) => Math.Max(Low, Math.Min(High, estimate));

    // 严格白名单，避免把未定级、旧制、接口变动或外部富文本当作有效评级。
    public static TufRating? Parse(int id, string? name)
    {
        if (id <= 0 || string.IsNullOrEmpty(name) || name!.Length > 18) return null;
        var tier = DifficultyTiers.Parse(name);
        if (tier > 0 && DifficultyTiers.Name(tier) == name) return new TufRating(id, name, tier, tier);
        if (name == "P0") return new TufRating(id, name, 1, 1);
        if (name.Length < 3 || name[0] is not ('G' or 'U') || name[1] != 'Q' || name[2] is < '0' or > '4') return null;
        var low = (name[0] == 'G' ? 21 : 41) + 4 * (name[2] - '0');
        var range = new TufRating(id, name.Substring(0, 3), low, low + 3);
        return name == range.Code || name == range.Name ? range : null;
    }
}

/// <summary>本地估算始终单独保留，关闭联网或官方数据失效时可直接恢复。</summary>
public readonly record struct LevelDifficulty(int Estimate, TufRating? Official = null)
{
    public int Tier => Official?.TierFor(Estimate) ?? Estimate;

    public string Name => Official?.Name ?? (Estimate > 0 ? DifficultyTiers.Name(Estimate) : string.Empty);
}
