using System;
using System.IO;
using System.Text;

namespace RhythmHint.Core;

public enum ExportFormat { Fingering, Malody, Mania, Bundle, Phira }

/// <summary>只向导出目录写新文件，不覆盖已有文件，也不改变本关在用的手序和保存状态。</summary>
public static class EditorExport
{
    public static string ExtensionFor(ExportFormat format) => format switch
    {
        ExportFormat.Fingering => EditSaver.Extension,
        ExportFormat.Bundle => FingeringShare.Extension,
        ExportFormat.Malody => ".mcz",
        ExportFormat.Mania => ".osz",
        ExportFormat.Phira => ".pez",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>从其它格式粘贴完整文件名时，只取主名。后缀统一由当前选择的格式决定。</summary>
    public static string EditableStem(string input)
    {
        var stem = input.TrimEnd();
        var original = stem.Length;
        while (true)
        {
            var length = stem.EndsWith(FingeringShare.Extension, StringComparison.OrdinalIgnoreCase) ? FingeringShare.Extension.Length
                : stem.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? 4
                : stem.EndsWith(EditSaver.Extension, StringComparison.OrdinalIgnoreCase) ? EditSaver.Extension.Length
                : stem.EndsWith(".mcz", StringComparison.OrdinalIgnoreCase) || stem.EndsWith(".osz", StringComparison.OrdinalIgnoreCase)
                    || stem.EndsWith(".pez", StringComparison.OrdinalIgnoreCase) ? 4 : 0;
            if (length == 0) return original == stem.Length ? input : stem.TrimStart();
            stem = stem.Substring(0, stem.Length - length).TrimEnd();
        }
    }

    public static bool ValidStem(string stem) => EditSaver.ValidName(stem.Trim() + EditSaver.Extension);

    /// <summary>在编辑线程截取当下的手序，返回的写入操作可在后台执行。与游戏保存使用相同的序列化方式。</summary>
    public static Func<string> PrepareFingering(EditDocument doc, string folder, string fileStem, DateTimeOffset now)
    {
        var snapshot = doc.ToFingering(now);
        return () => WriteNew(folder, fileStem, EditSaver.Extension, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(snapshot.ToJson());
        });
    }

    internal static string WriteNew(string folder, string fileStem, string extension, Action<Stream> write)
    {
        var stem = EditableStem(fileStem).Trim();
        if (!ValidStem(stem) || stem.Length + extension.Length > 255) throw new ArgumentException(nameof(fileStem));
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write)) write(file);
            var path = Path.Combine(folder, stem + extension);
            for (var i = 2; File.Exists(path) || Directory.Exists(path); i++)
            {
                var suffix = " (" + i + ")" + extension;
                var length = Math.Min(stem.Length, 255 - suffix.Length);
                if (char.IsHighSurrogate(stem[length - 1])) length--;
                path = Path.Combine(folder, stem.Substring(0, length) + suffix);
            }
            File.Move(temporary, path);
            return path;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
