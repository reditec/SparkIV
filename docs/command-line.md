# The command line

SparkIV is one program for the window and the command line. Started without a command it opens its window (also
with a file to open, as "Open with" in Explorer does). Started with a command it does that without a window and exits:

```powershell
SparkIV list "E:\GTA VI\script.rpf"
SparkIV export "E:\GTA VI\pack\story000\story000_script.rpf\levels\americas\script\script_story000_master.rpf\*.zscript" -o scripts --as decompiled
```

The command line uses the same code as the window: the same archive readers and keys, the same viewers and the same
exports. A texture exported here is the PNG "Export all" in the texture viewer writes, a script decompiled here is the
text the script viewer shows.

> Grand Theft Auto VI support is highly experimental, as in the window: expect files that don't open and results that
> aren't right. GTA VI's and Red Dead Redemption 2's archives are read-only.

## Where SparkIV.exe is

The installer puts SparkIV into `%LOCALAPPDATA%\reditec.SparkIV`. Use the program in its `current` folder: the
`SparkIV.exe` next to `Update.exe` is only a starter for the shortcuts.

```powershell
& "$env:LOCALAPPDATA\reditec.SparkIV\current\SparkIV.exe" help
```

To type just `SparkIV`, add that folder to your `PATH`. A build of your own is in
`src\SparkIV\bin\x64\<Debug|Release>\net10.0-windows10.0.19041.0\win-x64`.

## Paths

A path goes on into archives as if they were folders, also into archives in archives:

```
E:\GTA IV\pc\models\cdimages\vehicles.img\admiral.wft
E:\GTA VI\audio.rpf\sfx\core.policescanner.rpf
E:\GTA VI\data.rpf\data\lang\american_final.rpf\0060_l_f_m_cop_white_urban_dispatch_02.zldbmt
```

- `*` and `?` match names, in any part of the path inside an archive (`script.rpf\*\*.zscript`) and in the last part on
  disk (`E:\exports\*.zscript`).
- An archive named in full stands for what is in it: `SparkIV export x.rpf\y.rpf -o out` exports what is in `y.rpf`.
  An archive matched by `*` is a file like any other: `SparkIV extract x.rpf\*.rpf -o out` writes the archives as they
  are stored.
- Files on disk work too, also outside a game folder: `SparkIV export C:\exports\*.zscript -o text`. A folder on disk
  is read with everything in it, as the window reads a game's folder (a file: the folder it lies in, in a game the
  game's folder), so give the folder you mean, not a whole drive.
- Put a path with spaces in quotes.

## Games and keys

The archives of GTA IV, the episodes and RDR2 need keys, GTA VI's archives the game's executable. SparkIV finds them
as the window does:

- An archive in a game folder opens with that game's keys.
- `--game <folder>` gives the game for an archive outside its folder (a copy, a mod): `SparkIV list C:\mods\vehicles.img --game "D:\Games\GTA IV\GTAIV"`.
- GTA VI: the executable (`game_scarlett_master.exe`, or `eboot.bin` of the PlayStation 5) is looked for next to the
  archive and in the folders above it. `--exe <file>` (or the environment variable `RPF9_EXE`) gives it for archives and
  scripts elsewhere.
- Red Dead Redemption 2: open it once in the window first. Its setup assistant reads the keys from the running game.

`SparkIV games` lists the games and where they are installed (as set in Settings, or found).

## Commands

`SparkIV help` lists them, `SparkIV help <command>` explains one.

### list

```
SparkIV list <path>... [-r] [-l] [--archives]
```

Lists what is in a folder on disk, an archive or a folder in an archive: folders end with `\`. `-r` also lists what is
in the folders in it, `--archives` (with `-r`) also what is in the archives in it, as deep as they are nested. `-l`
adds the size, the stored size (when compressed), the file type and what SparkIV knows about the file (in the window:
the status line).

### info

```
SparkIV info <path>...
```

Shows a file's type, size, how it is stored, whether its name was recovered from a hash, and the forms `export` can
write it in. For a folder or archive: how many files are in it.

### extract

```
SparkIV extract <path>... -o <folder> [--archives]
```

Writes files as they are stored in the archive, as "Export" in the window does. A folder is written with everything in
it; an archive's top (an archive named in full) with everything in it, straight into the output folder. With several
paths each archive gets a folder of its name. `--archives` unpacks the archives in it as well, each into a folder of its
name (instead of the archive file).

### export

```
SparkIV export <path>... -o <folder> [--as <form>] [--raw] [--archives]
```

Writes files as the viewers export them. A folder or archive is exported with everything in it, its folders kept.
Each file is written in its first form unless `--as` names another; `--as all` writes every form (the form's name is
added to the file name). Files that have no readable form, or not the one asked for, are left out; `--raw` writes those
as they are stored instead.

| Files | Forms (`--as`) | Written |
|---|---|---|
| GTA VI scripts (`.zscript`, `.pscript`, `.#script`) | `decompiled`, `disasm`, `natives`, `summary`, `types` | text |
| GTA IV scripts (`.sco`) | `decompiled`, `scruff`, `disasm` | text (`.c`) |
| Textures (`.wtd`, `.ztd`, `.ptd`, `.dds`) | `png` | a folder with a PNG per texture |
| Models and collision (`.wdr`, `.wdd`, `.wft`, `.zdr`, `.zdd`, `.zft`, `.pdr` …, `.wbn`, `.wbd`) | `obj`, `smd` | the model as in the window's first view, its textures as PNG next to it |
| Audio banks (`.ivaud`, `.awc`) | `wav`; `.awc` also `raw`, GTA IV also `wav-bank`; GTA VI score banks (`Core.Score.rpf`) also `music`, `music-text` | a folder with a WAV per track; `raw`: each track's data as stored (`.bin`); `wav-bank`: one multichannel WAV; `music`: a WAV per section an event starts, played as the game does (see [the interactive music](gtavi-interactive-music.md)); `music-text`: the bank's sections, stems and events |
| Text tables (`.gxt`, `.zldbmt`, `.pldbmt`) | `text` | key, table and text, one per line |
| GTA VI parsed data (`.zmt`, `.pmt`) | `xml`, `nodes` | XML |
| GTA VI anim script data (`.zasd`, `.pasd`) | `text` | text |
| GTA VI audio metadata (`.rel`) | `overview`, `objects`, `fields`, `wavebanks`; the music chunk also `music` | text |
| Name tables (`.nametable`), text and data files, XML | `text` / `xml` | text |
| Shader databases (`.fxdb`) | `shaders` | a folder per stage and `effects.txt` |
| Web pages (`.whm`) | `html` | the page with its images |

