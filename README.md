# RubiksTrans

**Find the shortest path between any two Rubik's Cube configurations, on 3x3 and 4x4.**

RubiksTrans is a Windows desktop app (C# / .NET 9 / WinForms) that takes a start cube and a target cube, both freely editable in 3D, and computes the moves that turn one into the other. Paint stickers by hand, scramble, or scan a real cube with your webcam, then step through the solution with animated turns.

![RubiksTrans solving a 3x3 cube optimally](docs/screenshots/3x3-optimal.png)

## Features

- **Any start, any target.** The target does not have to be the solved cube. Both sides are editable 3D cubes with drag-to-rotate, wheel zoom and click-to-paint.
- **3x3 solver**
  - Fast first answer from a Kociemba-style two-phase solver (phase 1 to the `G1` subgroup, phase 2 with the reduced move set, both IDA* with pruning tables).
  - Exact refinement afterwards: bidirectional BFS up to depth 7, memory-bounded IDA* beyond that, up to 20 moves. When it finishes, the app tells you the solution is proven optimal.
  - Physically reachable center changes are handled with real whole-cube rotations (`x`, `y`, `z`).
- **4x4 reduction solver** in the outer block turn metric: centers, wing orbits and OLL parity, edge pairing without PLL parity, then the resulting pseudo-3x3 is solved by the 3x3 two-phase solver. Typical solves take a few seconds, and the app keeps improving the result for a short time after the first answer.
- **Animated step-through.** Click any step in the solution list to animate the start cube through the actual face, slice and wide turns to that point.
- **Webcam scan** of a real cube, face by face, with auto-capture, a live 3D preview of what has been captured, and per-sticker correction. Frames are processed locally.
- **Validation before searching.** Impossible configurations (wrong color counts, flipped edges, twisted corners, invalid center layouts) are reported instead of searched.
- **Friendly to your PC.** The app runs at idle CPU priority, so long searches only use CPU time other programs leave free, while the window stays responsive. Pruning tables are cached under `%LOCALAPPDATA%\RubiksTrans` after the first build.

## Screenshots

| 4x4 reduction solution | 4x4 wide turn mid-animation |
| --- | --- |
| ![4x4 solution](docs/screenshots/4x4-solution.png) | ![4x4 animation](docs/screenshots/4x4-animation.png) |

## Requirements

- Windows 10 version 2004 or later (the webcam scan uses Windows media capture APIs)
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) to build
- Optional: Visual Studio 2022 with the .NET desktop workload

## Build and run

Open `RubiksTrans.sln` in Visual Studio and start the `RubiksTrans` project, or use the command line:

```powershell
dotnet run --project .\RubiksTrans\RubiksTrans.csproj -c Release
```

A Release build is recommended: the solvers are noticeably faster than in Debug.

## Usage

1. Pick `3x3` or `4x4` in the top right.
2. Set up the **start** configuration on the left and the **target** on the right. Choose a paint color and click stickers, use `Scramble`, `Copy target` / `Copy start`, or `Webcam scan…`.
3. Click **Find shortest path**. The first solution appears quickly; for 3x3, exact search then looks for shorter ones within `Max depth`. `Quick max moves` limits the fast first pass.
4. Click a step in the solution list to animate the cube to that state. `Copy moves` copies the solution in standard notation such as `R U F2` or `Rw2 Uw'`.

Every solution of a run stays in the list as a numbered group, and the progress log shows search depths, visited states and intermediate results.

### Webcam scan

Choose `Webcam scan…` on either cube. Hold each face up to the camera, aligned with the grid, and choose `Capture face`, or enable `Auto-capture` and hold the face steady. The small cube in the corner shows which face to show next and how to turn the cube to get there. Click a cell in the correction grid to fix a misread sticker, then choose `Apply configuration` once all faces are captured. If your camera driver already mirrors its image, tick `Camera feed already mirrored`.

## How the solvers work

**3x3.** For a solved target, the quick pass starts with a small exact precheck for very short solves, then the two-phase reduction. Phase 1 uses cached orientation/slice tables; phase 2 uses IDA* over corner/slice and edge/slice permutation tables, up to 18 moves within the `Quick max moves` limit. A beam search remains as a fallback for hand-edited targets. Exact search then only looks for solutions shorter than the best one found: bidirectional BFS through depth 7, and IDA* with admissible orientation/slice, corner-permutation and two six-edge pattern bounds beyond that (about 50 MiB of shared tables). Arbitrary targets are transformed into a relative cubie state, and every returned solution is replayed against all 54 target stickers.

When the centers of start and target differ in orientation, whole-cube rotations align them first; rotations count toward the move limit. The face-turn part can be proven optimal, global optimality across all interleavings of rotations and face turns is not claimed.

**4x4.** A four-phase reduction solver. Phase 1 puts the L/R centers on L/R. Phase 2 puts the U/D centers on U/D, separates the wings into their two orbits, removes OLL parity and leaves the L/R centers in an arrangement phase 3 can finish. Phase 3 pairs the edges group by group and solves the centers without PLL parity. Phase 4 solves the resulting pseudo-3x3 with the 3x3 solver. Phases 1 and 2 are searched together by combined length, in parallel. The result is short, not optimal.

## Tests and benchmarks

`RubiksSmoke` is a console project with regression checks for the solvers:

```powershell
dotnet run --project .\RubiksSmoke\RubiksSmoke.csproj -c Release
```

| Option | What it does |
| --- | --- |
| `-- --phase2-only` | Skip full pipeline checks and phase-1 table initialization |
| `-- --benchmark` | Timed, replay-verified 15/20-move quick solves and 9/11-move exact solves, with allocations and cold/warm timings |
| `-- --cube4` | 4x4 reduction solver checks (`--count N`, `--budget-ms N`) |

## Project layout

| Path | Contents |
| --- | --- |
| `RubiksTrans/` | The WinForms app: UI, 3D cube view, webcam scan, and all solvers |
| `RubiksTrans/UI/` | Theme, custom controls, settings |
| `RubiksSmoke/` | Solver regression checks and benchmarks (links the solver sources) |
| `docs/screenshots/` | Images used in this README |

## License

Copyright (C) 2026 Zytrel

RubiksTrans is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.

This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See [LICENSE](LICENSE) for the full text of the GNU General Public License v3.0.
