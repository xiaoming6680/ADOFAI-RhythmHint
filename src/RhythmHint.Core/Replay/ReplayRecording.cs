using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace RhythmHint.Core;

/// <summary>
/// 一局的回放记录（格式 rhythmhint-replay，从 2.0.0 起）。以后只加字段，不改名、不改类型（同手序文件的规矩）。
/// 验证阶段：字段还可能调整，发布 2.0.0 前定下来。
/// </summary>
public sealed class ReplayRecording
{
    public const string FormatName = "rhythmhint-replay";

    public const int CurrentSchema = 1;

    public string Format { get; set; } = FormatName;

    public int SchemaVersion { get; set; } = CurrentSchema;

    public string ModVersion { get; set; } = string.Empty;

    /// <summary>关卡文件的完整路径（自制关卡）。</summary>
    public string LevelPath { get; set; } = string.Empty;

    /// <summary>游戏自己的关卡标识（levelData.Hash，曲师 + 曲名 + 谱师）。</summary>
    public string LevelHash { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    /// <summary>显示用的标题：去掉作者或曲名为空时留下的「 - 」（2.0.0 开发版存的回放里有「 - CE-TX Dramatic Entrance!」这样的）。</summary>
    [JsonIgnore]
    public string DisplayTitle => CleanTitle(Title);

    /// <summary>「作者 - 曲名」，有一边为空时只写另一边。</summary>
    public static string JoinTitle(string? artist, string? song)
    {
        artist = artist?.Trim() ?? string.Empty;
        song = song?.Trim() ?? string.Empty;
        return artist.Length == 0 ? song : song.Length == 0 ? artist : artist + " - " + song;
    }

    /// <summary>
    /// 显示用的标题：去掉游戏曲名、作者里的富文本标签（2026-12-09 用户截图：回放库写着「&lt;size=65&gt;linear ring - deleted&lt;/size&gt;」），
    /// 再去掉开头、结尾多出来的「-」（作者或曲名为空时拼出来的）。文件里照存游戏给的原样，旧回放读进来也按这里显示。
    /// </summary>
    public static string CleanTitle(string? title)
    {
        var t = CustomFingering.PlainText(title ?? string.Empty);
        if (t.StartsWith("-", StringComparison.Ordinal))
        {
            t = t.Substring(1).TrimStart();
        }

        if (t.EndsWith("-", StringComparison.Ordinal))
        {
            t = t.Substring(0, t.Length - 1).TrimEnd();
        }

        return t;
    }

    public DateTime RecordedAt { get; set; }

    /// <summary>从第几块砖开始打的（检查点、练习模式）。</summary>
    public int StartFloor { get; set; }

    /// <summary>速度试炼的倍率（1 是原速）。</summary>
    public double Speed { get; set; } = 1;

    /// <summary>录制时歌曲的 pitch（关卡 pitch × 速度试炼倍率）。</summary>
    public double Pitch { get; set; } = 1;

    public bool AsyncInput { get; set; }

    /// <summary>
    /// 录制时开着不死模式（编辑器的不死按钮，或自制关卡选关界面的「不死」选项）：漏按、过载不会死，星球自己走到下一块（判定 FailMiss）。
    /// 重演时照这个设，不然开着不死模式录的一局在第一处漏按就死（2026-12-14 用户：编辑器里开着不死模式录的，从主菜单打开看不了）。
    /// 只加的字段，以前的回放没有，按没开读。
    /// </summary>
    public bool NoFail { get; set; }

    /// <summary>won、died、quit。</summary>
    public string Result { get; set; } = string.Empty;

    /// <summary>结束时星球所在的砖。</summary>
    public int EndFloor { get; set; }

    /// <summary>结束（死亡、通关、退出）时的歌曲时间（秒）。</summary>
    public double EndT { get; set; }

    /// <summary>这一关一共几块砖（算进度百分比）。</summary>
    public int FloorCount { get; set; }

    /// <summary>游戏算的准确率（0–1，scrMistakesManager.percentAcc）；中途退出时游戏不算，为 0。</summary>
    public double Accuracy { get; set; }

    /// <summary>歌曲长度（秒，歌曲时间轴；进度条的总长）。</summary>
    public double SongLength { get; set; }

    /// <summary>玩家标了「保留」（2026-12-09 用户：回放每一局都存，要能把重要的留下来）：自动清理旧回放时不删。只加的字段，老版本读到时忽略。</summary>
    public bool Keep { get; set; }

    /// <summary>
    /// 本局显示的难度。只有记录了 TufLevelId 的局才来自已核对的 TUF 评级，旧文件均为估算。
    /// 设置窗口的回放库在关卡旁画档位图标（2026-12-14 用户）。只加的字段，老版本读到时忽略。
    /// </summary>
    public string Difficulty { get; set; } = string.Empty;

    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public int TufLevelId { get; set; }

    /// <summary>记录官方评级时同时保留本地估算，不把区间内选键用的数值当作精确评级。</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public int EstimatedTier { get; set; }

    /// <summary>
    /// 这一局属于哪一次游玩（从进关卡到通关或离开，见 <see cref="ReplaySessionTracker"/>）：同一次游玩的各局这里一样，整段观看按它归组。
    /// 2.0.0 之后加的字段，以前的回放没有，为空（归组时按录制时间和检查点推断，见 <see cref="ReplaySessions"/>）；老版本读到时忽略。
    /// </summary>
    public string Session { get; set; } = string.Empty;

    /// <summary>是这一次游玩的第几次尝试（从 1 起；一下都没按就结束的不算）；没有 <see cref="Session"/> 时为 0。</summary>
    public int Attempt { get; set; }

    // 新的字段加在这一行上面：回放库列概要时读到按键就停（ReplayLibrary.ReadSummary），放在后面的读不到
    public List<ReplayKey> Keys { get; set; } = new();

    public List<ReplayHit> Hits { get; set; } = new();

    private static readonly JsonSerializerSettings JsonSettings = new()
    {
        ContractResolver = new CamelCasePropertyNamesContractResolver(),
        Formatting = Formatting.None,
        NullValueHandling = NullValueHandling.Ignore,
        CheckAdditionalContent = true,
    };

    public string ToJson() => JsonConvert.SerializeObject(this, JsonSettings);

    public static ReplayRecording FromJson(string json)
    {
        // 新建录制会自动带上格式名。读文件不能沿用这个默认值，否则连空对象都会被当成回放改写。
        var value = new ReplayRecording { Format = string.Empty, SchemaVersion = 0 };
        JsonConvert.PopulateObject(json, value, JsonSettings);
        if (value.Format != FormatName)
        {
            throw new InvalidDataException($"不是回放文件（format = {value.Format}）");
        }

        if (value.SchemaVersion > CurrentSchema)
        {
            throw new InvalidDataException($"回放文件来自更新的版本（schemaVersion = {value.SchemaVersion}）");
        }

        if (value.SchemaVersion < 1 || !Finite(value.Speed) || !Finite(value.Pitch) || !Finite(value.EndT)
            || !Finite(value.SongLength) || !Finite(value.Accuracy)
            || value.Keys.Exists(k => k == null || !Finite(k.T))
            || value.Hits.Exists(h => h == null || !Finite(h.T) || !Finite(h.Ms)))
        {
            throw new InvalidDataException("回放版本、时间或按键记录无效");
        }

        if (value.Keys.Exists(key => IsPauseKey(key.Label))) value.RemoveKeys(key => IsPauseKey(key.Label));
        value.LinkReleases();
        value.NoFail = (value.NoFail || SurvivedAMiss(value)) && value.Result is not ("died-overload" or "died-multipress"); // 不死模式下过载不会死：记成开着的是错的
        return value;
    }

    internal static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    /// <summary>
    /// 长按砖结尾的判定按的是松开那一下（2026-12-14 查 Light Years Away 的回放：17 下没有对应按键的判定都在长按结尾，和某个键的松开同一时刻）。
    /// 以前录制只把判定和按下对上（<see cref="ReplayHit.KeyIndex"/>），读进来时把这样的判定对到同一时刻的按键事件上（先找松开）。
    /// 漏按、过载、中旋这类本来就没有按键的不动；之后还对不上的是自动前进（自动砖等，见 <see cref="ReplayAnalysis"/>）。
    /// </summary>
    public void LinkReleases()
    {
        // 判定通常按时间排列。已经早于匹配窗口的事件无需为后续长按逐条重扫。
        var start = 0;
        var previous = double.NegativeInfinity;
        foreach (var hit in Hits)
        {
            if (hit.KeyIndex >= 0 || JudgmentRules.FromGameName(hit.Margin) is null or Judgment.Miss or Judgment.Overload)
            {
                continue;
            }

            if (hit.T < previous) start = 0; // 兼容顺序颠倒的旧判定
            previous = hit.T;
            while (start < Keys.Count && hit.T - Keys[start].T > SameMoment) start++;
            var found = -1;
            for (var i = start; i < Keys.Count && Keys[i].T <= hit.T + SameMoment; i++)
            {
                if (Math.Abs(Keys[i].T - hit.T) <= SameMoment)
                {
                    found = i;
                    if (!Keys[i].Down)
                    {
                        break;
                    }
                }
            }

            hit.KeyIndex = found;
        }
    }

    /// <summary>按键事件和判定算同一时刻的误差（秒）：两者由同一个时间戳、同一帧的时间起点换算而来，实际相同。</summary>
    private const double SameMoment = 1e-6;

    /// <summary>
    /// 漏按、过载（FailMiss、FailOverload）了却没有死在这一局：录的时候一定开着不死模式（没开时漏按就死，只有少数安全砖例外，那样的局也没有死，照不死模式重演结果一样）。
    /// 因过载死的（died-overload）也是死了：原来只认 died，这样的局读进来被当成不死模式，重演时到了过载那一下不会死（2026-12-16，本机 5 局都是这样）。
    /// 记下 <see cref="NoFail"/> 以前录的回放没有这一项，读进来时按这个补上（2026-12-14 用户：编辑器里开着不死模式录的那一局，从主菜单打开在第 1 块漏按处死掉）。
    /// </summary>
    public static bool SurvivedAMiss(ReplayRecording recording) =>
        !recording.Result.StartsWith("died", StringComparison.Ordinal) && recording.Hits.Exists(h => h.Margin is "FailMiss" or "FailOverload");

    /// <summary>
    /// 死因（<see cref="Result"/> 的写法），参数是游戏 OnPlayerDied 给的。同时按键过多死的，游戏把 overload 也设为真
    /// （scrFailBar.Update、scrPlayer.OnDamage），要先看 multipress：原来反过来，这种死亡都记成了过载。
    /// </summary>
    public static string DeathResult(bool overload, bool multipress) => multipress ? "died-multipress" : overload ? "died-overload" : "died";

    /// <summary>
    /// 暂停键（Esc，SkyHook 的键名 Escape）：打到一半按 Esc 暂停时这一下也进了异步输入。它不是打砖的键，
    /// 重演时注入给游戏会让游戏暂停，继续后对不上、重演中断（2026-12-14 用户），所以不录、不重演、不显示。
    /// </summary>
    public static bool IsPauseKey(string label) => string.Equals(label, "Escape", StringComparison.Ordinal);

    /// <summary>去掉 drop 认出的按键事件，判定记的按键序号（<see cref="ReplayHit.KeyIndex"/>）跟着改；指向被去掉的那一下的改成 -1。返回去掉了几个。</summary>
    public int RemoveKeys(Func<ReplayKey, bool> drop)
    {
        var map = new int[Keys.Count];
        var kept = new List<ReplayKey>(Keys.Count);
        for (var i = 0; i < Keys.Count; i++)
        {
            if (drop(Keys[i]))
            {
                map[i] = -1;
                continue;
            }

            map[i] = kept.Count;
            kept.Add(Keys[i]);
        }

        var removed = Keys.Count - kept.Count;
        if (removed == 0)
        {
            return 0;
        }

        Keys = kept;
        foreach (var hit in Hits)
        {
            hit.KeyIndex = hit.KeyIndex >= 0 && hit.KeyIndex < map.Length ? map[hit.KeyIndex] : -1;
        }

        return removed;
    }

    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        AtomicFile.WriteAllText(path, ToJson());
    }
}

