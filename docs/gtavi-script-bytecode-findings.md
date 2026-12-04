# GTA VI scripts (.zscript): bytecode encoding and decompiler

**Date:** 2026-11-28. **Status:** the bytecode of GTA VI scripts is decoded, disassembled and decompiled to structured pseudo-code in SparkIV (`.zscript` viewer: Decompiled / Disassembly / Natives / Summary).

## Overview of the current state

| area | state |
|---|---|
| decoding | all 745 story scripts + main script, 32.5 M instructions, 0 decode errors, 0 bad jumps |
| structure | if/else, while/do/for/foreach, switch, break/continue; boolean, copy-propagation and struct-literal passes; since 2026-11-28 hash switches, switch joins, tail duplication, block moves and if/loop recovery; since 2026-11-30 merged values (`?:`, search loops with `break`), early exits as block breaks. Story scripts: 78,276 gotos left (from 768,506); 97.7 % of the 571,381 functions have none |
| stack analysis | story scripts 1,482 unresolved slots (was 18,862; static operands fixed, array element sizes shared per variable, 2026-11-30; functions without ENTER, 2026-12-03) |
| functions | main script: 2,240 by method name, 293 as `Type::vN`; story scripts named via vtables (`Type::vN`) |
| method names | 414 (86 sure, rest likely/guessed) |
| class names | 341 (namespaces unknown) |
| parameter names | 14 of 27 |
| hashed literals | 69,945 names: ≈ 11,200 from game data plus 58,779 file names from the GTA6-StringsDatabase (OpenVI-CE team, permission i64_re); 23.7 % of all u32 constant uses named. Master table with sources and status: `data/names/gtavi/strings.tsv` |
| natives | main script: 34 of 69 named by behaviour; story scripts: 6,800 natives, 213 named (native DB, RDR2 constants, usage), covering 58.5 % of 1.31 M calls |
| open | namespace strings, story method names (not in the files), field names, most story natives |

## Pipeline

```
stored member  →  AES-CTR member payload (Rpf9Cipher.DecryptPayload, descriptor from the TOC)
               →  zlib pages (Rpf9Resource.Unpack)  →  RSC9 system section = the script program
program        →  code at [+0xE8] (system base 0x50000000), length at [+0xF8]
code           →  encoded instruction stream, executed directly by the game's interpreter
```

There is **no separate page cipher** for scripts (earlier sessions chased one). The code is not plaintext either: it is an *encoded* instruction stream that the interpreter decodes on the fly.

## Instruction encoding

Found in the game's script interpreter (`FUN_143de2550` in `game_scarlett_master.exe`, located live with a VIctory memory-scan probe that page-guarded the loaded script):

```
instruction  = [u16 LE opcode word][operand bytes]
opcode       = (word × M_op) mod 0x10000            // 530 opcodes, 0..529
operand[i]   = ((byte ⊕ K[i]) × M_arg) mod 0x100    // i = 0..7 from the operand start
dispatch     = jmp [table + opcode*8]               // table in .rdata, 530 handlers
```

`M_op` (odd, 16 bits), `M_arg` (odd, 8 bits) and the 8-byte key `K` are constants of the game's interpreter. Operand
bytes 8..15 of long instructions (PUSH_U32x4, PUSH_VEC3, SELECT_U64) are decoded with a second 8-byte key `K2`,
derived from `K`. The values are not given here: SparkIV reads all of them **from the user's executable** by code
signature (`ScriptCodecVI`), and neither the program nor this repository contains them.

Consequences that confused the earlier analysis: zero operands encode as `K[i]` (so the most frequent operand bytes
are the key's), the encoding is relative to each instruction start (so repeated code shows up at every byte alignment —
not ECB), and entropy alone could not reveal it (entropy is invariant under byte permutation).

## Instruction lengths

Derived per opcode by symbolically tracing each handler until it fetches the next instruction (tracking the program counter, constants, and resolving per-opcode branches of shared handlers). 526 of 530 lengths are known; 127, 400, 467, 468 are not (they do not occur in the tested script). Verification: the only `.zscript` in the game's archives (`script.rpf`, hash `ed6778b1ca538829`, 0xD4EC0 code bytes) decodes to **233,756 instructions ending exactly at the code end**, with no invalid opcode — at ~0.8 % random-validity per instruction this is conclusive.

## Opcode semantics

All 530 opcodes have a name and a stack effect in `OpcodesVI.Spec`. They were found by running every handler (dispatch table at `0x146553900`) in Unicorn against a synthetic VM state: memory filled with unique tag values so every loaded value and address traces back to its origin, the operand stack filled with chosen integers/floats (7,3 / 3,3 / 3,7 / 0,0 / 3,−6 and float pairs) so arithmetic, comparisons, signedness and jump conditions show directly, plus a fake program/type table for the type-dependent ops. Handlers were read by hand where the emulation was ambiguous (VCALL, SWITCH, arrays, vectors, ENTER/CALL/RETURN).

VM model:

- Operand stack of 8-byte slots (`[ctx+0x90]` = top); vectors are 16 bytes = 2 slots (4 floats).
- Frame `[ctx+0x48]` (0x38 bytes per call): `+0x10` = args base, `+0x18` = locals base. A call (`CALL u8 prog, u32 offset`) sets args base = caller's stack top and gives the callee 4 zeroed local slots on a separate local stack; `ENTER u8` = `(nargs << 4) | extra locals`. `RETURN` / `RETURN_1` / `RETURN_N n` copy the results to the args base, so a call pops its args and pushes its results.
- Field access: base pointer + operand offset + a fixed base per opcode family (0, 8 = object header, 0x18); sizes 8/16/32/64/vector/block, u8 or u16 offsets.
- Globals: `(u8 block, u32 offset)`. Arrays: header 0x28 bytes, `+8` count, `+0x10` element size, bounds-checked loads/stores.
- Jumps: target = instruction offset + 2 + relative operand (s8 or s32); conditional jumps test zero/non-zero or compare two values as i32/u32/i64/u64/f32/f64. `SWITCH u32 count, u32 table` reads its relative targets from the data section at `[sys+0xF0]`.
- Arithmetic/compare families come in type variants (i32, i64, f32, f64; signed/unsigned for division, shifts, min/max, ordered compares), plus casts, vector ops (add/sub/mul/div/min/max/clamp/lerp/scale/madd/dot/normalize), math library calls.
- `VCALL u8 nargs, interface type id, u8 method slot`: virtual call on the object in the first argument (`this` is replaced by object+8). The resolver (`0x1453f3510`) looks the interface id up in the object type's interface list (`[type+0x60]`, entries `{u32 type id, u32 slot base}`) and returns base + slot as index into the method table `[type+0x58]` (64-bit descriptors; `0xFF…` in bits 32–39 marks engine methods). Shown as `obj->T_501::m26(...)`. The result size is not in the instruction.
- **The language is .NET-like and the full type table is in every program** (`ScriptTypesVI`): header `+0x28` = type count (1451 in the tested script), `+0x30` = 0x88-byte entries (own classes plus stubs of library/engine types). Per type: `+0x18` = **joaat(lower-case full name)** (`vector3`, `quaternion`, `matrix34`; engine types `system.string`, `system.int32`, …), `+0x1C` index, `+0x20` parent id, `+0x28`/`+0x30` method table/count. Method entries (0x20 bytes): `+0x00` = **joaat(name), case-sensitive** (`.ctor`, `Finalize`, `ToString`, `GetFloat`, `SetQuaternion`, …), `+0x04` = code offset of the implementation (→ function names `Type::Method`), `+0x18` return type (-1 = void), `+0x1C` declaring type. Engine types (`0x80000000|i`, runtime table at `0x14ABC3CB0`) are the .NET base library (`object`, `string`, `int`, `float`, `bool`, `Array`, `Guid`, `Dictionary`2`, …), confirmed by hash from a VIctory runtime dump.
- Names are not stored, only hashes; the retail exe has no such strings. SparkIV hashes the names of an optional list `script_names.txt` (next to the exe or in `%LOCALAPPDATA%\SparkIV`). A first list (215 method names, recovered by brute-forcing joaat against word lists from native names and parser names, filtered by signature: Get→returns, Is/Has→bool) names about half of the virtual calls in the tested script.
- **Program header (2026-12-03):** `+0x10` = joaat of the script's name (all 266 story scripts whose name was known,
  and 393 more whose names came from a name list with a matching 64-bit file hash: 659 of 745, no mismatch), `+0x18`
  = program version (111 in all 745), `+0x128` = size of the static data in bytes (11,832 in the main script). The
  decompiler prints them in its first lines. 86 story scripts and the main script (`0xB407AF85`) are still unnamed.
- **Libraries:** the 745 story scripts import other programs (header `+0x140` count, `+0x148` table of 0x18-byte entries {u32 program id, …, u32 type base, u32 type limit}; a program's id is at `+0x114`). The libraries are story scripts themselves (`shared` 29308 types/10 MB code, `native`, `scriptbase`, `headerdata`, `worldevents`, `shared.story000`, …). `ScriptLinkerVI` loads them (the viewer looks in the same archive folder) for cross-program calls, type and method names.
- **Engine API** (`EngineApiVI`, from a VIctory dump of the runtime-built engine type table): 806 interop methods {joaat name, argument count, return type} by interop id (engine type << 8 | method); used by `INTEROP` (138) and `INTEROP_NEW` (367).
- More opcodes: 126 `FUNC_REF` (u8 program, u32 offset), 127/400 `VFUNC_REF` (u32 interface, u8/u16 slot; length 7/8), 249 `DEREF_AT`. Regression over all 745 story scripts: 29.5 M instructions decode (1 script stops at opcode 468, length unknown), remaining stack underflows 10.5 k in 200 scripts (unknown-effect opcodes 90–98/121–125/426–433/446–450/140 still inferred).
- Native hashes are not a hash of the native name (tested Murmur3, FNV, joaat, SHA-1, MD5; RDR3's neither) — like GTA V PC, they are per-build random values.
- Type ops take a global type id (types of all loaded programs and the engine): NEW_OBJECT, NEW_ARRAY, CAST, BOX/UNBOX, STORE_TYPED.

## Decompiler (`ScriptDecompilerVI`)

1. Functions start at every ENTER and every direct call target (3062 in the tested script; all 2573 calls, 6151 jumps and 212 switch cases land on instruction boundaries).
2. Stack-effect inference: virtual-call result sizes, UNBOX/STORE_TYPED/INTEROP sizes and dynamic array element sizes depend on data outside the script. They become unknowns of a linear system: the stack depth must agree where control flow merges, hold exactly the results at RETURN, and never underflow; the instruction consuming a result gives extra evidence. Solved by weighted voting over all functions (per method id + result code, falling back to the majority of the result code). In the tested script this leaves no stack underflow.
3. Symbolic stack execution per function → statements and gotos; values that live across branches go through `s0, s1, …`.
4. Structuring: if / else-if / else, while (head- and bottom-tested), do-while, switch with case bodies, break / continue. 626 gotos remain in ~233k instructions.

5. Readability passes on the structured result: `if (!c) { } else { … }` becomes `if (c) { … }`; boolean materialisation (`if (c) x = 1; else x = 0;` → `x = c;`, `if (c) return 1; return 0;` → `return c;`); copy propagation of locals written once and read once (constants and addresses anywhere later in the block, pure expressions and call results only into the next statement when nothing before them is evaluated by a call; `(&x)->f` → `x.f`; constants written once and read several times); struct literals (`tmp = {}; tmp.a = …; use(tmp)` and `memset(&x, 0, n); x.a = …; use(x[k])` → `use({ .a = … })`). The main script shrinks from 81,344 to 68,839 lines. `for` loops: a `while` whose body ends in `L: step;` with all jumps to `L` from the body (outside nested loops) becomes `for (; c; step)` with `continue`; `while (c) { …; v++; }` without `continue` becomes `for`, and a preceding `v = e;` moves into the header (main script: 553 `for`, 71 `while`, gotos 626 → 543).

6. Control-flow passes on the printed text (2026-11-28). They run in a loop, because one pass can open the way for
   another, and they only fire when a jump target is reached from nowhere else and no code falls into it:

   - **Hash switches.** A C# `switch` on a hash compiles to a binary search:
     `if (v <= K) { if (v == A) goto La; … default } …`. This is rebuilt as `switch (v) { case A: … }`. The target
     block of each case moves into the case, and cases with the same body share it. Leaves may also be
     `if (v == K) return x;`, or a trailing `if (v != A) { if (v != B) default; }` chain, which is a set membership test.
   - **Switch joins.**
     - `switch { case a: goto L1; … }  L1: …; goto J;  J:` moves the blocks into their cases, and the jump to the join
       becomes `break`.
     - `case …: …; goto J; default: break; } S; J:` moves S into the default.
     - Arms with the same body that ends in a jump are merged.
   - **Tail duplication.** `goto L` or `if (c) goto L`, where L is at most three statements ending in `return`, copies
     the block to the jump. Labels that nothing jumps to any more are removed, and so are dead blocks.
   - **If recovery.**
     - `if (a) { if (b) … }` becomes `if (a && b) …`.
     - `if (c) goto A; B…; A:` becomes `if (!c) { B… }`.
     - `if (c) goto A; B…; goto J; A: A…; J:` becomes if/else.
     - `if (c) { S; goto L; } T; L:` becomes `if (!c) { T } S` when T ends in a jump, else `if (c) { S } else { T }`.
       Conditions are negated by flipping the comparison.
   - **Bottom-tested loops.** `goto B; A: body; B: S; if (c) goto A;` becomes `while (c) { body }`, or
     `while (true) { S; if (!c) break; body }`.
   - **Block moves.** A labeled block that exactly one jump reaches moves to that jump, when nothing falls into the
     block and it ends in a jump. Blocks with a `break`/`continue` (also `if (c) break;`) that leaves the block stay
     where they are; one that binds to a loop or switch inside the block moves with it.
   - **Jumps out of plain if blocks.** `if (c) { S; goto J; } T` followed only by closing braces and then `J:` becomes
     if/else. This does not apply when one of those braces closes a loop or a switch.
   - **Fall-through targets.**
     - `goto J;` is dropped when control falls to J anyway. It may sit right before `J:`, or J may follow across the
       closing braces of plain if/else blocks, skipping the rest of an else chain.
     - A switch arm ending in such a jump gets `break;`.
     - A moved block that falls into a label carries an explicit `goto` to it.
     - Labels nothing jumps to are removed at the end.
   - **Switch leaves with blocks.** `if (v == K) { …; return; }` and `if (v != K) { return; }` also count as tree
     leaves.
   - **typeof.** `PUSH_F32` also loads type handles (ldtoken), so a denormal bit pattern is a type id:
     `Type.GetTypeFromHandle(4.1E-41f)` becomes `typeof(T_72AF)`. That affected about 100,000 lines.
   - **Multi-slot call results** (bug fix). When the parts of a call result with several slots were taken apart, the
     call was printed once per part (`f(x)[0]`, `f(x)[1]`, …), which reads as several calls. It now goes into a temp
     first: `t = f(x); s0 = t[0]; …`. Before the fix there were tens of thousands of such lines; now 224 remain.
     Stack underflows went down from 18,884 to 18,616.
   - **Hashes printed as floats.** A `PUSH_U32` value counts as a float only with at most 5 significant digits (was
     6). This turns about 1 in 400 hashes less into numbers like `-12.8451f` (0xC14D8588).
   - **Constructors.** `obj = new T; f(obj, a);` (the call right after newobj) becomes
     `obj = new T(a);  // ctor: f`. The called function stays in the comment, so it can still be looked up.
   - **Default values.** `memset(&x, 0, n);` (initobj) becomes `x = {};`.

   Story scripts (745, 32.5 M instructions), before → after:

   | | before | after |
   |---|---|---|
   | gotos | 768,506 | 166,856 (−78 %) |
   | labels | 407,404 | 81,675 (−80 %) |
   | lines | 18.06 M | 17.14 M |
   | `while` loops | 27,918 | 35,466 |
   | `switch` | 32,548 | 43,693 |

   Decode errors (0), stack underflows (18,862 ± 30, the copies count too) and gotos to missing labels (9, as before)
   are unchanged.

