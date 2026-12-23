using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

/// <summary>参考排法里的一个音符：从哪块砖到哪块砖、按哪几个键。分组和手序里的那个音符一样才能套用。</summary>
public readonly record struct ReferenceNote(int LastTile, IReadOnlyList<LanePress> Lanes);

/// <summary>音符总数、改过几个、自动补齐的有几个（来源，看过了也照样算；还要检查几处看 <see cref="EditDocument.ReviewList"/>）。</summary>
public readonly record struct EditStats(int Notes, int Changed, int Auto);

/// <summary>
/// 游戏内手序编辑器正在改的一份手序（网页版 model.js 的 doc）：这一关要按的砖、每个音符按哪几个键、作者和说明、
/// 对照用的参考排法、键位、文件名。编辑只改每个音符按哪几个键（<see cref="EditOps"/> 算改动，<see cref="EditHistory"/> 落下）。
/// 写回手序文件用 <see cref="ToFingering"/>，格式和 <see cref="CustomFingering"/> 一致。
/// </summary>
public sealed class EditDocument
{
    /// <summary>手序作者、曲名这类文字最多这么多个字符（同 CustomFingering 读文件时的截断）。</summary>
    public const int MaxNameLength = 300;

    /// <summary>说明最多这么多个字符。</summary>
    public const int MaxCommentLength = 4000;

    private readonly List<EditNote> _notes;
    private string _author = string.Empty;
    private string _comment = string.Empty;
    private (string Author, string Comment, string FileName) _savedMeta;

    private EditDocument(CustomFingering fingering, IReadOnlyList<bool>? fromAuto, IReadOnlyDictionary<string, IReadOnlyList<PlannedNote>>? references,
        IReadOnlyList<string>? keyLabels, string fileName, string usedFile, string sessionId)
    {
        Keys = fingering.Keys;
        LeftHanded = fingering.LeftHanded;
        Song = fingering.Song;
        Artist = fingering.Artist;
        Charter = fingering.Charter;
        Author = fingering.Author;
        Comment = fingering.Comment;
        Charts = fingering.Charts.ToArray();
        Hits = fingering.Hits.ToArray();
        Extra = (JObject)fingering.Extra.DeepClone();
        _notes = BuildNotes(fingering, Hits, fromAuto);
        AutoFilledHits = _notes.Sum(n => n.Filled ? n.Last - n.First + 1 : 0);
        References = BuildReferences(references, Hits, Keys);
        RefreshKeyLabels(keyLabels);
        FileName = fileName.Length > 0 ? fileName : fingering.SuggestedFileName();
        UsedFile = usedFile;
        RepairSource = AutoFilledHits > 0 ? usedFile : string.Empty;
        SessionId = sessionId;
        Signature = SignatureOf(Hits);
        DraftId = sessionId.Length > 0
            ? sessionId + (usedFile.Length > 0 ? "." + Hex(Hash(usedFile.ToLowerInvariant()), 4) : string.Empty)
            : Signature + "." + Hex(Hash(FingeringText()), 8);
        Remember();
    }

    /// <summary>几键。左边一半是左手（<see cref="KeyLayout"/>）。</summary>
    public int Keys { get; }

    /// <summary>这份手序按哪只手为主手排的。</summary>
    public bool LeftHanded { get; }

    public string Song { get; }

    public string Artist { get; }

    public string Charter { get; }

    /// <summary>手序作者（玩家填，超过 <see cref="MaxNameLength"/> 个字符的截掉）。</summary>
    public string Author
    {
        get => _author;
        set => _author = TextLimit.Clip(value, MaxNameLength);
    }

    /// <summary>作者写的说明（超过 <see cref="MaxCommentLength"/> 个字符的截掉）。</summary>
    public string Comment
    {
        get => _comment;
        set => _comment = TextLimit.Clip(value, MaxCommentLength);
    }

    /// <summary>这份手序认得的谱面指纹：原样带回文件（游戏这一关的指纹由 Mod 在建文档前加好）。</summary>
    public IReadOnlyList<string> Charts { get; }

    /// <summary>这一关要按的砖，按时间排好。</summary>
    public IReadOnlyList<TileHit> Hits { get; }

