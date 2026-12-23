using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RhythmHint.Core;

/// <summary>
/// 改到一半的进度存在哪：一个文件夹里每份一个 <c>Id.json</c>（Id 是 <see cref="EditDocument.DraftId"/>）。
/// 网页版存在浏览器里，换浏览器、清缓存就没了；游戏内编辑器存成文件。放在哪个文件夹由 Mod 定。
/// 先写临时文件再换上，写到一半退出游戏不会留下半份。
/// </summary>
public sealed class EditProgressStore
{
    /// <summary>最多留几份（同网页版：原来从不删，越攒越多）。</summary>
    public const int MaxDrafts = 30;

    // 只认编辑器自己起的名字（谱面指纹、键数、文件名的哈希），不会指到文件夹外面
    private static readonly Regex SafeId = new(@"^[0-9a-z][0-9a-z.-]{0,119}\z", RegexOptions.CultureInvariant);

    private readonly string _folder;

    public EditProgressStore(string folder)
    {
        _folder = folder;
    }

    /// <summary>写下一份进度；Id 不合规时不写，返回 false。</summary>
    public bool Save(EditDraft draft)
    {
        if (!IsSafe(draft.Id))
        {
            return false;
        }

        Directory.CreateDirectory(_folder);
        var path = PathOf(draft.Id);
        AtomicFile.WriteAllText(path, draft.ToJson());
        return true;
    }

    /// <summary>读一份进度；没有、读不出来、Id 不合规时为 null。</summary>
    public EditDraft? Load(string id)
    {
        if (!IsSafe(id))
        {
            return null;
        }

        var path = PathOf(id);
        if (!File.Exists(path))
        {
            return null;
        }

        var draft = EditDraft.Parse(File.ReadAllText(path, Encoding.UTF8));
        return draft != null && draft.Id == id ? draft : null;
    }

    /// <summary>删掉一份进度（没有也不算错）。</summary>
    public void Delete(string id)
    {
        if (IsSafe(id) && File.Exists(PathOf(id)))
        {
            File.Delete(PathOf(id));
        }
    }

    /// <summary>文件夹里的每份进度（读不出来的不列）。</summary>
    public IReadOnlyList<EditDraft> List() => List(out _);

    private IReadOnlyList<EditDraft> List(out bool complete)
    {
        complete = true;
        if (!Directory.Exists(_folder))
        {
            return Array.Empty<EditDraft>();
        }

        var list = new List<EditDraft>();
        foreach (var path in Directory.GetFiles(_folder, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            if (!IsSafe(id))
            {
                continue;
            }

            try
            {
                var draft = EditDraft.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (draft != null && draft.Id == id)
                {
                    list.Add(draft);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 正被别的程序占着（杀毒软件在扫）：这次不列，下次再看
                complete = false;
            }
        }

        return list;
    }

    /// <summary>超过 <paramref name="keep"/> 份时删掉多的（先删已保存的、再删最久没改的，<paramref name="protect"/> 不删）。返回删了哪些。</summary>
    public IReadOnlyList<string> Prune(string protect, int keep = MaxDrafts)
    {
        // 先只数文件：没超过上限（几乎总是）就不读每份进度（2026-12-14 主会话审查：原来每写一次进度都把全部草稿读出来）
        if (!Directory.Exists(_folder) || Directory.GetFiles(_folder, "*.json").Length <= keep)
        {
            return Array.Empty<string>();
        }

        var drafts = List(out var complete);
        if (!complete) return Array.Empty<string>();
        var drop = EditDraft.ToDrop(drafts.Select(d => (d.Id, d.Saved, d.Time)), keep, protect);
        var deleted = new List<string>();
        foreach (var id in drop)
        {
            try
            {
                File.Delete(PathOf(id));
                deleted.Add(id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 删不掉（被占用）：下次再删
            }
        }

        return deleted;
    }

    private static bool IsSafe(string id) => !string.IsNullOrEmpty(id) && SafeId.IsMatch(id) && !id.Contains("..");

    private string PathOf(string id) => Path.Combine(_folder, id + ".json");
}
