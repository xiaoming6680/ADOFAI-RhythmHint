#:project ../src/RhythmHint.Reference/RhythmHint.Reference.csproj
#:property TargetFramework=net10.0
#:property TreatWarningsAsErrors=false
#:property PublishAot=false

// 难度估算的离线校准：拿一批已有 TUF 评级的谱面，看估算和评级差多少。
// 谱面和评级不进仓库（版权 / 第三方数据），放在仓库外的文件夹里：
//   <文件夹>/index.json      { "<id>": { "tier": "G12", "song": ..., ... }, ... }
//   <文件夹>/levels/<id>.adofai
// 用法：
//   dotnet run tools/Difficulty.cs -- sequence <文件夹> <输出.csv>  导出 38 项特征、当前显示分和自动键数，供 difficulty-kernel.py 校准
//   dotnet run tools/Difficulty.cs -- export <文件夹> <输出.csv>    导出每关的特征和 TUF 档位，拟合系数用
//   dotnet run tools/Difficulty.cs -- hits <文件夹> <输出.json>      导出每关要按的砖（真实秒数、转角），试新特征用
//   dotnet run tools/Difficulty.cs -- evaluate <文件夹>              用 Core 的估算跑一遍，按档位列出误差
//       （模型就是用这批谱拟合的，这里是训练集误差，偏乐观；真实误差看 difficulty-kernel.py 的交叉验证。
//        和 difficulty-kernel.py 的全量拟合误差一致，说明 C# 的特征和模型实现没有偏差）
//   dotnet run tools/Difficulty.cs -- level <关卡.adofai>            估算一关并列出特征
//   dotnet run tools/Difficulty.cs -- keys <文件夹>                  比较实际排法和自动选键结果

using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RhythmHint;
using RhythmHint.Core;
using RhythmHint.Reference;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length < 2)
{
    Console.Error.WriteLine("用法：dotnet run tools/Difficulty.cs -- sequence|export|hits <文件夹> <输出文件> | evaluate|keys <文件夹> | level <关卡.adofai>");
    return 2;
}

switch (args[0])
{
    case "sequence":
        return ExportSequence(args[1], args.Length > 2 ? args[2] : "sequence.csv");
    case "export":
        return Export(args[1], args.Length > 2 ? args[2] : "features.csv");
    case "hits":
        return ExportHits(args[1], args.Length > 2 ? args[2] : "hits.json");
    case "evaluate":
        return Evaluate(args[1]);
    case "keys":
        return Keys(args[1]);
    case "level":
        return Level(args[1]);
    default:
        Console.Error.WriteLine($"不认识的命令：{args[0]}");
        return 2;
}

static IEnumerable<(string Id, string Tier, JObject Info, AdofaiLevel? Level, double[] Angles, string? Error)> Load(string folder)
{
    var index = JObject.Parse(File.ReadAllText(Path.Combine(folder, "index.json")));
    foreach (var (id, token) in index)
    {
        var info = (JObject)token!;
        var tier = (string?)info["tier"] ?? "";
        AdofaiLevel? level = null;
        var angles = Array.Empty<double>();
        string? error = null;
        try
        {
            level = AdofaiLevelReader.Parse(File.ReadAllText(Path.Combine(folder, "levels", id + ".adofai")), out angles);
        }
        catch (Exception e) when (e is FormatException or JsonException or IOException or InvalidCastException or ArgumentException)
        {
            error = e.GetType().Name + ": " + e.Message;
        }

        yield return (id, tier, info, level, angles, error);
    }
}

static int ExportSequence(string folder, string output)
{
    var lines = new List<string> { "id,actual,hits,score,keys," + string.Join(",", DifficultyEstimator.SequenceNames) };
    var settings = new Settings();
    foreach (var (id, tier, _, level, angles, _) in Load(folder))
    {
        var actual = DifficultyTiers.Parse(tier);
        if (level == null || level.Unsupported.Count > 0 || actual == 0)
        {
            continue;
        }

        var hits = level.Hits();
        if (hits.Count < 20)
        {
            continue;
        }

        var result = DifficultyEstimator.Estimate(hits, level.PlaybackRate);
        if (result.SequenceValues == null)
        {
            throw new InvalidDataException($"#{id} 未能使用时序模型，请检查输入和嵌入资源。");
        }

        lines.Add($"{id},{actual},{hits.Count},{result.Score:R},{settings.KeyCountFor(PlansFor(level, angles, hits, settings), level.PlaybackRate, result.Tier).Keys},"
            + string.Join(",", result.SequenceValues.Select(x => x.ToString("R", CultureInfo.InvariantCulture))));
    }

    File.WriteAllLines(output, lines);
    Console.WriteLine($"导出 {lines.Count - 1} 张谱的时序特征 → {output}");
    return 0;
}

