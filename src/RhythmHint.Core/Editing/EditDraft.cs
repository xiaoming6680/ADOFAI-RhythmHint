using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core;

/// <summary>进度里一个音符：第一块、最后一块砖号，按哪几个键，改没改过，各键的长按（没有长按时为 null）。</summary>
public readonly record struct DraftTile(int Tile, int LastTile, IReadOnlyList<int> Lanes, bool Changed, IReadOnlyList<double>? Holds);

/// <summary>
/// 改到一半的进度（网页版的草稿，model.js 的 draftOf 等）：这一关在编辑器里现在的样子，关掉编辑器、下次打开同一关时接着改。
/// 存全部音符而不只是改过的：游戏重新载入这一关时原来的排法可能变了，照样能还原；按砖号记，多押分组变了也能逐条对上。
/// 记着打开时那份手序的指纹（<see cref="Base"/>）和最后存进游戏的那份（<see cref="SavedBase"/>）：对得上才自动套，对不上先问玩家。
/// 不再写网页版给 1.3.1 读的 lanes（2026-12-14 用户：浏览器里的旧草稿不迁移）。
/// </summary>
public sealed class EditDraft
{
    public const string Format = "rhythmhint-editor-progress";
    public const int Version = 1;

    private static readonly Regex Reserved = new(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\s*(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>存在哪一份里（<see cref="EditDocument.DraftId"/>）。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>这一关的 Id（<see cref="EditDocument.SessionId"/>）。</summary>
    public string Session { get; set; } = string.Empty;

    /// <summary>这一关砖块的指纹（<see cref="EditDocument.Signature"/>）。</summary>
    public string Signature { get; set; } = string.Empty;

    /// <summary>当时的惯用手：和这次不同时先镜像再套上。</summary>
    public bool LeftHanded { get; set; }

    public List<DraftTile> Tiles { get; } = new();

    public string? Author { get; set; }

    public string? Comment { get; set; }

    public string? FileName { get; set; }

    /// <summary>看过的自动补齐音符（第一块、最后一块砖号）。</summary>
    public List<(int Tile, int LastTile)> Confirmed { get; } = new();

    /// <summary>和存进游戏的文件一样。</summary>
    public bool Saved { get; set; }

    /// <summary>和打开时相比改了几处（列表里显示进度用）。</summary>
    public int Changed { get; set; }

    /// <summary>最后改动的时间。</summary>
    public DateTimeOffset Time { get; set; }

    public string Base { get; set; } = string.Empty;

    public string SavedBase { get; set; } = string.Empty;

    /// <summary>记下这一份现在的样子。<paramref name="saved"/>：和存进游戏的一样。</summary>
    public static EditDraft Of(EditDocument doc, bool saved, DateTimeOffset time)
    {
        var draft = new EditDraft
        {
            Id = doc.DraftId,
            Session = doc.SessionId,
            Signature = doc.Signature,
            LeftHanded = doc.LeftHanded,
            Author = doc.Author,
            Comment = doc.Comment,
            FileName = doc.FileName,
            Saved = saved,
            Time = time,
            Base = doc.Base,
            SavedBase = doc.SavedBase,
        };
        draft.Tiles.Capacity = doc.Notes.Count;
        foreach (var n in doc.Notes)
        {
            var count = n.Lanes.Count;
            var lanes = new int[count];
            double[]? holds = null;
            for (var i = 0; i < count; i++)
            {
                var press = n.Lanes[i];
                lanes[i] = press.Lane;
                if (press.Hold > 0) holds ??= new double[count];
            }
            if (holds != null)
            {
                for (var i = 0; i < count; i++) holds[i] = Math.Round(n.Lanes[i].Hold, 6);
            }

            var changed = n.Changed;
            if (changed) draft.Changed++;
            draft.Tiles.Add(new DraftTile(n.Tile, n.LastTile, lanes, changed, holds));
            if (n.Confirmed)
            {
                draft.Confirmed.Add((n.Tile, n.LastTile));
            }
        }

        return draft;
    }

    /// <summary>是在现在打开的这份手序上改的：和打开时的指纹，或者上次存进游戏的那份一样。</summary>
    public bool Matches(EditDocument doc) => Base.Length > 0 && (Base == doc.Base || (SavedBase.Length > 0 && SavedBase == doc.Base));

    /// <summary>
    /// 这份进度和现在不一样的音符（可撤销地套上去）；不是这一关的为 null。按砖号对：分组变了、对不上的音符不套，
    /// 其中玩家改过的个数记在 <see cref="EditChange.Missed"/>（提示玩家；没改过的对不上不算丢）。当时的惯用手和这次不同时先镜像。
    /// </summary>
    public EditChange? ChangeFor(EditDocument doc)
    {
        if (!((Session.Length > 0 && Session == doc.SessionId) || (Signature.Length > 0 && Signature == doc.Signature)))
        {
            return null;
        }

        var byTile = doc.Notes.ToDictionary(n => n.Tile);
        var mirror = LeftHanded != doc.LeftHanded;
        var change = new EditChange();
        foreach (var entry in Tiles)
        {
            LanePress[]? lanes = null;
            if (byTile.TryGetValue(entry.Tile, out var note) && note.LastTile == entry.LastTile)
            {
                var targets = entry.Lanes.Select(l => mirror ? doc.Keys - 1 - l : l).ToArray();
                lanes = entry.Holds != null && entry.Holds.Count == targets.Length
                    ? EditOps.WithHolds(doc, note, targets.Select((l, i) => new LanePress(l, entry.Holds[i])).ToArray())
                    : EditOps.WithLanes(doc, note, targets.OrderBy(l => l).ToArray());
            }

            if (lanes == null)
            {
                if (entry.Changed)
                {
                    change.Missed++; // 分组变了（或这一条坏了）：不套，改过的告诉玩家没接上
                }

                continue;
            }

            if (!LanePresses.Same(lanes, note!.Lanes))
            {
                change[note.Id] = lanes;
            }
        }

        return change;
    }

    /// <summary>进度里的作者、说明、文件名；没记的、文件名不能用的照这一次打开时的。</summary>
    public (string Author, string Comment, string FileName) MetaFor(EditDocument doc) =>
        (Author ?? doc.Author, Comment ?? doc.Comment, FileName != null && UsableFileName(FileName) ? FileName : doc.FileName);

    /// <summary>进度里记着看过的自动补齐音符（按砖号对上的音符 Id）。</summary>
    public IReadOnlyList<int> ConfirmedFor(EditDocument doc)
    {
        var byTile = doc.Notes.ToDictionary(n => n.Tile);
        return Confirmed.Where(c => byTile.TryGetValue(c.Tile, out var n) && n.Filled && n.LastTile == c.LastTile)
            .Select(c => byTile[c.Tile].Id).ToArray();
    }

    /// <summary>
    /// 放弃套上的进度时要改回去的：套上时改过的音符，之后没再改过的改回套上前的样子；之后又改过的留着（那是新改的）。
    /// </summary>
    public static EditChange UndoRestore(EditDocument doc, EditChange restored, IReadOnlyDictionary<int, IReadOnlyList<LanePress>> before)
    {
        var change = new EditChange();
        foreach (var kv in restored)
        {
            if (kv.Key < doc.Notes.Count && before.TryGetValue(kv.Key, out var old) && LanePresses.Same(doc.Notes[kv.Key].Lanes, kv.Value))
            {
                change[kv.Key] = old;
            }
        }

        return change;
    }

    /// <summary>进度太多时删哪些：留 <paramref name="keep"/> 份，先删已保存的（游戏里有文件），再删没保存的，各自从最久没改的删起；<paramref name="protect"/> 不删。</summary>
    public static IReadOnlyList<string> ToDrop(IEnumerable<(string Id, bool Saved, DateTimeOffset Time)> list, int keep, string protect)
    {
        var all = list.ToList();
        var extra = all.Count - keep;
        if (extra <= 0)
        {
            return Array.Empty<string>();
        }

        return all.Where(d => d.Id != protect).OrderByDescending(d => d.Saved).ThenBy(d => d.Time).Take(extra).Select(d => d.Id).ToArray();
    }

    private static readonly char[] InvalidFileChars = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };

    public static bool InvalidFileCharacters(string name) => name.IndexOfAny(InvalidFileChars) >= 0 || name.Any(c => c < 0x20);

    /// <summary>进度里记的文件名能不能直接用：.json 结尾、没有路径符号和控制字符、不是 Windows 的保留名。</summary>
    public static bool UsableFileName(string name) =>
        name.Length > 5 && name.Length <= 255 && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        && !InvalidFileCharacters(name) && !Reserved.IsMatch(name);

    public string ToJson()
    {
        var o = new JObject
        {
            ["format"] = Format,
            ["version"] = Version,
            ["id"] = Id,
            ["session"] = Session,
            ["signature"] = Signature,
            ["leftHanded"] = LeftHanded,
            ["author"] = Author,
            ["comment"] = Comment,
            ["fileName"] = FileName,
            ["saved"] = Saved,
            ["changed"] = Changed,
            ["time"] = Time.ToUnixTimeMilliseconds(),
            ["base"] = Base,
            ["savedBase"] = SavedBase,
        };
        // 数万音符直接写到输出流，避免为每个值建立整棵 JToken 树。
        using var text = new System.IO.StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        using var writer = new JsonTextWriter(text);
        writer.WriteStartObject();
        foreach (var property in o.Properties()) property.WriteTo(writer);
        writer.WritePropertyName("tiles");
        writer.WriteStartArray();
        foreach (var t in Tiles)
        {
            writer.WriteStartArray();
            writer.WriteValue(t.Tile);
            writer.WriteValue(t.LastTile);
            writer.WriteStartArray();
            for (var i = 0; i < t.Lanes.Count; i++) writer.WriteValue(t.Lanes[i]);
            writer.WriteEndArray();
            if (t.Changed || t.Holds != null) writer.WriteValue(t.Changed ? 1 : 0);
            if (t.Holds != null)
            {
                writer.WriteStartArray();
                for (var i = 0; i < t.Holds.Count; i++) writer.WriteValue(t.Holds[i]);
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
        writer.WritePropertyName("confirmed");
        writer.WriteStartArray();
        foreach (var (tile, last) in Confirmed)
        {
            writer.WriteStartArray();
            writer.WriteValue(tile);
            writer.WriteValue(last);
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return text.ToString();
    }

    /// <summary>读一份进度；不是进度文件、版本更新、读不出来时为 null。坏掉的单条跳过。</summary>
    public static EditDraft? Parse(string json)
    {
        JObject o;
        try
        {
            using var reader = new JsonTextReader(new System.IO.StringReader(json)) { DateParseHandling = DateParseHandling.None };
            o = JObject.Load(reader);
        }
        catch (JsonException)
        {
            return null;
        }

        if ((string?)o["format"] != Format || o["version"]?.Type != JTokenType.Integer || (int)o["version"]! > Version)
        {
            return null;
        }

        var draft = new EditDraft
        {
            Id = Text(o["id"]) ?? string.Empty,
            Session = Text(o["session"]) ?? string.Empty,
            Signature = Text(o["signature"]) ?? string.Empty,
            LeftHanded = o["leftHanded"]?.Type == JTokenType.Boolean && (bool)o["leftHanded"]!,
            Author = Text(o["author"]),
            Comment = Text(o["comment"]),
            FileName = Text(o["fileName"]),
            Saved = o["saved"]?.Type == JTokenType.Boolean && (bool)o["saved"]!,
            Changed = o["changed"]?.Type == JTokenType.Integer ? (int)o["changed"]! : 0,
            Time = o["time"]?.Type == JTokenType.Integer ? DateTimeOffset.FromUnixTimeMilliseconds((long)o["time"]!) : DateTimeOffset.MinValue,
            Base = Text(o["base"]) ?? string.Empty,
            SavedBase = Text(o["savedBase"]) ?? string.Empty,
        };
        if (o["tiles"] is JArray tiles)
        {
            foreach (var e in tiles.OfType<JArray>())
            {
                if (TryTile(e, out var tile))
                {
                    draft.Tiles.Add(tile);
                }
            }
        }

        if (o["confirmed"] is JArray confirmed)
        {
            foreach (var e in confirmed.OfType<JArray>())
            {
                if (e.Count == 2 && e[0].Type == JTokenType.Integer && e[1].Type == JTokenType.Integer)
                {
                    draft.Confirmed.Add(((int)e[0], (int)e[1]));
                }
            }
        }

        return draft;
    }

    private static string? Text(JToken? t) => t?.Type == JTokenType.String ? (string?)t : null;

    private static bool TryTile(JArray e, out DraftTile tile)
    {
        tile = default;
        if (e.Count < 3 || e[0].Type != JTokenType.Integer || e[1].Type != JTokenType.Integer || e[2] is not JArray lanes
            || lanes.Any(l => l.Type != JTokenType.Integer))
        {
            return false;
        }

        IReadOnlyList<double>? holds = null;
        if (e.Count > 4 && e[4] is JArray h && h.All(x => x.Type is JTokenType.Float or JTokenType.Integer))
        {
            holds = h.Select(x => (double)x).ToArray();
        }

        tile = new DraftTile((int)e[0], (int)e[1], lanes.Select(l => (int)l).ToArray(), e.Count > 3 && e[3].Type == JTokenType.Integer && (int)e[3] == 1, holds);
        return true;
    }
}

/// <summary>打开一关时，上次的进度怎么处理。</summary>
public enum DraftVerdict
{
    /// <summary>没有进度，或和这次打开的一样：不用管。</summary>
    Nothing,

    /// <summary>是在这份手序上改的：直接套上（<see cref="EditProgress.Apply"/>）。</summary>
    Restore,

    /// <summary>不是在这份手序上改的（换了一份手序、打开了别人的文件）：先问玩家要不要载入。</summary>
    Ask,
}

/// <summary>套上的进度（「放弃」时要用：<see cref="EditProgress.Discard"/>）。</summary>
public sealed class DraftRestore
{
    internal DraftRestore(EditChange restored, IReadOnlyDictionary<int, IReadOnlyList<LanePress>> before,
        (string Author, string Comment, string FileName) opened, IReadOnlyList<int> confirmed, bool saved)
    {
        Restored = restored;
        Before = before;
        Opened = opened;
        ConfirmedIds = confirmed;
        Saved = saved;
    }

    /// <summary>套上了几个音符。</summary>
    public int Count => Restored.Count;

    /// <summary>玩家改过、但分组变了没接上的音符个数（要提示玩家）。</summary>
    public int Missed => Restored.Missed;

    /// <summary>和存进游戏的文件一样（套上后不算没保存）。</summary>
    public bool Saved { get; }

    internal EditChange Restored { get; }

    internal IReadOnlyDictionary<int, IReadOnlyList<LanePress>> Before { get; }

    internal (string Author, string Comment, string FileName) Opened { get; }

    internal IReadOnlyList<int> ConfirmedIds { get; }
}

/// <summary>进度的接上、放弃、要不要写（app-draft.js 的 restoreDraft、applyDraft、discardDraft、writeDraft 里的规则）。</summary>
public static class EditProgress
{
    /// <summary>打开时这份进度怎么处理（<see cref="DraftVerdict"/>）。</summary>
    public static DraftVerdict Check(EditDocument doc, EditDraft? draft)
    {
        var change = draft?.ChangeFor(doc);
        if (change == null)
        {
            return DraftVerdict.Nothing;
        }

        if (draft!.Matches(doc))
        {
            return DraftVerdict.Restore;
        }

        return change.Count == 0 && !Differs(doc, draft.MetaFor(doc)) ? DraftVerdict.Nothing : DraftVerdict.Ask;
    }

    /// <summary>
    /// 套上进度（可撤销）：键位进撤销栈，作者、说明、文件名沿用进度里的（2026-11-19 评审：原来从历史接着改时存成默认名，
    /// 同一关两份文件），看过的待检查照样算看过，记下上次存进游戏的那份。进度和存进游戏的一样、也都接上了时不算没保存。
    /// 不是这一关的进度为 null。
    /// </summary>
    public static DraftRestore? Apply(EditDocument doc, EditHistory history, EditDraft draft)
    {
        var change = draft.ChangeFor(doc);
        if (change == null)
        {
            return null;
        }

        var opened = (doc.OpenedAuthor, doc.OpenedComment, doc.OpenedFileName);
        var meta = draft.MetaFor(doc);
        var confirmed = draft.ConfirmedFor(doc);
        doc.Confirm(confirmed.Select(id => doc.Notes[id]));
        doc.SavedBase = draft.SavedBase;
        var before = change.Keys.ToDictionary(id => id, id => doc.Notes[id].Lanes);
        history.Apply(change);
        doc.SetMeta(meta.Author, meta.Comment, meta.FileName);
        var saved = draft.Saved && change.Missed == 0; // 有没接上的改动时，和保存过的文件已经不一样
        if (saved)
        {
            history.MarkSaved();
            doc.MarkMetaSaved();
        }

        return new DraftRestore(change, before, opened, confirmed, saved);
    }

    /// <summary>
    /// 「放弃」套上的进度：套上时改过、之后没再动过的音符改回去，作者、说明、文件名回到打开时的，看过的待检查不再算看过。
    /// 返回是否和打开时一样了（一样了算已保存，界面删掉这份进度；之后又改了别处的照旧没保存，照现状写进度）。
    /// </summary>
    public static bool Discard(EditDocument doc, EditHistory history, DraftRestore restore)
    {
        var back = EditDraft.UndoRestore(doc, restore.Restored, restore.Before);
        history.Apply(back);
        doc.SetMeta(restore.Opened.Author, restore.Opened.Comment, restore.Opened.FileName);
        doc.Unconfirm(restore.ConfirmedIds);
        doc.SavedBase = string.Empty;
        doc.MarkMetaSaved();
        var clean = doc.Untouched;
        if (clean)
        {
            history.MarkSaved();
        }

        return clean;
    }

    /// <summary>现在要写下的进度；和打开时一样、也没有要保存的时为 null（不用记，删掉那一份）。</summary>
    public static EditDraft? ToWrite(EditDocument doc, EditHistory history, DateTimeOffset time)
    {
        var saved = !(history.Dirty || doc.MetaDirty);
        return saved && doc.Untouched ? null : EditDraft.Of(doc, saved, time);
    }

    private static bool Differs(EditDocument doc, (string Author, string Comment, string FileName) meta) =>
        meta.Author != doc.OpenedAuthor || meta.Comment != doc.OpenedComment || meta.FileName != doc.OpenedFileName;
}
