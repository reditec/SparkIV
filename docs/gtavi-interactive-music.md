# GTA VI interactive music

How GTA VI builds its score music from the stems in `audio.rpf\sfx\Core.Score.rpf`, as far as the files show it, and
what SparkIV plays from it. "Proven" means checked over all files of the game; "likely" and "open" say what is not.

## The files

| File | What it holds |
| --- | --- |
| `audio.rpf\sfx\Core.Score.rpf` | 254 banks (`<composer>_<project>_<date>_master_<mission>.awc`), 17,661 tracks: stereo Opus, 48 kHz |
| `audio.rpf\sfx\Core.Score.Stems.rpf` | 17 more banks (`..._stems.awc`, `end_credits_1.awc` ...) |
| `audio.rpf\core.metadata.rpf\config\music_common.dat86.rel` | the music logic: 86,715 objects |
| `audio.rpf\core.metadata.rpf\config\sounds_common.dat166.rel` | one sound per track (bank + track), which the music logic refers to |

Almost every track is a whole number of bars at its score's tempo: 13.714 s = 8 bars at 140 BPM, 3.0 s = 1 bar at
80 BPM. A track that loops has its loop start in its format chunk (0 = the whole track, n = an intro, then from
sample n).

## References in the music chunk

The music chunk (version 86) has no name table of its own. A field that refers to another object holds a **u32
index into a table after the object index**: `u32 n, n × u32` (data offsets), `u32 0`, `u32 0`, `u32 n, n × (u32
name hash, u32 chunk)`. The chunk number says where the object is: 4 = this music chunk, 2 = the sounds, 256 =
curves, 64 = dynamic mixer, 1 = game objects. Proven: of 98,212 entries, 72,382 of chunk 4 are keys of this file,
20,455 of chunk 2 are keys of the sounds, 4,342 of chunk 256 are curves.

## Objects (proven layouts)

| Type | Count | Role | Layout |
| --- | --- | --- | --- |
| 95 | 88 | **score**: one per composer project | its objects follow it in data order up to the next score |
| 105 | 3,894 | **stem** | `char[64]` name at +5, ref parent stem at +72, f32 volume (dB) at +76 |
| 104 | 5,912 | **section** | +8 own key, +12 f32 tempo (BPM), +16 beats per bar (always 4), +20 ref follow (109) or -1, +24 section number, +36 `n`, `n × (ref stem, u32 mode, ref clip)`; mode 2 = the stem has a clip; then `u32 n, n × ref clip` (every clip the section can reach) |
| 107 | 29,791 | **clip**: a track on a stem | +5 ref sound, +21 ref follow (109) or -1, +25 ref stem |
| 109 | 4,648 | **follow**: "after N beats go on with X" | +8 f32 beats, +16 key of a section (4,306) or clip (296) |
| 103 | 88 | **event names** of a score | +6 u16 `n`, `n × (char[64] name, u32 section number)` |

A clip's sound (in the sounds chunk) is a wrapper (type 6) followed by a type 12 sound that holds the bank,
`joaat("core.score/<bank>")`, and the track, `joaat(<track name>)` (its low 29 bits are the AWC stream id).

Not decoded: types 99–102 (about 4,300 objects that refer to sections and to each other; likely the actions), 106
(refers to two clips; likely transitions), 112 (a curve on a clip; likely fades), 114, the stem fields after the
volume, and the small types.

## The trigger chain

