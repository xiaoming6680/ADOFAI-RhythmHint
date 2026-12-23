# Changelog

[中文](CHANGELOG.md) | English

What changed in each version, newest first.

## Unreleased

### Fingering

- **New**　RhythmHint now checks TUF on startup and updates the F9 library and ratings from older versions in the background. The badge, library, replay list and automatic key selection prefer verified ratings. Local estimates remain available without a match and no longer carry the experimental label. Ratings received during play affect key selection from the next run. Turn off online checks under F8 → Display.
- **Fixed**　Time Groups now recognizes tight three-note chords formed by two 30° turns at 160 BPM in 6K and 8K. Slower rolls still play as separate notes.
- **Fixed**　Long rolls keep their hand changes through runs of two-note chords and changes between two, three and four notes. In 6K, each hand can take two notes of a four-note fill. In 8K, four rapid two-note chords can use all eight fingers before repeating a key.

### Settings and display

- **Fixed**　Closing settings during a drag, switching pages or leaving the game window now releases the mouse. The closing animation also avoids reading the whole chart again after a slider edit.
- **Improved**　The demo chart and hit feedback are prepared during loading to reduce the work needed the first time you press F8.
- **Fixed**　When the game takes back a UI camera while the hint panel is open, text returns to its original scale. Any new scale chosen by the game is preserved.
- **Fixed**　An inaccessible settings path could be mistaken for a new installation. RhythmHint now leaves the settings alone and only publishes a recovery copy once the write has finished.
- **Changed**　Repeatedly opening settings now requires fewer text layout calculations during the zoom animation. The window keeps its original bounce and fade.
- **Changed**　RhythmHint prepares fingerings for long charts in advance. The demo still updates as you drag a slider, and the level recalculates once when you release it. Restarts, changes to fingering options, and saving settings also need less work.
- **Fixed**　Closing settings with F8 in the game's level editor could cause sustained stuttering on some charts. The full closing animation now plays without rereading the entire chart every frame.

### Fingering editor

- **Improved**　Large libraries now load and sort in the background. Rating checks run in batches and skip songs you scroll past quickly. Search and folder changes reuse earlier results. Long charts, dense speed changes and large decoration sections take less memory to process.
- **Fixed**　If a custom song is locked or moved during play, previewing it in F9 no longer resets the paused level's music. Once the file is available, pause and play again to resume at the cursor.
- **Fixed**　Switching key counts or accent modes, or leaving the editor page, dismisses the previous draft's discard action. Clicking a notification no longer activates a button behind it.
- **Improved**　Selecting thousands of notes in F9 now reuses selection statistics and overlapping timeline markers. Mirroring a whole chart and undoing it refresh both.
- **Fixed**　Holding a lane key in the web editor no longer changes the next notes after auto-advance. Holding M mirrors once, and closing the key panel stops key capture.
- **Fixed**　The web editor supports touch dragging on notes, the timeline and Phira keys. Leaving the window stops the drag and discards uncommitted lane changes. The arrow keys and N work after selecting a long chart, and you can copy text manually when clipboard access fails.
- **Fixed**　The web playhead and transport agree to the millisecond and round correctly across minute boundaries. Replay times no longer show `0:60.0`.
- **Fixed**　Both editors keep characters like 🌟 intact when shortening author names and comments. The in-game library also keeps these characters together in long titles. On Windows it uses a system font for symbols that previously appeared as boxes.
- **Fixed**　If another installation or cloud sync changes a backup, editing or deleting your local file now preserves the other version.
- **Fixed**　Reopening F9 picks up new key bindings, handedness and song offsets. Unsaved edits are preserved, and the preview can play again after a quick close and reopen.
- **Fixed**　Saving a repaired copy again keeps the original safe. Draft recovery checks which keys carry holds in a chord. Discarding a recovery keeps later changes to the author and notes.
- **Fixed**　Interrupted web saves show an error and allow a retry. Narrow windows keep the save button, playback controls and last lane within reach. Repeated saves show only the latest result.
- **Fixed**　If a file is busy, retry the save preview without retyping anything. The game asks for confirmation again if the file changes before the write completes. The web editor keeps pending edits when it detects a conflicting write, so you can save a separate copy.
- **Fixed**　Reopening the in-game save dialog clears the previous “Saved” message. Pressing Ctrl+S while dragging a slider also ends the drag immediately.
- **Fixed**　Concurrent exports with the same name get separate numbers. Fingering transfers retry busy files. Shared backups keep different charts with the same file name separate, and recovery compares contents to avoid duplicates after cloud sync.
- **Fixed**　A locked recent list keeps its history. Damaged drafts no longer prevent other charts from opening.
- **Fixed**　When you open F9 in the game's level editor, Space plays the music and scrolls the chart together. It also keeps the underlying autoplay session paused so you can resume where you left off.
- **Fixed**　Both editors now give osu!mania chart files, audio files and difficulties distinct names across songs, fingering edits and offsets. This prevents imports with the same key count from overwriting each other.
- **Fixed**　Opening the editor with F9 during a level now shows the level's artwork in the header and on the export page, even if you haven't opened the library. If the image was unavailable, selecting the song again retries it.
- **Changed**　The Phira layout page now slides into view and back to the export format list. Reduced motion uses a fade in both directions.
- **Fixed**　Opening the in-game editor with F9 after pausing a level could leave the timeline frozen while the music played. Playback, seeking, speed changes, A/B loops, and library previews now work while the level is paused. The level stays paused when you leave the editor.

### Replays

- **Fixed**　Turning on automatic saving keeps the last unsaved attempt available for manual saving. Attempts that end in the same second get separate files. Cleanup waits if a recording is busy.
- **Changed**　Long replays use fewer lookups to match key releases.

## 2.2.0 · 2026-12-17

### Fingering

- **Added**　**Standard → More settings → Prefer the selected chord hand** is on by default. Chords favor the hand you chose, as in 1.5.1. Turn it off to alternate hands through chords as in 2.1.0. Both options keep the fix for slow runs with small turns.
- **Added**　**Timed groups** now offers **4K finger choices**. Choose a preset and preview five phrases with your own keys. Each phrase plays four times at a faster pace. Pause or replay any phrase. Open **Custom** to set taps, alternation and rolls for each hand. Beat accents also handle turns, missing beats and phrase endings more consistently.

