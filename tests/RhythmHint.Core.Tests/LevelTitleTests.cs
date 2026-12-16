using RhythmHint.Core;
using Xunit;

namespace RhythmHint.Core.Tests;

/// <summary>关卡没填曲名、曲师时用的名字（2026-12-14 用户：很多关卡是默认的空值）。</summary>
public class LevelTitleTests
{
    [Theory]
    [InlineData("残像音阶 _ M3mo - 感官过载.wav", @"E:\levels\感官过载\level.adofai", "残像音阶 _ M3mo - 感官过载")]
    [InlineData("song.ogg", @"E:\levels\Cool Level.adofai", "Cool Level")]
    [InlineData("Song.OGG", @"E:\levels\My Song\level.adofai", "My Song")]
    [InlineData("", @"E:\levels\My Song\Main.adofai", "My Song")]
    [InlineData(null, "CETX-X", "CETX-X")]
    [InlineData("music.mp3", "", "music")]
    [InlineData(null, null, "")]
    public void PrefersTheSongFileThenTheLevelFileThenItsFolder(string? songFile, string? levelPath, string expected) =>
        Assert.Equal(expected, LevelTitle.FromFiles(songFile, levelPath));

    [Theory]
    [InlineData("Song", "", "Song")]
    [InlineData("", "Artist", "")]
    [InlineData("<color=#ffffff></color>", " ", "a")]
    [InlineData(null, null, "a")]
    public void FilesOnlyStandInWhenSongAndArtistAreBothEmpty(string? song, string? artist, string expected) =>
        Assert.Equal(expected, LevelTitle.SongOrFiles(song, artist, "a.ogg", @"C:\x\level.adofai"));

    [Fact]
    public void ReplayTitleFallsBackToTheLevelFile()
    {
        Assert.Equal("12-E6 하나의 키보드로 즐기는 리듬게임 One-Keyboard Rhythm Game",
            ReplayShelf.TitleOf("12-E6 하나의 키보드로 즐기는 리듬게임\r\n\tOne-Keyboard Rhythm Game", "12-E6"));
        Assert.Equal("x", ReplayShelf.TitleOf("\u2028  \n", @"C:\levels\x\level.adofai"));
        Assert.Equal("Artist - Song", ReplayShelf.TitleOf("Artist - Song", @"C:\levels\x\level.adofai"));
        Assert.Equal("x", ReplayShelf.TitleOf(string.Empty, @"C:\levels\x\level.adofai"));
    }
}
