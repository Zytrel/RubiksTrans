# RubiksTrans

WinForms project for Visual Studio that solves a 3x3 Rubik's Cube between freely editable start and target configurations. It also includes an editable 4x4 visual playground.

## Start

Open `RubiksTrans.sln` in Visual Studio or start it from the terminal:

```powershell
dotnet run --project .\RubiksTrans\RubiksTrans.csproj
```

## Usage

- Choose `3x3` or `4x4` from the cube selector.
- Edit the start configuration on the left and the target configuration on the right.
- Choose `Webcam scan…` in either cube view. The cube in the corner of the live image shows the stickers captured so far and repeats the turn until you capture the selected face. The 3D scan preview turns to the selected face. If your camera driver already mirrors its output, select `Camera feed already mirrored` to correct the orientation of incoming and previously captured faces. Green outlines mark recognized stickers. In auto-capture, a blue outline marks a locked color. It stays locked while you bring the remaining stickers into view. Align the stickers with the grid and choose `Capture face`, or enable `Auto-capture` and hold the face steady. Auto-capture locks each sticker after five confident, matching readings spanning at least half a second and can capture a clear face after half a second. Brief glare or a missed frame is tolerated. The captured grid matches the camera image at capture time, including mirroring and face orientation. Click a cell to correct that sticker on the 3D model. Unscanned faces are gray. Auto-capture advances to the next missing face. The correction grid keeps the last capture until the next one arrives. Opening its color menu pauses auto-capture while you edit. In manual mode, choose `Next face` after capturing. Select any captured face to correct its stickers. Choose `Apply configuration` after reviewing all six faces. Frames are processed locally. The app targets Windows 10 version 2004 or later.
- Select a sticker color directly via the color buttons and click a visible sticker to paint it.
- The solver accepts physically reachable changes in center orientation. It first aligns the centers using real whole-cube rotations (`x`, `y`, `z`), then searches for face turns. Every returned step is replayed against all 54 target stickers; no center colors are ignored or repainted. Rotations count toward the move limit. Invalid painted center arrangements, edge flips and corner twists are reported before searching.
- Drag a cube to rotate it and use the mouse wheel to zoom.
- By default, start and target are both the solved cube.
- `Scramble` creates a legal start configuration by applying a random scramble to the solved cube.
- `Find shortest path` first runs a fast solver pipeline. If it finds a valid solution, that solution is shown immediately.
- `Quick max moves` controls the maximum number of moves the fast two-phase and heuristic passes may use for the first solution.
- For solved 3x3 targets, RubiksTrans also tries a Kociemba-style two-phase reduction pass before falling back to the older beam search.
- Very short solves are checked by a small exact precheck before the two-phase pass, so easy scrambles are not delayed by the fast-solver setup.
- After the quick pass, exact search looks only for solutions shorter than the result already found, within `Max depth`. Searches through depth 7 use bidirectional BFS; deeper searches use memory-bounded IDA* with shared pruning tables.
- Results are shown in standard notation such as `R U F2`.
- Click a solution step to animate the start cube through the actual face turns to that intermediate state.
- Each new solve clears the solution text and move-step list. Results found during that run remain available as numbered groups, including while exact refinement continues.
- Progress, visited states, search depths, and found intermediate states appear in the log.

## Solver Note

The exact solver searches for the shortest face-turn path within the configured maximum depth, up to 20 moves. Deep IDA* search combines admissible orientation/slice, corner-permutation and two six-edge pattern bounds. It reuses roughly 50 MiB of permutation tables across solves, with a search path whose size grows only with depth. The first deep search builds these tables with progress and cancellation support. Difficult optimal proofs can still take substantial time, but the deep search no longer stores an exponentially growing frontier of full sticker states. Arbitrary targets are transformed into a relative cubie state and every returned solution is replayed against the original target.

For different center orientations, physical rotation alignment precedes the face-turn search. The face-turn portion can be searched exactly, but global optimality over all possible interleavings of cube rotations and face turns is not established.

The 4x4 mode is currently an editable visual playground. A parity-aware 4x4 solver would require a separate reduction/phase solver and is intentionally not faked by this project.

The quick solver is heuristic and not guaranteed to find a solution for every hand-edited configuration. For solved 3x3 targets, the fast path starts with a Kociemba-style two-phase reduction: phase 1 reduces toward the `G1` subgroup and phase 2 solves with the reduced move set. Phase 2 uses IDA* with compact corner/slice and edge/slice permutation pruning tables, rather than a breadth-first search over full sticker states. Its tables are shared across solves in the process, and both table construction and search report progress and support cancellation. Phase 2 can use up to 18 moves, always within the total `Quick max moves` limit. Solutions are derived from the input state and checked by replaying every returned move.

The phase-1 pruning tables are cached under the user's local app data after the first build. Phase-2 candidates are derived directly from cubie permutations instead of repeatedly allocating and decoding sticker strings. Shorter phase-1 prefixes are not retried at larger IDA* bounds. The current implementation keeps the reduction self-contained so the same boundary can later feed a 4x4 reduction path. Both exact search modes use conservative move pruning. Consecutive turns of the same face are not expanded because they can always be combined into a shorter or equivalent single face turn. Adjacent turns on opposite faces of the same axis are expanded in one canonical order because those moves commute, avoiding duplicate branches such as `D U` versus `U D`.

Run the solver regression checks with:

```powershell
dotnet run --project .\RubiksSmoke\RubiksSmoke.csproj -c Release
```

Use `-- --phase2-only` to skip full pipeline checks and phase-1 table initialization.

Use `-- --benchmark` for timed, replay-verified 15/20-move quick solves and 9/11-move exact solves, reporting managed allocations and cold/warm exact-search timings.