### Display

- **Added**　Choose Overlay, Behind or Hybrid when the panel is centered. Side panels always stay in front. Centering the panel restores your last choice. Drag the note width, note height and guide opacity sliders to see the changes over the game.

### Fingering editor

- **Changed**　F9 still opens the in-game editor by default. Use **Custom fingering** to open the browser editor once or set it as the default. You can edit a loaded level in the game’s level editor without starting a playtest.
- **Added**　Import multiple fingering files in the browser library, filter by key count or source, and view saved charts offline.
- **Added**　Select **Phira** in either editor to arrange keys, split lines by hand and adjust height and speed per line. Reuse the last layout for that key count, choose a cover and export a .pez file.
- **Fixed**　Switching songs now saves pending drafts first. Brief file locks trigger retries to keep the current session and library in sync.

## 2.1.0 · 2026-12-16

### Fingering

- New: Switch between five styles at the top of the Fingering page. Standard, Alternate first, Hands by beat and Steady right hand return alongside Timed groups, the default for new installations.
- Changed: Each style remembers its own settings. Main hand, key bindings and key count are shared.
- Changed: The four returning styles choose the key count by estimated difficulty, starting at G1 for 6K and U6 for 8K by default. Adjust the thresholds under More settings on the Keys page. Timed groups still compares actual 4K, 6K and 8K layouts.
- Changed: Upgrades from 2.0.0 keep Timed groups. Direct upgrades from 1.5.1 or earlier retain the previous style and settings.

### Replays

- New: Pick any attempt in the replay library to start there. Autoplay is on by default and stops at the end of the session. Turn it off to pause at each summary. The clear screen also lets you start at the first attempt. Older recordings are grouped only when their times and checkpoints support it.
- New: The summary shows timing distribution, mean offset, consistency and judgment counts side by side. Buttons wrap on narrow layouts so the 10-second rewind stays available.
- Changed: Per-level cleanup now keeps attempts from the same session together whenever possible.
- Changed: The replay library opens faster when you have many recordings.
- Changed: A warning before playback explains that a level update may interrupt a replay.
- Changed: Overload now reads Pressed too early, indicating several early presses in quick succession.
- Fixed: Replays of attempts that ended due to early presses could continue past the recorded failure.
- Fixed: Pressing too many keys at once could be reported as overload.
- Fixed: Watching replays increased the attempt count for custom levels.
- Fixed: Attempts ended by quitting or restarting from the pause menu were missing from the library.
- Fixed: Watching a replay after a failed attempt could affect checkpoints used and accuracy on the next clear.
- Fixed: Timing markers on tiles could cover the taiko bar and song title.
- Fixed: Multiline level names now fit on one line so scores and run counts remain visible.

### Fingering editor and export

- New: Partially matched fingerings show the match rate and auto-filled sections. Jump to the first gap to review it. The first save creates a copy and keeps the original file.
- Changed: Play, import, restore, apply and delete dialogs identify the file or fingering involved.
- Changed: Returning to the library after editing with F9 selects the level you just edited.
- Changed: Malody and osu!mania exports include the same short revision ID in the suggested file name and difficulty name.
- Fixed: Small chart edits could discard short matching sections between changes. The start message now shows how many tiles kept their custom fingering. Only gaps are filled automatically.
- Fixed: Reopening Export while a package was being written could show the older file as the result of a new edit.

### Settings and display

- New: Disable the settings, editor and replay hotkeys individually without losing their bindings. Unity Mod Manager can still open settings.
- New: While you drag a display slider such as opacity, scale or fall speed, other controls fade away so you can see the result.
- Changed: Esc closes settings without pausing the game. It still clears search or cancels key recording.
- Fixed: The badge keeps the loaded level’s difficulty even while previewing different key counts. Outside a level it reads “Demo”.
- Fixed: Search results now scroll to the selected item under More settings.
- Fixed: Text in buttons, keycaps and labels was vertically off-center in settings, the editor, replays and the intro.
- Fixed: Automatic key count changes no longer interrupt dragging the hand-switch gap before a level starts.

## 2.0.0 · 2026-12-15

### Settings window and onboarding