    /// <summary>每个音符，按顺序、不重不漏地覆盖 <see cref="Hits"/>。</summary>
    public IReadOnlyList<EditNote> Notes => _notes;

    /// <summary>手序文件里不认识的顶层字段：原样写回（以后的版本加的字段不能被这一版编辑器弄丢）。</summary>
    public JObject Extra { get; }

    /// <summary>对照用的参考排法（强弱拍、同一关的其他手序）：Id → 按起始砖记的音符。</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<int, ReferenceNote>> References { get; }

    /// <summary>每条轨道的键（游戏里设的键位）。</summary>
    public IReadOnlyList<string> KeyLabels { get; private set; } = Array.Empty<string>();

    /// <summary>沿用现有编辑时同步游戏键位，不改变手序、历史或草稿标识。</summary>
    public void RefreshKeyLabels(IReadOnlyList<string>? labels) =>
        KeyLabels = labels != null && labels.Count == Keys ? labels.ToArray() : KeyBindings.Split(new Settings().KeyLabelsFor(Keys), Keys);

    /// <summary>保存用的文件名（含 .json）。</summary>
    public string FileName { get; set; }

    /// <summary>游戏这一关正用着的那份文件的名字（存同名文件时直接覆盖它）；没有为空串。</summary>
    public string UsedFile { get; }

    /// <summary>打开时由自动排键补上的砖块数。一个音符可能含多块砖，检查或改键不改变来源。</summary>
    public int AutoFilledHits { get; }

    /// <summary>补齐后仍需保护的原件。原件已不存在，且由这次保存新建了同名文件时清空。</summary>
    internal string RepairSource { get; set; }

    /// <summary>第一次保存补齐后的手序时保护原件。之后继续保存到副本。</summary>
    public bool NeedsRepairCopy => RepairSource.Length > 0 &&
        (SavedBase.Length == 0 || string.Equals(FileName, RepairSource, StringComparison.OrdinalIgnoreCase));

    /// <summary>这一关在「历史」里的 Id（谱面指纹，6K、8K 带 -6k、-8k，同 <see cref="SessionLibrary.IdOf"/>）；不是从关卡打开的为空串。</summary>
    public string SessionId { get; }

    /// <summary>这一关砖块的指纹（砖号、时间、有没有长按）：草稿认「是不是这一关」。</summary>
    public string Signature { get; }

    /// <summary>
    /// 试玩从检查点重开后，游戏可能把起始转角加上倒计时的半圈。
    /// 调用方先确认仍在原关。只在首砖之外完全一致、首砖也只差整数个半圈时还原预览角度。
    /// 仅修正本次读到的副本，不写游戏、不更改通用指纹算法。
    /// </summary>
    public static bool RestoreTrialStart(List<TileHit> live, IReadOnlyList<TileHit> original)
    {
        if (live.Count < 2 || original.Count != live.Count) return false;
        var angle = live[0].Angle - original[0].Angle;
        var turns = Math.Round(angle / 180);
        if (!(Math.Abs(turns) >= 1 && Math.Abs(angle - turns * 180) <= 0.1)
            || live[0] with { Angle = original[0].Angle } != original[0]) return false;
        for (var i = 1; i < live.Count; i++)
        {
            if (live[i] != original[i]) return false;
        }

        live[0] = original[0];
        return true;
    }

    /// <summary>
    /// 改到一半的进度存在哪一份里：从关卡打开的按这一关和打开的是哪份文件（自动排法的不带文件），
    /// 单独打开的文件按砖块加内容。打开时定下，之后另存成别的名字也不变。
    /// </summary>
    public string DraftId { get; }

    /// <summary>打开时的作者（草稿还要不要留着、放弃时回到哪里）。</summary>
    public string OpenedAuthor { get; private set; } = string.Empty;

    public string OpenedComment { get; private set; } = string.Empty;

    public string OpenedFileName { get; private set; } = string.Empty;

    /// <summary>打开时这份手序的指纹（草稿认「是在哪份手序上改的」，见 <see cref="BaseFor"/>）。</summary>
    public string Base { get; private set; } = string.Empty;

    /// <summary>最后一次存进游戏的那份的指纹（游戏下次用它打开时也算对得上）；没存过为空串。</summary>
    public string SavedBase { get; set; } = string.Empty;

