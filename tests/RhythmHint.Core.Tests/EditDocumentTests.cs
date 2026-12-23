using Newtonsoft.Json.Linq;
using RhythmHint.Core;
using Xunit;
using static RhythmHint.Core.Tests.EditFixture;

namespace RhythmHint.Core.Tests;

/// <summary>游戏内手序编辑器的编辑模型（规则照网页版 model.js，对应 model.test.cjs 里的同名用例）。</summary>
public class EditDocumentTests
{
    [Fact]
    public void SelectionCachesByMembershipAndRechecksLaneChangesAndConfirmation()
    {
        var doc = Doc();
        var history = new EditHistory(doc);
        var selected = new EditSelection(doc);
        Assert.Empty(selected.Notes);
        selected.Add(3);
        var original = selected.Notes;
        Assert.True(selected.Stats.NeedsReview);
        Assert.Equal(1 << 2, selected.Stats.Lanes);
        selected.Add(3);
        Assert.Same(original, selected.Notes);
        history.Apply(EditOps.ToLane(doc, selected.Notes, 3));
        Assert.Same(original, selected.Notes);
        Assert.False(selected.Stats.NeedsReview);
        Assert.Equal(1 << 3, selected.Stats.Lanes);
        history.Undo();
        Assert.Equal(1 << 2, selected.Stats.Lanes);
        Assert.True(selected.Stats.NeedsReview);
        doc.Confirm(selected.Notes);
        Assert.False(selected.Stats.NeedsReview);
        selected.Remove(3);
        selected.Add(4);
        Assert.NotSame(original, selected.Notes);
        Assert.Equal(9, selected.Stats.Lanes);
        Assert.Equal(1, selected.Stats.Chords);
        Assert.True(selected.Stats.SameWidth);
        selected.Clear();
        Assert.Empty(selected.Notes);
        Assert.Equal(0, selected.Stats.Lanes);
    }

    [Fact]
    public void SelectionOrderAndSpacingAreStableWhenReplacingAnInteriorNote()
    {
        var doc = Doc();
        var selected = new EditSelection(doc) { 4, 2, 0 };
        Assert.Equal(new[] { 0, 2, 4 }, selected.Notes.Select(n => n.Id));
        Assert.True(selected.Stats.Gaps.Even);
        Assert.False(selected.Stats.SameWidth);
        Assert.Equal(2, selected.Stats.Chords);
        var original = selected.Notes;
        selected.Remove(2);
        selected.Add(1);
        Assert.Equal(new[] { 0, 1, 4 }, selected);
        Assert.False(selected.Stats.Gaps.Even);
        Assert.Equal(1, selected.Stats.Chords);
        Assert.Equal(new[] { 0, 2, 4 }, original.Select(n => n.Id));
        foreach (var note in doc.Notes) selected.Add(note.Id);
        Assert.Same(doc.Notes, selected.Notes);
        Assert.Equal(15, selected.Stats.Lanes);
        Assert.True(selected.Stats.NeedsReview);
    }

    [Fact]
    public void RebindingWhenReopeningKeepsUnsavedWorkAndHistory()
    {
        var doc = Doc();
        var history = new EditHistory(doc);
        history.Apply(EditOps.Mirror(doc, new[] { doc.Notes[4] }));
        var id = doc.DraftId;
        var original = doc.Base;
        var now = DateTimeOffset.UtcNow;
        var before = doc.ToFingering(now).ToJson();
        doc.RefreshKeyLabels(new[] { "S", "D", "K", "L" });
        Assert.Equal(new[] { "S", "D", "K", "L" }, doc.KeyLabels);
        Assert.Equal(before, doc.ToFingering(now).ToJson());
        Assert.Equal(original, doc.Base);
        Assert.Equal(id, doc.DraftId);
        Assert.True(history.Dirty);
        Assert.NotNull(history.Undo());
        Assert.False(history.Dirty);
        doc.RefreshKeyLabels(new[] { "S" });
        Assert.Equal(new[] { "D", "F", "J", "K" }, doc.KeyLabels);
    }

