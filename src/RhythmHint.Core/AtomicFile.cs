using System.IO;
using System.Text;

namespace RhythmHint.Core;

/// <summary>
/// 整份换掉一个文件：先写临时文件，旧文件在时用 File.Replace 一步换上（不会出现旧的已删、新的还没移进来的空档），
/// 不在时直接移进来。中途被打断（退出游戏、断电）时旧文件还在，至多留下一个 .tmp。
/// 复现（2026-12-14 主会话审查）：手序、编辑进度、最近编辑原来都是先删旧文件再移临时文件，删完被打断就只剩 .tmp。
/// </summary>
public static class AtomicFile
{
    /// <summary>把 <paramref name="text"/> 写进 <paramref name="path"/>（UTF-8，不带 BOM）。</summary>
    public static void WriteAllText(string path, string text, bool replace = true)
        => Write(path, temp => File.WriteAllText(temp, text, new UTF8Encoding(false)), replace);

    internal static void WriteAllBytes(string path, byte[] bytes) =>
        Write(path, temp => File.WriteAllBytes(temp, bytes), replace: true);

    private static void Write(string path, System.Action<string> writeTemp, bool replace)
    {
        // 玩家输入的文件名可能已占满单个路径分量的 255 个字符，临时文件也须放在同一目录。
        var temp = Path.GetFileName(path).Length <= 251
            ? path + ".tmp"
            : Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, Path.GetRandomFileName() + ".tmp");
        writeTemp(temp);
        if (replace && File.Exists(path))
        {
            File.Replace(temp, path, null);
        }
        else
        {
            File.Move(temp, path);
        }
    }
}