7. More control-flow passes (2026-11-30):

   - **Switch joins, pattern B generalized.** `switch { …; goto J; … break; } S; J:`: arms that only `break` (and a
     missing `default`) share one arm with S; a jump to J anywhere in an arm (`if (!c) goto J;` too) becomes `break`
     unless a loop of the arm would take it; S goes to every `break` that leaves into it (copied when it is at most two
     statements and reached from up to four places). Refused for break forms not rewritten (`else break;`).
     **Bug fix:** before, a nested `if (c) break;` of an arm left the switch without running S.
   - **Skips to a block's end.** Where the end of the enclosing block falls (through plain if/else braces) to L:
     `if (c) goto L; REST` → `if (!c) { REST }`, and `if (c) { A; goto L; } REST` → `if (c) { A } else { REST }`.
   - **Loop jumps.** A jump to where the innermost loop is left → `break` (not through a switch); to the end of its
     body → `continue`.
   - **Dead jump blocks.** Unreachable blocks that hold only gotos (the compiler's leftovers after a return) are
     dropped. Unreachable blocks with other statements stay, in case the flow analysis missed a way in.
   - **Bottom-tested for loops.** `INIT; goto C; B: BODY [S: STEP;] C: if (cond) goto B;` → `for (INIT; cond; STEP)`.
   - Labels nothing jumps to are removed in every round (they blocked several patterns), and the rounds run until
     nothing changes (at most 12).
   - **Bug fixes (meaning):** loops were built around a `break`/`continue` of the enclosing loop, which then bound to
     the new loop. In 21 story scripts an outer `continue;` ended up in a new `while (true)` that never ends. The node
     structuring (`HasJumpOut`) and the text passes (`LeavesRange`) now refuse that.

   | | 2026-11-28 | 2026-11-30 |
   |---|---|---|
   | gotos | 166,856 | 118,048 (−29 %) |
   | labels | 81,675 | 60,514 (−26 %) |

   No new gotos to missing labels (still 9); stack underflows unchanged (18,622). Largest open shape: values merged
   by jumps (`s0 = 1; goto J; … s0 = 0; J: if (!s0)`, about 34,000 gotos), compiled `&&` / `||` / `?:` that need
   the structuring itself to handle values.

8. Values merged by jumps (2026-11-30, afternoon). Most of them are not `&&` / `||` expressions but functions the
   compiler inlined: their result goes into a stack temporary at every early return and jumps to the end
   (`s0 = 1; goto J; … s0 = 0; J: local0 = s0;`). Four passes in the same rounds:

   - **Value sinks.** `L: s0 = 0; J:` (only stack temporaries set, falling into the next label) is copied to every
     jump to L (`goto L` → `s0 = 0; goto J`). The block goes when nothing falls into it and nothing else jumps to it.
   - **Tails into branches.** `if (…) { … goto J; … } [else …] S; J:` with S up to three plain statements (or up to
     eight ending in a return; J may also be where the blocks after S fall to) → S copied to the end of every branch
     that does not end in a jump, an `else` added for it. The jumps then end their branches and become if/else. Not
     for the search-tree nodes of hash switches (`if (v <= K)` / `if (v != K)` without else), which `HashSwitches`
     needs as they are.
   - **Search loops.** `loop { … sN = x; goto J; … } sN = V; J:` (V a constant, sN used nowhere else in the loop, the
     jumps not inside an inner loop or switch) → `sN = V; loop { … sN = x; break; … }`.
   - **Choices.** `if (c) { x = a; } else { x = b; }` → `x = c ? a : b;` (`x = c;` / `x = !c;` for 1/0 when c is a
     truth value, else `c != 0`); a negated test is turned round so that nested choices read as a chain
     (`a == 1 ? x : a == 2 ? y : z`); `!(a != 1 && a != 2)` → `a == 1 || a == 2`, also in if conditions. After the
     rounds, temporaries used once are inlined again.
   - **Bug fix (older):** IfGotos took `else if` for the end of an if and turned `if (c) { goto L; } else if …` into
     `if (c) goto L;` with a dangling `else if` (1 place before, more with the new passes).

   | | before | after |
   |---|---|---|
   | gotos | 118,048 | 92,194 (−22 %) |
   | labels | 60,514 | 42,147 (−30 %) |
   | lines | 17.12 M | 16.02 M (−6 %) |

   Checks over all 745 story scripts (scratch `sanity.py`, `danglingelse.py`, `semdiff.py`): gotos to missing labels
   still 9, no `else` without its `if`, no `break` outside a loop or switch, braces balanced, no more unreachable lines
   after jumps than before, and in all 569,543 functions the same set of called functions with and without the new
   passes (`SPARKIV_NO_VALUE_PASSES=1` turns them off). Stack underflows 18,628 (copies count too). Open: early
   returns of inlined functions whose tail is longer than eight lines (copying more would read worse than the jump),
   and jumps out of nested loops.

9. Stack slots (2026-11-30, evening). `DecompilerCheck underflows` counts where a `?` (a slot taken from an empty stack)
   comes from: the instruction and the nearest inferred stack effect before it.

   - **Static operands were read wrong.** The short forms are `u8 program, u8 byte offset` (`STATIC_LOAD_N` /
     `STATIC_STORE_N`: then `u8 size`), the long forms `u8 program, u32 offset` (N: `u16 size`), e.g. `00 58 10` =
     static 0x58, 16 bytes, and `00 D8010000 0400` = static 0x1D8, 4 bytes. Before, the short forms read a u16 offset
     past the operands: every short static was printed as `static_0` (742 accesses in one script), and `STATIC_LOAD_N`
     pushed nothing (its size was read past the end too), so a 16-byte handle from a static lost a slot.
   - **Array element sizes.** `ARRAY_LOAD_N` has no operand: generic code reads the element size from the array. Each
     load was an unknown of its own; loads from the same argument, local (written at most once), field of one, field
     of `this` or static of a function now share one, so one load whose size shows (`local6[3] = arg0[i]`) settles
     the others (`comparer->Compare(arg0[i], arg0[j])`).
   - Unknowns still open after the voting rounds take their lower bound from "the stack never underflows".

   | | before | after |
   |---|---|---|
   | unresolved slots (`?`) | 18,628 | 2,194 (−88 %) |
   | slots from an empty stack | 26,511 | 3,782 |

   Left: loads from arrays reached through expressions, result sizes of virtual calls that only the majority of their
   result code gives (`{?, ?, ?, ?, call()}`), 236 calls of `story000` into `shared` at offsets that are no function
   start there, and unreachable blocks (759 slots, dead code).

10. Early exits as blocks (2026-11-30, evening). The jumps left to a label further down the same block, mostly early
    returns of inlined functions whose tail is too long to copy, become breaks out of a block around them:
    `do { …; if (c) break; …; break; … } while (false);`. Refused when a jump sits in a loop or switch of the block,
    when a break or continue of the block belongs to an enclosing loop or switch, or when a label inside is reached
    from outside (`SPARKIV_NO_BLOCK_BREAKS=1` turns it off). Gotos 92,021 → 78,319, labels 42,024 → 32,344; 97.7 %
    of the functions without goto. Left: jumps out of loops to beyond the code after them, and jumps into or
    across blocks.

11. Local names (2026-11-30, evening). A local set once from a named native is named after it, its number kept:
    `local80 = ENTITY::GET_ENTITY_COORDS(...)` → `coords80`, `_GET_PED_BY_NAME` → `ped`, `PLAYER_PED_ID` →
    `playerPed`, `GET_X_BY_NAME` → `x`, `IS_X` → `isX`. A two-slot value passed as `local77, local78` is one argument
    then (`GET_ENTITY_COORDS(ped77, 0)`) when the second slot is used nowhere else. Not for locals written more than
    once, written in part elsewhere or whose address is handed out. About 576,000 references in the story scripts
    (8.5 % of the local references) carry a name now (`SPARKIV_NO_LOCAL_NAMES=1` turns it off). Field names have no
    source: the scripts only hold offsets.

12. Cleanups (2026-11-30, evening), `SPARKIV_NO_READABILITY=1` turns them off:
    - **Constant tests** comparing two decimal literals (`if (-1.0f < 0)`, `if (1750 > 0)`, the compiler's leftovers of
      constant checks) keep only the branch that runs, before the branches could become `?:` (hex constants stay: they
      may be signed values printed unsigned). 71 functions lose a dead branch with a call in it.
    - **Empty then-blocks**: `if (c) { } else { X }` → `if (!c) { X }`, also with an `else if` chain after it.
    - **Statements after a jump** in the same block go (5,631 → 415 such lines; labels, case labels, comments and
      nested blocks end the search).
    - **Dead epilogues** (2026-12-03): an "// unreachable" block holding only gotos, `return;` or `return ?;` goes,
      and so does a lone marker before the block's end (story scripts: gotos 78,276 → 78,250, 3,858 lines less).
    - **Copies nobody reads**: `local27 = arg0->q_8;` goes when the value has no call or assignment in it and the
      local is not part of a larger value (`local26[2]`, `local26.m_8`, `&local26`).

    **A full control-flow-graph structurer** (regions from dominators, as in "No More Gotos") would replace the text
    passes and handle the rest systematically; not done yet. `tools/DecompilerCheck` (cases + whole-script checks) is
    the safety net for it.

13. Functions without ENTER (2026-12-03). The compiler leaves out ENTER when a function has no arguments and no
    extra locals. Such functions are called only from other programs (story000 calls into shared, gamemodes,
    shared.story000; e.g. shared 0x329141 = `return { .d_0 = { .d_0 = 0xD96F2B85 } };`), so splitting at ENTER and
    at the program's own call targets glued them to the function before them as "unreachable" code. Code that follows
    a return or an unconditional jump, that does not start with a jump or a return and that no jump or switch case
    enters or leaves is now a function of its own, named `func_0x<offset>` (the numbers of the other functions stay).
    Story scripts: +1,838 functions, unresolved stack slots 2,194 → 1,482, gotos 78,277 → 78,276; functions whose
    return size came from such a tail are now `void` (e.g. `scriptbase.func_7826`). The main script has 3,066
    functions, the count OpenVI-CE shows as well. `SPARKIV_NO_ENTERLESS_FUNCTIONS=1` turns it off.

14. Types of locals and arguments (2026-12-03). Typed opcodes give the type of their operands: arithmetic, comparisons
    and compare-jumps exist per type (int, uint, int64, uint64, float, double), float constants are PUSH_F32 / PUSH_F1,
    and a comparison result is a bool. Every plain local or argument collects that evidence (as an operand, or as the
    target of a store); when it agrees, the local is declared at the top of the function (`float local16;`,
    `int local1, local3;`, also under a name a text pass gave it, e.g. `float entitySpeed39`) and the argument gets
    its type in the signature. int/uint merge to int; int64 is not declared, because object references and handles
    are compared with 0 as 64-bit values too. Main script: 490 declaration lines (float 163, int 318, bool 9), 44
    signatures with typed arguments; story scripts unchanged otherwise (gotos, labels, stack slots, checks).
    `SPARKIV_NO_TYPES=1` turns it off.

15. **Values kept across a store (2026-12-04, a correctness fix).** A value left on the stack (by DUP, or pushed
    before) was printed as its expression even after a store had changed a variable in it. `PUSH_LOCAL_2; INC; DUP;
    STORE_LOCAL_2; ARRAY_LOAD` printed `local2 = local2 + 1; … arg0[local2 + 1]` (one element too far, in the generic
    sort helper of every script); a field-of-view check computed `dot(forward, forward)` because `normalize3(local2)`
    was read after `local2` had been overwritten; enumerators read `arr[index]` after `index++`. Now, before any store
    to a local, argument, field, static, global or pointer target, the copy of the stored value on the stack becomes
    the target and every other stack value that mentions the target is saved in a temporary first. 361 of 745 story
    scripts change (+11,840 / −10,283 lines); gotos 78,254, checks clean. The same holds for in-place increments
    (`local0++;` as a statement: `arr[local0++] = arr[local1++]` in List.RemoveAll was printed with the new indices)
    and for calls written as statements that get the address of a variable or field (`f(&local5);` may write it);
    inside one expression the left-to-right order of the language already keeps the old value, so pushed calls are
    left alone. Array element stores, typed pointer stores and `memset(&x, 0, n)` (printed `x = {};`) follow the same
    rule: the ring buffer push in many scripts read the evicted element (`t0 = buf[head]`) after overwriting it. A
    struct local zeroed again with nothing written in between (the compiler reuses one local for every `new T()`
    argument of a call) keeps its stack copies, since they hold the same zero value. `SPARKIV_NO_STORE_FIX=1` turns
    it off.

16. **do-while at a shared label (2026-12-04).** `B: S1; if (c) goto B;` where other jumps reach B too becomes
    `B: do { S1 } while (c);` (entering at B runs the body first either way); the bottom-tested outer loop around it
    then structures. This is the generic sort helper every script carries (`while (left < right) { while
    (cmp(keys[++left], pivot) < 0); … }`). Story scripts: gotos 78,254 → 68,748, labels 32,324 → 25,197, 98.1 % of the
    functions without goto; same called functions with the value passes off. `SPARKIV_NO_DO_AT_LABEL=1` turns it off.

17. **Nested switch arms (2026-12-04, a correctness fix).** The pass that turns a compare tree into `switch (x)`
    moves the labeled block of each case into its arm. That block ended only at the next label or closing brace, so
    inside an arm of an outer switch it took the following outer arms along: `case 1:` of `switch (state - 1)` was
    printed as a case of the inner `switch (local2)` (18 story scripts, e.g. moneykidnap `T_D9::v82`). A case line
    of an enclosing switch now ends the block. Also, a labeled block that only one switch arm jumps to and that ends
    in a return moves into that arm even when it holds a switch of its own, or labels only it jumps to (gotos
    68,721 → 67,274, labels 25,180 → 23,885).

18. **break in a hash compare tree (2026-12-04, a correctness fix).** When the tree's default (or a leaf
    `if (v == K) break;`) is a `break;`, it leaves the loop or switch around the tree. Rebuilt as `switch (v)` it
    became `default: break;`, which only leaves the new switch and runs the code after it: in sexrobots `func_634`
    unknown values ran the block meant for `0x5AE7AF4C`. Such trees now stay as compares (6 functions, +45 gotos).
    `SPARKIV_HASH_BREAK_OLD=1` gives the old output for comparison. The passes that move blocks into switch arms
    (hash switches, switch joins) also look for the one-line form `if (c) break;` now, not only a bare `break;`.