    [Fact]
    public void ANoteSpansItsTilesAndReachesTheLineOnTheFirstTile()
    {
        var doc = Doc();
        var chord = doc.Notes[2];
        Assert.Equal((2, 3), (chord.First, chord.Last));
        Assert.Equal((3, 4), (chord.Tile, chord.LastTile));
        Assert.Equal(2.0, chord.Start);
        Assert.Equal(chord.Start, chord.HintTime);
        Assert.Equal(new[] { "D", "F", "J", "K" }, doc.KeyLabels);
        Assert.Equal("Artist - Song.json", doc.FileName);
    }

    [Fact]
    public void EditsKeepNoteCountTimesAndHoldsAndInvalidEditsChangeNothing()
    {
        var doc = Doc();
        var before = doc.Notes.Select(n => (n.Tile, n.LastTile, n.Start, n.Lanes.Count, n.Lanes.Sum(l => l.Hold))).ToArray();
        var h = new EditHistory(doc);
        var single = doc.Notes[0];
        var chord = doc.Notes[2];

        Assert.True(h.Apply(EditOps.ToLane(doc, new[] { single }, 0)));
        Assert.Equal(new[] { 0 }, LanesOf(single));
        Assert.True(h.Apply(EditOps.Mirror(doc, new[] { chord })));
        Assert.Equal(new[] { 0, 1 }, LanesOf(chord));
        Assert.Null(EditOps.Shift(doc, new[] { chord }, 5)); // 超出轨道
        Assert.Null(EditOps.MoveKey(doc, chord, 0, 1));      // 目标已经有键
        Assert.Null(EditOps.MoveKey(doc, chord, 3, 2));      // 这个键不在音符里
        Assert.Empty(EditOps.MoveKey(doc, chord, 0, 0)!);    // 原地不动
        var cross = EditOps.Set(doc, chord, new[] { 1, 2 });
        Assert.True(h.Apply(cross), "专属手序允许跨手双押");
        Assert.Equal(new[] { 1, 2 }, LanesOf(chord));
        Assert.Null(EditOps.Set(doc, chord, new[] { 1 }));     // 个数要一样
        Assert.Null(EditOps.Set(doc, chord, new[] { 0, 0 }));  // 不能重复

        Assert.Equal(before, doc.Notes.Select(n => (n.Tile, n.LastTile, n.Start, n.Lanes.Count, n.Lanes.Sum(l => l.Hold))).ToArray());
        Assert.True(h.Dirty);
        h.Undo();
        h.Undo();
        h.Undo();
        Assert.False(h.Dirty);
        Assert.All(doc.Notes, n => Assert.False(n.Changed));
        Assert.Null(h.Undo());
        h.Redo();
        Assert.Equal(new[] { 0 }, LanesOf(single));
    }

    [Fact]
    public void AnInvalidNoteCancelsTheWholeEdit()
    {
        var doc = Doc();
        // 第一个单押能挪到 3，D+K 双押挪 1 会超出：整次不做
        Assert.Null(EditOps.Shift(doc, new[] { doc.Notes[0], doc.Notes[4] }, 1));
        Assert.Equal(new[] { 2 }, LanesOf(doc.Notes[0]));
    }

    [Fact]
    public void ToLaneOnlyMovesSingleNotes()
    {
        var doc = Doc();
        var change = EditOps.ToLane(doc, new[] { doc.Notes[0], doc.Notes[2] }, 3)!;
        Assert.Equal(new[] { 0 }, change.Keys);
    }

    [Fact]
    public void PressingTheLaneANoteIsAlreadyOnConfirmsIt()
    {
        var doc = Doc();
        var auto = doc.Notes[3]; // 自动补齐，在 J（2）上
        var change = EditOps.PressLane(doc, new[] { auto, doc.Notes[1] }, 2, out var kept);
        Assert.Equal(new[] { 1 }, change!.Keys);
        Assert.Equal(new[] { auto }, kept);
        new EditHistory(doc).Apply(change);
        Assert.Equal(1, doc.Confirm(kept));
        Assert.False(auto.NeedsReview);

        Assert.Empty(EditOps.PressLane(doc, new[] { doc.Notes[2] }, 0, out kept)!);
        Assert.Empty(kept);
        Assert.Null(EditOps.PressLane(doc, new[] { doc.Notes[0] }, 9, out kept));
        Assert.Empty(kept);
    }

