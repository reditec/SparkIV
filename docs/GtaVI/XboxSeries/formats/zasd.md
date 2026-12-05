# Anim script data: `.zasd` (GTA VI, Xbox Series)

Author: reditec. Status: **used** (2026-12-05). Reader: `src/RageLib/GtaVI/Scripting/AnimScriptDataVI.cs` (the whole
forest as text: roots grouped by type, fields judged over all objects of a class as name, float, number or hash);
viewer: `src/SparkIV/Viewers/GtaVIAnimScriptDataViewer.cs` (the text view, types from the `.zscript` next to the file,
root keys named from the model file names).

Extension code 96. The name comes from the executable's extension table (rows `zasd` / `iasd` / `#asd`, see
`Rpf9Extensions` in `src/RageLib/GtaVI/Pc/Rpf9Resource.cs`). The game has a single `.zasd` (searched in all 4,373
archives of the Xbox build, nested ones included). Worked out on that file in
`script.rpf\levels\americas\script\animscript_master.rpf` (member `C634289B7589EFBA`, zlib, 461,648 bytes stored,
2,702,384 decoded), next to the anim script program `ED6778B1CA538829.zscript` (script name code `0xB407AF85`, the
script that has `Update(this, IVehicle vehicle, IMove move, float deltaTime, …)` methods).

In short: a saved heap of objects of the anim script's own classes, a forest of 483 trees whose roots are found by
name hash. The script reads them with `SCRIPT::_GET_OBJECT_BY_HASH(hash, 0)` and casts them to its types. "asd" most
likely stands for anim script data (not confirmed).

## File

| offset | content |
|---|---|
| 0x00 | 0x14 zero bytes |
| 0x14 | u32 record count N (30,683) |
| 0x18 | 0x10 zero bytes |
| 0x28 | N × u64 record offsets, ascending; the first one points right behind this table |

## Records and objects

A record is an 8-byte key followed by one object:

| record offset | content |
|---|---|
| +0x00 | u32 key: joaat name of a root object, 0 for every other object (483 keys); u32 0 |
| +0x08 | the object |

Pointers are 64-bit: `0x71717171` in the upper half, the file offset of the object (record + 8) in the lower half.
All 30,200 pointers point at an object; none points elsewhere.

An object starts with its type:

| object offset | content |
|---|---|
| +0x00 | u32 type: joaat(lower-case full name) of a class of the script program, the same hash the program's type table keeps at +0x18 of each type entry; or 0x14 for an array (engine type 20, `Array`) |
| +0x04 | u32 0 |
| +0x08 | the fields, laid out as the script addresses them (`p->d_8` is object +8) |

66 of the 67 types in the file are classes of `animscript_master` (by their hash in its type table, ids `T_24`,
`T_30B`, `T_34E` …); the 67th is the array. Their names are unknown (the game stores only the hashes).

An array object:

| object offset | content |
|---|---|
| +0x00 | 0x14 |
| +0x08 | u32 count, u32 capacity (equal in this file) |
| +0x10 | u32 element size |
| +0x20 | u32 element type (joaat of its type name: `vector3`, `T_520` …; `0x0F` for float, engine type 15) |
| +0x28 | the elements, inline (structs) or as pointers (classes, 8 bytes each) |

## Roots

Every object hangs under one of the 483 keyed roots, and no object has two parents (a forest). The script finds a
root by its key: all 72 `cast<T_…>(SCRIPT::_GET_OBJECT_BY_HASH(0x…, 0))` of the decompiled script name a key of this
file except one (`0x7C69ED09`), and every found object has the type the script casts it to (71 of 71).

| root type | roots | keys | content (bone and control names in the subtrees) |
|---|---:|---|---|
| `T_24` | 375 | vehicle model names (283 known: `sedna`, `airbus`, `ambulance`, `banshee` …); +0x08 = the model it builds on (`216cstreamer` → `dodo`, `airmule` → `metromule`) | wipers (`wiper_arm_lf_mover`, `wiper_blade_lf_mover` …), doors, `bonnet`, `boot`, mirrors |
| `T_30B` | 44 | unnamed hashes (the ones the script asks for) | garment bones `gm_u01_*` (spine, pelvis, armpit, upper arm) |
| `T_4F6` | 24 | props (`prop_am_bag_player_rucksack_leather_01a` …) and unnamed | body helper bones: `skel_root`, collarbones, `bm_*` (breasts, spine, trapezius), `mh_*` (pectorals, ribs, diaphragm), lists of `vector3` |
| `T_316` | 11 | escalators and belts (`prop_am_escalator_4m_a` … `16m_a`, `prop_am_airport_conveyor_belt_02a_anim`, `prop_am_loader_baggage_01a`) | `vector3` lists |
| `T_3D4` | 4 | unnamed | face: `face_jaw`, lip corner pullers and stretchers, upper/lower lip funnel, pucker, raiser |
| `T_235` | 3 | unnamed | neck and spine (`skel_neck1`–`3`, `skel_spine1`–`5`) |
| single roots | | unnamed | parachute canopy (`canopy_c_r_01` …), helicopter swash plate (`rotor_main_swash`, actuators), engine-rev parts of motorbikes (`cables_f_enginerev`, `driveshaft_*_rotation`), landing gear and wheel drive links, radar dishes (`radar_01`), hydraulics look-at targets, plane wings (`wing_l_flex`), `block_01`–`20` |

So the file holds the per-model settings of the procedural animation the anim scripts do: which bones of which
vehicle, ped or prop move, driven by what, with which parameters (comparable in purpose to GTA V's expression
dictionaries).

## Classes

The most common classes, with what every instance holds per 8-byte slot (offsets from the object start):

| class | objects | size | fields |
|---|---:|---:|---|
| `T_34E` | 3,165 | 0x18 | +0x08 bone name hash (`wiper_arm_lf_mover` …), +0x10 → `T_44B` or `T_55` |
| `T_51C` | 3,043 | 0x18 | +0x08 → array of `T_533` (48-byte structs); the script reads its count with `T_51C::m04()` |
| `T_2B0` | 2,491 | 0x18 | +0x08 → array (8-byte elements of `T_3B`) |
| `T_44B` | 1,935 | 0x18 | +0x08 → `T_15C` → array of `T_47D` (32-byte structs) |
| `T_50F` | 1,641 | 0x28 | +0x08 int, +0x10 → `T_41A` (array of `T_34E`: the bones), +0x18 → the driver: `T_232`, `T_460`, `T_13A` or `T_249` (classes derived from `T_415`) |
| `T_55` | 1,230 | 0x18 | floats (+0x08, +0x0C, +0x10) |
| `T_232` | 1,043 | 0x38 | +0x08 hash (a control key: for these driver objects the script adds +0x08 to `key("genericcontrol", 0)`), +0x18 … +0x24 floats |
| `T_460` | 575 | 0x38 | same layout as `T_232` |
| `T_24` | 375 | 0x18 | +0x08 base model hash, +0x10 → `T_492` → array of `T_50F` |

A vehicle (`T_24`) therefore has a list of rules (`T_50F`); a rule names the bones it moves (`T_34E`, each with its
own values) and the object that drives them (`T_415` subclasses, with a generic-control key and parameters). The
script iterates these lists in its update functions.

## Open

- The class and field names (only hashes; the script's type table has none either).
- The meaning of the int at `T_50F` +0x08 and of the driver parameters.
- 182 of the 483 root keys are not named yet: 92 vehicle keys, the 44 `T_30B` roots, most of the others.
- The PS5 build (code 96 is `.pasd` there): not checked yet.
