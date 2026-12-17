using System.Xml.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RhythmHint.Core.Tests;

public sealed class WebSongLibraryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhythmhint-catalog-").FullName;
    private string Catalog => Path.Combine(_root, WebSongLibrary.Folder);
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-14T06:20:30Z");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private JObject Publish(params FingeringCandidate[] files)
    {
        var levels = new[] { new RecentLevel(@"C:\Songs\测试 & #1\main.adofai", "曲名", "Artist", Now) };
        WebSongLibrary.Publish(_root, _root, files, levels);
        var js = File.ReadAllText(Path.Combine(Catalog, "index.js"));
        Assert.StartsWith(WebSongLibrary.Prefix, js);
        Assert.EndsWith(";\n", js);
        return JObject.Parse(js[WebSongLibrary.Prefix.Length..^2]);
    }

    private string Payload(JToken entry)
    {
        var id = (string)entry["id"]!;
        Assert.Matches("^[a-f0-9]{32}$", id);
        var js = File.ReadAllText(Path.Combine(Catalog, id + ".js"));
        var prefix = $"window.RHYTHMHINT_CHARTS[\"{id}\"] = ";
        Assert.StartsWith(prefix, js);
        Assert.DoesNotContain("</script>", js);
        return JsonConvert.DeserializeObject<string>(js[prefix.Length..^2])!;
    }

    [Fact]
    public void NativeIsDefaultForNewAndOldSettingsAndWebChoiceSurvivesRestart()
    {
        var path = Path.Combine(_root, "Settings.xml");
        Assert.False(new Settings().PreferWebEditor);
        File.WriteAllText(path, "<Settings><EditorHotkey>F4</EditorHotkey></Settings>");
        var settings = SettingsFile.Load<Settings>(path, Now.LocalDateTime).Value;
        Assert.False(settings.PreferWebEditor);
        Assert.Equal("F4", settings.EditorHotkey);
        settings.PreferWebEditor = true;
        using (var w = new StreamWriter(path)) new XmlSerializer(typeof(Settings)).Serialize(w, settings);
        var loaded = SettingsFile.Load<Settings>(path, Now.LocalDateTime);
        Assert.Equal(SettingsReadResult.Read, loaded.Result);
        Assert.True(loaded.Value.PreferWebEditor);
        Assert.Equal("F4", loaded.Value.EditorHotkey);
    }

    [Fact]
    public void IndexOnlyContainsKnownGameFilesAndPathsStayOutOfFingeringData()
    {
        const string name = "曲名 #1 6K.json";
        var file = EditorContractTests.Sample().Variants.Single().Fingering;
        file.Comment = "</script><script>\";\n\u2028";
        var path = Path.Combine(_root, name);
        var text = file.ToJson();
        File.WriteAllText(path, text);
        File.WriteAllText(Path.Combine(_root, "not-listed.json"), text);
        var index = Publish(new FingeringCandidate(name, file), new FingeringCandidate("../not-listed.json", file),
            new FingeringCandidate("missing.json", file), new FingeringCandidate(@"nested\x.json", file));
        Assert.Equal(WebSongLibrary.Format, (string?)index["format"]);
        Assert.Equal(@"C:\Songs\测试 & #1\main.adofai", (string?)index["levels"]![0]!["levelPath"]);
        var row = Assert.Single(index["files"]!);
        Assert.Equal(6, (int)row["keys"]!);
        Assert.Equal(path, (string?)row["path"]);
        Assert.Equal(file.Charts, row["charts"]!.Values<string>());
        Assert.Equal(text, Payload(row));
        Assert.DoesNotContain(_root, text);
        Assert.DoesNotContain("levelPath", text);
        Assert.DoesNotContain("originalAudio", text);
        Assert.False(File.Exists(Path.Combine(_root, "session.js")));
    }

    [Fact]
    public void RefreshReusesTheSameCacheKeyAndPreservesTheOldWebArchive()
    {
        var file = EditorContractTests.Sample().Fingering;
        const string name = "4K.json";
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, file.ToJson());
        var candidate = new FingeringCandidate(name, file);
        var row = Assert.Single(Publish(candidate)["files"]!);
        var archive = Path.Combine(Catalog, "imports.js");
        File.WriteAllText(archive, "window.RHYTHMHINT_IMPORTS = {\"sessions\":{}};\n");
        file.Author = "new author";
        File.WriteAllText(path, file.ToJson());
        File.SetLastWriteTimeUtc(path, Now.UtcDateTime.AddHours(-2));
        var next = Assert.Single(Publish(candidate)["files"]!);
        Assert.Equal((string?)row["id"], (string?)next["id"]);
        Assert.Equal(file.ToJson(), Payload(next));
        File.Delete(path);
        Assert.Empty(Publish(candidate)["files"]!);
        Assert.Contains("sessions", File.ReadAllText(archive));
    }

    [Fact]
    public void NativeSnapshotsKeepTrackAndTimingSeparateFromWebSessionAndGameFiles()
    {
        var session = EditorContractTests.Sample();
        var original = Path.Combine(_root, "session.js");
        File.WriteAllText(original, "untouched");
        WebSongLibrary.RememberNative(_root, "draft-A", session, Now);
        var row = Assert.Single(Publish()["files"]!);
        Assert.True((bool)row["native"]!);
        Assert.Equal(session.LevelPath, (string?)row["levelPath"]);
        Assert.Equal(session.ToJson(), Payload(row));
        var json = JObject.Parse(Payload(row));
        Assert.Equal(EditorSession.Format, (string?)json["format"]);
        Assert.Equal(session.Path.Count, json["path"]!.Count());
        Assert.Equal(session.Beats.Count, json["beats"]!.Count());
        session.Fingering.Author = "edited";
        WebSongLibrary.RememberNative(_root, "draft-A", session, Now.AddMinutes(1));
        Assert.Equal(session.ToJson(), Payload(Assert.Single(Publish()["files"]!)));
        WebSongLibrary.RememberNative(_root, "draft-B", session, Now.AddMinutes(2));
        Assert.Equal(2, Publish()["files"]!.Count());
        Assert.Equal("untouched", File.ReadAllText(original));
        Assert.Empty(Directory.GetFiles(_root, "*.json"));
        Assert.False(Directory.Exists(Path.Combine(_root, "recent")));
    }
}