    [Fact]
    public void ADifferentEditAfterSavingAndUndoingStillCountsAsUnsaved()
    {
        // 复现（2026-11-19 评审）：只数改了几步时，改 A → 保存 → 撤销 → 改 B 回到保存时的步数，显示已保存，其实游戏里还是 A
        var doc = Doc();
        var h = new EditHistory(doc);
        Assert.True(h.Apply(EditOps.ToLane(doc, new[] { doc.Notes[0] }, 3)));
        h.MarkSaved();
        Assert.False(h.Dirty);
        h.Undo();
        Assert.True(h.Dirty);
        h.Redo();
        Assert.False(h.Dirty);
        h.Undo();
        Assert.True(h.Apply(EditOps.ToLane(doc, new[] { doc.Notes[1] }, 3)));
        Assert.True(h.Dirty);
    }

    [Fact]
    public void SavingMarksTheStepThatWasSavedNotTheOneReachedMeanwhile()
    {
        var doc = Doc();
        var h = new EditHistory(doc);
        h.Apply(EditOps.ToLane(doc, new[] { doc.Notes[0] }, 3));
        var saving = h.Current;
        h.Apply(EditOps.ToLane(doc, new[] { doc.Notes[1] }, 3)); // 等文件写完的这段时间又改了
        h.MarkSaved(saving);
        Assert.True(h.Dirty);
        h.Undo();
        Assert.False(h.Dirty);
    }

    [Fact]
    public void HoldsFollowTheirKey()
    {
        // 复现：多押按轨道排好后重新分长按，镜像 D 长按 + K 应得 D + K 长按（同 Mod 的镜像）
        var doc = Doc();
        var dk = doc.Notes[4];
        var change = EditOps.Mirror(doc, new[] { dk })!;
        Assert.Single(change);
        new EditHistory(doc).Apply(change);
        Assert.Equal(new[] { (0, 0.0), (3, 0.25) }, HoldsOf(dk));
        Assert.True(dk.Changed, "键一样、长按换了键也算改过");

        doc = Doc();
        new EditHistory(doc).Apply(EditOps.MoveKey(doc, doc.Notes[4], 0, 2));
        Assert.Equal(new[] { (2, 0.25), (3, 0.0) }, HoldsOf(doc.Notes[4]));

        doc = Doc();
        new EditHistory(doc).Apply(EditOps.Set(doc, doc.Notes[4], new[] { 1, 3 }));
        Assert.Equal(new[] { (1, 0.25), (3, 0.0) }, HoldsOf(doc.Notes[4]));

        doc = Doc();
        new EditHistory(doc).Apply(EditOps.Set(doc, doc.Notes[4], new[] { 0, 1 }));
        Assert.Equal(new[] { (0, 0.25), (1, 0.0) }, HoldsOf(doc.Notes[4]));
    }

    [Fact]
    public void ReferencesApplyOnlyWhereTheGroupingMatchesAndKeepTheirHoldOnTheirKey()
    {
        var refs = new Dictionary<string, IReadOnlyList<PlannedNote>>
        {
            ["accentRegular"] = new[]
            {
                Note(1, 1.0, 1, (1, 0)),           // 套
                Note(3, 2.0, 3, (0, 0)),           // 分组不同（只到砖 3）：跳过
                Note(6, 3.0, 6, (1, 0), (3, 0.25)), // 长按在 K：套过来也在 K
                Note(7, 3.5, 7, (0, 0), (1, 0)),   // 键的个数不同：跳过
                Note(99, 9, 99, (0, 0)),           // 不在这一关：读的时候就不收
                Note(8, 4.0, 8, (7, 0)),           // 轨道超出：读的时候就不收
            },
        };
        var doc = Doc(refs);
        Assert.Equal(4, doc.References["accentRegular"].Count);
        var change = EditOps.Reference(doc, doc.Notes, "accentRegular")!;
        Assert.Equal(new[] { 0, 4 }, change.Keys.OrderBy(k => k));
        new EditHistory(doc).Apply(change);
        Assert.Equal(new[] { 1 }, LanesOf(doc.Notes[0]));
        Assert.Equal(new[] { (1, 0.0), (3, 0.25) }, HoldsOf(doc.Notes[4]));
        Assert.Empty(EditOps.Reference(doc, doc.Notes, "missing")!);
    }

