using RhythmHint.Core;
using Xunit;
using static RhythmHint.Core.Tests.EditFixture;

namespace RhythmHint.Core.Tests;

/// <summary>改到一半的进度（规则照网页版 model.js 的草稿、app-draft.js 的接上和放弃）。</summary>
public class EditDraftTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static EditDraft RoundTrip(EditDraft draft) => EditDraft.Parse(draft.ToJson())!;

    /// <summary>砖 3、4 的伪双押拆成两个单押（比如 Mod 改了多押规则）。</summary>
    private static List<PlannedNote> SplitChord()
    {
        var notes = Notes();
        notes[2] = Note(3, 2.0, 3, (2, 0));
        notes.Insert(3, Note(4, 2.03, 4, (3, 0)));
        return notes;
    }

    [Fact]
    public void ADraftRoundTripsThroughItsFile()
    {
        var doc = Doc();
        var h = new EditHistory(doc);
        h.Apply(EditOps.Mirror(doc, new[] { doc.Notes[4] }));
        doc.Confirm(new[] { doc.Notes[5] });
        doc.FileName = "My take.json";
        var draft = RoundTrip(EditDraft.Of(doc, saved: false, Now));

        Assert.Equal(doc.DraftId, draft.Id);
        Assert.Equal("8-abc", draft.Session);
        Assert.Equal(doc.Signature, draft.Signature);
        Assert.Equal(Now, draft.Time);
        Assert.Equal(1, draft.Changed);
        Assert.Equal("My take.json", draft.FileName);
        Assert.Equal(new[] { (7, 7) }, draft.Confirmed);
        Assert.Equal(new[] { 0, 3 }, draft.Tiles[4].Lanes);
        Assert.True(draft.Tiles[4].Changed);
        Assert.Equal(new[] { 0.0, 0.25 }, draft.Tiles[4].Holds);
        Assert.Null(draft.Tiles[0].Holds);
        Assert.Equal(doc.Base, draft.Base);
    }

    [Fact]
    public void OnlyProgressFilesOfThisVersionOrOlderAreRead()
    {
        Assert.Null(EditDraft.Parse("not json"));
        Assert.Null(EditDraft.Parse("{\"format\":\"rhythmhint-fingering\",\"version\":1}"));
        Assert.Null(EditDraft.Parse("{\"format\":\"rhythmhint-editor-progress\",\"version\":2}"));
        var draft = EditDraft.Parse("{\"format\":\"rhythmhint-editor-progress\",\"version\":1,\"tiles\":[[1,1,[2]],\"bad\",[1,1,[\"x\"]],[2]],\"author\":5}");
        Assert.NotNull(draft);
        Assert.Single(draft!.Tiles);
        Assert.Null(draft.Author);
    }

    [Fact]
    public void DraftsRestoreOnlyOntoTheSameLevel()
    {
        var doc = Doc();
        new EditHistory(doc).Apply(EditOps.ToLane(doc, new[] { doc.Notes[0] }, 3));
        var draft = RoundTrip(EditDraft.Of(doc, false, Now));

        var fresh = Doc();
        var change = draft.ChangeFor(fresh)!;
        Assert.Equal(new[] { 0 }, change.Keys);

        var other = EditDocument.FromFingering(Fingering(hits: Hits.Select(x => x.TileIndex == 8 ? x with { Time = 4.2 } : x).ToArray()), sessionId: "8-zzz");
        Assert.Null(draft.ChangeFor(other));
    }

    [Fact]
    public void ADraftStillRestoresWhenTheGameGroupsTheNotesDifferently()
    {
        var doc = Doc();
        var h = new EditHistory(doc);
        h.Apply(EditOps.ToLane(doc, new[] { doc.Notes[6] }, 2));
        h.Apply(EditOps.Mirror(doc, new[] { doc.Notes[2] }));
        var draft = RoundTrip(EditDraft.Of(doc, false, Now));

        var fresh = Doc(fingering: Fingering(notes: SplitChord()));
        Assert.Equal(8, fresh.Notes.Count);
        var change = draft.ChangeFor(fresh)!;
        Assert.Equal(1, change.Missed); // 拆开的那个双押改过、接不上
        Assert.Single(change);
        new EditHistory(fresh).Apply(change);
        Assert.Equal(new[] { 2 }, LanesOf(fresh.Notes.Single(n => n.Tile == 8)));
    }

    [Fact]
    public void ADraftMadeRightHandedIsMirroredOntoALeftHandedLevel()
    {
        var doc = Doc();
        new EditHistory(doc).Apply(EditOps.ToLane(doc, new[] { doc.Notes[6] }, 0));
        var draft = RoundTrip(EditDraft.Of(doc, false, Now));

        var left = Doc(fingering: Fingering(leftHanded: true, notes: Mirrored(Notes())));
        new EditHistory(left).Apply(draft.ChangeFor(left));
        Assert.Equal(doc.Notes.Select(n => LanesOf(n).Select(l => 3 - l).OrderBy(l => l).ToArray()), left.Notes.Select(LanesOf));
        Assert.Equal(new[] { (0, 0.0), (3, 0.25) }, HoldsOf(left.Notes[4]).OrderBy(x => x.Item1)); // 长按跟着镜像过去
    }

    [Fact]
    public void ADraftBringsHoldsBackOnTheSameKey()
    {
        var doc = Doc();
        new EditHistory(doc).Apply(EditOps.Mirror(doc, new[] { doc.Notes[4] })); // D 长按 + K → D + K 长按
        var draft = RoundTrip(EditDraft.Of(doc, false, Now));
        var fresh = Doc();
        new EditHistory(fresh).Apply(draft.ChangeFor(fresh));
        Assert.Equal(new[] { (0, 0.0), (3, 0.25) }, HoldsOf(fresh.Notes[4]));
    }

    [Fact]
    public void AChordWithTheHoldOnAnotherKeyCannotSilentlyInheritADraft()
    {
        var doc = Doc();
        var draft = EditDraft.Of(doc, false, Now);
        var changed = Notes();
        changed[4] = Note(doc.Notes[4].Tile, doc.Notes[4].Start, doc.Notes[4].LastTile, (0, 0), (3, 0.25));
        var other = Doc(fingering: Fingering(notes: changed));
        Assert.Equal(DraftVerdict.Ask, EditProgress.Check(other, draft));
        var mirrored = Doc(fingering: Fingering(leftHanded: true, notes: Mirrored(Notes())));
        Assert.Equal(DraftVerdict.Restore, EditProgress.Check(mirrored, draft));
    }

    [Fact]
    public void DiscardingARestoreOnlyRevertsFieldsThatStillContainTheRestoredValue()
    {
        var doc = Doc();
        doc.Author = "draft";
        doc.FileName = "draft.json";
        doc.Comment = "old";
        var current = Doc();
        var history = new EditHistory(current);
        var restore = EditProgress.Apply(current, history, EditDraft.Of(doc, true, Now))!;
        current.Author = "my new author";
        current.Comment = "new";
        Assert.False(EditProgress.Discard(current, history, restore));
        Assert.Equal(current.OpenedFileName, current.FileName);
        Assert.Equal("my new author", current.Author);
        Assert.Equal("new", current.Comment);
        Assert.True(current.MetaDirty);
        Assert.False(EditProgress.ToWrite(current, history, Now)!.Saved);
    }

    [Fact]
    public void OutOfRangeEntriesDoNotBlockReadingTheUsableRestOfADraft()
    {
        const string malformed = """
            {"format":"rhythmhint-editor-progress","version":1,"id":"a","time":9223372036854775807,
             "changed":9223372036854775808,"confirmed":[[0,1],[2147483648,5]],
             "tiles":[[1,1,[0]],[2147483648,3,[1]],[2,2,[999999999999]],[3,3,[2]]]}
            """;
        var draft = EditDraft.Parse(malformed)!;
        Assert.Equal(new[] { 1, 3 }, draft.Tiles.Select(tile => tile.Tile));
        Assert.Single(draft.Confirmed);
        Assert.Equal(DateTimeOffset.MinValue, draft.Time);
        Assert.Null(EditDraft.Parse(malformed.Replace("\"version\":1", "\"version\":999999999999")));
        Assert.Null(EditDraft.Parse(malformed.Replace("\"rhythmhint-editor-progress\"", "{}")));
        Assert.Null(EditDraft.Parse(malformed + "{}"));
        Assert.NotNull(EditDraft.Parse(malformed + " /* old editor */"));
    }

    [Fact]
    public void ADraftMatchesTheFingeringItWasMadeOnOrTheOneLastSaved()
    {
        var doc = Doc();
        new EditHistory(doc).Apply(EditOps.ToLane(doc, new[] { doc.Notes[0] }, 0));
        var draft = RoundTrip(EditDraft.Of(doc, false, Now));
        Assert.True(draft.Matches(Doc()));

        var friendFile = Fingering();
        friendFile.Author = "Friend";
        var friend = Doc(fingering: friendFile);
        Assert.False(draft.Matches(friend));
        Assert.Equal(DraftVerdict.Ask, EditProgress.Check(friend, draft));

        doc.SavedBase = friend.Base;
        Assert.True(RoundTrip(EditDraft.Of(doc, true, Now)).Matches(friend));
        Assert.False(new EditDraft { Session = "8-abc" }.Matches(Doc()), "没有指纹的认不出");
    }

    [Fact]
    public void NothingToAskWhenTheOtherDraftIsTheSameAsWhatOpened()
    {
        var draft = RoundTrip(EditDraft.Of(Doc(), false, Now));
        draft.Base = "bother";
        Assert.Equal(DraftVerdict.Nothing, EditProgress.Check(Doc(), draft));
        Assert.Equal(DraftVerdict.Nothing, EditProgress.Check(Doc(), null));
    }

    [Fact]
    public void TheFileNameAuthorAndCommentComeBackWithTheDraft()
    {
        var doc = Doc();
        Assert.True(doc.Untouched);
        doc.FileName = "My take.json";
        Assert.False(doc.Untouched);
        var draft = RoundTrip(EditDraft.Of(doc, true, Now));
        var fresh = Doc();
        Assert.Equal("My take.json", draft.MetaFor(fresh).FileName);
        draft.FileName = "../evil.json";
        Assert.Equal(fresh.FileName, draft.MetaFor(fresh).FileName);
        draft.FileName = "x.txt";
        Assert.Equal(fresh.FileName, draft.MetaFor(fresh).FileName);
        draft.FileName = "NUL.json";
        Assert.Equal(fresh.FileName, draft.MetaFor(fresh).FileName);
        draft.Author = null;
        Assert.Equal("Felix", draft.MetaFor(fresh).Author);
    }

    [Fact]
    public void ConfirmedNotesStayConfirmed()
    {
        var doc = Doc();
        doc.Confirm(new[] { doc.Notes[6] });
        var draft = RoundTrip(EditDraft.Of(doc, false, Now));
        var fresh = Doc();
        Assert.Equal(new[] { 6 }, draft.ConfirmedFor(fresh));
        draft.Confirmed.Add((1, 1)); // 不是自动补齐的：不算
        Assert.Equal(new[] { 6 }, draft.ConfirmedFor(fresh));
    }

    [Fact]
    public void ApplyingASavedDraftCountsAsSavedAndDiscardingGoesBack()
    {
        var doc = Doc();
        var h = new EditHistory(doc);
        h.Apply(EditOps.ToLane(doc, new[] { doc.Notes[0] }, 0));
        doc.Confirm(new[] { doc.Notes[6] });
        doc.FileName = "Mine.json";
        var draft = RoundTrip(EditDraft.Of(doc, true, Now));

        var fresh = Doc();
        var history = new EditHistory(fresh);
        Assert.Equal(DraftVerdict.Restore, EditProgress.Check(fresh, draft));
        var restore = EditProgress.Apply(fresh, history, draft)!;
        Assert.True(restore.Saved);
        Assert.Equal(1, restore.Count);
        Assert.False(history.Dirty || fresh.MetaDirty, "和存进游戏的一样");
        Assert.Equal("Mine.json", fresh.FileName);
        Assert.True(fresh.Notes[6].Confirmed);
        Assert.True(history.CanUndo, "套上的进度可以撤销");

        h = history;
        h.Apply(EditOps.ToLane(fresh, new[] { fresh.Notes[1] }, 3)); // 套上以后又改了别处
        Assert.False(EditProgress.Discard(fresh, h, restore), "新改的留着");
        Assert.Equal(new[] { 2 }, LanesOf(fresh.Notes[0]));
        Assert.Equal(new[] { 3 }, LanesOf(fresh.Notes[1]));
        Assert.Equal(fresh.OpenedFileName, fresh.FileName);
        Assert.False(fresh.Notes[6].Confirmed);
        Assert.True(h.Dirty);
    }

    [Fact]
    public void DiscardingWithNothingElseChangedIsClean()
    {
        var doc = Doc();
        new EditHistory(doc).Apply(EditOps.ToLane(doc, new[] { doc.Notes[0] }, 0));
        var draft = RoundTrip(EditDraft.Of(doc, false, Now));
        var fresh = Doc();
        var h = new EditHistory(fresh);
        var restore = EditProgress.Apply(fresh, h, draft)!;
        Assert.False(restore.Saved);
        Assert.True(h.Dirty);
        Assert.True(EditProgress.Discard(fresh, h, restore));
        Assert.False(h.Dirty);
        Assert.True(fresh.Untouched);
    }

    [Fact]
    public void AnUnsavedDraftWithMissedNotesIsNotCountedAsSaved()
    {
        var doc = Doc();
        new EditHistory(doc).Apply(EditOps.Mirror(doc, new[] { doc.Notes[2] }));
        var draft = RoundTrip(EditDraft.Of(doc, true, Now));
        var fresh = Doc(fingering: Fingering(notes: SplitChord()));
        var h = new EditHistory(fresh);
        var restore = EditProgress.Apply(fresh, h, draft)!;
        Assert.Equal(1, restore.Missed);
        Assert.False(restore.Saved);
    }

    [Fact]
    public void UndoingARestoreLeavesNotesEditedAfterItAlone()
    {
        var doc = Doc();
        var before = new Dictionary<int, IReadOnlyList<LanePress>> { [0] = doc.Notes[0].Lanes, [1] = doc.Notes[1].Lanes };
        var restored = new EditChange { [0] = new[] { new LanePress(0, 0) }, [1] = new[] { new LanePress(3, 0) } };
        var h = new EditHistory(doc);
        h.Apply(restored);
        h.Apply(EditOps.ToLane(doc, new[] { doc.Notes[1] }, 2));
        var back = EditDraft.UndoRestore(doc, restored, before);
        Assert.Equal(new[] { 0 }, back.Keys);
        Assert.Equal(before[0], back[0]);
    }

    [Fact]
    public void NothingIsWrittenWhenItIsSavedAndUntouched()
    {
        var doc = Doc();
        var h = new EditHistory(doc);
        Assert.Null(EditProgress.ToWrite(doc, h, Now));
        h.Apply(EditOps.ToLane(doc, new[] { doc.Notes[0] }, 0));
        Assert.False(EditProgress.ToWrite(doc, h, Now)!.Saved);
        h.MarkSaved();
        Assert.True(EditProgress.ToWrite(doc, h, Now)!.Saved, "存过了但和打开时不同：留着，下次接着改");
        doc.Author = "Other";
        Assert.False(EditProgress.ToWrite(doc, h, Now)!.Saved, "作者改了还没存");
    }

    [Fact]
    public void OldDraftsAreDroppedSavedOnesFirstOldestFirst()
    {
        var t = Now;
        var list = new[]
        {
            ("a", false, t.AddDays(-3)), ("b", true, t.AddDays(-1)), ("c", true, t.AddDays(-2)), ("d", false, t.AddDays(-5)), ("e", false, t),
        };
        Assert.Equal(new[] { "c", "b", "d" }, EditDraft.ToDrop(list, 2, "e"));
        Assert.Equal(new[] { "b", "d" }, EditDraft.ToDrop(list, 3, "c"));
        Assert.Empty(EditDraft.ToDrop(list, 5, "e"));
    }

    [Fact]
    public void IncompleteDraftScanCannotPreferUnsavedWorkForDeletion()
    {
        var folder = Directory.CreateTempSubdirectory("rhythmhint-progress-").FullName;
        try
        {
            var store = new EditProgressStore(folder);
            for (var i = 0; i < 4; i++)
                store.Save(new EditDraft { Id = "1-a" + i, Saved = i < 2, Time = Now.AddMinutes(i) });
            using (File.Open(Path.Combine(folder, "1-a0.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.Equal(3, store.List().Count);
                Assert.Empty(store.Prune("1-a3", keep: 2));
            }
            Assert.Equal(new[] { "1-a0", "1-a1" }, store.Prune("1-a3", keep: 2));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void PruningDoesNotReportAnUndeletedDraftOrDiscardANewerOneInstead()
    {
        var folder = Directory.CreateTempSubdirectory("rhythmhint-progress-").FullName;
        var old = Path.Combine(folder, "1-old.json");
        try
        {
            var store = new EditProgressStore(folder);
            store.Save(new EditDraft { Id = "1-old", Saved = true, Time = Now });
            store.Save(new EditDraft { Id = "1-new", Time = Now.AddMinutes(1) });
            store.Save(new EditDraft { Id = "1-open", Time = Now.AddMinutes(2) });
            using (File.Open(old, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (OperatingSystem.IsWindows()) Assert.Empty(store.Prune("1-open", keep: 2));
            }
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(old, FileAttributes.ReadOnly);
                try { Assert.Empty(store.Prune("1-open", keep: 2)); }
                finally { File.SetAttributes(old, FileAttributes.Normal); }
            }
            Assert.Equal(3, store.List().Count);
            Assert.Equal(new[] { "1-old" }, store.Prune("1-open", keep: 2));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void TheStoreKeepsOneFilePerDraftAndPrunesTheOldest()
    {
        var folder = Path.Combine(Path.GetTempPath(), "rhythmhint-progress-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new EditProgressStore(folder);
            Assert.Empty(store.List());
            Assert.Null(store.Load("8-abc"));

            var doc = Doc();
            new EditHistory(doc).Apply(EditOps.ToLane(doc, new[] { doc.Notes[0] }, 0));
            Assert.True(store.Save(EditDraft.Of(doc, false, Now)));
            Assert.Equal(1, store.Load("8-abc")!.Changed);
            Assert.False(File.Exists(Path.Combine(folder, "8-abc.json.tmp")));

            Assert.False(store.Save(new EditDraft { Id = "../escape" }));
            Assert.False(store.Save(new EditDraft { Id = "Upper" }));
            Assert.False(store.Save(new EditDraft { Id = "1-bad\n" }));
            Assert.Null(store.Load("..\\8-abc"));

            for (var i = 0; i < 3; i++)
            {
                store.Save(new EditDraft { Id = "1-a" + i, Saved = i == 0, Time = Now.AddMinutes(i) });
            }

            File.WriteAllText(Path.Combine(folder, "9-bad.json"), "{");
            Assert.Equal(4, store.List().Count);
            Assert.Equal(new[] { "1-a0", "8-abc" }, store.Prune(protect: "1-a1", keep: 2));
            Assert.Equal(new[] { "1-a1", "1-a2" }, store.List().Select(d => d.Id).OrderBy(x => x));
            store.Delete("1-a1");
            store.Delete("1-a1");
            Assert.Single(store.List());
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
