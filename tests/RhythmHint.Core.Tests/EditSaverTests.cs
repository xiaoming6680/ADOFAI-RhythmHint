using System.Linq;
using System.Text;
using RhythmHint.Core;
using Xunit;
using static RhythmHint.Core.Tests.EditFixture;
using V131 = RhythmHint131.Core;

namespace RhythmHint.Core.Tests;

/// <summary>游戏内手序编辑器直接存进手序文件夹（同名另存规则同 FingeringInbox.SaveName / model.js 的 saveName）。</summary>
public sealed class EditSaverTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "rhythmhint-save-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private void Put(string name, CustomFingering f)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, name), f.ToJson(), new UTF8Encoding(false));
    }

    [Fact]
    public void SharedJsonIsAnIndependentSnapshotWithNoMusicOrLocalSaveState()
    {
        var doc = Doc();
        doc.Author = "XIAOMING6680";
        doc.Comment = "副歌换手";
        doc.Extra["future"] = 17;
        var history = new EditHistory(doc);
        Assert.True(history.Apply(EditOps.Mirror(doc, doc.Notes)));
        var before = (doc.FileName, doc.SavedBase, doc.MetaDirty, history.Current, history.Dirty);
        var write = EditorExport.PrepareFingering(doc, _folder, "练习.v2.JSON.json", Now);
        var first = write();
        Assert.Equal(before, (doc.FileName, doc.SavedBase, doc.MetaDirty, history.Current, history.Dirty));
        Assert.Equal("练习.v2.json", Path.GetFileName(first));
        var text = File.ReadAllText(first);
        Assert.Equal(doc.ToFingering(Now).ToJson(), text);
        var received = CustomFingering.Parse(text);
        Assert.Equal(17, (int)received.Extra["future"]!);
        Assert.Equal(doc.Charts, received.Charts);
        Assert.Equal(doc.Author, received.Author);
        Assert.Equal(doc.Comment, received.Comment);
        var old = V131.CustomFingering.Parse(text);
        Assert.Equal(doc.Notes.Count, old.Notes.Count);
        Assert.Equal(doc.Notes.Select(n => n.Lanes.Select(l => l.Lane)), old.Notes.Select(n => n.Lanes.Keys.AsEnumerable()));
        Assert.Equal(doc.Notes.Select(n => n.Lanes.Select(l => l.Hold)), old.Notes.Select(n => n.Lanes.Values.AsEnumerable()));
        history.Undo();
        doc.Author = "Later";
        var copy = write();
        Assert.Equal("练习.v2 (2).json", Path.GetFileName(copy));
        Assert.Equal(text, File.ReadAllText(copy));
        Assert.Equal(text, File.ReadAllText(first));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
    }

    [Fact]
    public async Task ParallelExportsNeverLoseASnapshotOrOverwriteAnExistingFile()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "同名 (2).json"));
        var original = Path.Combine(_folder, "同名.json");
        File.WriteAllText(original, "old");
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobs = Enumerable.Range(0, 24).Select(async i =>
        {
            var doc = Doc();
            doc.Comment = "take " + i;
            var export = EditorExport.PrepareFingering(doc, _folder, "同名", Now);
            await start.Task;
            var path = export();
            Assert.Equal(doc.Comment, CustomFingering.Parse(File.ReadAllText(path)).Comment);
            return path;
        }).ToArray();
        start.SetResult();
        var paths = await Task.WhenAll(jobs);
        Assert.Equal(jobs.Length, paths.Distinct().Count());
        Assert.Equal("old", File.ReadAllText(original));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../outside")]
    [InlineData("NUL.JSON")]
    [InlineData(".json")]
    public void InvalidShareNamesDoNotCreateFiles(string name)
    {
        var write = EditorExport.PrepareFingering(Doc(), _folder, name, Now);
        Assert.Throws<ArgumentException>(() => write());
        Assert.False(Directory.Exists(_folder));
    }

    private static CustomFingering By(string author)
    {
        var f = Fingering();
        f.Author = author;
        return f;
    }

    [Fact]
    public void RepairCountsTilesAndOnlyWritesANewFileEvenIfThePreviewGoesStale()
    {
        const string original = "Song.json";
        var flags = new[] { false, false, true, true, false, false, true };
        var doc = EditDocument.FromFingering(Fingering(), flags, fileName: original, usedFile: original);
        Assert.Equal(4, doc.AutoFilledHits); // 伪双押的两块砖和两块单砖
        Assert.Equal(new[] { 2, 6 }, doc.ReviewList());
        var history = new EditHistory(doc);
        Put(original, By(doc.Author));
        var before = File.ReadAllText(Path.Combine(_folder, original));
        var preview = EditSaver.TargetName(doc, _folder, doc.Author, Now);
        Assert.Equal("Song (2).json", preview);
        Put(preview, By(doc.Author));
        var other = File.ReadAllText(Path.Combine(_folder, preview));
        var input = new EditSaver.Input(original, doc.Author, "补齐");
        Assert.Null(EditSaver.SaveAs(doc, history, _folder, Now, input, new EditSaver.Target(preview, false)));
        Assert.Equal(original, doc.FileName);
        doc.Confirm(doc.Notes);
        Assert.Empty(doc.ReviewList());
        var copy = EditSaver.SaveAs(doc, history, _folder, Now, input);
        Assert.Equal("Song (3).json", copy);
        Assert.Equal(copy, EditSaver.Save(doc, history, _folder, Now));
        Assert.Equal(3, Directory.GetFiles(_folder).Length);
        Assert.Equal(before, File.ReadAllText(Path.Combine(_folder, original)));
        Assert.Equal(other, File.ReadAllText(Path.Combine(_folder, preview)));
    }

    [Fact]
    public void ARepairedCopyCannotOverwriteTheSourceByRetypingItsName()
    {
        const string original = "Song.json";
        var doc = EditDocument.FromFingering(Fingering(), new[] { true }, fileName: original, usedFile: original);
        var history = new EditHistory(doc);
        Put(original, By(doc.Author));
        var before = File.ReadAllText(Path.Combine(_folder, original));
        var copy = EditSaver.Save(doc, history, _folder, Now);
        Assert.Equal("Song (2).json", copy);
        var input = new EditSaver.Input(original, doc.Author, "继续改副本");
        Assert.Equal(copy, EditSaver.PrepareNameCheck(doc, _folder, doc.Author, Now, original)!());
        Assert.Equal(copy, EditSaver.SaveAs(doc, history, _folder, Now, input));
        Assert.Equal(before, File.ReadAllText(Path.Combine(_folder, original)));
        Assert.Equal(input.Comment, CustomFingering.Parse(File.ReadAllText(Path.Combine(_folder, copy))).Comment);
    }

    [Fact]
    public void RecreatingAMissingSourceInAnEmptyFolderDoesNotMakeANewCopyEveryTime()
    {
        const string name = "Song.json";
        var doc = EditDocument.FromFingering(Fingering(), new[] { true }, fileName: name, usedFile: name);
        var history = new EditHistory(doc);
        Assert.Equal(name, EditSaver.Save(doc, history, _folder, Now));
        Assert.False(doc.NeedsRepairCopy);
        doc.Comment = "next";
        Assert.Equal(name, EditSaver.Save(doc, history, _folder, Now));
        Assert.Single(Directory.GetFiles(_folder));
        Assert.Equal("next", CustomFingering.Parse(File.ReadAllText(Path.Combine(_folder, name))).Comment);
    }

    [Fact]
    public void AFolderWithTheSameNameCountsAsOccupiedEvenInThePreview()
    {
        var doc = Doc();
        Directory.CreateDirectory(Path.Combine(_folder, doc.FileName));
        var expected = FingeringInbox.Numbered(doc.FileName, 2);
        Assert.Equal(expected, EditSaver.TargetName(doc, _folder, doc.Author, Now));
        Assert.Equal(expected, EditSaver.Save(doc, new EditHistory(doc), _folder, Now));
    }

    [Fact]
    public void NamedSaveCommitsTheDialogOnlyAfterWriting()
    {
        var doc = Doc();
        var history = new EditHistory(doc);
        var input = new EditSaver.Input(EditSaver.FileNameFromInput("  试打.一.JSON  "), "XIAOMING6680", "第二版");
        Assert.Equal("试打.一.json", input.FileName);
        Put(input.FileName, By("Mika"));
        var check = EditSaver.PrepareNameCheck(doc, _folder, input.Author, Now, input.FileName);
        Assert.NotNull(check);
        Assert.Equal("试打.一 (2).json", check());
        Assert.Equal("Artist - Song.json", doc.FileName);
        Assert.False(doc.MetaDirty);

        var target = new EditSaver.Target(check(), false);
        Assert.Equal(target.Name, EditSaver.SaveAs(doc, history, _folder, Now, input, target));
        Assert.Equal(target.Name, doc.FileName);
        Assert.Equal(doc.BaseFor(target.Name), doc.SavedBase);
        Assert.False(doc.MetaDirty);
        var written = CustomFingering.Parse(File.ReadAllText(Path.Combine(_folder, target.Name)));
        Assert.Equal(input.Author, written.Author);
        Assert.Equal(input.Comment, written.Comment);
        Assert.Equal("Mika", CustomFingering.Parse(File.ReadAllText(Path.Combine(_folder, input.FileName))).Author);
    }

    [Fact]
    public void ChangingAnExistingFileAfterPreviewRequiresFreshConfirmationEvenWhenItsSizeAndTimeMatch()
    {
        var doc = Doc();
        var history = new EditHistory(doc);
        Assert.True(history.Apply(EditOps.Mirror(doc, doc.Notes)));
        var input = new EditSaver.Input(doc.FileName, "Mika", "local");
        var file = By(input.Author);
        file.Comment = "alpha";
        Put(input.FileName, file);
        var path = Path.Combine(_folder, input.FileName);
        var time = File.GetLastWriteTimeUtc(path);
        var check = EditSaver.PrepareTargetCheck(doc, _folder, input.Author, Now);
        Assert.NotNull(check);
        var target = check();
        Assert.True(target.Exists);
        Assert.Equal(new EditSaver.Target(input.FileName, true), target);
        Assert.Equal(new EditSaver.Target(input.FileName, true).GetHashCode(), target.GetHashCode());
        file.Comment = "bravo";
        Put(input.FileName, file);
        File.SetLastWriteTimeUtc(path, time);
        var before = (doc.FileName, doc.Author, doc.Comment, doc.SavedBase, history.Current);
        Assert.Null(EditSaver.SaveAs(doc, history, _folder, Now, input, target));
        Assert.Equal(before, (doc.FileName, doc.Author, doc.Comment, doc.SavedBase, history.Current));
        Assert.True(history.Dirty);
        Assert.Equal(file.ToJson(), File.ReadAllText(path));
        Assert.Equal(input.FileName, EditSaver.SaveAs(doc, history, _folder, Now, input, check()));
        Assert.False(history.Dirty);
        Assert.Equal("local", CustomFingering.Parse(File.ReadAllText(path)).Comment);
    }

    [Fact]
    public async Task ConcurrentEditorsCannotBothReplaceTheSamePreview()
    {
        const int count = 8;
        var doc = Doc();
        var input = new EditSaver.Input(doc.FileName, "XIAOMING6680", "");
        Put(input.FileName, By(input.Author));
        var check = EditSaver.PrepareTargetCheck(doc, _folder, input.Author, Now);
        Assert.NotNull(check);
        var target = check();
        Assert.True(target.Exists);
        using var ready = new Barrier(count);
        var saves = Enumerable.Range(0, count).Select(i => Task.Factory.StartNew(() =>
        {
            var copy = Doc();
            var history = new EditHistory(copy);
            copy.Comment = "window " + i;
            if (!ready.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            var result = EditSaver.SaveAs(copy, history, _folder, Now, input with { Comment = copy.Comment }, target);
            Assert.Equal(result == null, copy.MetaDirty);
            return result == null ? null : copy.Comment;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        var results = await Task.WhenAll(saves);
        var winner = Assert.Single(results, item => item != null);
        var file = Assert.Single(Directory.GetFiles(_folder));
        Assert.Equal(winner, CustomFingering.Parse(File.ReadAllText(file)).Comment);
    }

    [Fact]
    public void SameNameRequiresThePreviewedOverwriteAndFailedWritesKeepTheDocument()
    {
        var doc = Doc();
        var h = new EditHistory(doc);
        var input = new EditSaver.Input("一.json", "XIAOMING6680", "abc");
        var old = (doc.FileName, doc.Author, doc.Comment, doc.SavedBase);
        Put(input.FileName, By(input.Author));
        Assert.Null(EditSaver.SaveAs(doc, h, _folder, Now, input, new EditSaver.Target(input.FileName, false)));
        Assert.Equal(old, (doc.FileName, doc.Author, doc.Comment, doc.SavedBase));
        var file = Path.Combine(_folder, input.FileName);
        Assert.NotEqual("abc", CustomFingering.Parse(File.ReadAllText(file)).Comment);
        Assert.ThrowsAny<IOException>(() => EditSaver.SaveAs(doc, h, file, Now, input));
        Assert.Equal(old, (doc.FileName, doc.Author, doc.Comment, doc.SavedBase));
        Assert.Equal(input.FileName, EditSaver.SaveAs(doc, h, _folder, Now, input, new EditSaver.Target(input.FileName, true)));
        Assert.Equal("abc", CustomFingering.Parse(File.ReadAllText(file)).Comment);
    }

    [Theory]
    [InlineData("练习稿", "练习稿")]
    [InlineData("加空格 ", "加空格 ")]
    [InlineData("  练习稿.二.JSON  ", "练习稿.二")]
    [InlineData("A.json.json", "A")]
    [InlineData("A.json.二.json", "A.json.二")]
    [InlineData(".JSON", "")]
    public void TheEditablePartNeverIncludesTheFileExtension(string text, string stem)
    {
        Assert.Equal(stem, EditSaver.EditableStem(text));
        Assert.Equal(stem.Trim() + ".json", EditSaver.FileNameFromInput(text));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData(".json")]
    [InlineData("..")]
    [InlineData("CON")]
    [InlineData("COM1.txt")]
    [InlineData("../不允许")]
    [InlineData("D:\\file")]
    [InlineData("foo?bar")]
    [InlineData("a\nb")]
    public void InvalidDialogNameCannotBeReadOrWritten(string input)
    {
        var doc = Doc();
        var name = EditSaver.FileNameFromInput(input);
        Assert.False(EditSaver.ValidName(name));
        Assert.Throws<ArgumentException>(() => EditSaver.PrepareNameCheck(doc, _folder, doc.Author, Now, name));
        Assert.Throws<ArgumentException>(() => EditSaver.SaveAs(doc, new EditHistory(doc), _folder, Now, new EditSaver.Input(name, "x", "")));
        Assert.False(Directory.Exists(_folder));
        Assert.False(doc.MetaDirty);
    }

    [Fact]
    public void MaximumLengthAndConflictSuffixNeverSplitAnEmoji()
    {
        var original = new string('a', 245) + "🌟XYZ.json";
        var doc = Doc();
        var history = new EditHistory(doc);
        Assert.True(EditSaver.ValidName(original));
        Assert.False(EditSaver.ValidName("x" + original));
        var input = new EditSaver.Input(original, "XIAOMING6680", "");
        Assert.Equal(original, EditSaver.SaveAs(doc, history, _folder, Now, input));
        var expected = new string('a', 245) + " (2).json";
        Assert.Equal(expected, EditSaver.SaveAs(doc, history, _folder, Now, input with { Author = "" }));
        Assert.True(File.Exists(Path.Combine(_folder, original)));
        Assert.True(File.Exists(Path.Combine(_folder, expected)));
    }

    [Fact]
    public void SavingWritesTheFileAndCountsAsSaved()
    {
        var doc = Doc();
        var h = new EditHistory(doc);
        h.Apply(EditOps.ToLane(doc, new[] { doc.Notes[0] }, 0));
        doc.Comment = "改了第一下";
        Assert.True(h.Dirty && doc.MetaDirty);

        var name = EditSaver.Save(doc, h, _folder, Now);
        Assert.Equal("Artist - Song.json", name);
        Assert.False(h.Dirty || doc.MetaDirty);
        Assert.False(File.Exists(Path.Combine(_folder, name + ".tmp")));

        var back = CustomFingering.Parse(File.ReadAllText(Path.Combine(_folder, name)));
        Assert.Equal("改了第一下", back.Comment);
        Assert.Equal(new[] { 0 }, back.Notes[0].Lanes.Keys);

        // 下次游戏用存进去的这份打开时，进度认得（上次存进游戏的那份）
        var draft = EditDraft.Parse(EditDraft.Of(doc, true, Now).ToJson())!;
        var reopened = EditDocument.FromFingering(back, FromAuto, fileName: name, usedFile: name, sessionId: "8-abc");
        Assert.True(draft.Matches(reopened));
    }

    [Fact]
    public void AnotherAuthorsFingeringOfTheSameLevelIsNotOverwritten()
    {
        Put("Artist - Song.json", By("Mika"));
        var doc = Doc();
        var name = EditSaver.Save(doc, new EditHistory(doc), _folder, Now);
        Assert.Equal("Artist - Song (2).json", name);
        Assert.Equal(name, doc.FileName);
        Assert.Equal("Mika", CustomFingering.Parse(File.ReadAllText(Path.Combine(_folder, "Artist - Song.json"))).Author);
    }

    [Fact]
    public void TheTargetNameFollowsTheAuthorTypedInTheSaveDialog()
    {
        // 保存对话框按玩家填的作者提前算文件名：别人的同名手序在时另存 (2)，同一位作者直接覆盖；只算不写
        Put("Artist - Song.json", By("Mika"));
        var doc = Doc();
        Assert.Equal("Artist - Song (2).json", EditSaver.TargetName(doc, _folder, "Felix", Now));
        Assert.Equal("Artist - Song.json", EditSaver.TargetName(doc, _folder, "Mika", Now));
        Assert.False(File.Exists(Path.Combine(_folder, "Artist - Song (2).json")));
        Assert.Equal("Felix", doc.Author);
    }

    [Fact]
    public void PreviewDoesNotSerializeUnusedNamesAndKeepsTheSnapshotOnConflict()
    {
        var doc = Doc();
        Directory.CreateDirectory(_folder);
        Assert.Null(EditSaver.PrepareNameCheck(doc, _folder, "Mika", Now));
        Put("Artist - Song.json", By("Mika"));
        var check = EditSaver.PrepareNameCheck(doc, _folder, "Felix", Now);
        Assert.NotNull(check);
        doc.Author = "Mika";
        doc.FileName = "New name.json";
        Assert.Equal("Artist - Song (2).json", check());
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void TheAuthorsOwnFingeringIsUpdated()
    {
        Put("Artist - Song.json", By("felix "));
        var doc = Doc();
        Assert.Equal("Artist - Song.json", EditSaver.Save(doc, new EditHistory(doc), _folder, Now));
    }

    [Fact]
    public void AFileOfAnotherChartIsNotOverwrittenEvenWhenItWasOpenedAsTheUsedFile()
    {
        // 复现（2026-12-14 主会话审查）：曲库选过 A 的手序卡片、再换到 B 开始编辑，B 的文档 UsedFile 是 A.json，保存时把 A 的手序整份覆盖
        var other = Fingering(hits: Hits.Select(h => h with { Time = (h.Time * 2) + 1 }).ToArray()); // 另一首谱：时间不同，谱面指纹也不同
        Put("Artist - Song.json", other);
        var doc = EditDocument.FromFingering(Fingering(), usedFile: "Artist - Song.json", sessionId: "8-abc");
        Assert.Equal("Artist - Song (2).json", EditSaver.Save(doc, new EditHistory(doc), _folder, Now));
        Assert.Equal(other.Charts, CustomFingering.Parse(File.ReadAllText(Path.Combine(_folder, "Artist - Song.json"))).Charts);
    }

    [Fact]
    public void TheFileTheGameUsesIsOverwrittenEvenByAnotherAuthor()
    {
        Put("Artist - Song.json", By("Mika"));
        var doc = EditDocument.FromFingering(Fingering(), usedFile: "artist - song.json", sessionId: "8-abc");
        Assert.Equal("Artist - Song.json", EditSaver.Save(doc, new EditHistory(doc), _folder, Now));
        Assert.Equal("Felix", CustomFingering.Parse(File.ReadAllText(Path.Combine(_folder, "Artist - Song.json"))).Author);
    }

    [Fact]
    public void ASavedFileIsReadBy131TheSameWay()
    {
        var doc = Doc();
        var h = new EditHistory(doc);
        h.Apply(EditOps.Set(doc, doc.Notes[2], new[] { 1, 2 })); // 跨手双押
        h.Apply(EditOps.Mirror(doc, new[] { doc.Notes[4] }));     // 长按换到 K
        var name = EditSaver.Save(doc, h, _folder, Now);
        var text = File.ReadAllText(Path.Combine(_folder, name));
        var now = CustomFingering.Parse(text);
        var old = V131.CustomFingering.Parse(text);
        Assert.Equal(now.Notes.Count, old.Notes.Count);
        for (var i = 0; i < now.Notes.Count; i++)
        {
            Assert.Equal(now.Notes[i].Lanes, old.Notes[i].Lanes);
            Assert.Equal(now.Notes[i].LastTileIndex, old.Notes[i].LastTileIndex);
        }

        Assert.Equal(now.Charts, old.Charts);
    }
}