    [Fact]
    public void RevertGoesBackToHowItWasOpened()
    {
        var doc = Doc();
        var h = new EditHistory(doc);
        h.Apply(EditOps.Mirror(doc, doc.Notes));
        Assert.All(doc.Notes, n => Assert.True(n.Changed || n.Lanes.Count == 2));
        h.Apply(EditOps.Revert(doc.Notes));
        Assert.All(doc.Notes, n => Assert.False(n.Changed));
        Assert.Equal(new EditStats(7, 0, 3), doc.Stats());
    }

    [Fact]
    public void NextToReviewGoesOnFromTheSelectedNoteAndWrapsAround()
    {
        var doc = Doc();
        var list = doc.ReviewList();
        Assert.Equal(new[] { 3, 5 }, list); // 第 5、6 个连着，只算一处
        Assert.Equal(3, EditDocument.NextReview(list, -1));
        Assert.Equal(5, EditDocument.NextReview(list, 3));
        Assert.Equal(3, EditDocument.NextReview(list, 6));
        Assert.Equal(-1, EditDocument.NextReview(Array.Empty<int>(), 0));
    }

    [Fact]
    public void AutoFilledNotesNoLongerNeedReviewOnceChangedOrConfirmed()
    {
        var doc = Doc();
        var h = new EditHistory(doc);
        var a = doc.Notes[3];
        var b = doc.Notes[5];
        Assert.True(a.NeedsReview && a.Filled && b.NeedsReview);

        h.Apply(EditOps.ToLane(doc, new[] { a }, 3));
        Assert.False(a.NeedsReview);
        Assert.True(a.Filled, "来源不变");
        h.Undo();
        Assert.True(a.NeedsReview, "撤销回去又要检查");

        Assert.Equal(1, doc.Confirm(new[] { b }));
        Assert.Equal(0, doc.Confirm(new[] { b, doc.Notes[0] })); // 已确认过；文件里的音符不用确认
        Assert.False(b.NeedsReview);
        Assert.Equal(new[] { 3, 6 }, doc.ReviewList());
        Assert.Equal(3, doc.Stats().Auto);
    }

    [Fact]
    public void FileAndDocumentLimitsKeepWholeUnicodeCharacters()
    {
        var file = Fingering();
        var name = new string('音', EditDocument.MaxNameLength - 1);
        var comment = new string('文', EditDocument.MaxCommentLength - 1);
        file.Artist = file.Author = name + "🌟";
        file.Comment = comment + "🎵";
        file.Charter = name.Substring(1) + "🌟";
        var parsed = CustomFingering.Parse(file.ToJson());
        Assert.Equal(name, parsed.Author);
        Assert.Equal(name, parsed.Artist);
        Assert.Equal(comment, parsed.Comment);
        Assert.Equal(file.Charter, parsed.Charter);
        var doc = EditDocument.FromFingering(parsed, FromAuto);
        doc.Author = name + '\ud83c';
        doc.Comment = comment + '\ud83c';
        Assert.Equal(name, doc.Author);
        Assert.Equal(comment, doc.Comment);
    }