1. **A mission script triggers a story music event** (see [Story events](#story-events-the-mission-flow) below), which
   starts a section. The sections have names of their own, e.g. `KA_COMPOUND2_SNEAKLO`, `KA_COMPOUND2_ALERT`,
   `KA_COMPOUND2_ACTION1_A`, `KA_COMPOUND2_ALLDEAD_A`, `MTL_PAIN_ESC_COMP`: the 88 event tables hold 6,011 names, and
   *proven:* 5,905 of them (98 %) give the number of a section of their own score. The scripts do not pass these
   names: `AUDIO::_TRIGGER_MUSIC_EVENT`, `PREPARE_MUSIC_EVENT` and `CANCEL_MUSIC_EVENT` get the 32-bit key of an
   object in the story pack's music chunk.
2. **The event selects a section.** The section starts **one clip per stem at the same moment** (the mode-2 entries):
   e.g. `OWM_OM_MC8_ROB_INTENSE` starts 13 stems (kicks, drum kit, toms, bass, gated guitar, drone guitar, synths,
   arps, atmos), `KA_COMPOUND2_SNEAKLO` a single synth. *Proven* from the layout; that they start on the same sample
   is how SparkIV plays it and fits the tracks being whole bars long.
3. **Each clip loops or goes on.** A clip whose track loops repeats (from its loop start); a clip with a follow (109)
   goes on with the next clip on its stem after N beats (`GTR_DRONE` → 4 more drone parts, 32 beats each); otherwise
   it plays once (hits, crashes, swells: the `HITS`, `CRASH_TS`, `RISERS_TRANSITION` stems).
4. **A section with a follow goes on with another section after N beats** (32, 16, 4 or 8 beats in most). These are the
   `FA_` names ("follow action", 3,411 of the 6,011 event names): `OWM_OM_MC8_WANTED_3_A` plays a 2-bar transition,
   then `FA_..._WANTED_3_B`, `_B2`, `_C` ... each the next 8-bar segment of a playlist (in the 2-star chain
   `FA_..._WANTED_2_H` goes back to `_C`). No `FA_` name is among those strings: the music reaches them by itself.
5. **The mix**: stems form a bus tree per score (`2BUS` > `DRUMS` > `KICKS`, `KICKS_ALERT`, `PERC` > `HATS` ...), each
   with its own volume (mostly 0 dB, some −1 to −3 or +2 to +5 dB). Variants of a part are stems of their own
   (`KICKS` / `KICKS_ALERT`, `808` / `808_ALERT`, `SYNTH2` / `SYNTH2MED`, `..._TS`): the intensity of a moment is
   chosen by the section (which stems it starts), not by fading stems of one long mix. A stem is switched off by a
   silent clip: `KA_COMPOUND2_ALERTOFF` puts the track of the `BLANK` stem on `KICKS_ALERT` and `808_ALERT`.

**Open:** when a section the script asks for starts (next bar, beat, or the end of a segment: the 106 and 99–102
objects are the likely places), how the game crossfades, and what the curves on clips (112) do.

**Loop points.** The tracks of the score banks are not marked as streamed, but are encoded like the streamed music: they
decode to the header's sample count plus a run-in in front (1,920 samples in `justice_oaksmoke_013026_master_mny_kidnp`,
2,345 in `justice_elmsnow_083126_master_robdeath`) whose last 20 ms repeat the track's end. The track is the decode's
last *count* samples; with only the Opus pre-skip cut, the run-in stayed in front and every loop jumped into it (a
click). Measured over all whole-track loops of four banks, the jump at the loop point is now 1.1 to 2.1 times an
ordinary sample step (median; before up to 6.7 times); what is left larger is mostly a drum hit on the loop's first
sample, as encoded.

The run-in is the track's end as the encoder decoded it, not the same samples: the two differ by the codec's error
(5-17 % of the signal), so a jump from the track's real end to its start still leaves a step of that size, a click on
loud tracks. The player therefore fades the track's last 10 ms into the run-in's last 10 ms (linear: the same sound) and
goes on at the start, which the encoder joined to the run-in without a seam. A loop from a later point (an intro, then a
loop) fades the track's end into the 10 ms before the loop start (equal power: different sounds). Measured on the
cg_ship, robdeath and om_mc8 banks, the joint is now the encoder's own in all but 4 of 432 looping tracks (before 184).

## Story events: the mission flow

A story pack has a music chunk of its own: `pack\story000\story000.rpf\audio\story000.metadata.rpf\config\
dlcstory000_music_common.dat86.rel` (14,800 objects; its references are indices into its own name table, which names
the common chunk's sections by their keys). *Proven:* of the 348 different keys the story scripts pass to the music
natives (decompiled with SparkIV), 335 are objects of this chunk and 5 of the common chunk; none is a hash of an event
name.

The objects lead to sections, some through **choices that ask what played before**:

| Type | Role | Layout |
|---|---|---|
| 88 | event | actions from +8 |
| 67 / 69 | trigger | action at +44 / +40 |
| 99 | action | starts a section: count at +152, section references from +156 |
| 60 / 100 | choice | condition, then, else: +20 / +24 / +28, or +136 / +140 / +164 |
| 102 | sequence | count at +136, entries of 12 bytes (action, value, float) from +140 |
| 143 | condition | "the music came from one of these": count at +8, actions from +12 |
| 185 | condition | "this clip has played": +8, a clip's play-state object (type 108 of the common chunk, referenced by the clip at +9) or a set of them (type 2) |
| 129 / 130 | condition | several conditions: count at +8, conditions from +12 (one is "all", the other "any"; which is not known) |
| 170 | condition | a float at +8 (1.0 and 0.0 seen): read as a chance |
| 124 | sync | (cycle +8, position +12), on an action at +26 when its byte +25 is 1: (1,1), (2,1), (2,2), (4,1), (4,2), (4,4), (10,1) |
| 4 | named slots | count at +8, then (name hash, reference) pairs: the stages of a mission, or (as pairs named `0x7E2BDCF6` / `0xF0632B4A`) a value-and-next list |

*Proven* are the references (each field points at the type named, in all objects of the type); the meaning of the
conditions is *read from how they are used*. Other condition types (131, 132, 133, 135, 139, 141, 152, 160, 161,
164 ...) take few or no parameters (a small number, a base type 94 or 142 object, two hashes): they ask the game's state
(the mission, the player), which the music files do not hold.

**Mission stages.** A mission script's class names its music table: in `robberdeathambush` a virtual method returns
three keys, among them `0x57D4A0F6`, a type 4 table whose slots are the mission's stages. The same names are the cases
of the method that creates the mission's stage objects (`introcs`, `boatchase`, `outrocs` and seven not named yet). The
slot `outrocs` holds the escape choice: entering the outro cutscene stage starts it, which is how the game reaches
`ESCAPE_CS_ALT_A_VB1` after the boat. 530 story events are the target of a stage slot. Of the 3,594 slot names of all
1,316 stage tables, 1,616 are in SparkIV's name lists (1,053 of them from GPU searches: words of the known stage names
and of SparkIV's string lists run together, `gotomarina`, `drivetoairport`, `escapebank`, or joined with "_",
`walk_and_talk`, `stage_outro`, and pieces of known file names; against random targets the same searches name about
6 % by chance, so the names are `guess`, or `likely` where their words occur in the mission's script); of the 736 that
start a story event, 131. Names in the style of the cutscenes (`rob_death_mcs1_discover_robber`) gave no hits above
chance: the cutscenes of the story pack's cinematic archives are all named already.

**The script chooses too.** Before the boat, `robberdeathambush` tests a bit of its mission flags: set, it triggers
`0xBCFEC59F` (`BOAT_FROM_PIER_A_VB1` directly), else the choice `0x80C895A3`. Such choices live in the script, not in
the music data.

**Sync grids** (*read*, not confirmed): an action with a type 124 object waits for bar *position* of every *cycle* bars
of the playing section ((1,1) = the next bar, (4,1) = the start of the next 4-bar phrase). All the actions with one
start 4/4 sections, so bars and beats cannot be told apart from the data.

*Open:* which of 129 / 130 is "all"; the float at +133 of the actions (0 in most, −6 to +3 in 250: a volume in dB?); the
flags of the type 123 objects some actions use instead of a 124; the value-and-next lists of type 4 (1,414 of them,
values in the common chunk's type 68 objects).

Example, the robbery mission of `justice_elmsnow_083126_master_robdeath`: the mission script starts `ROB_DEATH_FIAH`
(a song). Its boat event (`0x80C895A3`) chooses: if the song's last bar (`ROB_DEATH_FIAH_LAST_BAR`) has played, it
starts `ROB_DEATH_BOAT_FROM_FIAH_VB1` (the song's instrumental stem, then `FA_..._BOAT_FROM_FIAH_B` looping); if the
pier music played, `ROB_DEATH_BOAT_FROM_PIER_A_VB1`. The escape choice starts `ROB_DEATH_ESCAPE_CS_A_VB1` if the music
came from the pier or the boat parts after it, else `ROB_DEATH_ESCAPE_CS_ALT_A_VB1`, the instrumental ending. The
section `ROB_DEATH_FIAH_INST` itself is referred to by nothing. The script's own escape trigger (`0x34BB7834`, straight
to `ESCAPE_CS_A`) sits in the function that sets up a checkpoint (it also sets the clock); in a normal run the mission's
`outrocs` stage starts the escape choice (see below).

## Wanted level and open-world music

The scores `om_mc4`, `om_mc8`, `om_mc9`, `om_md1`–`om_md5`, `om_mb19` hold the open-world music (`OWM_...`) with 1,013
events about the wanted level: `OWM_OM_MC8_WANTED_HEATSTART`, `..._FROMHEATHOLDINGB`, `..._WANTED_2_INTRO`,
`..._WANTED_2_A`, `..._3_FROMZEROA`, `..._WANTED_3_A`, `..._WANTED_2_LOSING_A`, `..._WANTED_2_REENTRY`,
`KILLINGSPREE1`–`4`, `BRADY_TRANSITION_5STARS`, and stems named `STEREO_STARS`, `MAINSTARS`, `KILLINGSPREE`. So the
music follows the stars: one section chain per star count, with transitions for heat starting, rising from zero,
losing the police and coming back. *Proven:* these sections and chains exist. *Likely:* the game's wanted-level
code triggers them (`IS_GAME_IN_CONTROL_OF_MUSIC` is among the candidate natives); the triggering code is not found.

## Surround / Dolby Atmos

The tracks are stereo, and the stem objects hold no position or speaker data that was found (the fields after the
volume are not decoded). The stem tree is a mixing structure. Whether the engine places stems in the room for
surround or Atmos output is **not shown by the files**: open.

## In SparkIV

Three ways lead to the player; all need the game folder open (Xbox `audio.rpf` or PlayStation 5 `audio_concat.rpf`):

- **A score bank** (`.awc` in `audio.rpf\sfx\Core.Score.rpf` or `Core.Score.Stems.rpf`): the audio viewer opens with
  its tracks as before and finds out in the background which score and mission the bank belongs to (by its name, or by
  its tracks when the name is not known). Then the column **In the music** shows each track's stem and the first event
  that starts it (the tooltip lists them all), a bar offers **Play as in the game**, and **Tracks / Interactive music**
  switches between the two views (the choice is kept while SparkIV runs). The ▶ next to a track, or a right-click: **Play in the music,
  with the other stems** starts a section that plays it, **only its stem** solos it. 28 banks are not part of the
  music logic (`*_stems`, one-shots, minigolf, end credits) and stay plain banks.
- **The main window**: right-click a score bank, `Core.Score.rpf` / `Core.Score.Stems.rpf` or the music chunk:
  **Play as interactive music** opens the bank on its music, or the music chunk with every score.
- **The music chunk** `audio.rpf\core.metadata.rpf\config\music_common.dat86.rel`: the tab **Interactive music**.

The player is laid out like a small DAW, with a short "How it works" note on top (it can be closed):

- **Transport**: play / pause and stop, the bar and beat, tempo and metre, the section that plays and the one that
  comes next with a countdown, the score, the speakers (stereo, 5.1, 7.1), when a pad takes over (**Switch on the
  next bar**, on the next beat, at once), **Plays on by itself** (sections go on as in the game; off: the section you
  picked loops), a meter per output channel and the master level.
- **Pads**: a pad per event, by mission (opened from a bank, only that bank's, with a switch for the whole score),
  labelled with the event's name without the mission's prefix (`SNEAKLO`, `ALERT`, `ACTION1 A`). The `FA_` steps a
  section goes through by itself have no pads of their own: a pad with such steps has a small "n parts" list that
  shows them in order (with their length in bars and where the music goes after the last one), marks the one that
  plays and jumps to one on a click; while one of them plays, its pad says "part 2 of 4". Its colour is read from the name (blue calm, amber alert, red action, grey end,
  violet other; a legend explains it): a reading aid, not data of the game. A pad blinks until its bar comes, then it
  has a ring.
- **Mission flow** (when the game folder has a story pack): instead of the pads, the steps the mission's scripts start
  (the story events of the opened bank, by section number, the same step once). A step with a choice shows its
  branches and the mission stage that starts it ("Mission stage: outrocs"); a click decides as the game does, from the
  clips that have played since the music started and the section the last pad or step started, and says what it chose
  and why. Where the game's state decides, a menu lists the ways to pick from. A step whose action has a sync grid
  changes on it (else as the timing box says). Opened from the music chunk itself (not from a bank), the player has no
  mission flow.
- **Lanes**: a row per stem that plays, with its own mute and solo (the same as on its channel strip), each clip a
  block on the section's bars with its loops and where it plays once; the section that comes next shows faint from
  where it starts; a line follows the music. The zoom slider (or Ctrl + mouse wheel) goes from everything the lanes show
  (all the way left: the section to its end, the clips to theirs and the next section's start) to one bar, the wheel
  over the bar numbers, Shift + wheel or dragging scrolls; scrolling stops following the music, the follow button
  brings it back. A click on the bars or a lane jumps there: every stem plays from where it would be then (its loops
  and the clips that follow on its stem counted, sample-exact), and the follow section still comes on time.
- **Mixer** (it can be folded; in a short window it starts folded so that the pads have room): a channel strip per
  group of instruments. The buses that only route (`2BUS`, `FILTERED`, `INDIVIDUAL` ...) are skipped, so the strips
  start at the score's instrument groups (DRUMS, BASS, SYNTHS ...) in the order of its stem tree, each group in its own
  colour (the lanes use it too); the arrow opens a group to its stems. Each strip: a level meter (left, right; peak
  with a hold of one second) measured while mixing; while a strip is not heard (muted, or another one soloed) its meter goes on in grey, a fader (from +6 dB down to silence, on top
  of the score's own volumes; its gain grows exponentially with the travel as on a mixing desk: 0 dB at about 80 %,
  -15 dB at about 37 %, -40 dB at about 4 %), pan, in 5.1 and 7.1 front / back, mute, solo, and a button (lightning) that fires one of the stem's clips
  once on top at the next beat. Double-click a fader or pan to reset it. In the music view the tool bar keeps only
  "Export original" (the track exports belong to the track list).

The tracks are stereo and the files give no positions: in 5.1 and 7.1 each strip places its stems between front and
back (7.1: front, sides, back); centre and LFE stay empty. A receiver or Windows' spatial sound (Dolby Atmos for
headphones, Windows Sonic) plays these channels as a bed; Atmos objects with height are not supported. Only one
player plays at a time in a window: a track started in the track list stops the music and the other way round. The
stems are mastered near full scale each, so every stem goes into the mix at −6 dB (the master starts at 0 dB), and a
soft limit catches what still goes over.

On the command line (see [the command line](command-line.md)):

```powershell
SparkIV show "E:\GTA VI\audio.rpf\sfx\Core.Score.rpf\100g_gta4_psmaster_032024_ka_compound2.awc" --as music-text
SparkIV export "E:\GTA VI\audio.rpf\sfx\Core.Score.rpf\*ka_compound2.awc" --as music -o music
SparkIV show "E:\GTA VI\audio.rpf\core.metadata.rpf\config\music_common.dat86.rel" --as music
```

`music` writes one WAV per section an event starts, as the player plays it from that event: the follow chain until it
comes back or ends (then the longest clip once more), at most two minutes. The music metadata and the score banks of
the PlayStation 5 build are byte-identical to the Xbox build's; the renders of both are identical too.

Code: `src/RageLib/GtaVI/Audio/MusicData.cs` (reader), `MusicMixer.cs` (playback), `src/SparkIV/Services/GameMusic.cs`
(the game's music, which score a bank belongs to), `ScoreAudio.cs` (banks, decoded clips), `MusicExport.cs` (text,
WAV), `src/SparkIV/Viewers/MusicPlayerView.xaml(.cs)`, the music parts of `AudioView` and `RelView`.