<div align="center">

# RhythmHint

**A rhythm-game style hint panel for A Dance of Fire and Ice**

![A Dance of Fire and Ice](https://img.shields.io/badge/A%20Dance%20of%20Fire%20and%20Ice-Unity%206-F57829)
![Unity Mod Manager](https://img.shields.io/badge/Unity%20Mod%20Manager-0.27%2B-3D9EE0)
![License](https://img.shields.io/badge/license-MIT-222)

[简体中文](README.md) | [繁體中文](README.zh-Hant.md) | English | [한국어](README.ko.md) | [日本語](README.ja.md)

<img src="docs/images/hero.webp" alt="In-game screenshot" width="880">

</div>

<br>

In A Dance of Fire and Ice any key counts, but once the rhythm gets messy, watching the planets spin just isn't enough to read what's coming.

So I made this mod: it turns every level's tiles into falling notes, so you can see what to press next, just like in a rhythm game. It only shows hints and never touches judgment, so your results work exactly as before.

> [!WARNING]
> Not touching judgment doesn't make it welcome everywhere: some communities and competitions treat key hints like this as cheating. Use it only for solo practice. Keep it off in multiplayer (e.g. Together, which blocks it outright), leaderboards and clear verification (e.g. TUF), and competitions. If you post a video or a score, say you had it on, and don't rename it to get past detection. Each place's own rules come first; when in doubt, leave it off.

## What it looks like

<img src="docs/images/anatomy.webp" alt="Parts of the screen" width="880">

- **Falling lanes** (four, or six or eight on hard charts; see 6K / 8K below): one note for every tile you need to press. Orange for single notes, blue for doubles, purple for triples and quads, and holds get a tail. Notes can be bars, round notes like the ones on the taiko bar, or arrows
- **Key boxes at the bottom**: light up when you press D F J K; the keys can be changed
- **Taiko bar**: a long stretch of the upcoming rhythm at a glance; purple triples and quads are marked 3 and 4
- **Lane side of the taiko bar**: current BPM, real BPM (how fast you actually press, handy as a hand-speed reference on snowflakes and straight lines), time left, and a difficulty estimated from the level's tiles (experimental)
- **Fit game view beside panel**: the game view and its UI text (combo, judgments, pause menu) shrink into the space next to the panel, so nothing is covered

The falling panel can sit on the left or the right, and the taiko bar at the top or the bottom; the game view moves out of the way.

The panel slides in when a level starts and out when it ends. It also hides when you pause with Esc, so it never covers the pause menu, and it freezes when you die and continues when you restart. Works with official levels, custom levels, and editor playtests and autoplay.

## Settings

Press **F8** in game (the hotkey can be changed).

The first time you reach the main menu, RhythmHint checks how smoothly the game runs and selects Full or Reduced motion. The result appears in the top right. You can change it under **General → Interface motion**.

<img src="docs/images/demo.webp" alt="Settings window and demo" width="880">

Outside a level, a demo that follows the menu music plays next to the settings window, so you see every change right away.

<img src="docs/images/settings.en.webp" alt="Appearance and Fingering pages of the settings window" width="760">

The home screen has a search box and a list of common problems: type things like speed, opacity or sync to find the matching setting, and flip switches right in the results. Hover over a setting and the part of the overlay it changes is outlined behind the window. Settings come in seven categories:

| Category | What it's for |
|---|---|
| Display | Note style (bars / circles / arrows), panel position, fall speed, judgment hints, taiko bar and BPM box, size; rarely used ones such as opacity are under More settings |
| Keys | Key count (automatic by fingering, or 4K / 6K / 8K), the key layout for each count (click a key box and press the key you want), the hotkey that opens the settings |
| Fingering | Fingering style, rhythm thresholds, dominant hand, chord hand, primary and secondary keys for each hand, rolls |
| Custom fingering | Make your own fingering for this song, open the fingering folder |
| Replay (Experimental) | The replay library lists every saved run by level, and runs of the level you are in can be watched right there; automatic saving, the replay hotkey (F7 by default), the replay folder |
| Calibration | Visual offset: adjust it here when the notes and the music don't line up |
| General | Interface language, automatic updates, align frames to screen refresh, setup wizard, status, version and QQ group |

After updating, the setup wizard opens once and walks you through the basics step by step; the Setup wizard button in the title bar runs it again. You can drag the window, it saves when you close it, and clicking or typing in it never reaches the game.

The interface comes in 简体中文, 繁體中文, English, 한국어 and 日本語, and follows the game's language by default.

## How keys are assigned

<img src="docs/images/layouts.webp" alt="Layouts for four situations" width="760">

These examples use standard 4K with right-hand dominance. The default primary and secondary keys are F and D on the left, J and K on the right.

- Slow (more than 130 ms apart): **tap with the right index finger, J**
- A bit faster: **J F, alternating index fingers**
- Very fast (within 65 ms): two fingers of one hand take turns, **K J D F**
- After a pause the **right hand** usually starts. A nearby chord or roll may need that hand free
- Doubles go to the **right hand, J K**, when possible; single notes right next to a double go to the **left hand**. A double is never split across hands
- Taps favor the primary key. Two-finger rolls go from secondary to primary. The next tap on that hand still uses the primary key
- Beat accents avoid introducing repeats on the same key within 150 ms by default. Existing short rolls stay intact

These thresholds follow how a strong player actually plays: we went through a perfect clear of Avantgarde frame by frame. Fast sections at 75 ms per note alternate both index fingers, while bursts around 50 ms still roll.

In 4K, one hand plays two keys of a native triple and the other plays the third. A native quad takes all four keys. An isolated pair of closely spaced tiles with a small turn can form a double. Runs of three or more keep their individual timings. Multitap tiles follow the in-game setting.

On the Fingering page you can also:

- Open **F8 → Fingering → Beat accents** for 4K. **Off** uses standard timed groups by default. **Medium** uses recurring rhythms and track directions to adjust local hand choices while keeping the main hand steady. **High** also alternates on evenly spaced right angles and can carry that pattern across a straight section when both ends line up. All three preserve chords, holds and matched custom fingerings
- **Play left-handed**: set the dominant hand to left to mirror everything, with left F as the main key and rolls as D F K J
- **Put chords on the other hand**: for example, single notes on right J and doubles on left D F, with single notes next to a double moving to the right hand
- Under **F8 → Fingering → Hand zones and rolls**, choose a layout, click a primary or secondary key, then press its replacement. With O and P on the right and W and E on the left, right-led rolls play `[PO][EW]` and alternation plays `O W`. **Swap** on the right changes the roll to `[OP][EW]` and right taps to P. Each layout saves separately. Swapping keeps lanes and custom fingering files in place

## 6K / 8K

The default layouts are 4K (D F J K), 6K (S D F J K L) and 8K (A S D F J K L ;). Auto compares repeated taps on the same finger across the song and in dense sections. It also checks for keys still held down. It adds fingers only when they help and keeps the same layout throughout the song. A matching custom fingering takes priority.

- **Slow notes on the right index finger, medium ones alternating the two index fingers**, as easy to pick up as 4K
- Fast runs follow the hand switches across a phrase, including two- and three-finger rolls and taps after chords. You can turn off same-hand rolls.
- Three isolated tiles with small turns and similar gaps spanning at most 30 ms can form a one-hand triple. Chord hints land on the first tile.
- **A finger that has no time to rest is swapped out**: for example, if the same key would come again right after a double, a rested finger takes it

To fix the key count, choose 4K, 6K or 8K on the Keys page. Each layout has its own key bindings.

## Custom fingering

If the automatic fingering doesn't suit you, make your own for a song, or use one someone shared.

<img src="docs/images/editor.en.webp" alt="Fingering editor" width="880">

Press Space in the library to play or pause a preview. Click the waveform beside the cover to seek. In the editor, set A and B on the bottom bar to repeat a section. Click the loop icon to clear it.

1. In the song (before starting or while paused is fine), press F9, or F8 → Custom fingering → Edit this level's fingering. The fingering editor opens right in the game with the level's tiles, music and auto styles. Outside a level, F9 or the same button (then labeled Open the fingering editor) opens the library so you can pick a song
2. Click a note to select it, then press D F J K to move it, or drag one of its keys to another lane. Space plays the song, and T starts a test play from the selected note. When you miss or finish, one key brings you back. Click Save to review the file name, author and notes. Change the file name to keep the original. The game uses your fingering as soon as you confirm
3. For a custom level, choose **Export → Level + fingering**. A friend with the same mod version can use **F8 → Custom fingering → Import** or **F9 → Import** to open the .rhythmhint.zip pack without extracting it. Choose **Play now** and confirm the match. A standalone .json needs a matching level. Open its .adofai file or subscribe to the level. After a batch import, select the level and a fingering card in the library to play. The library suggests new files in Downloads. You can turn this off in Import. Check sharing rights for music and assets first. Multiple downloads appear together, selected by default. Choose **Import → Batch import** to scan the current folder and import your selection in one go.
4. Choose **Export → Fingering only** to share your current edits without music. Send the .json file to a friend and have them put it in `Mods/RhythmHint/Fingerings`. The mod keeps a backup in `Documents\RhythmHint\FingeringsBackup` and restores your fingerings if UMM uninstalls or reverts the mod
5. Can't finish in one go? Just close the editor; your changes are kept and come back the next time you open that level. The old browser editor is still there: click Edit in browser on the Custom fingering page

Open **Tools** in the game to edit the three 4K accent levels separately and adjust the page line and beat grid. Copy and paste with Ctrl+C / Ctrl+V. After switching key counts, paste with nothing selected to match the original tiles. The .json extension stays outside the name field. Click **Export** next to Save and choose a folder, a file name and the game icon to package your fingering and music for Malody Key (.mcz) or osu!mania (.osz). Check sharing rights before distributing a pack.

Once a file is in the folder there's nothing else to do: it's used automatically for its song. If the chart gets updated, the parts that still match keep your fingering, the rest use auto fingering, and you get a notice when the level starts. If several files look like the same song, the Custom fingering page lists them so you pick once. Details: [custom fingering guide](docs/专属手序.md) (in Chinese).

## Estimated difficulty (experimental)

In a level, the left half of the BPM box shows a TUF-style difficulty tier (P1–U20) estimated only from the tiles you press in that level. It works for official levels and workshop charts alike.

The mod estimates difficulty locally and distinguishes repetitive runs from fast passages with frequent rhythm changes. Across 748 charts grouped by song, the average error was about 2.1 tiers. Difficulty has a small influence on automatic key selection. Hiding the badge does not change the result. TUF assigns its own ratings, and key limits or special timing rules can make them differ considerably. See the [difficulty notes](docs/难度估算.md) in Chinese.

## Installation

1. Install [Unity Mod Manager](https://www.nexusmods.com/site/mods/21) (0.27 or later, using the DoorstopProxy method)
2. Download `RhythmHint-<version>.zip` from [Releases](https://github.com/xiaoming6680/ADOFAI-RhythmHint/releases), then click **Install Mod** on the Mods tab of the UMM installer and choose it (or just drag the zip into the window)
   - You can also unzip it by hand and put the `RhythmHint` folder into `<game folder>\Mods\`
3. Start the game and press `Ctrl+F10` to check that it is enabled

From 1.3.1 on, the mod updates itself: when the game starts it checks for a new version, downloads and installs it in the background, and the update takes effect the next time you start the game; your settings are kept (you can turn this off on the General page). If GitHub can't be reached, it downloads through mirror sites in mainland China instead (1.3.2 and earlier only use GitHub). If the download still fails, right-click the mod on the Mods tab of the UMM installer and choose **Update**, or install the new `RhythmHint-<version>.zip`; there's no need to reinstall UMM. See the [changelog](CHANGELOG.en.md) for what changed in each version.

To build it yourself, see the [development notes](docs/开发说明.md) (in Chinese).

## Troubleshooting

- **No hints showing**: F8 → Status on the General page tells you why; the UMM log `Managed\UnityModManager\Log.txt` has it too
- **Not using D F J K**: under Key boxes on the Keys page, pick the 4K, 6K or 8K layout to edit, then click Custom and pick your own keys on the on-screen keyboard (Shift, Space, arrow keys, the numpad, F1–F12 and mouse side buttons all work). The hotkey that opens the settings is on the Keys page too
- **Notes and music don't line up**: adjust Visual offset on the Calibration page until notes land right on the beat
- **Does it affect my results?** No, judgment is not touched at all

## Credits

- Inspired by, and technically based on, the video [《【冰与火之舞·全节奏提示】CE-TX Dramatic Entrance!》](https://www.bilibili.com/video/BV17Agv6sEug) by Bilibili creator **Winkle雪线**. Thank you!
- [Linxi-1105](https://github.com/Linxi-1105) contributed the earlier fingering algorithms
- Built on [Unity Mod Manager](https://www.nexusmods.com/site/mods/21)
- Difficulty icons from [The Universal Forums Assets](https://github.com/T21C/T21C-assets) (`pguDiff/`, © 2022-2024 the Universal Forums, [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)), scaled from 800×800 to 192×192. Using these icons does not mean TUF endorses this mod
- In-game screenshots are from the official level CI-X "REINCARNA✝ION!! ~Idol Graduation~" (7th Beat Games), music *REINCARNA✝ION!! Idol Graduation* by Turbo ft. Moon Jelly; the editor screenshot is from the official level XO-X (7th Beat Games)

## License

The code is open source under [MIT](LICENSE). The difficulty icons are used under CC BY 4.0 (see above). The level visuals and music in the screenshots belong to their original creators.