- New: intro animation. After a fresh install or an upgrade from an older version, an intro of about 13 seconds plays once outside levels, introducing the falling panel, the taiko bar and BPM box, the settings window and replays; the hint panel in the animation is exactly what you see in game and follows your settings, and each caption sits next to the part it describes. Right after the game starts, while other mods are still loading, it waits for the frame rate to settle before playing, to reduce stutter. It then opens the setup wizard; press Esc or click Skip to jump to the end. It can be replayed later under F8 → General → Help
- New: setup wizard. It opens once after updating to 2.0.0 and walks through language, hints, appearance, keys, dominant hand, fall speed and visual offset; each step starts with what you use now selected, so clicking Next all the way keeps everything, and the last step lists all your settings. Run it again from F8 → General → Help
- New: a one-time performance check selects Full or Reduced motion in the main menu. A brief notice shows the result. Existing Reduced preferences are kept. Change it anytime under F8 → General → Interface motion.
- The settings window (F8) is redesigned from scratch. Tabs along the top switch between an overview and the seven categories (Display, Keys, Fingering, Custom fingering, Replay, Calibration, General); the window's tint, tab underline and buttons take on the color of the current category. The overview fits on one page: the current level, two small cards for the most adjusted values (falling speed and hand-switch interval) and seven sections with the most used switches of each category; click a section title for all settings in that category (the title flies over, and flies back when you return to the overview), with rarely used ones under More settings. The search box sits in the top bar on every page and finds settings by name and by common wording (speed, opacity, sync and so on), and switches can be flipped in the results; picking a common problem jumps to the matching settings with a suggestion. Hovering over a setting outlines the part of the overlay it changes behind the window. On the overview, the Calibration section has plus and minus buttons for the visual offset, and the Display section has a panel scale slider; animations in the settings window, the intro animation, the loading screen and replays now use Apple-style spring curves: when you switch pages the groups of settings fade in one after another and slide in from the direction you are moving, settling in about 0.35 seconds, and the section title flies over and back in about 0.4 seconds, continues from where it is if you switch again mid-flight instead of starting over, and no longer jumps when it lands, cards and buttons no longer lift on hover, switches and selection bars no longer bounce when they settle, More settings and Replay settings are each a single rounded card you can click anywhere to expand, with the expanded settings inside the same card and a small arrow on the right that turns as it opens, cards are translucent glass with a thin highlight along the top edge, and the window no longer casts a shadow. Buttons and descriptions in the settings window, the intro animation and replays no longer show hotkeys; the hotkeys still work, hovering over a button for a moment shows a faint hint, and the full list is under General → Help. The window sits in the middle of the area beside the overlay; set Interface motion to Reduced under General → Updates and performance for fewer animations
- Key layouts are now recorded by pressing keys: click a key box and press the key you want, and it moves on to the next box; Esc cancels. The settings hotkey works the same way. While the settings window is open, the game receives no key presses, mouse clicks or wheel scrolling, so using the window never turns the planets, registers hits or scrolls the level list; pressing the settings or replay hotkey is not taken as a key press by the game either. Very old game versions keep the on-screen keyboard
- Changed: set up all three layouts in the wizard, with automatic key count enabled by default. Swap primary and secondary keys or click a keycap to rebind it in the wizard or on the Fingering page. See examples as you change the hand-switch interval. Selecting the left hand now highlights the correct side.
- The search field, key labels and sample notes are prepared ahead of time to reduce hitches when opening settings and switching pages.
- The hand-switch interval card now suggests raising the value if you struggle to keep up. Hover over the new close icon to see the shortcut.
- Changed the title transition from Overview. Click a section or its tab to move the title along a curve with a gentle bounce. The text stays visible even if you return to Overview mid-transition. Tabs and setup steps slide in from the direction you choose.
- Updated selection indicators, switches, buttons and expandable sections. Button labels stay in place when pressed. The intro, loading screen and hint panels also use the new motion.
- Settings and setup now close on the page you were using. Reopen mid-transition to reverse direction. Windows and slider handles ease to a stop after a drag. Slider values still snap to the same steps.
- Fixed missed notes being judged only after closing settings or releasing a shortcut. Releasing a held key inside settings no longer leaves it stuck.
- Fixed the background after returning from a replay to the custom level list. Song information and bottom controls now fit beside the panels, with a separate row for the demo caption.

### Replays

- New: in-game replays (Experimental). After dying or clearing, press F7 to replay the run inside the game exactly as it happened, with the same planet movement, judgment text and death; works for custom and official levels. The control bar at the bottom has a timeline showing your timing curve (click or drag to jump; for a death, a red line marks the moment of death), pause, 0.25–3× speed, previous / next mistake (jumping lands a few hits earlier), and temporary toggles for the taiko bar, the falling panel and the key panel. The key panel stays at the bottom of the screen by default (above the control bar while the bar is shown); click the pin in its top-right corner to let it hide with the control bar instead, and gives each key you actually pressed in the run its own row (pressing Esc to pause mid-run is not recorded) (ordered by keyboard position, no binding needed); every press is a segment whose length is how long you held it and whose color is the game's judgment, with presses that hit no tile drawn hollow. Each row ends with the number of presses and the average offset for that key, and hovering a segment shows the details. On the falling panel each note is drawn solid at the moment you actually pressed it and as a ghost at the charted moment, so you can see whether you were early or late, with every key of a chord drawn separately; the taiko bar works the same way. The side card shows how many ms early or late each key of the current hit was, the timing distribution for the run, average offset, consistency and a suggested input offset, and can be tucked away to the right. With the falling panel off, the ms values appear next to the game's judgment text, and mistakes are marked on their tiles as soon as the tiles come into view. A summary appears when the replay ends. While paused, the time is shown to the millisecond. Keys: Space plays or pauses, ← → jump 5 seconds (one hit at a time while paused), [ ] jump to the previous or next mistake, Tab hides the side card; the replay pauses when the window loses focus. The death and clear screens have a Watch this run button in the bottom-left corner, which can be turned off in the settings; watching the run from the death screen starts 10 s before the death and plays right away, and every other replay starts from the beginning. Opening a replay shows a loading transition that covers the whole screen while the level loads and restarts and is lifted before playback begins; replays opened from the F8 replay library return to the library when you leave them; the hint panel no longer shrinks and comes back when jumping or changing speed. Every run is saved to Documents\RhythmHint\Replays and can be watched at any time: if you are not in that level, it is loaded first, and leaving the replay takes you back to where you were. F8 → Replay opens straight into the replay library: the left column lists the levels you have played, with a search box, the current level on top and the estimated difficulty (TUF tier) beside each level; the middle column lists every run of that level, filtered by result and sorted by time or accuracy; clicking a run shows its details on the right, where you can watch it, mark it to keep, delete it (to the Recycle Bin) or show it in its folder. Double-click a run or use its play button to watch it right away; ↑ ↓ select a run and Enter watches it. Automatic saving, the replay hotkey and how many recent runs to keep per level are in Replay settings at the top; the replay folder opens from the top right. Playtests in the level editor are recorded too: press F7 in the editor to replay right there without leaving it, so unsaved changes stay, and leaving the replay returns to editing; a new level that has never been saved keeps only its latest run in memory and is not added to the replay library; runs with auto-play on are not recorded, and auto-play is switched off during a replay. A run recorded with No Fail on (the editor's No Fail button or the No Fail option on the level select screen) is also replayed with No Fail, so the planet carries on past missed tiles wherever the replay is opened from. Special tiles: tiles the planet clears by itself, such as auto tiles and midspins, no longer count as your presses or appear in the stats and tile labels; the end of a hold tile is judged on release, and the replay now shows which key was released; misses under No Fail count as mistakes but are left out of the average offset and the distribution; jumping and realigning never restart on a free-roam, midspin or hold tile. Starting partway through a level now sets the camera as it was during play (the game's own fast-forward finished long camera moves early, so the camera ended up elsewhere and the track was out of view). Requires the game's async input; deaths and clears during a replay do not count as records
- The replay interface now uses gold (the Replay category color), the control bar sits centered at the bottom, and the accuracy and judgment counts on the run summary count up from 0; the level list in the settings window's Replay page is wider, so long song titles show more text. Opening a replay now covers the screen with RhythmHint's shared loading screen: seven colored bands lead a curtain across, the logo, song title and a loading bar appear in turn, and it opens once everything is ready. Pressing Tab without moving the mouse only hides or shows the right-hand card and no longer brings up the bottom control bar; the key panel slides down more smoothly when the control bar hides
- In replays (Experimental), when a level uses a filter that distorts the picture (distortion, fisheye, waves, drunk, mirror, flip, glitch, screen tile, screen scroll and the like), mistake markers, the ms labels on tiles and the ms values next to the judgment text are drawn into the game picture and distorted along with the tiles, so they stay on them. With filters that only change colors or blur the picture, the markers are drawn on top
- Changed: each run's replay is now saved in the background, so dying or clearing no longer stutters while the replay file is written
- Replay controls and camera callbacks start on demand. Long replays reuse statistics and skip offscreen key presses.
- The stats drawer, controls, key panel and summary each have their own transitions. Exiting immediately returns control to the game.
- Fixed the alignment of Open replay folder and Reset this page. The saved run count now lines up with the description. With replay settings collapsed, the page fits a standard window. Details slide in from the selected run, while actions stay at the bottom.

