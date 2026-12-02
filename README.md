# DeskShardling

<img src="assets/icon.png" width="128" alt="The glass cube, half filled with blue liquid">

A tiny desktop fidget toy: a translucent glass cube drawn purely from geometry
(3D triangles, rotated and projected each frame, rendered as vector polygons; no bitmaps).

- Click: knock it away from the click point; it bounces around the screen edges.
- Multi-monitor: it moves freely across monitors that touch; outer edges and gaps are walls.
- Drag and release: throw it, with spin following the drag direction.
- Double-click or a very hard wall hit: it shatters into triangular shards, which then reassemble.
- Start-up: shards fly in from around the spot and assemble the cube.
- Swipe: a fast cursor swipe passing right by the cube (no click) spins it in place, the way set by the side the cursor passed on.
- Click while broken: pull the shards back together immediately.
- Idle: when left alone it occasionally spins, hops, shivers or glints, and leans toward a nearby cursor.
- Sleep: after 5 minutes without input (1 minute between midnight and 6 am) it droops forward, dims and breathes slowly, redrawing at a low rate. Any input wakes it with a hop, and it soon comes over to say hello.
- Boredom: left alone it grows bored, so idle tricks and cursor visits come sooner; clicks, drags, swipes and visits settle it.
- Typing: input while the cursor stays still counts as a keystroke, and each one makes it nod a little. Only input timing is read, never which keys.
- New windows: when a sizeable window appears it glances toward it for a moment.
- Roaming: at rest it drifts to a plain spot on screen (single colour, not changing between two captures), preferring its current monitor. On the primary monitor it works its way toward the edges; on other monitors any plain spot will do. If nothing is plain it stays put.
- Visits: every few minutes when idle it flies over to rest beside the cursor (following it if it moves), says hello with a hop or spin, then returns home. It leaves early if the cursor moves away.
- CPU glow: a soft yellow halo behind the cube whose strength follows overall CPU load (5 s average); invisible below about 30%, full past about 90%, fading between levels.
- Memory liquid: blue liquid inside the cube, filled to the physical memory load. The surface stays level as the cube turns and sloshes when it is pushed, dragged or spun; on shattering it bursts out as falling drops, and the cube refills once whole.
- Right-click menu: shatter / exit.

## Build / run

```
dotnet run
```

Requires .NET 8 SDK (WPF, Windows only).

The app icon (`assets/DeskShardling.ico`) and `assets/icon.png` are rendered by the toy's own
drawing code. After changing the look, regenerate them, then build again so the exe picks up the new icon:

```
dotnet run -- --export-icon assets
```

## Layout

- `ToyScene.cs` — shape model (shards), physics, shatter/reform state machine, vector rendering.
- `MainWindow.xaml.cs` — transparent overlay window covering every monitor, mouse input.
- `Playfield.cs` — union of monitor work areas: wall collisions, open edges between monitors.
- `Monitors.cs` — monitor work-area enumeration.
- `UserInput.cs` — last-input time and mouse-button state (away and typing detection).
- `MemoryLoad.cs` — physical memory load (GlobalMemoryStatusEx).
- `CpuLoad.cs` — whole-machine CPU load (GetSystemTimes), averaged over recent samples.
- `WindowObstacles.cs` — visible top-level window rects, used only to notice the screen layout changed.
- `ScreenCapture.cs` — screen grab (toy excluded) + "is this spot plain / did it change" checks.
- `IconExport.cs` — renders the cube to `icon.png` and a multi-size `.ico` (`--export-icon`).
