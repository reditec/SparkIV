# Parsed data and table-form metadata: `.zmt` "PSIN metadata" (GTA VI, Xbox Series)

Author: reditec. Status: **used** (2026-12-05). Readers: `src/RageLib/GtaVI/Meta/PsinDocument.cs` (the table form),
`src/RageLib/GtaVI/Meta/ParsedDataFileVI.cs` (rage::sysParsedDataFile); viewer:
`src/SparkIV/Viewers/GtaVIMetadataViewer.cs` (parsed data as XML, either as the source was or as a generic tree of
nodes and parameters; other types as a layout summary, other forms of `.zmt` as bytes). The layout matches OpenRage's table-form reader (MIT), against which every file was checked.

## Table form

Sections framed by a big-endian `{ident, length}`, always `PSIN LSCH LENM LSNS LGID LRSC CHKS`; the records inside are
little-endian.

| section | content |
|---|---|
| `LRSC` | 0x40 bytes, marker `0DRP`; +0x10 root block (from 1), +0x38 / +0x3A / +0x3C class, enum and block counts |
| `LSCH` | per class a 32-byte header `{u32 name hash, u32 signature, u8 flags, u8 align, 6 pad, u64, u32 size, u16 version, u16 member count}`, then all members, 16 bytes `{u32 name hash, u32 offset, u8 type, u8, u16, u32 ref}`; an array member follows a member named `0x100` that describes its element (`ref` = the element class) |
| `LENM` | 24-byte enum headers `{u32 name hash, …, u32 value count at +0x10}`, then 16-byte values `{i64 value, u32 name hash, u32}` |
| `PSIN` | at +8 one 16-byte row per block `{u32 type, u32 size}`, then the blocks, each on 16 bytes (offsets from the frame start) |
| `LSNS` | string runs `{u32 count; count × (u32 id, u32 length); data}`, see below |

LSNS: a run with an id below 0x100 is plain; a higher id is enciphered and belongs to category `id - 0x101`. The
loader of the Xbox build (1.0.2.1) only uses runs of categories 1 and 30; it deciphers them with the PSO string cipher
(mode 0x13, key `0x1000000E`, the TOC block shape over the string tables, CBC with a fixed IV), and would take key
`0x1000000D` for every other category. That key is in neither the Xbox nor the PS5 executable. Every PSIN file of the
game (the 1,012 parsed-data files and the 291 others) has a single run of id 0x101, category 0: the game never reads
these strings, and they can't be deciphered with what the game ships. Names therefore come from hashes only.

Pointers: block = bits 0–11 (from 1), offset = bits 20–31 of the low word, then the high word's top byte as bits
12–19. Arrays (type 0x5C): `{u32 count, u32 capacity, pointer}`. Class and member names are joaat as written (case
kept, e.g. `rage__sysParsedDataFile__Data` = `0xDE396FE2`).

## rage::sysParsedDataFile

A tree compiled from XML: every file of `script.rpf\levels\americas\script\parseddata_final.rpf` (1,012 files, 20,379
nodes, 63,288 parameters): shop and location setups `<type>_<area>_<nr>_sg<id>` (barbers, bars, banks, Ammu-Nation,
clothing, delis, kiosks, gyms, drive-throughs, food trucks, tattoo menu scenes, vehicle charge points …).

| class | members |
|---|---|
| `Data` | arrays `attributes`, `attributeValueStringStore`, a vector store (`AttribContentVec`, member name `0xD54B8545`), `attributeValueInt64Store`, `dataNodes` |
| `DataNode` (16 bytes) | `name` (joaat of the lower-case name), `parentIndex`, `childIndex` (first child), `siblingIndex` (next), `previousSiblingIndex`, first attribute (`0x03341D59`), `attributeCount`, `isEnabled`; 0xFFFF = none |
| `Attribute` (16 bytes) | `name`, `valueHash` (joaat of the value's text), value (`0x93BAB68E`: the number itself, or an index into a store), `contentType` (u8), `isEnabled` |
| `AttribContentVec` | three floats |
| `eContentType` | `CONTENT_TYPE_STRING` 0, `VECTOR` 1 (vector store), `FLOAT` 2, `INT` 3, `BOOL` 4, `INT64` 5 (int64 store) |

A text value is stored as `CONTENT_TYPE_INT64` with two hashes: the 32-bit `valueHash` and a 64-bit hash in the int64
store, the same 64-bit hash as the archive paths (300 values are file names, such as interiors `int_clt_5_gfa`).
SparkIV names a text value only if both hashes match the text. The `valueHash` of a number is the joaat of the text it
was written as in the source: floats as `%f` (`-0.803000`), vectors `x,y,z` from such floats, bools `true`/`false`,
ints in decimal. All 43,283 numbers of the 1,012 files hash back in these forms, so the XML view writes them exactly
as the source XML had them. Elements are the nodes, attributes their parameters; no node repeats a parameter, and none
is disabled.

## Scripts

The scripts read these trees through an interface of `scriptbase` (global type `T_BA7A` in the story scripts, local
`0x606`, no method table, 17 vtable slots). By the parameters they pass, its methods are: `m00` an int, `m02` a text
(hash), `m06` a float, `m07` a vector, `m0B` / `m0C` for each child node of a name (with a delegate), `m10` one child
node. 515 hashes of the parsed data are unnamed constants in the decompiled story scripts (360 values, 95 parameter
and 52 node names); the names found for the parsed data name both.