19. **Broken text from three passes (2026-12-04, correctness fixes found by a new bracket check).**
    - Negations stripped an outer `(`...`)` that did not belong together: `(p->q_110)->m07(x) != 0` became
      `p->q_110)->m07(x != 0` (2,416 lines in 396 story scripts).
    - The hash switch pass took a compound test `if (v == 0x67 && w - 0x69 > 1) goto L` as `case 0x67 && w - 0x69 > 1:`
      (14 cases); only constants are case keys now.
    - A case key with a `:` in a string (`joaat("pack:/gameplay@…")`) was cut at the colon when a switch was re-read.
    - `tools/DecompilerCheck` now counts lines whose brackets do not pair up and fails on them.

20. **Merged values in their reader (2026-12-04).** A value kept on the stack across a branch (`sN`) is handed to
    exactly one reader. When that reader is the next statement, the value goes into it:
    `s0 = c ? 0 : x; if (s0)` → `if (!c && x)`, `s2 = !local0; s1->d_18 = s2;` → `s1->d_18 = !local0;`. Not into a
    loop test, and a value with a call only where nothing in front of it is evaluated first. A condition that is a
    choice with a constant arm becomes && / || (`c ? 0 : x` → `!c && x`, `c ? x : 1` → `!c || x`, also
    `(c ? 0 : v) <= 0` → `!c || v <= 0`), and a negated chain is spread over its parts where they negate plainly.
    Story scripts: 82,000 lines less (15.97 M); with the value passes off every function still calls the same
    functions. Locals are no longer named after a native that is only the test of a choice. `SPARKIV_NO_MERGED_INLINE=1`
    turns it off.

