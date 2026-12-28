# Potato Bug Fixes Implementation Plan (steps 0 and 1)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every chart the stock game opens also opens and is listed with Potato, and the smaller defects found with it are gone.

**Architecture:** Small edits inside the existing loaders, editor session and decoration lifecycle. A chart the virtual loader refuses goes to the stock loader the module already keeps (`original.LoadLevel` in the game, `OpenRoute.Stock` in the editor).

**Tech Stack:** C# (netstandard2.1, Unity Mono), Harmony, UnityModManager, `tests/UnifiedVerifier`.

**Spec:** docs/superpowers/specs/2026-12-27-aether-port-design.md

## Global Constraints

- Game r152, Unity 6000.3.25f1. Output must match the stock game.
- On failure, return to stock behaviour. No chart may stay closed because of the mod.
- Working files use CRLF. Keep the line endings of files that are edited.
- Commit on `aether-port` only. Do not push.
- `UnifiedVerifier` must report 25/25 modules and 0 failures after every task.

## Review Focus

- A chart with a raw control character at the very end of a truncated string: must be refused as malformed, not read past the end (Task 1).
- A chart refused after decorations or prefetch already started: the stock load must not see leftovers (Task 3, in game).
- A very large chart that is refused: must keep the error message instead of filling memory with stock tiles (Task 3).
- `.bak` files the player made: names that do not match Potato's pattern must never be deleted (Task 6).
- A chart cache file that is read-only or open elsewhere: valid content must still be used (Task 7).

---

### Task 0: Baseline in the game

**Files:** none in the repository.

- [ ] Back up the game's `User` folder and `Params.xml` outside the game folder.
- [ ] Install the unmodified build as `Mods/Potato` and the probe as `Mods/ChartProbe`. Leave other mods as they are.
- [ ] Record stock and Potato frame times on the same tile ranges, alternating the two. Record the time per player loop phase once for each.
- [ ] Take the same-tile screenshots of a sprite-tile chart (version below 5) and a chart with planet objects.

### Task 1: Control characters in JSON strings

**Files:**
- Modify: `src/Patches/LoadingAndScrub/FastJsonParser.cs` (`String`, `Escaped`)
- Modify: `src/Patches/VirtualTiles/Data/StreamingChartLoader.cs` (`Quoted`)
- Test: `tests/UnifiedVerifier/VirtualData.cs` (`Streaming`), `tests/UnifiedVerifier/Program.cs` (JSON checks)

- [ ] **Failing test:** a chart whose `levelDesc` holds raw CR, LF and tab, once in a plain string and once after an escape. `StreamingChartLoader.Scan` in both modes must be `Successful`, `ScanSettingsOnly` must return the same text, and `FastJsonParser` must equal `GDMiniJSON.Json.Deserialize`. A file cut inside such a string must still fail.
- [ ] Run the verifier. Expected: FAIL on the new check.
- [ ] Remove the `*p >= ' '` condition in `String` and the control character throw in `Escaped`. In `Quoted` reject only the end of the file (`c < 0`).
- [ ] Run the verifier. Expected: 25/25, 0 failures. Compare all local charts with the stock reader: 263/263 identical.
- [ ] Commit.

### Task 2: Zero speed on the last tile

**Files:**
- Modify: `src/Patches/VirtualTiles/Data/VirtualFloorStore.cs` (speed check in the path builder)
- Test: `tests/UnifiedVerifier/VirtualData.cs`

- [ ] **Failing test:** a store with `SetSpeed` multiplier 0 on its last tile builds, and that tile's speed is 0. The same event on an earlier tile still throws `Invalid speed at N`.
- [ ] Accept `speed >= 0` when `i == Count - 1`. NaN and negative values stay refused.
- [ ] Verifier passes. Entry time, speed and direction of chart 2335289218 equal the stock formulas on every tile.
- [ ] Commit.

### Task 3: Refused charts go to the stock loader

**Files:**
- Modify: `src/Patches/VirtualTiles/Runtime/VirtualTileModule.cs` (`Load`)
- Modify: `src/Patches/VirtualTiles/Editor/Session/Entry.cs` (`Open`)
- Test: `tests/UnifiedVerifier/VirtualData.cs`, then the game

**Interfaces:**
- Produces: `VirtualTileModule.StockCanLoad(string path, int floors) -> bool`: true when the file is below 16 MB and `floors` is at most 100,000. 0 means the count is unknown.

- [ ] **Failing test:** `StockCanLoad` for a small file (true), 100,001 floors (false) and a missing file (false).
- [ ] In `Load`, a refusal after `Eligible` closes the virtual state, logs the reason as a warning and returns `original.LoadLevel(path, out status)` when `StockCanLoad`. Otherwise keep the error. Recursive loads and charts owned by the editor keep the error.
- [ ] In `Open`, an error from `loader.Open` or the first projection disposes the document and continues with `OpenRoute.Stock` under the same condition. New charts and cancelled opens keep the error.
- [ ] In the game: a chart that Potato refuses (hold length 400) opens in the editor and plays from the custom level list, and a normal chart opened afterwards is virtual again.
- [ ] Commit.

### Task 4: Core glow of planet decorations

**Files:**
- Modify: `src/Patches/Rendering/DecorationCore/DecoLifecycle.cs` (`Build`)

- [ ] Confirm in the game first: same-tile screenshots of a chart with planet objects, stock against Potato.
- [ ] After the created rows are positioned, clear the core particles and play them again. No particle may stay at the origin, which is what the original change prevented.
- [ ] Screenshots match stock apart from random particles.
- [ ] Commit.

### Task 5: Cloud files are not links

**Files:**
- Modify: `src/Patches/VirtualTiles/Editor/Session/Files.cs` (`Stamp`)
- Test: `tests/UnifiedVerifier/EditorChecks.cs`

**Interfaces:**
- Produces: `EditorSession.NameSurrogate(uint tag) -> bool`

- [ ] **Failing test:** `NameSurrogate` is true for 0xA000000C (symbolic link) and 0xA0000003 (junction), false for 0x9000001A and 0x9000601A (cloud files) and 0x80000017 (compressed system file).
- [ ] On Windows read the tag with `FindFirstFileW` and refuse only name surrogates. Elsewhere every reparse point is a link, as now.
- [ ] Commit.

### Task 6: Limit `.bak` copies

**Files:**
- Modify: `src/Patches/VirtualTiles/Editor/Session/Files.cs` (`Write`)
- Test: `tests/UnifiedVerifier/EditorChecks.cs`

**Interfaces:**
- Produces: `EditorSession.PruneBackups(string chart, int keep)`

- [ ] **Failing test:** five files named `level.adofai.<32 hex digits>.bak` with different times, plus `level.adofai.bak`, `level.adofai.old.bak` and another chart's backup. With `keep` 3 only the two oldest matching files go.
- [ ] Call it with 3 after a successful replace. A failed delete is a warning, never a failed save.
- [ ] Commit.

### Task 7: Chart cache on Windows

**Files:**
- Modify: `src/Patches/VirtualTiles/Data/ChartBinaryCache.cs` (`TryRead`)
- Test: `tests/UnifiedVerifier/CacheWrites.cs`

- [ ] **Failing test:** a valid cache file is still read when it is read-only, and when another handle has it open for writing with full sharing.
- [ ] Open with `FileShare.ReadWrite | FileShare.Delete`, retry up to three times on `IOException`, and update the timestamp in its own try block.
- [ ] Commit.