### Fingering editor

- New: in-game fingering editor (Experimental). Press F9 in a level to edit it, or outside a level to open the library. Choose from recent edits, custom levels, Workshop subscriptions and favorite folders, or open a level file directly. Preview songs and estimate difficulty in the background. Watch the track and planets as you drag notes between keys, edit chords, undo or redo changes, and playtest from the selection.
- Added file import in F8, a match check before playing shared fingerings, and paging for fingering cards.
- Saved custom levels now default to a .rhythmhint.zip pack containing the level, current fingering, music and referenced assets. Fingering only exports a .json with edits, author and notes, without music.
- Import fingerings and level packs in the editor library. Confirm before installing, ignore a file or turn off suggestions from Downloads.
- New batch import lists pending downloads together. Select all, toggle individual files or ignore the selection. Scan another folder in Import and retry failed files without reinstalling the rest.
- New in-game editing tools keep separate drafts and undo histories for each 4K accent level. Compare edits, jump between differences, select lanes, remap chords in batches, copy across key counts, measure intervals, check spacing and adjust the page line and beat grid.
- Added a draggable auto-page marker with its position and a brief explanation on first use or hover. The editor tools now also let you change the global note style.
- The library now shows the waveform of the entire preview. Only the progress color changes during playback, seeking and looping. Click or drag to seek and press Space to pause or resume. Set A and B in the editor to loop a section.
- New Export button in the top bar opens a dedicated page. Choose Malody Key (.mcz) or osu!mania (.osz) by icon, edit the file name and select a folder. The last successful folder is remembered. Song details and audio offset are under More settings. The pack includes the music and unsaved changes.
- Added an editable file name to the save dialog. The editor adds .json automatically and the in-game dialog shows which file will be replaced or created.
- Fingering editor: arrows are added to the note styles, and Same as in game follows the game's setting; switching between 4K, 6K and 8K now eases the lane width and fades the new notes in. The Standard reference column (there is no Standard style any more) and the jack warning are removed
- Changed: when saving a fingering, a file with the same name for the same level but by a different fingering author (for example a fingering imported from another player and your own, both named Artist - Song.json) is no longer overwritten; the new one is saved as Name (2).json and the game lets you choose which to use. Previously any file for the same level was overwritten, so importing someone else's fingering replaced your own. When neither file names an author they cannot be told apart and the file is still overwritten
- Play and pause buttons animate in the library, editor and replays. Notes and receptors transition together when switching between bars, circles and arrows, with one moving label per lane.
- The .json extension stays outside the name field. Pasting a full file name no longer duplicates it.
- The editor skips rendering the level behind it when fully opaque, narrows track rendering to the visible area and autosaves drafts in the background.
- Notes now scroll 75% faster by default. Adjust the bottom zoom slider to taste. Music and hit sounds keep their original timing.
- Song titles scale smoothly as you scroll the library. Covers follow a curved path in both directions. The drawer and note inspector respond faster.
- Added transitions in both directions for shortcuts, the file browser and save and confirmation dialogs. Text is prepared in advance to reduce stalls. The browser editor also supports interrupted drawer, dropdown, dialog and notification transitions.
- Fixed: a fingering file shared by another player could not be saved into the game after opening it in the fingering editor. With the game in Program Files (Steam's default location), the opened file did not know it had to go through Documents\RhythmHint\Fingerings, so Save to game asked for the game's own folder, which the browser does not allow. Opened files now save to the same place as levels opened from the game. Also, when the opened fingering belongs to a level the editor already has (the one on screen, one opened from the game, or one in History), the level's music, track preview, beat lines and auto-fingering references come with it; previously they were all dropped
- Fixed: when the editor saved straight into the fingering folder, an earlier fingering for the same level with the same name was not recognized unless the game was using it, so every save added another Name (2).json, Name (3).json
- Fixed countdown changes invalidating a selected fingering and levels with the same rhythm inheriting another version's timing.
- Open selected files at their original key count. Preserve your default author when saving another author's file and reopen the draft recovery prompt after dismissal.
- Fixed clicks on favorite folder tabs. The close button removes the shortcut and leaves all files on disk.
- Opening a fingering, clicking rewind or pressing Home now includes the whole intro. Rewind and Home still return to A during a loop.
- Fixed menu music playing over previews in the fingering editor. Closing the editor restores the previous mute state. Fast scrolling skips loading full covers for levels you pass.
- Fixed the cursor disappearing when loading a level from the library with the game’s hide-cursor option enabled. Settings and playtest results also show the cursor while open. Gameplay keeps the original preference.
- Fixed previews set to start at zero, playback starting mid-scroll and the timeline jumping back after pausing. Opening the editor during play now pauses the level before the transition.
- Fixed stale difficulty ratings in the library. Selecting a level refreshes ratings from older models or modified charts. Level duration now matches the editor timeline.
- Fixed previews showing only the planets on levels that replace tiles with decorations. Hidden tiles now show a faint path.
- Fixed the track preview disappearing early when leaving the editor. The playtest banner and results card now leave room for the taiko strip and completion percentage.

### Falling panel and display

- New: arrow notes, the third option under F8 → Display → Note style. Notes are arrows and the key boxes are hollow arrows; press when an arrow overlaps its key box. 4K reads ← ↓ ↑ → from left to right, 6K ← ↖ ↓ ↑ ↗ →, and 8K one ← ↓ ↑ → set per hand. Colors stay the same (orange for singles, blue for doubles, purple for triples and quads), and holds trail a tail behind the arrow. Older versions of the Mod show your previous choice of bars or circles instead
- New: note direction. In F8 → Display → Falling panel you can choose top to bottom (the original falling style) or bottom to top (upscroll). With bottom to top, the judgment line and key boxes move to the top of the panel below the BPM box, notes rise from below, key names are written above the key boxes, judgment hints appear below the judgment line, and the judgment line position moves the line down instead; it works with bars, circles and arrows and in replays. It can also be chosen next to the fall speed on the Display tile of the home page and in the Look step of the setup wizard. The fingering editor's Display panel gains a note direction that can follow the game or be set on its own
- New: note values. Below each note on the taiko bar, small gray text shows the gap to the next note as a note value, such as 8 for half a beat, 12 for a triplet and 16 for a quarter of a beat, measured against the beat lines on the taiko bar. Gaps of one beat or longer are left blank, dense runs are labeled every few notes, and labels fade out near the judgment circle. Modeled on the full rhythm hint videos; on by default, and can be turned off in F8 → Display → Taiko bar and BPM box or in the hints step of the setup wizard
- New: judgment line position (requested in GitHub Issue #2). In F8 → Display → Falling panel you can raise the hit point together with the key boxes, as a percentage of the panel height, up to 50%, for bars, circles and arrows alike. Judgment hints and the ms marks in replays move with it. The default is 0%, no raise. The higher the line, the less time each note is visible before you press it; if that feels rushed, lower the fall speed a little
- Changed: the bar style now overlaps like circles and arrows. It used to have a judgment line with a row of square key boxes below it, and you pressed when the middle of a bar crossed the line; many players pressed as soon as the bottom edge touched it and ended up early. Now each lane has a key box of the same shape as the bar, slightly larger, with the key name below it; press when the bar sits fully inside the box with equal space above and below. At the default fall speed, the bottom edge of a bar touches the top of the box about 18 ms before the right moment, so wait for it to settle inside. The hit point sits as high above the bottom of the panel as for circles and arrows, so switching styles does not move it. Only the drawing changed; judgment is unchanged. The fingering editor draws bars the same overlapping way
- Changed: a hint that passes the judgment point without being hit (a late press, or waiting at a checkpoint) keeps moving and fades out over 0.15 seconds instead of vanishing abruptly a little past the line, in all three falling-panel styles and on the drum bar. A hint hit only slightly late barely fades
- Changed: judgment hints now show perfect judgments too by default, so you can see how every press went. Only non-perfect judgments used to be shown by default; after updating, this option is turned on once if it was off, and you can turn Show perfect judgments off again in F8 → Display → More settings
- Notes and beat lines on the falling panel and the taiko bar are now drawn at subpixel positions. New: Align frames to screen refresh (Experimental): on Windows displays of 120 Hz or higher, each frame starts according to the screen refresh timing so that notes move more evenly. It is on by default; game FPS may drop to around the refresh rate, which also lowers the input sampling rate. You can turn it off in F8 → General → Updates and performance, and notes are still drawn at subpixel positions.
- Align frames to screen refresh moved from Appearance to General → Updates and performance
- Trial: a very faint soft glow on the falling panel's judgment line, on receptors that were just hit and on notes about to reach the line; everything else about the hints looks the same
- Reduced repeated work on dense patterns, holds and chords. The mod checks for fingering file changes in the background.
- Switching note direction moves the judgment line and keys together. Replay markers, settings previews and editors follow the transition. Reduced motion skips the move.

### Fingering

- Changed: timed groups by Linxi-1105 now switch between single-hand taps, alternating hands and rolls as the rhythm changes. In 4K, beat accents can use interval patterns and track shape to choose hands. Adjust primary and secondary keys for each layout under F8 → Fingering. The four previous styles have been retired.
- Auto compares 4K, 6K and 8K fingerings across the song and in dense passages, accounting for repeated taps, held keys and multi-tap tiles. Fixed difficulty cutoffs are gone. Manual choices and custom fingerings still take priority.
- Changed 6K and 8K rolls to follow hand switches across the phrase and recognize compact triples. The same-hand roll switch still applies. Multi-tile chord hints and in-game editor hit sounds now use the first tile.
- Changed: estimated difficulty (Experimental) better distinguishes repeated runs, short bursts and frequent rhythm changes. Badges and replays use the same estimate.
- Fixed: small turns drawn without a speed-up were treated as chords. For example, a 22.5° zigzag at 160 BPM, three tiles about 47 ms apart, is a run of 32nd notes but used to be merged into a triple. Tiles that turn by at most 30° still count as one chord within 35 ms; from 35 to 60 ms only when the chart speeds up for them (no more than 1/12 of a beat at the level's starting BPM). No per-song setting is needed

### Other

- Preloading at startup: a small notice in the top-right corner shows that RhythmHint is loading, then that loading has finished, and slides away. Previously, entering a level without having opened the settings window first could freeze the start of the level for several seconds while the hint panel was drawn for the first time, with the music still playing. The notice shows the four logo bars bouncing in rhythm while loading, with a seven-color progress line along the bottom
- Changed: when a level has no song title or artist (common for levels still being made in the level editor), replays, the replay library and the fingering editor now name it after the song file. If the song file has a generic name such as song or music, the level file name is used, and if that is also generic, such as level or main, the name of the folder the level is in. The replay library used to show just level, and fingerings were saved as fingering.json by default

## 1.5.1 · 2026-11-28

- Fixed: on game versions before 3.4.0, 1.5.0 reported an error and disabled itself as soon as the Appearance settings were opened or a level started, so neither the four-lane panel nor the taiko bar showed. Judgment hints used the judgment text setting and colors that only arrived in game 3.4.0; they no longer do. If the game lacks something needed to read judgments, only judgment hints are turned off and everything else works; F8 → Appearance → Falling panel explains why
- Changed: judgment hint text and colors now come with the Mod, matching the game's defaults, in the Mod's interface language; if you changed the judgment colors or perfect text in the game, the panel still uses the defaults

## 1.5.0 · 2026-11-26

- New 6K (S D F J K L) and 8K (A S D F J K L ;), experimental. By default the key count is chosen from the estimated difficulty: P tiers stay 4K, 6K from G1, 8K from U6; a custom fingering in use is shown with its own key count. Under F8 → Keys you can turn the automatic choice off and pick 4K / 6K / 8K, or change the tiers where 6K and 8K start; the keys for each key count are set there too
- 6K and 8K have a layout of their own instead of copying 4K: slow notes on the right index finger, medium ones alternating the index fingers; fast runs roll from the outside in to the index finger on one hand and move to the other hand only once every finger of the first has played, so short runs keep off the middle whenever they can (K J for two notes and L K J for three in 6K; long runs L K J S D F in 6K, ; L K J A S D F in 8K); chords stay on one hand when it has enough fingers; where a finger would have to press again before it could rest (such as the same key right after a double), another rested finger takes the note. 4K fingering is unchanged, note for note
- 6K and 8K custom fingerings now work: a 4K fingering is used on the middle four keys in 6K and 8K; in the editor, 6K and 8K key names, unsaved drafts and history are kept apart from 4K, and the suggested file name ends with 6K or 8K so it doesn't overwrite the 4K fingering of the same song
- In 6K and 8K the falling panel uses slightly narrower lanes, 336 px wide for 6K and 384 px for 8K (1080p, scale 1); the game view makes room for it
- Two new fingering styles, both experimental (F8 → Fingering → Style), designed by Linxi-1105: Hands by beat uses the beat and the direction each tile comes from to keep each hand on its own rhythm; Steady right hand (strong and weak beats) only looks at hit intervals: slow hits stay on the right index finger, dense ones alternate, and dotted rhythms share one time unit. In both styles, fake chords made of three or more ordinary tiles are hinted one tile at a time. In 6K and 8K every note stays on the hand it has in 4K; fast runs played by one hand roll from the outside in over more of that hand's fingers, so fingers rest longer, with no more lane jumps than in 4K. The fingering editor gets a Hands by beat reference column that can be applied to a selection or the whole chart. With Hands by beat selected, the settings page hides the rhythm thresholds, hand-off around chords and same-key minimum gap, which it does not use. The default style is unchanged
- Plainer names and descriptions on the fingering page: Main-hand reset gap is now Hand-switch gap, Chord hand-off range is Hand-off around chords, Min. same-key repeat gap is Same-key minimum gap, and Max chord angle is Chord merge angle; the four style descriptions are rewritten. Your values are kept
- The falling panel can sit in the middle of the screen (F8 → Appearance → Position); it is then drawn over the game view and the BPM box moves to the left
- Pseudo chords (doubles, triples and quads made of several closely spaced tiles) now reach the judgment line halfway between their first and last tile, on the falling panel, the taiko bar and in the fingering editor. They used to arrive with the first tile, so pressing all keys at once as shown always hit the later tiles early
- New judgment hints on the falling panel: when a press is off, a small line of text appears above the judgment line of its lane and fades quickly, using the game's own judgment names and colors (following the game's language and judgment color settings, without punctuation). By default only non-perfect judgments such as early and late are shown; turn it off or also show perfect judgments in F8 → Appearance → Falling panel
- The BPM box now shows the real BPM next to the BPM label: the actual press rate, 60 divided by the seconds between two consecutive presses. It stays constant through evenly spaced sections such as snowflakes and straight lines, so it works as a reference for hand speed. The large number is still the tile BPM; a chord counts as one press, and pauses longer than 2 seconds show -. On by default; turn it off in F8 → Appearance → BPM and time left
- Panel background opacity now also applies to the key boxes and judgment circles, so a centered panel no longer hides the accuracy on the results screen when made transparent; pressed keys, outlines and key names stay readable
- Panel background opacity can now go down to 0, and a new Note opacity setting (F8 → Appearance → Size & speed) fades the notes on the falling panel and the taiko bar while the judgment line and key boxes stay as they are
- Changing the key count or the panel position, or turning the falling panel, the taiko bar or the BPM box on or off, now animates smoothly instead of jumping: the taiko bar slides in and out from the screen edge with the game view making room, and the BPM box slides away while the rhythm track stretches to fill its place; the panel no longer stutters the first time it slides in with 6K or 8K
- The display switches on the Appearance page are split into three cards, Falling panel, Taiko bar and BPM and time left: judgment hints, chord numbers, the estimated difficulty and the real BPM sit in a drawer under their card that closes while that item is off; the Light up key boxes on press switch is gone and key boxes always light up when pressed
- The settings window is regrouped so things are easier to find: a new Keys page holds the key count, the keys for each key count and the hotkey that opens the settings; the rhythm thresholds sit right under the layout choice on the Fingering page, ready to raise when single-finger streams get too fast, while rolls and other rarely changed options are folded into Advanced, whose header shows the current values; the demo key count moved to Calibration; the update notice now sits next to the automatic update switch on the General page. The settings file is unchanged, so everything you set is kept, and the guide runs once more the first time you open the window
- The fingering editor shows the key count of the level in the File panel on the left; levels opened from the game can switch between 4K, 6K and 8K there, each saved as its own file with unfinished edits kept
- The fingering editor's scrollbars are now slim and rounded instead of the system's grey bars with arrows
- The mirror site gh-proxy.com stopped working; auto-update now uses edgeone.gh-proxy.org instead (ghfast.top and ghproxy.net are unchanged)
- Fixed: with the Alternate first layout, setting Short run: shortest gap above Short run: longest gap (for example dragging it all the way right after raising the rhythm thresholds) stopped the mod with an error; the longest gap now moves up with it, and the short-run note counts behave the same way

## 1.3.5 · 2026-11-20

- Fixed: the purple tiles in RJ-X that need two keystrokes at once (multitap tiles) showed a single note, so pressing once as hinted didn't get you through. They now show a double on one hand (tiles needing three or four taps show a triple or quad); if Multitap Tile Behavior is set to Hit Once in the game's settings they still show a single, and changing the setting updates the hints right away. Custom fingerings made earlier get keys added or removed on multitap tiles to match the current setting

## 1.3.4 · 2026-11-20

- Fixed: when two hold tiles were next to each other (for example the workshop level DoG Nonstop Mix), the hints merged them into one long hold, but the game needs a new press on the second one, so following the hints got you killed. Each hold tile now has its own hint, held until the next tile. On levels with such holds, custom fingerings made earlier fall back to automatic fingering around those holds
- Back-to-back holds now alternate hands: while one hold is still down, the next one goes to the other hand, and you let go of the first after pressing, instead of releasing and re-pressing the same key on the exact beat
- Fixed: in the fingering editor, dragging a chord selected with a box moved only the key under the cursor. Box-selected notes now move together; dragging one key of a chord directly still moves only that key

## 1.3.3 · 2026-11-20

- When auto-update can't reach GitHub, it downloads through mirror sites in mainland China instead (ghfast.top, gh-proxy.com, ghproxy.net); the download is still checked against its SHA-256. 1.3.2 and earlier only use GitHub, so if GitHub can't be reached, install this version by hand once
- Fixed: on computers with fonts such as Cascadia Mono installed, the version number, hotkey keycaps and status in the settings window showed nearby heading text instead, and the window lagged and kept growing the game log (Player.log) while open
- Fixed: on high-refresh-rate monitors the hints didn't fall smoothly and looked like they weren't running at the monitor's frame rate. The game's song position jumps a little every time it syncs to the audio clock; the hints now advance evenly with real frame time and match the game's song position on average, so judgement is unaffected. The demo on the settings page is smoother too

## 1.3.2 · 2026-11-19

- Triples and quads on the taiko bar now show 3 or 4 in the middle, so you can tell them apart with only the taiko bar on; turn it off under F8 → Appearance → Show if you don't need it
- Fixed: on screens above 1080p, expanding Advanced in the settings window moved its arrow to the top-left corner of the window
- Fixed: one broken fingering file in the folder (for example a field of the wrong type or a number that is too large) disabled the whole mod, again on every launch. Now only that file is skipped and listed on the Custom fingering page
- Fixed: the mod could not read a fingering whose author or comment happened to be a date and time (for example 2026-11-18T00:00:00Z)
- Custom fingerings are backed up to Documents\RhythmHint\FingeringsBackup automatically. Uninstalling or reverting the mod with UMM deletes the whole mod folder; the fingerings are restored from the backup on the next launch
- When saving a fingering, a file with the same name that belongs to another chart (another charter's chart of the same song, or one shared by someone else) is no longer overwritten; the new one is saved as name (2).json
- Fixed: in the fingering editor, saving, undoing and then editing something else still showed the level as saved, while the game still had the saved version
- Fixed: when the game exported a level with its notes grouped differently (for example after a mod update changed the chord rules), unsaved progress in the editor was not restored and was lost on the next edit. Progress is now restored by tile, the editor tells you how many edits could not be restored, and switching to left-handed restores correctly too
- Fixed: the fingering editor's track preview froze for seconds and used several GB of memory on levels with many Move Track events
- Fixed: in the fingering editor, the first few hit sounds played ahead of the music after starting playback, seeking, changing the practice speed, looping back, or starting before the song begins
- Beat and measure lines are now inferred from the level's speed changes and tiles: beats are counted continuously across speed changes, levels whose BPM is far above the music no longer show overly dense beat lines, and measures start on accents such as chords and holds; the note values in the fingering editor follow the beat lines too
- The fingering editor's track preview now replays Repeat Events and Conditional Events, shows tiles with opacity above 100% correctly, keeps the planets on the last tile at the end of a level, and plays more smoothly on levels with many tiles
- Custom fingerings: duplicate files for the same chart no longer block automatic selection, fingerings with a different key count are now noted as unsupported in the settings, entering a level no longer stalls when many fingerings are installed, and large fingering files load faster with much less memory
- The fingering editor keeps fields added by newer versions when saving and no longer saves files the game cannot read; files over 20 MB are not opened; suggested file names avoid Windows reserved names and control characters
- Fingering editor: pressing N moves through every spot to review in turn and wraps around at the end; auto-filled notes stop being marked for review once you change or confirm them; holds stay on their own key when mirroring, moving one key or applying an auto fingering
- Fingering editor: the File panel can change the save location, choosing a wrong folder asks you to choose again, and a remembered folder that can no longer be used is asked for again; downloading the file no longer counts as saved; a changed file name is kept with your progress
- Fingering editor: it warns when lane keys clash with shortcuts, game keys such as the numpad and Shift work in it, and Ctrl+S in a text box saves the fingering instead of opening the browser's save page dialog
- Fingering editor: clicking levels quickly in History opens the last one clicked, tabs editing the same level no longer overwrite each other's progress, and it tells you when browser storage is full and keeps progress for the latest 30 levels
- Fingering editor: a loop whose start and end are too close is no longer turned on (it used to stall in silence), hit sounds at the end of a loop are no longer dropped with visual calibration set, the play button resets when the song ends, long songs no longer freeze the view briefly after loading, long charts play more smoothly, and the view stays sharp after moving to a display with different scaling
- Custom fingerings follow chart updates more closely: changing, adding or removing a tile inside a stream no longer shifts the run before it by one key, and unchanged charts are recognized faster when entering a level
- Fixed: opening someone else's fingering for the same chart in the fingering editor, or editing after switching to another fingering in the game, put your own earlier progress on it. Progress is now picked up automatically only when it belongs to the same fingering; otherwise the editor asks first
- Fingering editor: editing or switching levels while saving to the game no longer marks unsaved changes as saved, and pressing Ctrl+S again no longer starts a second save; discarding restored progress no longer throws away edits made afterwards; when browser storage is full, older unsaved progress is cleared and you are told how many levels were affected
- Fingering editor: music you pick right after opening a level is no longer replaced by the level's own song; switching levels quickly decodes one song at a time and uses less memory; the Reference panel shows both auto styles as soon as it opens
- Fingering backup: if some fingerings cannot be read when restoring after a UMM reinstall, the backup is no longer deleted and they are restored on the next launch; two game installs no longer delete each other's backed-up fingerings
- A damaged or unreadable settings file no longer resets everything: the original is kept as a copy, readable settings (including per-chart fingering choices) are kept, and the settings window tells you; out-of-range values in a hand-edited settings file are corrected instead of disabling the mod
- Auto-update fully restores the old files if installation fails partway, and no longer stays stuck downloading after an error
- Fixed: Edit this level's fingering failed when a hold tile was followed by a destroyed tile, or when an entry in the editor's History was damaged; levels with extremely dense speed changes no longer stall on load, levels with invalid speed values no longer disable the mod, and song titles that look like dates show as written in the editor's History
- Large fingering folders no longer cause a hitch every second while playing; file lists in English, Japanese and Korean use the right separator

## 1.3.1 · 2026-11-19

- Automatic updates: when the game starts, the mod checks for a new version, downloads and installs it in the background, and the update takes effect after you restart the game; your settings and fingerings are kept. You can turn it off on F8 → General. If the download fails, the About page lets you retry, or you can update from the group files or the download page as before. Update checks used to rely on UMM, which often never ran on some networks; the mod now checks by itself
- Fixed: in the fingering editor, music and notes fell out of sync after pausing and resuming or scrolling during playback (OGG and MP3 songs of custom levels). The song is now decoded in full before it plays, so every jump lands exactly, and custom levels get a waveform too. For levels opened before, click Edit this level's fingering in the game once more
- Fixed: with the game installed under Program Files on drive C (Steam's default location), Save to game in the fingering editor was blocked by the browser (it said the folder contains system files). The editor now saves to Documents\RhythmHint\Fingerings and the game moves the file into its fingering folder automatically

## 1.3.0 · 2026-11-19

- The settings window is redesigned: F8 opens it with pages on the left (Overview, Appearance, Fingering, Custom fingering, Calibration, General, About), icons and animations; a short guide plays the first time it opens, and the question mark in the top right shows it again. The window sits in the middle of the area the hint panels leave free and moves aside when they switch sides
- Custom fingering: make your own fingering for a song, or use one someone shared. Put it in Mods/RhythmHint/Fingerings and it's used automatically for that song; if the chart is updated, parts that no longer match use auto fingering, with a notice when the level starts
- New fingering editor: F8 → Custom fingering → Edit this level's fingering opens the level in your browser with its music, both auto styles for comparison, beat lines and a track preview (experimental); drag notes to change lanes, and saved changes take effect in the game right away; five languages
- The fingering editor can be closed halfway and keeps your changes; History on the left lists the levels you recently opened from the game, click one to pick up where you left off. The Custom fingering page can create a desktop shortcut, so the editor opens without the game
- The fingering editor uses the game's visual calibration, plays hit sounds on the musical beat, and shows a faint path through hidden tiles; practice speed changes the pitch of the music
- Estimated difficulty (experimental): in a level, the left side of the BPM box shows a TUF difficulty tier estimated from the level's tiles. It's for reference only and not an official TUF rating; turn it off on the Appearance page
- New fingering style option on the Fingering page: Standard (default) and Alternate first (experimental: fast short runs alternate both index fingers, with fewer hand changes around chords). Alternate first was contributed by Linxi-1105
- The main-hand reset gap now defaults to 130 ms instead of 165 ms: fast sections around 75 ms alternate both index fingers, bursts within 65 ms still roll on one hand, and notes 130 ms or more apart are tapped with one finger. It follows a frame-by-frame study of an Avantgarde perfect clear and matches the keys in that video 86% of the time (44% before). Settings still at 165 ms are moved to 130 ms automatically
- The four-lane panel can go on the right and the taiko bar at the bottom
- With the taiko bar off, its whole strip is gone and the game view no longer makes room for it; BPM and time left stay in the four-lane panel's column
- The on-screen keyboard for custom keys adds the numpad, F1–F12, editing keys such as Insert and Home, and mouse side buttons; the hotkey that opens the settings window can be customized the same way

## 1.2.1 · 2026-11-18

- Fixed: with Fit game view beside panel on, only the top edge of the autoplay button in the editor's bottom-right corner could be clicked during playback
- Fixed: in the level editor, notes on the lanes and the taiko bar kept moving after you died

## 1.2.0 · 2026-11-17

- Interface in Simplified Chinese, Traditional Chinese, English, Korean and Japanese; follows the game language by default, or pick one on F8 → Status
- Triple and quad chords are detected by the angle between tiles, so very fast streams are no longer taken as doubles; triples and quads are purple
- On the Fingering page, the chord time threshold (ms) is replaced by Max chord angle (°)
- New Chord hand setting on the Fingering page: chords can go to the other hand
- On the taiko bar, later notes are drawn on top of earlier ones
- The settings window's title bar tells you when a new version is out; right-click the mod on the Mods tab of the UMM installer and choose Update to update in one click
- The Status page now shows the author, the QQ group and the GitHub link

## 1.1.0 · 2026-11-17

- Custom keys: F8 → Display → Custom, pick your four keys on the on-screen keyboard; Shift, Space and arrow keys work too
- Round note style like the taiko bar, with judgment rings instead of key boxes
- The two millisecond settings on the Fingering page show the equivalent straight-path BPM
- Settings window re-laid out with shorter descriptions
- Key presets reduced to D F J K; use Custom for other keys (existing settings are kept)
- Fixed: the editor's autoplay button didn't respond during autoplay
- Fixed: pseudo-double notes moved past the judgment line after the first tile was hit

## 1.0.0 · 2026-11-16

- Fingering reworked around the gap between hits: right-hand J when slow, J F alternating when faster, same-hand rolls K J D F when very fast, back to the right hand after a pause
- Doubles go to the right hand and singles right next to them move to the left, so no more J → J+K → J and no index-then-outer-finger moves
- New Dominant hand setting (F8 → Fingering): left-handed players can mirror the whole layout
- Fit game view beside panel: the game view, combo, judgments, accuracy bar and pause menu move out from under the panel
- The panel hides when you pause with Esc
- Each settings page can be reset to its defaults
- The release zip can be installed directly with the UMM installer