Animations, cutscenes and other files without a form are written by `extract`, or by `export --raw`.

GTA VI scripts find the libraries they import (`shared`, `native`, `scriptbase` …) next to them, as in the window: in
their folder and in the folders around it. Exported with SparkIV, the libraries' file names start with a number
(`00553_native.zscript`); the pseudo-code calls them by their names (`native.`).

### show

```
SparkIV show <path> [--as <form>]
```

Writes a text form of one file to standard output: a script decompiled, metadata as XML, a text table. Without `--as`
the first text form.

```powershell
SparkIV show "E:\GTA VI\script.rpf\levels\americas\script\animscript_master.rpf\*.zscript" --as natives
```

### wav

```
SparkIV wav <path>... -o <folder>
```

Converts the audio banks (`.awc`) of GTA VI and RDR2 to WAV files, as "Export as WAV" in the file list does: each bank
becomes a folder with one WAV per track; folders and archives (up to four archives deep) are searched through and keep
their structure. Music that loops gets a loop marker (`smpl` chunk).

### import

```
SparkIV import <folder> <file>... --yes
```

Replaces files of a folder in an archive (or on disk) with files of the same name and saves the archive, as Import and
Save in the window do. An archive in an archive is written into the one around it, up to the file on disk. Before a
file on disk is replaced the first time, its original is kept in the backup folder (Settings → Backups; by default
`Documents\SparkIV\Backups`). Without `--yes` nothing is written: SparkIV lists what it would replace. In a protected
folder Windows asks for administrator rights. Only GTA IV's and the episodes' archives can be changed.

### replace-texture

```
SparkIV replace-texture <file> <texture> <picture> --yes
```

Replaces a texture of a texture dictionary (`.wtd`), a model with textures (`.wdr`, `.wdd`, `.wft`) or a web page
(`.whm`) with a picture (PNG, JPEG, BMP …), as "Replace" in the texture viewer does: scaled to the texture's size,
encoded in its format, its mipmap levels made again. Then the file is saved as `import` saves. GTA IV's textures only.

### games, help, version

`SparkIV games` lists the games and platforms SparkIV reads with their folders. `SparkIV help [command]` and
`SparkIV version` say what they say.

## Options of every command

| Option | |
|---|---|
| `--game <folder>` | the game whose keys open archives that don't lie in its folder |
| `--exe <file>` | the GTA VI executable, for archives and scripts that don't lie next to it |
| `-q`, `--quiet` | no progress lines, only warnings and errors |
| `--` | everything after it is a path, also when it starts with `-` |

Options can also be written `--out=folder`.

## Output and exit codes

What a command is asked for (a list, a file's text) goes to standard output; progress lines, warnings and errors go
to standard error, so `SparkIV list x.rpf -r > files.txt` gets only the list.

| Exit code | |
|---|---|
| 0 | done |
| 1 | an error: nothing was done, or not everything (a path not found, an option missing, nothing written) |
| 2 | done, but some files failed (each is named on standard error) |

## The window from a terminal

SparkIV.exe is a console program, so a terminal waits for a command and gets its output and exit code. Started from
Explorer or the Start menu, Windows 11 (24H2 and later) gives the window no console; older Windows show a console
window for a moment, which closes when the window opens. Typed into a terminal without a command, `SparkIV` opens the
window and the terminal waits until it is closed; `start SparkIV` (cmd) or `Start-Process SparkIV` (PowerShell) don't
wait.

## Examples

```powershell
# Every script of the story, decompiled, one text file each
SparkIV export "E:\GTA VI\pack\story000\story000_script.rpf\levels\americas\script\script_story000_master.rpf" -o story --as decompiled

# A script's type table (its classes, interfaces and the methods in each vtable slot)
SparkIV show "E:\exports\abandonedresearchoutpost.zscript" --as types --exe "E:\GTA VI\game_scarlett_master.exe"

# All textures of GTA IV's vehicles as PNG
SparkIV export "E:\GTA IV\pc\models\cdimages\vehicles.img\*.wtd" -o vehicles

# The police scanner banks as WAV
SparkIV wav "E:\GTA VI\audio.rpf\sfx\core.policescanner.rpf" -o scanner

# Every file of an archive, as stored, archives in it unpacked as folders
SparkIV extract "E:\GTA VI\script.rpf" -o script --archives

# Replace a model in a copy of vehicles.img
SparkIV import "C:\mods\vehicles.img" C:\mods\new\admiral.wft --game "E:\GTA IV" --yes
```
