using System;
using System.IO;

namespace RhythmHint.Core;

/// <summary>
/// 游戏内手序编辑器的「保存」：直接写进游戏的手序文件夹（网页版要选文件夹、游戏装在 Program Files 时还要走中转文件夹，游戏里都不用了）。
/// 文件名按 <see cref="FingeringInbox.SaveName"/>：同名的是另一首谱、别的键数或别人的手序时另存「名字 (2).json」……，
/// 游戏这一关正用着的那份直接覆盖，自动补齐过的手序首次保存为副本。写文件用 AtomicFile，防止写到一半退出。
/// </summary>
public static class EditSaver
{
    /// <summary>弹窗内的临时输入。保存成功之前不修改文档或草稿。</summary>
    public readonly record struct Input(string FileName, string Author, string Comment);

    /// <summary>玩家看到的最终文件名和是否覆盖。</summary>
    public readonly record struct Target(string Name, bool Exists);

    public const string Extension = ".json";

    /// <summary>可编辑的主名。粘贴完整文件名时移除末尾的后缀，保留名称内部的点和正在输入的空格。</summary>
    public static string EditableStem(string input)
    {
        var stem = input.TrimEnd();
        if (!stem.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) return input;
        do
        {
            stem = stem.Substring(0, stem.Length - Extension.Length).TrimEnd();
        }
        while (stem.EndsWith(Extension, StringComparison.OrdinalIgnoreCase));

        return stem.TrimStart();
    }

    public static string FileNameFromInput(string input) => EditableStem(input).Trim() + Extension;

    public static bool ValidName(string name) =>
        EditDraft.UsableFileName(name) && name.Substring(0, name.Length - 5).Trim(' ', '.').Length > 0;

    private static void CheckName(string name)
    {
        if (!ValidName(name))
        {
            throw new ArgumentException("无效的手序文件名", nameof(name));
        }
    }

    /// <summary>
    /// 作者填成 <paramref name="author"/> 存的话会存成哪个文件名（保存对话框里提前显示：文件夹里同名的是别人的手序时会另存「名字 (2).json」）。
    /// 只算不写，文档不变；文件夹还不存在时就是文档的文件名。同名的已有 99 份时抛 <see cref="IOException"/>。
    /// </summary>
    public static string TargetName(EditDocument doc, string folder, string author, DateTimeOffset now) =>
        PrepareNameCheck(doc, folder, author, now)?.Invoke() ?? doc.FileName;

    /// <summary>
    /// 同名文件不存在时直接用原名，无需序列化整首谱。重名时取一份独立快照，
    /// 返回的只读检查可以放在后台跑。实际保存仍会按当时的文件和内容重新选名。
    /// </summary>
    public static Func<string>? PrepareNameCheck(EditDocument doc, string folder, string author, DateTimeOffset now, string? fileName = null)
    {
        var name = fileName ?? doc.FileName;
        CheckName(name);
        if (!File.Exists(Path.Combine(folder, name)))
        {
            return null;
        }

        var file = doc.ToFingering(now);
        file.Author = author;
        var used = doc.UsedFile;
        var copy = doc.NeedsRepairCopy;
        return () => FingeringInbox.SaveName(folder, name, file.ToJson(), used, copy);
    }

    /// <summary>
    /// 存进 <paramref name="folder"/>，返回存成的文件名。另存成了别的名字时文档的文件名跟着改；记下存进去的这份的指纹（下次用它打开时进度也认得），
    /// 撤销栈记成已保存。写不进去、同名的已有 99 份时抛 <see cref="IOException"/> 或 <see cref="UnauthorizedAccessException"/>，文档不变。
    /// </summary>
    public static string Save(EditDocument doc, EditHistory history, string folder, DateTimeOffset now) =>
        SaveAs(doc, history, folder, now, new Input(doc.FileName, doc.Author, doc.Comment))!;

    /// <summary>按弹窗输入保存。文件夹在预览后变过、需要改名或改为覆盖时返回 null，留给玩家重新确认。</summary>
    public static string? SaveAs(EditDocument doc, EditHistory history, string folder, DateTimeOffset now, Input input, Target? confirmed = null)
    {
        CheckName(input.FileName);
        var step = history.Current;
        var file = doc.ToFingering(now);
        file.Author = input.Author;
        file.Comment = input.Comment;
        var text = file.ToJson();
        var copy = doc.NeedsRepairCopy;
        var name = FingeringInbox.SaveName(folder, input.FileName, text, doc.UsedFile, copy);
        var path = Path.Combine(folder, name);
        if (confirmed is { } target && target != new Target(name, File.Exists(path)))
        {
            return null;
        }

        Directory.CreateDirectory(folder);
        AtomicFile.WriteAllText(path, text, replace: !copy && (confirmed?.Exists ?? true));
        doc.SetMeta(input.Author, input.Comment, name);
        doc.SavedBase = doc.BaseFor(name);
        history.MarkSaved(step);
        doc.MarkMetaSaved();
        return name;
    }
}
