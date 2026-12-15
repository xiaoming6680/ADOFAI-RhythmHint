using System.IO.Compression;
using System.Text;
using RhythmHint.Core;
using static RhythmHint.Core.Tests.EditFixture;

namespace RhythmHint.Core.Tests;

public sealed class FingeringShareTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rh-share-" + Guid.NewGuid().ToString("N"));
    private string Downloads => Path.Combine(_root, "Downloads");
    private string Hands => Path.Combine(_root, "Fingerings");
    private string Worlds => Path.Combine(_root, "Worlds");
    private string Level => Path.Combine(_root, "source", "自制.adofai");
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    public FingeringShareTests()
    {
        Directory.CreateDirectory(Downloads);
        Directory.CreateDirectory(Path.Combine(_root, "source", "图像"));
        File.WriteAllText(Level, """
            {"angleData":[0,90,180],"settings":{"songFilename":"song.ogg","previewImage":"图像/封面.png","bgVideo":"mv.mp4"},
             "actions":[{"eventType":"AddDecoration","decorationImage":"图像/封面.png"},{"eventType":"PlaySound","sound":"tap.wav"}]}
            """, Encoding.UTF8);
        foreach (var file in new[] { "song.ogg", "图像/封面.png", "mv.mp4", "tap.wav", "unused.png", "unrelated.txt", "backup.adofai" })
            File.WriteAllText(Path.Combine(_root, "source", file), file);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Bundle() => FingeringShare.Prepare(Doc(), Level, Downloads, "练习", Now)();

    [Fact]
    public void BundleOnlyIncludesDependenciesAndRestoresBothFilesAfterConfirmation()
    {
        var file = Bundle();
        Assert.EndsWith(".rhythmhint.zip", file);
        var preview = FingeringShare.Inspect(file);
        Assert.True(preview.Bundle);
        Assert.Equal(4, preview.AssetCount);
        Assert.False(Directory.Exists(Worlds));
        Assert.False(Directory.Exists(Hands));
        var saved = FingeringShare.Install(preview, Hands, Worlds);
        Assert.Equal(File.ReadAllBytes(Level), File.ReadAllBytes(saved.LevelPath!));
        Assert.Equal(5, Directory.GetFiles(Worlds, "*", SearchOption.AllDirectories).Length);
        foreach (var name in new[] { "song.ogg", "图像/封面.png", "mv.mp4", "tap.wav" })
            Assert.Equal(name, File.ReadAllText(Path.Combine(Path.GetDirectoryName(saved.LevelPath!)!, name)));
        Assert.Equal(Doc().ToFingering(Now).ToJson(), File.ReadAllText(Path.Combine(Hands, saved.Name)));
        Assert.True(FingeringShare.IsInstalled(preview, Hands, Worlds));
        Assert.Equal(saved, FingeringShare.Install(preview, Hands, Worlds));
        Assert.Single(Directory.GetFiles(Hands));
        Assert.Single(Directory.GetDirectories(Worlds));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void DownloadsIgnoreUnrelatedPartialNestedAndAlreadyImportedFiles()
    {
        File.WriteAllText(Path.Combine(Downloads, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(Downloads, "broken.rhythmhint.zip"), "bad");
        Directory.CreateDirectory(Path.Combine(Downloads, "nested"));
        EditorExport.PrepareFingering(Doc(), Path.Combine(Downloads, "nested"), "private", Now)();
        var scanner = new ShareDownloads();
        Assert.Empty(scanner.Scan(Downloads, Hands, Worlds, "").Items);
        var hand = EditorExport.PrepareFingering(Doc(), Downloads, "share", Now)();
        var prompt = scanner.Scan(Downloads, Hands, Worlds, "").Single;
        Assert.NotNull(prompt);
        Assert.False(prompt.Bundle);
        Assert.False(Directory.Exists(Hands));
        Assert.Empty(new ShareDownloads().Scan(Downloads, Hands, Worlds, prompt.ContentKey).Items);
        File.Copy(hand, Path.Combine(Downloads, "other.json"));
        Assert.Empty(scanner.Scan(Downloads, Hands, Worlds, "").Items);
        var installed = FingeringShare.Install(prompt, Hands, Worlds);
        Assert.Null(installed.LevelPath);
        Assert.Empty(new ShareDownloads().Scan(Downloads, Hands, Worlds, "").Items);
        var pack = Bundle();
        var levelPrompt = scanner.Scan(Downloads, Hands, Worlds, "").Single;
        Assert.Equal(pack, levelPrompt!.Source);
        Assert.Equal(installed.Name, FingeringShare.Install(levelPrompt, Hands, Worlds).Name);
        Assert.Empty(new ShareDownloads().Scan(Downloads, Hands, Worlds, "").Items);
    }

    [Fact]
    public void OneScanCollectsAllDistinctSharesAndOneInstallPreservesOtherVersions()
    {
        var first = Bundle();
        File.Copy(first, Path.Combine(Downloads, "copy.rhythmhint.zip"));
        var doc = Doc();
        doc.Author = "XIAOMING6680";
        var next = FingeringShare.Prepare(doc, Level, Downloads, "second", Now)();
        var standalone = Doc();
        standalone.Comment = "different";
        EditorExport.PrepareFingering(standalone, Downloads, "standalone", Now)();
        File.WriteAllText(Path.Combine(Downloads, "bad.json"), "not a fingering");
        var scanner = new ShareDownloads();
        var scan = scanner.Scan(Downloads, Hands, Worlds, "");
        Assert.Null(scan.Single);
        Assert.Equal(3, scan.Items.Count);
        Assert.Equal(2, scan.Items.Count(x => x.Bundle));
        Assert.Empty(scanner.Scan(Downloads, Hands, Worlds, "").Items);
        Assert.False(Directory.Exists(Hands));
        Assert.False(Directory.Exists(Worlds));

        var progress = new List<int>();
        var selected = scan.Items.Where(i => i.Bundle).ToList();
        var installed = ShareDownloads.InstallSelected(selected, Hands, Worlds, progress.Add);
        Assert.Empty(installed.Failed);
        Assert.Equal(2, installed.Completed);
        Assert.Equal(new[] { 1, 2 }, progress);
        Assert.Single(Directory.GetDirectories(Worlds));
        Assert.Equal(2, Directory.GetFiles(Hands).Length);
        Assert.True(File.Exists(next));
        var pending = new ShareDownloads().Scan(Downloads, Hands, Worlds, "");
        Assert.False(Assert.Single(pending.Items).Bundle);
        Assert.NotNull(pending.Single);
    }

    [Fact]
    public void FailedOrChangedFilesDoNotBlockTheRestAndOnlyFailuresNeedRetrying()
    {
        var a = EditorExport.PrepareFingering(Doc(), Downloads, "A", Now)();
        var source = Doc();
        source.Comment = "B";
        var b = EditorExport.PrepareFingering(source, Downloads, "B", Now)();
        var scanner = new ShareDownloads();
        var candidates = scanner.Scan(Downloads, Hands, Worlds, "");
        var bytes = File.ReadAllBytes(a);
        File.WriteAllBytes(a, File.ReadAllBytes(b));
        var result = ShareDownloads.InstallSelected(candidates.Items.OrderBy(i => i.Source).ToArray(), Hands, Worlds);
        Assert.Equal(1, result.Completed);
        Assert.Equal(a, Assert.Single(result.Failed).Source);
        Assert.Single(Directory.GetFiles(Hands));
        File.WriteAllBytes(a, bytes);
        var retry = ShareDownloads.InstallSelected(result.Failed, Hands, Worlds);
        Assert.Equal(1, retry.Completed);
        Assert.Empty(retry.Failed);
        Assert.Equal(2, Directory.GetFiles(Hands).Length);
        Assert.Equal(2, Directory.GetFiles(Downloads).Length);
    }

    [Fact]
    public void IgnoreKeysSuppressOnlyTheChosenFilesAndNewDownloadsCanBeAppended()
    {
        var scanner = new ShareDownloads();
        var doc = Doc();
        for (var i = 0; i < 12; i++)
        {
            doc.Comment = "Version " + i;
            EditorExport.PrepareFingering(doc, Downloads, "file" + i, Now)();
        }
        var rows = scanner.Scan(Downloads, Hands, Worlds, "").Items;
        Assert.Equal(12, rows.Count);
        var ignored = string.Join("|", rows.Take(9).Select(i => i.ContentKey));
        var remaining = new ShareDownloads().Scan(Downloads, Hands, Worlds, ignored).Items;
        Assert.Equal(rows.Skip(9).Select(i => i.Id), remaining.Select(i => i.Id));
        Bundle();
        Assert.True(Assert.Single(scanner.Scan(Downloads, Hands, Worlds, ignored).Items).Bundle);
        Assert.Empty(scanner.Scan(Downloads, Hands, Worlds, ignored).Items);
    }

    [Theory]
    [InlineData("../private.ogg")]
    [InlineData("/outside.ogg")]
    [InlineData("D:\\private.ogg")]
    [InlineData("script.exe")]
    public void UnsafeDependenciesAreRejectedBeforeWriting(string name)
    {
        File.WriteAllText(Level, File.ReadAllText(Level).Replace("song.ogg", name.Replace("\\", "\\\\")));
        Assert.Throws<InvalidDataException>(() => Bundle());
        Assert.Empty(Directory.GetFiles(Downloads));
    }

    [Fact]
    public void MissingMediaAndUnlistedArchiveEntriesAreRejected()
    {
        var package = Bundle();
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Update)) zip.CreateEntry("../extra.txt");
        Assert.Throws<InvalidDataException>(() => FingeringShare.Inspect(package));
        File.Delete(Path.Combine(_root, "source", "song.ogg"));
        Assert.Throws<FileNotFoundException>(() => Bundle());
        Assert.Single(Directory.GetFiles(Downloads));
        Assert.False(Directory.Exists(Hands));
    }

    [Fact]
    public void ChangingTheInputAfterPreviewCannotSilentlyInstallOtherNotes()
    {
        var hand = EditorExport.PrepareFingering(Doc(), Downloads, "share", Now)();
        var preview = FingeringShare.Inspect(hand);
        File.WriteAllText(hand, Doc().ToFingering(Now.AddDays(1)).ToJson());
        Assert.Throws<InvalidDataException>(() => FingeringShare.Install(preview, Hands, Worlds));
        Assert.False(Directory.Exists(Hands));
    }

    [Fact]
    public void SameHandFromDifferentExportTimesIsOnlyInstalledOnce()
    {
        var original = Doc();
        var path = EditorExport.PrepareFingering(original, Downloads, "first", Now.AddHours(-1))();
        var first = FingeringShare.Install(FingeringShare.Inspect(path), Hands, Worlds);
        var fromPack = FingeringShare.Install(FingeringShare.Inspect(Bundle()), Hands, Worlds);
        Assert.Equal(first.Name, fromPack.Name);
        Assert.Single(Directory.GetFiles(Hands));
        var secondPack = FingeringShare.Prepare(original, Level, Downloads, "another", Now.AddDays(1))();
        var reexport = FingeringShare.Inspect(secondPack);
        Assert.True(FingeringShare.IsInstalled(reexport, Hands, Worlds));
        Assert.Equal(fromPack, FingeringShare.Install(reexport, Hands, Worlds));
        Assert.Single(Directory.GetDirectories(Worlds));
        original.Comment = "另一种练习方法";
        var changed = EditorExport.PrepareFingering(original, Downloads, "second", Now)();
        var another = FingeringShare.Install(FingeringShare.Inspect(changed), Hands, Worlds);
        Assert.NotEqual(first.Name, another.Name);
        Assert.Equal(2, Directory.GetFiles(Hands).Length);
    }

    [Fact]
    public void PreviewOnlyUsesBoundedImagesFromThePackAndCanFallBackToTrack()
    {
        var path = Path.Combine(_root, "source", "图像", "封面.png");
        var oddImage = new byte[30];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82, 0, 1, 0, 0, 0, 1, 0, 0 }.CopyTo(oddImage, 0);
        File.WriteAllBytes(path, oddImage);
        var preview = FingeringShare.Inspect(Bundle());
        Assert.Null(preview.Cover);
        Assert.NotNull(preview.Header);
        Assert.NotEmpty(preview.Header.Angles);
        Assert.False(Directory.Exists(Worlds));
        Assert.False(Directory.Exists(Hands));
    }

    [Fact]
    public void NameConflictKeepsTheExistingHand()
    {
        var hand = EditorExport.PrepareFingering(Doc(), Downloads, "share", Now)();
        Directory.CreateDirectory(Hands);
        var old = Path.Combine(Hands, Doc().FileName);
        File.WriteAllText(old, "existing");
        var added = FingeringShare.Install(FingeringShare.Inspect(hand), Hands, Worlds);
        Assert.EndsWith(" (2).json", added.Name);
        Assert.Equal("existing", File.ReadAllText(old));
    }
}