static int Export(string folder, string output)
{
    // 每关一行：编号、TUF 档位（1–60）、离线时间准不准、Core 算出的各项特征。拟合系数在仓库外用这个表做
    var lines = new List<string> { "id,tier,actual,exact,hits," + string.Join(",", DifficultyFeatures.Names) };
    int ok = 0, skipped = 0;
    foreach (var (id, tier, _, level, _, error) in Load(folder))
    {
        if (level == null)
        {
            Console.Error.WriteLine($"#{id} {tier}: 读不了（{error}）");
            skipped++;
            continue;
        }

        var hits = level.Hits();
        var features = DifficultyEstimator.Measure(hits, level.PlaybackRate);
        lines.Add($"{id},{tier},{DifficultyTiers.Parse(tier)},{(level.Unsupported.Count == 0 ? 1 : 0)},{hits.Count},"
            + string.Join(",", features.Values.Select(v => v.ToString("R", CultureInfo.InvariantCulture))));
        ok++;
    }

    File.WriteAllLines(output, lines);
    Console.WriteLine($"导出 {ok} 关，读不了 {skipped} 关 → {output}");
    return 0;
}

static int ExportHits(string folder, string output)
{
    // 每关要按的砖（按播放倍率换算成真实秒数）和转角，给分析脚本试新特征用
    var list = new JArray();
    foreach (var (id, tier, _, level, angles, _) in Load(folder))
    {
        if (level == null)
        {
            continue;
        }

        var hits = level.Hits();
        list.Add(new JObject
        {
            ["id"] = id,
            ["tier"] = DifficultyTiers.Parse(tier),
            ["exact"] = level.Unsupported.Count == 0,
            ["t"] = new JArray(hits.Select(h => Math.Round(h.Time / level.PlaybackRate, 5))),
            ["a"] = new JArray(hits.Select(h => double.IsNaN(h.Angle) ? -1 : Math.Round(h.Angle, 3))),
            ["h"] = new JArray(hits.Select(h => Math.Round(h.HoldSeconds / level.PlaybackRate, 4))),
        });
    }

    File.WriteAllText(output, list.ToString(Formatting.None));
    Console.WriteLine($"导出 {list.Count} 关 → {output}");
    return 0;
}

static int Evaluate(string folder)
{
    var rows = new List<(string Id, string Tier, int Actual, double Score)>();
    var skipped = new Dictionary<string, int>();
    foreach (var (id, tier, _, level, _, error) in Load(folder))
    {
        var actual = DifficultyTiers.Parse(tier);
        if (level == null || actual == 0)
        {
            skipped[error == null ? "档位" : "读不了"] = skipped.TryGetValue(error == null ? "档位" : "读不了", out var n) ? n + 1 : 1;
            continue;
        }

        if (level.Unsupported.Count > 0)
        {
            skipped["时间不准"] = skipped.TryGetValue("时间不准", out var n) ? n + 1 : 1;
            continue;
        }

        var estimate = DifficultyEstimator.Estimate(level.Hits(), level.PlaybackRate);
        rows.Add((id, tier, actual, estimate.Score));
    }

    if (rows.Count == 0)
    {
        Console.Error.WriteLine("没有能用的关卡。");
        return 1;
    }

    var errors = rows.Select(r => (double)DifficultyTiers.Clamp((int)Math.Round(r.Score, MidpointRounding.AwayFromZero)) - r.Actual).ToList();
    Console.WriteLine($"能用 {rows.Count} 关；跳过 {string.Join("，", skipped.Select(kv => $"{kv.Key} {kv.Value}"))}");
    Console.WriteLine("（训练集误差，偏乐观；应和 difficulty-kernel.py 的全量拟合一致）");
    Console.WriteLine($"平均差 {errors.Average(e => Math.Abs(e)):F2} 档；偏差 {errors.Average():+0.00;-0.00} 档");
    foreach (var within in new[] { 0, 1, 2, 3, 5, 8 })
    {
        Console.WriteLine($"  差 ≤ {within} 档：{errors.Count(e => Math.Abs(e) <= within) * 100.0 / errors.Count:F0}%");
    }

    Console.WriteLine("各大档（实际 → 平均估算，平均差）：");
    foreach (var group in rows.GroupBy(r => r.Tier[0]).OrderBy(g => "PGU".IndexOf(g.Key)))
    {
        Console.WriteLine($"  {group.Key}: {group.Count()} 关，平均差 {group.Average(r => Math.Abs(DifficultyTiers.Clamp((int)Math.Round(r.Score, MidpointRounding.AwayFromZero)) - r.Actual)):F2}");
    }

    return 0;
}