21. **Struct copies through a temporary (2026-12-04).** Handles and other structs are passed as copies:
    `tmp1 = {}; tmp1.m_0 = ped0.m_0; SetEntity(…, tmp1, 0);` (one field covering the whole temporary). When the copy is
    read once, right after or after at most three statements that leave the source alone, the source goes into the
    reader: `SetEntity(…, ped0, 0);` (`X.m_0` when X is not known to be that size). The source is a local whose address
    is never taken (so no call can change it) or a field path read with nothing but the enclosing call before it.
    93,143 such copies → 4,963 left, 15.79 M lines; with fewer reads, more locals get their native names (`prop2`,
    `playerPed6`). `SPARKIV_NO_WHOLE_COPIES=1` turns it off. The `return;` a void function ends with is left out too
    (kept after a label): 15.52 M lines.

22. **One name per new object (2026-12-04).** An object initializer keeps the new object on the stack (`objN`) and
    sets its fields through a temporary local: `obj0 = new T; local8 = obj0; local8->d_C = 0.2f;`. When that copy is
    the local's only write, `objN` is written once (by the `new`), the local's address is never taken and all its
    reads follow the copy in the same block, the local is `objN`: `obj0->d_C = 0.2f;`. The same holds for a local
    written once before the copy and for an argument never written (the parameters of an inlined method:
    `local0 = arg1; return (arg0->q_278 & local0) == local0;` → `return (arg0->q_278 & arg1) == arg1;`). Neither may
    be covered by a multi-slot `localK[n]` (that would read the removed slot). Copies 186,000 → 108,000, 15.31 M
    lines. Struct copies `localA[k] = localB[k];` follow the same rule, where in addition no slot after the first
    of either is named on its own and localA is only used whole (handle copies around `Guid.op_Equality`,
    `obj3->m_2C = ped31;`): 95,749 → 41,874, 15.25 M lines. A merged value `sN = X;` with such an X (argument, new
    object, local written once) is X in every read up to the end of its block or the next `sN = ` at its level,
    unless sN is set again inside or a label lies in between (`s0 = arg0; if (...) {...} s0->q_230 = obj7;` →
    `arg0->q_230 = obj7;`): 191,886 → 160,031, 15.22 M lines. `SPARKIV_NO_OBJ_ALIASES=1` turns all three off.
    After these steps the single-read inlining and the struct-literal folding run once more (they find new single
    reads: `local1 = {}; f(x, local1);` → `f(x, {});`, `local0 = arg0->q_80; foreach (local2 in local0)` →
    `foreach (local2 in arg0->q_80)`): 15.05 M lines. A struct value is no longer moved when the slot after its
    variable is named on its own (`local22 = {}` zeroes local22 and local23: moving `{}` alone would leave local23
    unset). `SPARKIV_NO_LATE_FOLD=1` turns the second round off.

23. **Inlined state setters (2026-12-04).** A variable or field set to a constant and tested on the next line
    (`arg0->d_20 = 0xFFFFFFFF; if (arg0->d_20 != 0xFFFFFFFF) { switch (arg0->d_20) … }`) has a known outcome: only
    == and != (as 32-bit values) and only when the test is the whole condition, so nothing runs in between. The
    test goes and the branch that runs stays (not when the dropped branch holds a label). At the end, a
    `switch (x)` right after `x = k;` becomes the arm for k when that arm breaks only at its end and the other arms
    hold no labels (not for a switch whose arms are only jumps, which would leave their blocks behind as dead code).
    Story scripts: gotos 67,301 → 66,186 (no function gets more), 14.98 M lines. `SPARKIV_NO_CONST_STORES=1` turns
    it off. Statements right after a jump now also go when their run ends at the next arm of a switch or at a label
    of the block, not only at the block's end (lines after a jump 448 → 58, gotos 66,139).

24. **Constant merges tested right away (2026-12-04).** `if (c) { A; s0 = 1; } else { s0 = 0; } if (!s0) return;`
    (the inlined TryGet / timer helpers) now reads `if (c) { A; } else { return; }`: the test after the if/else
    (one line, or a block with an optional else) moves into the branch where it holds, each branch gets the part
    that runs there, the same outcome in both goes after the if, an emptied else goes and an emptied then turns the
    condition around. Only when s0 is read nowhere else (not in the branches, not further down before it is set
    again) and no label lies in the moved code. 9,228 such merges → 2,402, 14.95 M lines; no call is added or lost.
    `x ? x : 0` and `a == b ? 1 : 0` as whole operands are also printed as `x` and `a == b`.
    `SPARKIV_NO_THREAD_CONSTS=1` turns the merge step off.

25. **Early exits (2026-12-04).** `if (c) { A } else { B; return; }` becomes `if (!c) { B; return; } A` when the else
    block leaves (return, goto, break or continue at its own level) and the then block does not: A loses a level of
    nesting. A condition with <, <=, > or >= is turned around as `!(...)`, not by flipping the operator (a float
    NaN makes both a < b and a >= b false). 14.92 M lines; the same calls in every function.
    `SPARKIV_NO_EARLY_EXITS=1` turns it off. The same `x = {};` twice in a row (one temporary zeroed for each `new T()`
    argument of a call) is printed once: 14.90 M lines. A call whose result nobody reads (`local78 =
    GET_ENTITY_COORDS(...)` with local78 named nowhere else) is printed as the call alone; an array element store
    (`local0[0] = f()`) is left alone, and an unread constant printed like a call (`joaat("tv_normal")`) goes.

   **Fixed 2026-12-03:** in 9 functions a case of a switch that could not be structured jumps to the head of the
   loop around it (`case 0: case 9: goto L_04BC33;` in 00250 func_2194). Building the loop removed that label but
   kept the jump; such cases now print `continue;` (a jump to the loop exit stays a `goto`, since `break` would leave
   the switch). DecompilerCheck now counts no jumps to missing labels. `SPARKIV_NO_GOTO_PASSES=1` turns the
   passes off for comparison. The largest script (shared, 3.2 M instructions) takes 29 s instead of 22.7 s. Functions
   without jumps only get the cheap nested-if merge.