    [Fact]
    public void WritingBackGivesTheSameFileTheModReads()
    {
        var f = Fingering();
        f.Extra["laterField"] = new JArray(1, 2);
        f.Comment = "说明";
        var doc = EditDocument.FromFingering(f, FromAuto);
        new EditHistory(doc).Apply(EditOps.Mirror(doc, new[] { doc.Notes[4] }));
        doc.Author = new string('a', 400);

        var back = CustomFingering.Parse(doc.ToFingering(new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero)).ToJson());
        Assert.Equal(300, back.Author.Length);
        Assert.Equal("说明", back.Comment);
        Assert.Equal(f.Charts, back.Charts);
        Assert.Equal(new JArray(1, 2), back.Extra["laterField"]);
        Assert.Equal(Hits.Select(h => (h.TileIndex, h.HoldSeconds)), back.Hits.Select(h => (h.TileIndex, h.HoldSeconds)));
        Assert.Equal(doc.Notes.Count, back.Notes.Count);
        for (var i = 0; i < back.Notes.Count; i++)
        {
            Assert.Equal(doc.Notes[i].LastTile, back.Notes[i].LastTileIndex);
            Assert.Equal(HoldsOf(doc.Notes[i]), back.Notes[i].Lanes.Select(kv => (kv.Key, kv.Value)));
        }
    }

    [Fact]
    public void TheFingerprintChangesWithKeysAuthorCommentAndFileNameButNotWithHandedness()
    {
        var doc = Doc();
        var base0 = doc.Base;
        Assert.Equal(base0, doc.BaseFor(doc.FileName));
        Assert.NotEqual(base0, doc.BaseFor("Other.json"));

        doc.Author = "Mika";
        Assert.NotEqual(base0, doc.BaseFor(doc.FileName));
        doc.Author = "Felix";
        doc.Comment = "x";
        Assert.NotEqual(base0, doc.BaseFor(doc.FileName));
        doc.Comment = string.Empty;
        Assert.Equal(base0, doc.BaseFor(doc.FileName));

        new EditHistory(doc).Apply(EditOps.ToLane(doc, new[] { doc.Notes[0] }, 3));
        Assert.NotEqual(base0, doc.BaseFor(doc.FileName));

        // 左撇子的同一份手序（整体镜像）：指纹一样
        var left = EditDocument.FromFingering(Fingering(leftHanded: true, Mirrored(Notes())), FromAuto, sessionId: "8-abc");
        Assert.Equal(Doc().Base, left.Base);
    }

    [Fact]
    public void ProgressIsKeptPerLevelAndPerFile()
    {
        Assert.Equal("8-abc", Doc().DraftId);
        var withFile = EditDocument.FromFingering(Fingering(), usedFile: "Artist - Song.json", sessionId: "8-abc");
        Assert.StartsWith("8-abc.", withFile.DraftId);
        Assert.Equal(withFile.DraftId, EditDocument.FromFingering(Fingering(), usedFile: "ARTIST - SONG.json", sessionId: "8-abc").DraftId);
        var loose = EditDocument.FromFingering(Fingering());
        Assert.StartsWith(loose.Signature + ".", loose.DraftId);
        Assert.Matches("^[0-9a-z.-]+$", withFile.DraftId);
        Assert.Matches("^[0-9a-z.-]+$", loose.DraftId);
    }

    [Fact]
    public void TheSignatureTellsLevelsApart()
    {
        var other = Hits.Select(h => h.TileIndex == 8 ? h with { Time = 4.1 } : h).ToArray();
        Assert.NotEqual(EditDocument.SignatureOf(Hits), EditDocument.SignatureOf(other));
        Assert.Equal(EditDocument.SignatureOf(Hits), EditDocument.SignatureOf(Hits.ToArray()));
        Assert.StartsWith("8-", EditDocument.SignatureOf(Hits));
    }

    [Fact]
    public void AVariantFromTheGameOpensWithItsLabelsFileAndAutoFilledNotes()
    {
        var variant = new SessionVariant
        {
            Id = "8-abc-6k",
            Fingering = CustomFingering.From(Hits, Notes(), leftHanded: false, keys: 6),
            FromAuto = FromAuto,
            UsedFile = "x 6K.json",
            FileName = "x 6K.json",
            KeyLabels = new[] { "S", "D", "F", "J", "K", "L" },
        };
        var doc = EditDocument.FromVariant(variant);
        Assert.Equal(6, doc.Keys);
        Assert.Equal("x 6K.json", doc.FileName);
        Assert.Equal("x 6K.json", doc.UsedFile);
        Assert.Equal(variant.KeyLabels, doc.KeyLabels);
        Assert.Equal(new[] { 3, 5 }, doc.ReviewList());
        Assert.Equal(1, doc.HandOf(3));
        Assert.Equal(0, doc.HandOf(2));
    }
}