    /// <summary>作者、说明、文件名和最后一次保存（或打开）时不一样（键位的改动看 <see cref="EditHistory.Dirty"/>）。</summary>
    public bool MetaDirty => (Author, Comment, FileName) != _savedMeta;

    /// <summary>
    /// 和打开时完全一样（键位、作者、说明、文件名都没变，也没有看过的待检查）：不用留进度。
    /// </summary>
    public bool Untouched => _notes.All(n => !n.Changed && !n.Confirmed)
        && Author == OpenedAuthor && Comment == OpenedComment && FileName == OpenedFileName;

    /// <summary>从游戏导出的一种键数的会话建文档（<see cref="SessionVariant"/>：手序、哪些是自动补齐的、键位、参考排法、文件名）。</summary>
    public static EditDocument FromVariant(SessionVariant variant) =>
        new(variant.Fingering, variant.FromAuto, variant.AdditionalReferences, variant.KeyLabels, variant.FileName, variant.UsedFile, variant.Id);

    /// <summary>从一份手序建文档（单独打开的文件、测试）。</summary>
    /// <param name="fromAuto">和音符一一对应，哪些是自动补齐的；不给就都不是。</param>
    public static EditDocument FromFingering(CustomFingering fingering, IReadOnlyList<bool>? fromAuto = null,
        IReadOnlyDictionary<string, IReadOnlyList<PlannedNote>>? references = null, IReadOnlyList<string>? keyLabels = null,
        string fileName = "", string usedFile = "", string sessionId = "") =>
        new(fingering, fromAuto, references, keyLabels, fileName, usedFile, sessionId);

    /// <summary>
    /// 记下现在的作者、说明、文件名和这份手序的指纹，当作「打开时的样子」（打开后改了文件名、放弃草稿时再记一次）。
    /// </summary>
    public void Remember()
    {
        OpenedAuthor = Author;
        OpenedComment = Comment;
        OpenedFileName = FileName;
        Base = BaseFor(FileName);
        SavedBase = string.Empty;
        MarkMetaSaved();
    }

    /// <summary>现在的作者、说明、文件名记成已保存（存进游戏后、套上已保存的进度后）。</summary>
    public void MarkMetaSaved() => _savedMeta = (Author, Comment, FileName);

    /// <summary>一起改作者、说明、文件名（套上进度、放弃进度时）。</summary>
    internal void SetMeta(string author, string comment, string fileName)
    {
        Author = author;
        Comment = comment;
        FileName = fileName;
    }

    /// <summary>这几个音符不再算看过（放弃套上的进度时）。</summary>
    internal void Unconfirm(IEnumerable<int> ids)
    {
        foreach (var id in ids)
        {
            _notes[id].Confirmed = false;
        }

        MarkReview();
    }

    /// <summary>
    /// 现在这份手序存成 <paramref name="fileName"/> 时的指纹：键数、作者、说明、每个音符的砖号和键、文件名有一样不同就是另一份；
    /// 左撇子的先镜像成右手（游戏里切换惯用手不算换了一份）。保存时先记下内容，存成什么名字要等写完才知道。
    /// </summary>
    public string BaseFor(string fileName) => "b" + Hex(Hash(FingeringText(includeHolds: true) + "|" + fileName), 12);

    /// <summary>音符总数、改过的、自动补齐的。</summary>
    public EditStats Stats() => new(_notes.Count, _notes.Count(n => n.Changed), _notes.Count(n => n.Filled));

    /// <summary>改键、撤销重做或确认都会更改选区统计。确认不进撤销栈，不能只看撤销步号。</summary>
    internal int NoteRevision { get; private set; }

    /// <summary>重算每个音符还要不要检查。<see cref="EditHistory"/> 每次改动后自动调用。</summary>
    public void MarkReview()
    {
        NoteRevision++;
        foreach (var n in _notes)
        {
            n.NeedsReview = n.Filled && !n.Confirmed && !n.Changed;
        }
    }

    /// <summary>这几个音符看过了：自动补齐的记成确认过。返回新确认了几个。</summary>
    public int Confirm(IEnumerable<EditNote> notes)
    {
        var count = 0;
        foreach (var n in notes)
        {
            if (n.Filled && !n.Confirmed)
            {
                n.Confirmed = true;
                count++;
            }
        }

        if (count > 0)
        {
            MarkReview();
        }

        return count;
    }