/// <summary>一次按下或松开。</summary>
public sealed class ReplayKey
{
    /// <summary>歌曲时间（秒）。</summary>
    public double T { get; set; }

    public bool Down { get; set; }

    /// <summary>SkyHook 的键码。</summary>
    public int Key { get; set; }

    /// <summary>键名（SkyHook 的 KeyLabel 名字，显示用；按名字存，游戏改了编号也认得）。</summary>
    public string Label { get; set; } = string.Empty;
}

/// <summary>一次判定（让星球前进的，和没让星球前进的太快、过载等）。</summary>
public sealed class ReplayHit
{
    /// <summary>要打的砖（判定时星球所在砖的下一块）。</summary>
    public int Floor { get; set; }

    /// <summary>按下时的歌曲时间（秒）。</summary>
    public double T { get; set; }

    /// <summary>偏差（毫秒，真实时间，正值偏慢）。</summary>
    public double Ms { get; set; }

    /// <summary>游戏判定的名字（HitMargin 的名字）。</summary>
    public string Margin { get; set; } = string.Empty;

    /// <summary>星球前进了没有。</summary>
    public bool Advanced { get; set; }

    /// <summary>引起这次判定的按键在 Keys 里的序号；不知道时 −1。</summary>
    public int KeyIndex { get; set; } = -1;
}