// 与游戏一致：在原谱时钟排键，用原始音高换算手指实际休息时间。
static LevelPlans PlansFor(AdofaiLevel level, double[] angles, List<TileHit> hits, Settings settings)
{
    var path = new List<PathPoint> { new(0, 0, 0, 0, false) };
    foreach (var hit in hits)
    {
        int index = hit.TileIndex - 1;
        while (index >= 0 && angles[index] == 999) index--;
        path.Add(new PathPoint(hit.TileIndex, 0, 0, hit.Time, true, index < 0 ? double.NaN : angles[index] * Math.PI / 180)
        {
            IncomingSpeed = level.Floors[hit.TileIndex - 1].Speed,
        });
    }
    return new LevelPlans(hits, settings.ToFingering(levelBeat: level.Crotchet), path); // 没给速度：按拍分手只看砖块间隔，这里只校准默认排法
}

static int Keys(string folder)
{
    var settings = new Settings();
    var counts = new int[9];
    var totals = new long[9];
    long chosen = 0;
    foreach (var (_, tier, _, level, angles, _) in Load(folder))
    {
        if (level == null || level.Unsupported.Count > 0 || DifficultyTiers.Parse(tier) == 0) continue;
        var hits = level.Hits();
        if (hits.Count < 20) continue;
        var plans = PlansFor(level, angles, hits, settings);
        var rate = level.PlaybackRate;
        var choice = settings.KeyCountFor(plans, rate, DifficultyEstimator.Estimate(hits, rate).Tier);
        counts[choice.Keys]++;
        foreach (var keys in KeyLayout.Modes)
        {
            var p = KeyCountChooser.Measure(plans.Automatic(keys), rate, settings.ResetWindowMs / 1000.0);
            totals[keys] += p.Repeats;
            if (keys == choice.Keys) chosen += p.Repeats;
        }
    }

    foreach (var k in KeyLayout.Modes)
        Console.WriteLine($"{k}K 自动选择 {counts[k]} 关，全用 {k}K 时同指快速连按 {totals[k]} 次");
    Console.WriteLine($"自动选键合计 {chosen} 次");
    return 0;
}

static int Level(string path)
{
    var level = AdofaiLevelReader.Parse(File.ReadAllText(path), out var angles);
    var settings = new Settings();
    var hits = level.Hits();
    var estimate = DifficultyEstimator.Estimate(hits, level.PlaybackRate);
    Console.WriteLine($"{hits.Count} 次按键，播放倍率 {level.PlaybackRate:0.##}；估算 {DifficultyTiers.Name(estimate.Tier)}（{estimate.Score:F2}）");
    if (level.Unsupported.Count > 0)
    {
        Console.WriteLine($"离线时间可能不准：{string.Join("、", level.Unsupported)}");
    }

    Console.WriteLine($"默认自动选键 {settings.KeyCountFor(PlansFor(level, angles, hits, settings), level.PlaybackRate, estimate.Tier).Keys}K；模型：{(estimate.SequenceValues != null ? "时序" : "基础")}");
    var named = estimate.SequenceValues == null ? estimate.Features.Named()
        : DifficultyEstimator.SequenceNames.Zip(estimate.SequenceValues, (name, value) => (name, value));
    foreach (var (name, value) in named)
    {
        Console.WriteLine($"  {name,-16} {value,10:F3}");
    }

    return 0;
}