    /// <summary>待检查的位置（音符 Id，按顺序）：还要检查的自动补齐音符，连着的一段只算一处，取开头。</summary>
    public IReadOnlyList<int> ReviewList()
    {
        var ids = new List<int>();
        var last = false;
        foreach (var n in _notes)
        {
            if (n.NeedsReview && !last)
            {
                ids.Add(n.Id);
            }

            last = n.NeedsReview;
        }

        return ids;
    }

    /// <summary>下一处待检查：<paramref name="from"/>（当前选中的音符）后面的第一处，到尾了从头再来；没有为 -1。</summary>
    public static int NextReview(IReadOnlyList<int> list, int from)
    {
        if (list.Count == 0)
        {
            return -1;
        }

        foreach (var id in list)
        {
            if (id > from)
            {
                return id;
            }
        }

        return list[0];
    }

    private readonly Dictionary<string, IReadOnlyDictionary<int, ReferenceNote>> _draftRefs = new(StringComparer.Ordinal);

    public void ClearReferenceDrafts() => _draftRefs.Clear();

    public bool IsDraftReference(string name) => _draftRefs.ContainsKey(name);

    public void UseReferenceDraft(string name, EditDocument draft)
    {
        if (!References.ContainsKey(name) || draft.Keys != Keys || draft.Signature != Signature) return;
        _draftRefs[name] = draft.Notes.ToDictionary(n => n.Tile, n => new ReferenceNote(n.LastTile, n.Lanes));
    }

    /// <summary>参考排法 <paramref name="which"/> 在这个音符上的键；分组或键的个数不一样时为 null（不能套）。</summary>
    public IReadOnlyList<LanePress>? ReferenceLanes(EditNote note, string which) =>
        (_draftRefs.TryGetValue(which, out var map) || References.TryGetValue(which, out map)) && map.TryGetValue(note.Tile, out var r) && r.LastTile == note.LastTile && r.Lanes.Count == note.Lanes.Count
            ? r.Lanes
            : null;

    /// <summary>轨道属于哪只手：0 左、1 右（左边一半是左手）。</summary>
    public int HandOf(int lane) => lane * 2 < Keys ? 0 : 1;

    /// <summary>写回一份手序（保存、存进游戏），格式和 Mod 写的一样；<paramref name="updatedAt"/> 是保存时间。</summary>
    public CustomFingering ToFingering(DateTimeOffset updatedAt)
    {
        var f = new CustomFingering
        {
            Keys = Keys,
            LeftHanded = LeftHanded,
            Song = Song,
            Artist = Artist,
            Charter = Charter,
            Author = Author,
            Comment = Comment,
            UpdatedAt = updatedAt,
        };
        f.Charts.AddRange(Charts);
        f.Hits.AddRange(Hits);
        foreach (var n in _notes)
        {
            var note = new PlannedNote(n.Tile, Hits[n.First].Time) { LastTileIndex = n.LastTile };
            foreach (var l in n.Lanes)
            {
                note.Lanes[l.Lane] = l.Hold;
            }

            f.Notes.Add(note);
        }

        foreach (var p in Extra.Properties())
        {
            f.Extra[p.Name] = p.Value.DeepClone();
        }

        return f;
    }

    /// <summary>一份手序的内容（不含文件名）：键数、作者、说明、每个音符的砖号和键，左撇子的先镜像成右手。</summary>
    private string FingeringText(bool includeHolds = false)
    {
        var sb = new StringBuilder(JsonConvert.SerializeObject(new object[] { Keys, Author, Comment }));
        sb.Append('|');
        foreach (var n in _notes)
        {
            sb.Append(n.Tile).Append(',').Append(n.LastTile).Append(':');
            // 进度文件名沿用旧算法。判断能否自动套用时，另比对多押中每个键的长短顺序。
            // 只看相对顺序，整体变速不算换手序。
            int Lane(LanePress l) => LeftHanded ? Keys - 1 - l.Lane : l.Lane;
            if (n.Lanes.Count == 1) sb.Append(Lane(n.Lanes[0]));
            else
            {
                var ordered = n.Lanes.OrderBy(Lane);
                sb.Append(string.Join("+", ordered.Select(Lane)));
                if (includeHolds && n.Lanes.Any(l => l.Hold > 0))
                {
                    var lengths = ordered.Select(l => Math.Round(l.Hold, 6)).ToArray();
                    if (lengths.Any(h => h != lengths[0]))
                        sb.Append('@').Append(string.Join("+", lengths.Select(h => lengths.Count(v => v < h))));
                }
            }
            sb.Append(';');
        }

        return sb.ToString();
    }