Output is C-like pseudo-code (`arg<n>`, `local<n>`, `p->d_2C` = 32-bit field at byte 0x2C, `vfunc_XXX`, `T_XXX`, `global<b>_<off>`, natives by name from the shipped `Data\GTAVI.natives.json` or a user's `natives.json`). Decompiling the whole tested script takes about 0.8 s.

### 64-bit constants: composite keys and doubles

Most 64-bit constants are **composite keys** `(joaat(group) << 32) | id` (in the main script 979 distinct keys share 78 high halves, and 3 groups cover 93 % of the 3081 uses). Keys are also built at runtime as `0x7AAA9F6000000000 | (ulong)boneId`. The group names were recovered by hashing lowercase compounds (expected random hits ≤ 0.3 per run, all hits mutually consistent): they are **animation track types** as in RAGE clips plus the gameplay blackboard:

| group hash | name | | group hash | name |
|---|---|---|---|---|
| 2DEEFADD | genericcontrol | | 98E1750C | bonerotation |
| 364D3BDB | facialtranslation | | F791A95F | bonetranslation |
| 833288FB | metapedcontrol | | 7AAA9F60 | bonescale |
| AC5B95D8 | facialrotation | | F5C3A5B6 | generictranslation |
| D1E00769 | genericrotation | | 9D1E216D | cameralimit |
| 6DDEF121 | cameratranslation | | D9AD1A74 | camerarotation |
| 7E58C0A0 / 103CA38A | moverabsolutetranslation / -rotation | | 70977DD5 / 70D27729 | moverdeltatranslation / -rotation |
| E6770DEA | gameplayblackboard | | (joaat) | shaderslideu, shaderslidev |

The low half is the id inside the group: for bone tracks the bone id (the same value is passed to `GetLocalScale`/`GetWorldPos`), for controls and the blackboard the hash of an entry name (not in the executable; 0 of 944 matched ~970k harvested strings). The decompiler prints `key("genericcontrol", 0x20EB320C)` and folds runtime-built keys to `key("bonescale", local2->d_0)`; unknown groups stay `key(0xHHHHHHHH, 0xLLLLLLLL)`. Constants whose bit pattern is a short double (`0x3FECCCCCCCCCCCCD`) are shown as doubles (`0.9`).

Open: names of the engine types and virtual methods (ids only), the math library functions 313–320 (shown as `math_NNN`), opcodes never used by the tested script (marked `OP_nnn` / unknown effect), and the meaning of the VCALL result code beyond its size.

### Class names (namespaces unknown) and bone names

Type hashes are joaat of the lower-case **full** name `namespace.name`, so plain word lists never matched. joaat is invertible step by step (multiply by inverses of 1025 / 9 / 32769, undo the xor-shifts), so for every (type, candidate name) the state *before* `.name` can be computed; types of one namespace share that state. Interfaces (parent = -1) were tried with an `i` prefix, classes without. Over all 165,677 distinct types × 3,014 words (load 0.12) this gives 139 states shared by ≥ 7 types (≈ 0.2 expected by chance); a forward pass with 32k executable tokens and 2.25M word pairs inside those namespaces added more (110 hits vs 2.6 expected). 341 types are named, e.g. `IVehicle`, `IPed`, `IObject`, `IEntity`, `IMove`, `IFrame`, `IAnimation`, `IBlackboard`, `GameplayBlackboard`, `IInputParameters`, `IOutputParameters`, `IBehaviorContext`, `Behavior`, `RagdollLod`, `PhysicsBound`, vehicle parts (`Train`, `Bicycle`, `Parachute`, `LandingGear`, …) and audio/inventory groups. The namespace strings themselves were not found (2- and 3-segment searches, also under `rage.`, stay at chance level). Name list lines: `@<hash> Name ?`.

Bone ids (low halves of track keys, arguments of `GetWorldPos`/`GetObjectPos`/…) are joaat of the **lower-case bone name**: `skel_head`, `skel_l_upperarm`, `skel_spine3`, `ik_r_hand`, `ph_l_heel`, `ctrl_l_eye`, `ctrl_c_jaw`, `mh_neck`, … (121 ids from a prefix_[side_]word[num] search, ≈ 4 chance matches expected). Name list lines: `$text`; the decompiler prints `joaat("skel_head")` and `key("bonerotation", "skel_head")`. Facial/generic control ids use another naming scheme and stay numeric.

Facial and control ids use the same lower-case joaat with a FACS-like scheme: `face_<l|r>_<part>_<action>` (`face_l_lipcorner_puller`, `face_r_nose_wrinkler`, `face_l_upperlip_roll`, `face_r_cheek_raiser`), `ctrl_<l|r|c>_<part>_<action>` (`ctrl_l_eye_blink`, `ctrl_r_mouth_dimple`, `ctrl_c_tongue_roll`). 83 found with a GPU search (`tools/re/gtavi_script/gpujoaat.cs`, ILGPU/CUDA, ~1.6·10⁹ candidates/s with a 2³²-bit target bitmap); a hit was accepted only when its left/right mirror is also an id (names with the side as the *last* token are marked guesses: a state collision before the suffix produces mirror pairs by itself).

The class names `T_4FA` and `T_2E7` are related exactly: unfinal(H(T_4FA)) = mix(unfinal(H(T_2E7)), "pose"), i.e. the names are `IXxx` and `IXxxPose` in one namespace (Xxx unknown).

### Hashed literals from game data

Scripts hold names as joaat constants (lower-case), as in GTA V: characters, models, anim dictionaries/clips, events, relationship groups, firing patterns, weapons, scenarios, typed variable names. All 32-bit constants of all scripts were collected (248,376 distinct, 1.49 M uses, floats and small numbers included) and matched on the GPU against identifier corpora built from the game's own data:

| corpus | strings | hits | expected by chance |
|---|---|---|---|
| name lists (files, folders, parser, vehicle, texture) + harvested metadata tokens + exe strings | 891,043 | 6,533 | 52 |
| anim.rpf (77,996 clip dictionaries `.zcd`, `.zascd`, motions `.zpm`, motion matchers `.zmmd`: dictionary names `a@b@c`, `pack:/x.clip`) | 420,737 | 500 | 24 |
| data/packs/common/script.rpf, all member types (identifiers with `_ @ /`) | 207,561 | 2,691 | 12 |
| same, plain words | 474,541 | 2,587 | 27 |
| typed variable names `s_ b_ f_ i_ …` + word | 42,000 | 328 | 2.4 |
| two-word names (`_`-joined / concatenated) for the 2,000 most used unnamed hashes | 18 M | 128 | 8.4 |
| levels.rpf (524,488 members: drawables, maps, fragments, type definitions), identifiers | 2,063,291 | 1,878 | 119 |
| levels.rpf, plain words | 1,383,182 | 776 | 80 |

The levels.rpf rows carry a higher chance share (≈ 15 % of their 1,306 new names may be coincidences); all corpus names are marked "likely".

≈ 9,900 hashes are named (e.g. `player_jason` 14,287 uses, `jason`, `lucia`, `player_lucia`, `intro`, `rel_player_ally`, `event_entity_damaged`, `firing_pattern_burst_fire`, `weaponspec_pistol_polymer_default`, `stand_armscrossed`, `buddy_on_mission`, `s_trigger`, `b_start`, `f_progress`). The decompiler prints them as `joaat("player_jason")`. `.mrf` (MoVE networks, magic `MoVE`) and `.zmt` (PSIN) members are zlib streams that store names only as hashes. Two-segment typed names (`s_a_b`) stayed at chance level.

### Story scripts: vtables instead of method tables

Story scripts and libraries are compiled without method metadata (e.g. `worldevents` has 670 types but 8 method entries; only the main script carries a full table). Their functions are reached through **vtables**: type +0x58 = vtable `{u32 target, u32 program}` (count u16 at +0x7E; program 0xFF = engine method id, 0 (bit 8 may be set) = code offset in this program, 1.. = import index), type +0x60 = base types and interfaces `{u32 type id, s32 first slot}` (count u16 at +0x80; classes of the inheritance chain have first slot 0). Method entry +0x12 (u16) is the vtable slot (absolute for classes, relative for interfaces; verified against the main script's vtables: 23/23). The decompiler names such functions `Type::Method` when the interface or base class has a method table, otherwise `Type::v<slot>` (293 more functions in the main script; most story functions become `T_x::vN` instead of `func_N`).

### Parameter names, `this`, name confidence

Header +0x58 / +0x60 = count / table of all method entries (0x20 each; the per-type method tables point into it). Header +0x38 / +0x40 = count / table of 16-byte records `{u64 parameter list, u32 global method index, u8 count, u8 flags}`; flag bit 0 = the first entry describes the return value. Parameter entries are 16 bytes `{joaat(name) case-sensitive, type id, 0, flags}`. Only ~56 methods across all scripts carry them (27 distinct names; 14 recovered: `entity`, `ped`, `vehicle`, `move`, `frame`, `param`, `context`, `outputContext`, `deltaTime`, `networkId`, `transitionName`, `exitPointName`, `ragdollLod`, `skeleton`). Method entry byte +0x10 bit 2 = instance method (arg0 = `this`). The decompiler prints typed, named parameters where known, e.g. `void T_2EA::Update(this, T_3AA vehicle, T_F5 move, float deltaTime, T_150 arg4)`.

`script_names.txt` lines may carry a confidence marker: `Name` = sure (string in the executable or a .NET runtime name), `Name ?` = likely (hash hit consistent with the signature/class), `Name ??` = guess (also for `$text` literals). The decompiled text shows every name plain; the viewer marks the
likely and guessed ones (and native names whose `natives.json` entry has `"confidence": "likely"` / `"guess"`) in
yellow / yellow italics when Settings → Names asks for it, with a legend below the text
(`docs/gtavi-rpf9-file-names.md`, "Marking names").

## Natives

`NATIVE` calls a native by the **RVA of its handler** in the executable (the interpreter adds the runtime image base), with argument and return counts. A native handler starts with `cmp dword [rcx+10h], 0` and, for a negative argument count, branches to a block that stores its own 64-bit hash (`mov reg, imm64`); SparkIV follows that branch to get the hash of every called native. The tested script calls 69 natives 1595 times; all 69 hashes resolve. Names are shown when a `natives.json` (namespace → `{ "0xHASH": { "name": … } }`) lies next to the executable or in `%LOCALAPPDATA%\SparkIV`, otherwise as `_0x<HASH>`. (The script's own 69-entry table at `+0xA8`/count `+0xB8` holds encrypted values and is not needed.)

Native calling convention: handler(rcx = context) with `[ctx+0]` = argument slots (8 bytes each; vector3/quaternion = 16 bytes = 2 slots), `[ctx+8]` = result buffer, `[ctx+0x10]` = argument count (negative = report hash). Since the hashes are random per build, names were derived **from the handler code** (`tools/re/gtavi_script/natives_behaviour.json`, merged into `natives.json`; names start with `_` like community-named natives, `"confidence": "guess"` / `"likely"` is shown as a yellow mark, see Settings → Names). 27 math natives are certain by behaviour (vector lerp/normalize/distance/dot/cross/angle, angle wrap, random float, Perlin noise, quaternion from/to Euler, axis-angle, from-to, multiply, conjugate, rotate, nlerp, slerp, look-at, rigid-transform point/inverse/multiply/relative); 7 engine natives carry guessed names (object lookup by hash, event-callback registration). With them 1464 of the 1595 native calls in the main script are named. The remaining ~33 engine natives (entity/bone queries through a handle at `+0x9C`, event queues, 21-argument calls) are left as hashes.

Across all 745 story scripts there are **6,800 distinct natives with 1.31 million calls** (top: `0x35AC71F2B30D834B`, 1 argument → vector, 123,713 calls); 115 carry names from the native database (`PLAYER::PLAYER_PED_ID`, `ENTITY::GET_ENTITY_COORDS`, …). These are deep engine natives (entity lookup, locks, thread-local state); naming them is left to matching handlers against a build whose native names are known (RDR2). With the named literals, argument profiles narrow some of them down (19 natives take one literal family at a fixed position in ≥ 50 % of their calls: firing patterns at argument 8 of four natives with 9+ arguments, clip names, weapons, relationship groups, player characters) – useful as constraints for that matching, not enough for names on their own.

**Names from RDR2 scripts (2026-11-28).** GTA VI native hashes share nothing with RDR2's, so natives are matched by
the constants they are called with. RDR2: all 2,195 `.ysc` walked (see `docs/Rdr2/Pc/data-support.md`), 3.9 M native
calls with their literal arguments (string literals as joaat of the lower-case text, as GTA VI scripts write them).
GTA VI: the literal arguments in the story decompiles (`joaat("…")`, 32-bit hex) and the hashes a native's result is
compared with or switched on. A GTA VI native is matched to the RDR2 native with the highest sum of 1/(uses in GTA VI ×
uses in RDR2) over shared constants, only if the match is mutual, has at least 2 shared constants and at least twice
the score of the runner-up.
- **Chance control:** the same run after a random one-to-one remapping of the RDR2 constants (keeps how often each
  constant occurs, destroys the cross-game identity). Real 19 matches; three control runs 2, 1, 1 (≈ 7 %).
- **Result:** 19 natives, 10 `likely` (score ≥ 2 and ≥ 3 shared constants) and 9 `guess`, e.g.
  `PAD::DISABLE_CONTROL_ACTION` (46 shared control-action hashes), `PED::_SET_PED_COMBAT_STYLE`,
  `ENTITY::HAS_ANIM_EVENT_FIRED`, `LAW::SUPPRESS_CRIME_THIS_FRAME`, `ENTITY::GET_ENTITY_BONE_INDEX_BY_NAME`
  (`seat_pside_f`, `boot`, `SKEL_ROOT`, …), `GRAPHICS::SET_PARTICLE_FX_LOOPED_EVOLUTION`.
- The argument counts often differ between the games (GTA VI natives take different parameters), so the names say what
  a native does, not its GTA VI signature.
- Stored in `tools/re/gtavi_script/natives_rdr2.json` (each entry with its score, shared constants and the RDR2 hash)
  and merged into `natives.json` where the native had no name.
- Only natives called with hash-like constants can be matched this way (1,075 of 6,800 in GTA VI; 423 shared
  constants).
- A second matching by context (which already named natives are called within ±4 calls, IDF-weighted cosine, mutual
  best) showed signal (211 mutual matches against 48 in a control with shuffled anchors), but no match stood clearly
  above its runner-up, so it named nothing (`tools/re/gtavi_script/usage/ctxmatch.py`).
- Enum arguments do not carry over: GTA VI's `SET_PED_CONFIG_FLAG` values (526, 528, 539, …) share nothing with
  RDR2's (297, 130, 315, …), so small-integer arguments cannot match natives across the games.

**Names from how the story scripts use them (2026-11-28).** Before this, named natives made up 15 % of the 1.31 M native
calls in the story scripts, while the 50 most-called unnamed ones made up 43 %. For the 180 most-called unnamed natives
SparkIV collected the evidence (`tools/re/gtavi_script/usage/dossier.py`):
- argument and result slots;
- the literal arguments, resolved through `data/names/gtavi/strings.tsv`;
- the values the result is compared with;
- example call sites;
- the handler code;
- which native a script calls right after `case joaat("ped" / "vehicle" / "prop" / "perschar" / "volume" / …)` when
  it switches on an object type (`casemap.py`).

81 natives got names (`tools/re/gtavi_script/natives_usage.json`, written and merged by `usage/natusage.py`).
Named natives now make up 58.5 % of all native calls. Examples:
- **Mission objects by placement name:** `_GET_PED_BY_NAME` (123,713 calls), `_GET_VEHICLE_BY_NAME`,
  `_GET_PROP_BY_NAME`, `_GET_PERSCHAR_PED_BY_NAME`, `_GET_VOLUME_BY_NAME` + `_IS_POINT_IN_VOLUME`, locations, doors.
- **Characters:** `_GET_CHARACTER_NAME_HASH(_GET_PED_CHARACTER(PLAYER_PED_ID())) == joaat("player_jason")`.
- **Time:** `GET_GAME_TIMER` (`max(GET_GAME_TIMER() + 1000, 1)` timeouts), `_START_DELAYED_CALLBACK` /
  `_CANCEL_DELAYED_CALLBACK`.
- **Entities:** `DOES_ENTITY_EXIST(e, 1026) && !IS_ENTITY_DEAD(e, 1)`, `GET_ENTITY_MODEL` → `GET_MODEL_DIMENSIONS`,
  `DECOR_GET_INT` / `DECOR_SET_INT`.
- **Tasks:** `OPEN_SEQUENCE_TASK` … `CLOSE_SEQUENCE_TASK`, `TASK_PERFORM_SEQUENCE`, `CLEAR_SEQUENCE_TASK`. This is the
  GTA V / RDR2 pattern, including tasks with an empty ped inside the sequence.
- **Tasks with RDR2's exact parameters:** `TASK_START_SCENARIO_IN_PLACE_HASH(ped, joaat("stand_cellphone"), 0, 1,
  conditional, -1.0, 0)`, `TASK_ENTER_VEHICLE(ped, vehicle, 20000, -1, 1.0, 1)` and
  `SET_PED_DEFENSIVE_AREA_VOLUME(ped, volume, 0, 0, 0)`.
- **Interactions:** `_CREATE_INTERACTION` → `_ADD_INTERACTION_OPTION` → action (`insult`, `talk`, `taunt`), callback,
  tags.
- **Others:** `_CREATE_ANIM_SCENE` (same five parameters as RDR2's; the last two are 0 and 1 in all 1,933 literal GTA VI
  calls, as in 96–98 % of RDR2's), `SET_PED_RELATIONSHIP_GROUP_HASH` (`rel_player_enemy`, …), conversations,
  waypoint recordings.

**Naming rule:**
- A name taken from an RDR2 / GTA V native with the same role keeps that spelling.
- A name made up here starts with `_` and matches no RDR2 native.
- A name already used by a confirmed native is not reused: `SET_PED_INTO_VEHICLE` is live-confirmed for
  `0xEE3A097B6582F6EB`, so its sibling with the same parameters is `_PUT_PED_INTO_VEHICLE`.

- `TASK_ENTER_VEHICLE` is also the name of `0x3020D780C1CFFDD7` (`likely`, from a live test). That native has 4
  argument slots and 2 calls in one story script; this one has 1,183 calls. The duplicate is left for a decision.

**Engine systems from the handler code (2026-11-29).** Every handler takes the same global script lock
(`0x0AAD44E0` via `0x00004B40`, all 6,647 natives), calls one implementation function and unlocks. The
implementation usually loads one global manager object first (`mov rcx, [rip + X]`); natives sharing that object belong
to one engine system (`usage/impl_globals.py`). Examples: `0x0AB739C0` (39 natives, with `_IS_CONVERSATION_ACTIVE`,
`_STOP_CONVERSATION`: dialogue), `0x0AB45EB8` (8 natives, with the three weather natives: the other 5 are weather
natives too), `0x0AB5CDF8` (36 natives: radio / music; they look a station up by hash, `0x009C9040`, then call a method;
`_0x244BE52884A66C63` gets a station and a track list, `radio_v_rock` + a list hash, like GTA V's
`UNLOCK_RADIO_STATION_TRACK_LIST`). This gives the system (and so the namespace) of a native reliably; the exact role
still needs call sites or a reference game, and RDR2 has no radio. Audio metadata keys as arguments
(`usage/audio_args.py`) only single out three music natives: sound-set entry names are plain words and game-object
names double as character / vehicle names, so they also turn up outside audio.

**No registration functions (2026-11-29).** Nothing in the executable refers to a native handler: no 8-byte pointer
in any section and no rip-relative `lea` in the code (`usage/find_registration.py`, 0 of 6,800). The scripts are compiled
against this exact build and call handlers by address, so the game needs no registration table, and the namespaces of
the original command files are not recorded anywhere. The namespaces in `natives.json` are the GTA V / RDR2 community
convention, not GTA VI's. The code layout comes closest: handlers that follow each other in the function table
(`.pdata`) form 34 runs covering 6,783 handlers (`usage/handler_runs.py`). A few are clean (31 handlers with 27 MATH
natives; 32 with the DECORATOR natives), but most are large and mixed (818 handlers: 33 ENTITY, 2 SCRIPT, 2 WORLD; 550:
PLAYER, MISC, WORLD, SCRIPT), as if several command files were compiled together (unity build). So the layout gives
coarse groups, not the original namespaces.

**Natives called from outside the script VM (2026-11-30).** A Lua script hook calls handlers of the Xbox Series build
directly, with a context as above. What that showed:
- **Finding a handler by its hash** in the mapped code: the `mov rcx, imm64` hash store, the nearest
  `cmp dword [rcx+10h], 0` before it, and the 16-byte boundary at most 32 bytes before that test which follows padding
  (`int3`), a `ret` or a `jmp rax`. Against the 6,799 natives of the story scripts: 6,506 found exactly, none wrong
  (14 handlers hold no hash, 279 have a longer prologue). A 96-byte window finds 13 more but 41 wrong ones.
- **The script lock is per title thread.** `0x00004B40` keys the lock on a thread id it reads from the title's static
  TLS (`gs:[58h]` → slot 0 → `+0x1454`), so a handler has to run on a thread the title made; the hook calls them at
  the start of a frame, on the thread that waits for frames. Reading natives work there.
- **Argument and result sizes confirmed live:** an entity handle is 16 bytes (2 slots; `PLAYER_PED_ID` is all zero
  while the game loads, then constant) and so is a vector (`GET_ENTITY_COORDS`: floats x, y, z at bytes 0, 4, 8). The
  `GET_ENTITY_COORDS(ped, alive)` argument count of 3 slots is handle + bool.
- **Clock:** `GET_CLOCK_HOURS` / `_MINUTES` match the HUD clock (now `confirmed`); their getters are each one
  `mov eax, [rip + X]; ret` on three adjacent ints (hours, minutes, seconds; Xbox build `0x0AB5CDD0`, `D4`, `D8`).
- **`GET_ENTITY_HEADING`** returns a float that changes while the player turns, 0.51 to 2.62 seen: radians, it seems,
  not degrees as in GTA V.

**Status:** 9 names are `likely`:
- `_CREATE_ANIM_SCENE`;
- the four sequence natives;
- `SET_PED_RELATIONSHIP_GROUP_HASH`;
- `TASK_START_SCENARIO_IN_PLACE_HASH`;
- `TASK_ENTER_VEHICLE`;
- `SET_PED_DEFENSIVE_AREA_VOLUME`.

The other 72 are `guess`: they say what a native does in the scripts, not that the game uses this name. The handler code
was too uniform (argument unpacking, then one engine call) to tell more.

**Shipped with SparkIV.** All 261 named natives (20 `confirmed`, 95 `likely`, 146 `guess` on 2026-11-30; these 81, the
19 from RDR2's scripts, the earlier ones from live tests and handler analysis, and later ones) are in `data/names/gtavi/natives.json`, with
`name`, `confidence` and `comment` (the source). `tools/re/gtavi_script/usage/ship_natives.py` writes it from a working
`natives.json`; the build copies it to `Data\GTAVI.natives.json`. `ScriptDisassemblerVI.NativeNames` reads that file
first, then a `natives.json` in `%LOCALAPPDATA%\SparkIV`, then one next to the game executable; a later file replaces
the names of the hashes it names.

Further opcode effects read off the story scripts: 140 `CALL_INDIRECT` (u16 slots popped = target + arguments, u16 slots pushed), 461–464 checks whose value passes through (failure jumps to an exception routine), 369 one slot in / two out. 98 stays inferred (a fixed push of 1 made the stack analysis worse). Story-script underflows: 18,963 → 18,868.

## Tooling (tools/re/gtavi_script)

- `vmlen3.py` — symbolic handler tracer (lengths), `vmfeat.py` — handler features, `vmwalk3.py` — whole-code walk, `natjs.py` — native hash resolution.
- `emu.py` / `emu2.py` / `emu3.py` — Unicorn black-box semantics of every handler (tag memory, int/float stack runs, fake type table); `hdump.py` — handler disassembly.
- `scriptguard.rs.victory` — the VIctory probe (signature search on deliveries + background memory scanner + page guards) that found the interpreter.
