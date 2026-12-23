<div align="center">

# RhythmHint

[简体中文](README.md) | [繁體中文](README.zh-Hant.md) | English | [한국어](README.ko.md) | [日本語](README.ja.md)

**Preview each beat and see which finger to use in A Dance of Fire and Ice.**

**[Latest release](https://github.com/xiaoming6680/ADOFAI-RhythmHint/releases/latest)** · [Quark Drive](https://pan.quark.cn/s/6ef42ac0c8dd?pwd=uxha) · [Baidu Netdisk](https://pan.baidu.com/s/1OA9Zdmn8tSbMUXB6cw8mNA?pwd=mehf) · [Changelog](CHANGELOG.en.md)

<img src="docs/images/hero.webp" alt="Gameplay with four key lanes on the left and a rhythm strip and BPM above" width="880">

</div>

Use **F8** to set up your practice screen, **F9** to edit fingerings and **F7** to replay a run. The game still handles judgment and scoring.

> [!WARNING]
> For solo practice only. Disable hints in multiplayer, including Together, and before competitions, leaderboard submissions or clear verification such as TUF. Disclose the mod when sharing scores or videos and follow community rules.

## First installation

1. Close the game. Use [Unity Mod Manager](https://www.nexusmods.com/site/mods/21) 0.27 or later to install the loader for A Dance of Fire and Ice. Choose **DoorstopProxy**.
2. Download the `RhythmHint-<version>.zip` asset above. In UMM, choose **Mods → Install Mod** and select the ZIP without extracting it.
3. Start the game and press **Ctrl+F10** to check that RhythmHint is active. A one-time check in the main menu picks Full or Reduced motion. A brief notice shows the result. To change it, go to **F8 → General → Interface motion**.

<details>
<summary>Updating</summary>

Versions 1.3.1 and later download updates automatically by default. Restart the game to apply them. If the update fails, repeat step 2 with the new ZIP. Settings and fingerings are kept. For a manual install, extract the `RhythmHint` folder into the game's `Mods` directory.

</details>

## Got a fingering from a friend?

Choose **F8 → Custom fingering → Import** or open the library with **F9** and choose **Import**.

<img src="docs/images/import.en.webp" alt="The Import button on the Custom fingering page" width="880">

- **Level bundle (`.rhythmhint.zip`)** — Select the ZIP as it is. Check the song and author, confirm the import and choose **Play now**.
- **Fingering only (`.json`)** — You also need the level. Subscribe to it on Steam Workshop or open its `.adofai` file. Import the fingering, check the match and choose **Play now**.
- **Several files** — Use **Batch import** to pick files. In the library, select the song and its fingering card, then **Play now**. Same-name files from different authors stay separate.

## Reading the hints

<img src="docs/images/anatomy.en.webp" alt="The tutorial shows the taiko bar, falling notes and judgment line" width="880">

Press when a note reaches its key box. Orange means one key, blue means two at once, and purple means three or four. Hold notes have tails.

The taiko bar previews the rhythm ahead. The actual BPM uses the interval between consecutive hits, which helps with speed changes. You can move the panels or make notes scroll upward.

## F8 · Settings

<img src="docs/images/settings.en.webp" alt="Panel position, scroll direction and note shapes on the Display page" width="880">

- **Display** — Adjust scroll speed, judgment line and panel size. Choose bars, circles or arrows. Adjust note width, note height and guide opacity independently. Drag a slider to see the change in the background. Center the panel to choose Overlay, Behind or Hybrid under **Lane layer**.
- **Keys** — Choose 4K, 6K or 8K, click a key box and press the key to bind. Esc cancels.
- **Calibration** — Adjust Visual offset if the notes and music disagree. Outside a level, the demo follows the menu music.
- **General** — Change language, rerun the setup wizard or check for updates. If hints are missing, check Status here.

## F9 · Fingering editor (Experimental)

**F9** opens the in-game editor by default. Under **F8 → Custom fingering**, you can open the browser editor once or change the **Default fingering editor**. The browser library supports bulk JSON imports, key count filters and offline access to saved entries. You can also export Phira charts (.pez).

Press **F9** in a level to edit it. Elsewhere, **F9** opens the library. Press Space to preview a song and click the waveform to seek. Choose a level, then start a new fingering or open an existing one.

If only part of a fingering matches, the editor shows the match rate and marks auto-filled sections in yellow. Choose **Review gaps** to jump to the first section and press **N** for the next. Your first save creates a separate copy.

<img src="docs/images/editor.en.webp" alt="The in-game editor showing the selected note, reference fingerings and track preview" width="880">

Select a note and press a bound key or drag the note to another lane. Space plays or pauses. Click **A** and **B** on the bottom bar or press `[` and `]` to mark a loop. Press **T** to playtest from the selection. Unfinished work is kept as a draft.

Choose **Save** to use the fingering next time. Give it another filename to keep both versions. For custom levels, **Export → Level + fingering** creates a bundle. **Fingering only** leaves out audio. Check permission before sharing music or assets.

<details>
<summary>Editing tools and backups</summary>

Open **Tools** in the game to edit the three 4K accent levels separately and adjust the page line and beat grid. Copy and paste with Ctrl+C / Ctrl+V. After switching key counts, paste with nothing selected to match the original tiles. The .json extension stays outside the name field. Click **Export** next to Save and choose a folder, a file name and the game icon to package your fingering and music for Malody Key (.mcz), osu!mania (.osz) or Phira (.pez). Select **Phira** to drag keys into place and set the height and speed of each judgment line. Check sharing rights before distributing a pack.

To tell exports of the same song apart, match the eight-character ID at the end of the default file name with the one in the difficulty name. Editing a key changes the ID, even before you save.

Fingerings live in `Mods/RhythmHint/Fingerings` and are backed up to `Documents/RhythmHint/FingeringsBackup`.

If the level changes, matching sections keep your edits. Any gaps use automatic fingering, with a notice at the start. If several versions match, choose one on the Custom fingering page. [Fingering guide in Chinese](docs/专属手序.md)

</details>

## F7 · Replay (Experimental)

Press **F7** after a miss ends your run or after a clear. Drag the timeline back a few seconds, slow it down and compare your key presses with the timing graph. To watch an older run, open its level and use **F8 → Replay**. Change auto-save and the replay shortcut there too.

Pick an attempt on the replay library’s attempt strip and press Play. Later attempts in that session play automatically. Pick the first attempt to watch from the start. Turn **Autoplay** off at the top right of the controls to stop at each summary. The setting is remembered.

<img src="docs/images/demo.en.webp" alt="Replay tutorial showing timing error for one hit and the distribution for a run" width="880">

## Fingering and key count

Auto compares repeated taps, occupied hold keys and chords across the whole song and its busiest sections. The key count stays fixed throughout the song. A matching custom fingering takes priority. To choose a fixed layout yourself, open **F8 → Keys**.

<img src="docs/images/layouts.en.webp" alt="The Fingering page showing primary and secondary keys for each hand" width="880">

<details>
<summary>4K examples, beat accents and multi-finger rolls</summary>

These examples use Timed groups (the default style) in 4K with right-hand dominance. The default primary and secondary keys are F and D on the left, J and K on the right.

- Slow (more than 130 ms apart): **tap with the right index finger, J**
- A bit faster: **J F, alternating index fingers**
- Very fast (within 65 ms): two fingers of one hand take turns, **K J D F**
- After a pause the **right hand** usually starts. A nearby chord or roll may need that hand free
- Doubles go to the **right hand, J K**, when possible; single notes right next to a double go to the **left hand**. A double is never split across hands
- Taps favor the primary key. Two-finger rolls go from secondary to primary. The next tap on that hand still uses the primary key
- Beat accents avoid introducing repeats on the same key within 150 ms by default. Existing short rolls stay intact

In 4K, one hand plays two keys of a native triple and the other plays the third. A native quad takes all four keys. An isolated pair of closely spaced tiles with a small turn can form a double. Runs of three or more keep their individual timings. Multitap tiles follow the in-game setting.

On the Fingering page you can also:

- Open **F8 → Fingering → Fingering style** (the dropdown at the top) to switch styles. Timed groups is the default. The styles from before 2.0.0 are there too: Standard, Alternate first, Hands by beat, and Steady right hand. Each style keeps its own settings
- **Standard → More settings → Prefer the selected chord hand** is on by default. Keep chords on your preferred hand when possible, or turn this off to alternate hands through chords as in 2.1.0
- **Timed groups → 4K finger choices** starts on **Default**. Choose **Reverse right roll** to change K J to J K. The preview on the right plays each phrase four times. Click a phrase to replay it, or open **Custom** to adjust individual fingers
- Open **F8 → Fingering → Beat accents** for 4K. **Off** uses standard timed groups by default. **Medium** uses recurring rhythms and track directions to adjust local hand choices while keeping the main hand steady. **High** also alternates on evenly spaced right angles and can carry that pattern across a straight section when both ends line up. All three preserve chords, holds and matched custom fingerings
- **Play left-handed**: set the dominant hand to left to mirror everything, with left F as the main key and rolls as D F K J
- **Put chords on the other hand**: for example, single notes on right J and doubles on left D F, with single notes next to a double moving to the right hand
- Under **F8 → Fingering → Hand zones and rolls**, choose a layout, click a primary or secondary key, then press its replacement. With O and P on the right and W and E on the left, right-led rolls play `[PO][EW]` and alternation plays `O W`. **Swap** on the right changes the roll to `[OP][EW]` and right taps to P. Each layout saves separately. Swapping keeps lanes and custom fingering files in place

### 6K / 8K

The default layouts are 4K (D F J K), 6K (S D F J K L) and 8K (A S D F J K L ;). Auto compares repeated taps on the same finger across the song and in dense sections. It also checks for keys still held down. It adds fingers only when they help and keeps the same layout throughout the song. A matching custom fingering takes priority. With a style from before 2.0.0, Auto uses the level’s difficulty. The defaults are 6K from G1 and 8K from U6. You can change both under **F8 → Keys → More settings**.

- **Slow notes on the right index finger, medium ones alternating the two index fingers**, as easy to pick up as 4K
- Fast runs follow the hand switches across a phrase, including two- and three-finger rolls and taps after chords. You can turn off same-hand rolls.
- Three isolated tiles with small turns and similar gaps spanning at most 30 ms can form a one-hand triple. Chord hints land on the first tile.
- **A finger that has no time to rest is swapped out**: for example, if the same key would come again right after a double, a rested finger takes it

To fix the key count, choose 4K, 6K or 8K on the Keys page. Each layout has its own key bindings.

</details>

<details>
<summary>Difficulty ratings and estimates</summary>

RhythmHint prefers [official TUF ratings](https://tuforums.com/). When enabled, it automatically updates the F9 library and ratings from older versions in the background. The level you play or select takes priority. The replay library shows updated level ratings and keeps each recorded run intact. The BPM badge shows “TUF” for a verified match, “Estimated” for a local estimate and “Demo” outside a level. Range ratings keep their full range. A rating received during play updates the badge immediately and affects automatic key selection from the next run.

To opt out, turn off **F8 → Display → Prefer TUF ratings**. Requests use only a tile count and a public level ID. The mod compares charts locally without uploading files. Verified ratings are cached for 24 hours. If the chart is unlisted, differs from the public version or has no valid rating available offline, the mod uses a [local estimate](docs/难度估算.md) (Chinese). Hiding the badge leaves key selection unchanged.

</details>

## Help and feedback

If **F8** does nothing, check **Ctrl+F10** and use your custom shortcut if you changed it. When reporting a problem, include the game version, mod version and steps to reproduce it.

[GitHub Issues](https://github.com/xiaoming6680/ADOFAI-RhythmHint/issues) · QQ group **1136407588** · [Building the mod](docs/开发说明.md)

## Credits

- Inspired by, and technically based on, the video [《【冰与火之舞·全节奏提示】CE-TX Dramatic Entrance!》](https://www.bilibili.com/video/BV17Agv6sEug) by Bilibili creator **Winkle雪线**. Thank you!
- [Linxi-1105](https://github.com/Linxi-1105) contributed the earlier fingering algorithms
- Built on [Unity Mod Manager](https://www.nexusmods.com/site/mods/21)
- Difficulty icons from [The Universal Forums Assets](https://github.com/T21C/T21C-assets) (`pguDiff/`, © 2022-2024 the Universal Forums, [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)), scaled from 800×800 to 192×192. Using these icons does not mean TUF endorses this mod
- Gameplay captured on the CE-EX chart of *Dramatic Entrance!* by Uaaaaak. Chart by SaJabe, ChyaRyam and TeoC. UI screenshots use the 2.0.0 preview build.

## License

The code is open source under [MIT](LICENSE). The difficulty icons are used under CC BY 4.0 (see above). The level visuals and music in the screenshots belong to their original creators.