    /// <summary>这一关砖块的指纹：砖数加「砖号、到达时间（毫秒）、有没有长按」的 SHA-256 前 12 个字节。</summary>
    public static string SignatureOf(IReadOnlyList<TileHit> hits)
    {
        var sb = new StringBuilder();
        foreach (var h in hits)
        {
            sb.Append(h.TileIndex).Append(',').Append(Math.Floor((h.Time * 1000) + 0.5).ToString("R", System.Globalization.CultureInfo.InvariantCulture))
                .Append(',').Append(h.HoldSeconds > 0 ? '1' : '0').Append(';');
        }

        return hits.Count + "-" + Hex(Hash(sb.ToString()), 12);
    }

    private static List<EditNote> BuildNotes(CustomFingering fingering, IReadOnlyList<TileHit> hits, IReadOnlyList<bool>? fromAuto)
    {
        var index = new Dictionary<int, int>(hits.Count);
        for (var i = 0; i < hits.Count; i++)
        {
            index[hits[i].TileIndex] = i;
        }

        var notes = new List<EditNote>(fingering.Notes.Count);
        var next = 0;
        foreach (var p in fingering.Notes)
        {
            if (!index.TryGetValue(p.TileIndex, out var first) || first != next || !index.TryGetValue(p.LastTileIndex, out var last) || last < first)
            {
                throw new ArgumentException($"音符（砖 {p.TileIndex}）没有接着上一个音符，手序必须按顺序覆盖全部砖块", nameof(fingering));
            }

            var lanes = LanePresses.Sorted(p.Lanes.Select(kv => new LanePress(kv.Key, kv.Value)));
            var filled = fromAuto != null && notes.Count < fromAuto.Count && fromAuto[notes.Count];
            notes.Add(new EditNote(notes.Count, first, last, hits[first], hits[last], lanes, filled));
            next = last + 1;
        }

        if (next != hits.Count)
        {
            throw new ArgumentException("音符没有覆盖到最后一块砖", nameof(fingering));
        }

        return notes;
    }

    /// <summary>参考排法按起始砖记；砖号不在这一关、分组反了、键数超出、键重复、长按无效的音符不收。</summary>
    private static IReadOnlyDictionary<string, IReadOnlyDictionary<int, ReferenceNote>> BuildReferences(
        IReadOnlyDictionary<string, IReadOnlyList<PlannedNote>>? references, IReadOnlyList<TileHit> hits, int keys)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<int, ReferenceNote>>(StringComparer.Ordinal);
        if (references == null)
        {
            return result;
        }

        var tiles = new HashSet<int>(hits.Select(h => h.TileIndex));
        foreach (var kv in references)
        {
            var map = new Dictionary<int, ReferenceNote>();
            foreach (var n in kv.Value)
            {
                var lanes = n.Lanes;
                if (!tiles.Contains(n.TileIndex) || !tiles.Contains(n.LastTileIndex) || n.LastTileIndex < n.TileIndex || lanes.Count == 0 || lanes.Count > keys
                    || lanes.Any(l => l.Key < 0 || l.Key >= keys || double.IsNaN(l.Value) || double.IsInfinity(l.Value) || l.Value < 0))
                {
                    continue;
                }

                map[n.TileIndex] = new ReferenceNote(n.LastTileIndex, LanePresses.Sorted(lanes.Select(l => new LanePress(l.Key, l.Value))));
            }

            if (map.Count > 0)
            {
                result[kv.Key] = map;
            }
        }

        return result;
    }

    private static byte[] Hash(string text)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(Encoding.UTF8.GetBytes(text));
    }

    private static string Hex(byte[] bytes, int count)
    {
        var sb = new StringBuilder(count * 2);
        for (var i = 0; i < count; i++)
        {
            sb.Append(bytes[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }
}
