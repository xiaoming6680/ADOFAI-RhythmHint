using System.Text.RegularExpressions;

namespace RhythmHint.Core.Tests;

/// <summary>
/// 设置窗口的搜索和「遇到问题」（2026-12-13 用户：要确保搜索能搜到对应的选项）：读 Mod 源码核对，
/// 搜索表里每一项、每个问题要闪的那几行，在设置页上都真的有一个同名的控件或标记，跳过去能找到；常见说法要能搜到对应的设置。
/// </summary>
public class SettingsSearchTests
{
    private static readonly string Root = FindRoot();

    private static string ModDir => Path.Combine(Root, "src", "RhythmHint.Mod");

    private static string HomeSource => File.ReadAllText(Path.Combine(ModDir, "SettingsWindow.Home.cs"));

    /// <summary>除首页（搜索表本身）以外的设置窗口源码：控件和标记的 id 都写在这些文件里。</summary>
    private static string PageSources() => string.Join("\n", Directory.GetFiles(ModDir, "*.cs", SearchOption.AllDirectories)
        .Where(f => !Path.GetFileName(f).Equals("SettingsWindow.Home.cs", StringComparison.Ordinal)
            && !Path.GetRelativePath(ModDir, f).StartsWith("bin", StringComparison.OrdinalIgnoreCase)
            && !Path.GetRelativePath(ModDir, f).StartsWith("obj", StringComparison.OrdinalIgnoreCase))
        .Select(File.ReadAllText));

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("找不到仓库根目录（Directory.Build.props）");
    }

    /// <summary>搜索表（Catalog）里的每一项：id、标题、常见说法。</summary>
    private static List<(string Id, string Title, string Keys)> Entries() =>
        Regex.Matches(HomeSource, @"new Entry\(""(\w+)"", Category\.\w+, Lang\.T\(""([^""]*)""\), Lang\.T\(""([^""]*)""\)")
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value)).ToList();

    [Fact]
    public void EveryEntryPointsAtSomethingOnThePage()
    {
        var pages = PageSources();
        var entries = Entries();
        Assert.True(entries.Count > 40, $"只读到 {entries.Count} 项，搜索表的写法变了？");
        var missing = entries.Where(e => !pages.Contains("\"" + e.Id + "\"", StringComparison.Ordinal)).Select(e => e.Id).ToList();
        Assert.True(missing.Count == 0, "搜索表里这些项在设置页上找不到同名的控件或标记：" + string.Join(", ", missing));
    }

    [Fact]
    public void EveryProblemFlashesRowsThatExist()
    {
        var pages = PageSources();
        var flashes = Regex.Matches(HomeSource, @"new\[\] \{ ((?:""\w+""(?:, )?)+) \}\)")
            .SelectMany(m => Regex.Matches(m.Groups[1].Value, @"""(\w+)""").Select(x => x.Groups[1].Value)).Distinct().ToList();
        Assert.NotEmpty(flashes);
        var missing = flashes.Where(id => !pages.Contains("\"" + id + "\"", StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, "「遇到问题」要闪的这些行在设置页上找不到：" + string.Join(", ", missing));
    }

    [Theory]
    [InlineData("底力", "reset")]
    [InlineData("地力", "reset")]
    [InlineData("体力", "reset")]
    [InlineData("纵连", "jack")]
    [InlineData("一号", "zoneset")]
    [InlineData("互换", "zoneset")]
    [InlineData("中指", "first")]
    [InlineData("左撇子", "hand")]
    [InlineData("双押", "chordhand")]
    [InlineData("多押优先", "chordFollow")]
    [InlineData("跟随交替", "chordFollow")]
    [InlineData("伪双押", "angle")]
    [InlineData("轮指", "roll")]
    [InlineData("4K 用指", "fingers4")]
    [InlineData("用指预设", "fingers4")]
    [InlineData("手序示例", "fingers4")]
    [InlineData("自定义", "fingers4")]
    [InlineData("原排", "fingers4")]
    [InlineData("交替换指", "fingers4")]
    [InlineData("右轮反向", "fingers4")]
    [InlineData("交替最短长度", "fingers4")]
    [InlineData("回拍", "fingers4")]
    [InlineData("节奏分界", "ruler")]
    [InlineData("重音", "rstyle")]
    [InlineData("多K", "keyn")]
    [InlineData("重排", "rebuild")]
    [InlineData("上落", "dir")]
    [InlineData("判定线在上", "dir")]
    [InlineData("反向", "dir")]
    public void CommonWordsFindTheSetting(string word, string id)
    {
        // 同首页的匹配：标题和常见说法里含有这个词（简体中文界面）
        var hits = Entries().Where(e => (e.Title + " " + e.Keys).Contains(word, StringComparison.OrdinalIgnoreCase)).Select(e => e.Id).ToList();
        Assert.Contains(id, hits);
    }
}
