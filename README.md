# DeskShardling

<img src="assets/icon.png" width="128" alt="The glass cube with two eyes, half filled with blue liquid">

A tiny desktop fidget toy: a translucent glass cube drawn purely from geometry
(3D triangles, rotated and projected each frame, rendered as vector polygons; no bitmaps).

- Click: it winds up (a quick squash), then tumbles off like a die to another plain spot 150 to 600 DIPs away, on the side away from the cursor (or just steps away if there is none). It waits 0.2 s first, so a double-click can still catch it. As it leaves, a few chips of glass fly off the side it was struck from, more the farther it goes. On the way its faces show die pips instead of eyes; as it slows, gravity drops it onto whichever face is nearest the floor, tipping over an edge, and it stops dead with a squash. It lies still as a die for a second, then the pips fade and the eyes come back on the face looking most toward you. One roll in sixteen (clicked or idle) it cracks as it lands: the pieces fall onto the desk under the die's own tilted gravity, bounce and slide to a stop, the water spills onto the same desk, and it pulls itself together where it fell.

  <img src="assets/die.gif" width="480" alt="Clicked, the cube tumbles off as a die showing pips, lands on a face and its eyes come back">

- Multi-monitor: it moves freely across monitors that touch; outer edges and gaps are walls.
- Pick up and put down: held, it is drawn slightly larger, as if lifted off the desk. Let go all but still, it stays where you put it, tips flat onto its nearest face and squashes a little.
- Drag and release: throw it, with spin following the drag direction. It slows to a stop with a steady friction rather than drifting on.
- Slingshot: right-drag from the cube and pull back. It stays put and turns to face the way it will fly, with an arrow through it showing the aim; let go and it shoots off the opposite way, faster the further you pulled (full power at 6 times its radius). Let go back over the cube to call the shot off. A right-click that barely moves still opens the menu.
- Catch: while it drifts or spins (thrown, knocked, swiped), moving the cursor onto it, or holding the cursor in its way, catches it: it stops dead with a little squash and wide eyes. No click needed. A cursor racing past still counts as a swipe, and the cursor that just let go of a throw does not catch it.
- Double-click or a very hard wall hit: it shatters into triangular shards (with *Double-click to chat with Claude* on, a double-click opens the [chat](#chat-with-claude) instead, unless the chat is already in view). Usually they reassemble on the spot a second later; sometimes (about 40%) they fade away instead, and 3 to 12 seconds later it turns up again somewhere random (roaming then moves it off any clutter). Nothing is drawn while it is gone; shaking the mouse calls it back at once.

  <img src="assets/shatter.gif" width="480" alt="The cube bursts into triangular shards that drift, then fly back together">

- Wary: broken by you (double-click or a throw into a wall) 3 times within 2 minutes, it keeps away from the cursor: when the cursor comes within 100 DIPs of its edge, 25 more for each further break (up to 250), or you click it, it glides off. From 5 breaks it is scared: it dashes off faster and farther, or shrinks away and pops up somewhere at least 400 DIPs from the cursor. Meanwhile swipes don't spin it and it doesn't come visiting. Each break is forgotten after 2 minutes, so it calms down again on its own; breaks it causes itself (a die cracking on landing) don't count.

  <img src="assets/wary.gif" width="600" alt="Scared after five breaks: the cube dashes away from the chasing cursor and once shrinks away, popping up elsewhere">

- Start-up and turning up again: either shards fly in from around the spot and assemble the cube, or it pops up whole from nothing, unwinding a turn. Exit from the menu: either it bursts apart and fades, or it swells a touch and shrinks away, twirling.
- Swipe: a fast cursor swipe passing right by the cube (no click) spins it in place, the way set by the side the cursor passed on.
- Size: the mouse wheel over the cube makes it about 10% bigger or smaller per notch, from half to double size; remembered in the settings (`Size`). Uses Windows' "scroll inactive windows when hovering" setting (on by default).
- Fit its size to the free space (Settings in the menu, off by default): when it moves to a plain spot it takes the largest size that fits there, from 0.7 to 1.3 times the one set with the wheel (never past half or double size). If something turns up beside it, it first shrinks where it is; with no gap left at your size it squeezes into a smaller one before giving up and keeping to the edge. The wheel still works and sets the size it goes by; the sizes it picks itself are not saved.
- Eyes: two strokes (like a power socket) on one face of the cube, lined up with its edges. That face turns toward the cursor when it comes near, toward a newly opened window, and now and then (every 15 to 40 s while idle) toward wherever the cursor is; afterwards it keeps facing that way. It never turns square on to you (that looks flat): a side always shows. The screen reads like a desk seen from the front: a cursor over the cube or just past its top hovers in front of it, so it looks up at it; only well past the top is the cursor behind it, so it turns around to look back, keeps looking while the cursor stays up there (even twice as far off), and a moment after it leaves turns back to its resting pose (the eyes show faintly through the glass meanwhile). It only ever turns about the vertical, so its upright edges stay upright; after tumbling or travelling it stands itself upright again, turning to look at the cursor wherever it is. It blinks every 6 to 12 s, looks down while you type, squints "> <" when hit (swiped more than twenty times before it has righted itself, it may instead go an unimpressed "- -", kept until it has), opens wide when it speaks or is called, and closes its eyes asleep. Now and then it eyes the cursor doubtfully, one eye narrowed: on a quarter of its peeks at the cursor, on a third of the look-arounds that end on it, and half the time when the cursor rests on it for 3 s.
- Squash and stretch: it flattens against walls it hits, when clicked and when brushed by a swipe, then wobbles back; hops crouch first and land with a squash; waking up, it stretches tall. Display only (collisions and clicks are unchanged), keeping its area.
- Cracks: a hard hit against a screen edge cracks the glass where it struck, more and longer cracks the harder the hit, running round onto the next faces past an edge. They stay about 20 s, then fade as the glass heals; breaking clears them. Once it has settled it takes a look at the crack: it peers at one on a side in view, and turns after one on a side it can't see, which turns along with it, until it gives up with a doubtful look. Hits also knock chips of glass off the struck spot, by chance, on average more in proportion to the speed (about eight just short of shattering); they tumble, glint and fade within a second.
- Glass husks: now and then (2% of idle tricks that change its pose, 10% of the times its pieces rearrange into another shape) it leaves that pose behind as an empty glass copy, without water, eyes or glow. The copy shows once the cube has moved clear of it and stays until the cursor passes over it or the cube bumps into it, then breaks into chips. Rarely a trip leaves a trail of five in a row instead, like a slow-motion exposure (10% of fast throws, 3% of longer trips). Carrying it about by hand leaves such a trail too, every 6000 pixels or so. Up to 10 stay; past that, each new one breaks the oldest as it appears, except that carrying leaves no more once there are 10. It also tidies up by itself: when it drifts to another spot it may go and bump one to bits instead, the likelier the less bored it is, and always the oldest once 8 or more are about. About 1 in 20 is tinted red: touched, that one bursts into fine crumbs that are gone at once, pushing the copies around it a little way off and making the cube flinch. All of them break when it exits.
- Stained-glass husks: a quarter of the husks its idle tricks leave take the shape of something else, in stained glass: an umbrella or a frog when it rains, a moon or an owl late at night, a snowman when it is cold, bells and gifts at Christmas; if nothing fits the moment, the plain cube. With *Mimic pictures from the web* ticked, half of them are drawings found online instead. See [Pictures from the web](#pictures-from-the-web).

  <img src="assets/trail.gif" width="600" alt="A thrown cube leaves a row of empty glass copies of itself along its path">

- Shake to find: shake the mouse hard back and forth (about 7 swings within 1.5 s, no button held) and it flies over to rest beside the cursor (about 1.5 s from anywhere, across monitors) and hops hello; if it is in pieces or there is no way across, it reassembles there instead. If it is already close it just hops and flashes.
- Click while broken: pull the shards back together immediately.
- Idle: when left alone it now and then does one of sixteen tricks: spin, hop, shiver, glint, stretch, try on other water colours, shrink to the smallest size for a while, look around, rock so the water sloshes, jiggle like jelly, doze off and jerk awake, roll over onto the next face, blow a few bubbles, roll itself like a die where it stands (pips, a tumble, a landing on the nearest face, then its eyes come back), burst apart and rearrange its twelve pieces into a new shape for a while, or try to hide by taking on the screen colour around it for 20 to 60 seconds (dotted edges, faded rim), given up at once if the cursor finds it. Move the cursor onto the rearranged shape and, one time in three each, it pulls back into the cube, takes yet another shape, or falls to pieces on the desk and then pulls itself together there. The hour leans the odds: livelier tricks (hops, spins, rolls, jiggles, shivers) come more in the afternoon, quieter ones (dozing, shrinking, stretching, looking around) late at night. Each picks its own strength and pace, and most have other versions (a double hop or a twirl in the air, a half turn and back, puffing up instead of shrinking, noticing the cursor at the end of a look around, waking gently, rolling back or falling short, one big bubble). It also leans toward a nearby cursor.
- Sleep: after 5 minutes without input (1 minute between midnight and 6 am) it droops forward, dims and breathes slowly, redrawing at a low rate. Any input wakes it with a hop, and it soon comes over to say hello.
- Boredom: left alone it grows bored, so idle tricks and cursor visits come sooner; clicks, drags, swipes and visits settle it.
- Typing: input while the cursor stays still counts as a keystroke, and each one makes it nod a little. Only input timing is read, never which keys.
- New windows: when a sizeable window appears it glances toward it for a moment.
- Roaming: at rest it drifts to a plain spot on screen (single colour, not changing between two captures): it keeps a plain spot, and from a busy one moves to the nearest plain spot, its current monitor first; if nothing is plain, or two spots in a row don't stay plain (a game's scrolling map), it goes to the least cluttered spot along the screen's edge and stays there, or wherever you drag it, until a window moves or a plain spot lasts (checked every 5 minutes). After resting a few minutes (sooner when bored) it drifts to another plain spot on the same monitor, 120 to 600 DIPs away.
- Visits: every few minutes when idle it flies over to rest beside the cursor (following it if it moves), says hello with a hop or spin, then returns home. It leaves early if the cursor moves away.
- Load glow: a soft amber halo behind the cube (saturated enough to show on a white background too), with the cube's edges warming halfway from white toward the same amber whose strength follows how hard the machine is working: the larger of the CPU (whole-machine load, or the busiest core's load x 0.75, 5 s average) and the GPU (busiest engine, read every 10 s since its counters are costly). Invisible below about 30%, full past about 90%, fading between levels.

  <img src="assets/glow.gif" width="360" alt="Under CPU load an amber halo fades in behind the cube">

- Memory liquid: blue liquid inside the cube, filled to the physical memory load. The surface stays level as the cube turns and sloshes when it is pushed, dragged or spun; on shattering it bursts out as falling drops, and the cube refills once whole.
- Paging fizz: while the machine keeps reading pages back from disk (`\Memory\Pages Input/sec`, 5 s average), small bubbles rise inside the liquid and pop at its surface. None below about 20 pages/s, the most past about 300 pages/s (log scale between); these are the common published rules of thumb, not tuned to one machine. Not shown while asleep or updating.
- Talking: right-click → Do something, and about half the time it says a line in a speech bubble (the other times it does a trick). Asked more than five times within a minute it refuses and wants to be left alone for two (both items are grayed out). Out of the box it has about 770 lines of its own (Traditional and Simplified Chinese, English) (news flashes, star reviews, forecasts, commit messages… about Mondays, coffee, meetings, reboots), some only when they fit (Monday morning, lunch, winter, Lunar New Year); none repeats until all have been said, but for the few about the weather (at most one every 4 hours). Settings → Say things now and then lets it talk by itself, about every 30 or 10 minutes (off at first).
- Quotes: pick a folder of notes (right-click → Settings → Quotes from my notes) and about half its lines come from them instead: a heading with its first line (glossary style), a list item, or a sentence. Code, tables, tables of contents, HTML and front matter are skipped. It stays quiet while you type, while you are away, and while something full-screen, a presentation or Do Not Disturb is on. Rest the cursor on the bubble to keep it up (it goes a moment after the cursor leaves); right-click it to dismiss it, or with the chat on, click it to [talk about it](#chat-with-claude). Nothing is read until a folder is chosen.
- Claude activity (right-click → Settings → Show Claude activity): for [Claude Code](https://claude.com/claude-code) users, the bubble shows what Claude is doing where you can't see it: background agents step by step, and the main session while its window is hidden or covered. See [Claude Code activity](#claude-code-activity). Grayed out when Claude Code isn't installed.
- Chat with Claude (right-click → Settings → Double-click to chat with Claude): a small chat window that runs Claude Code underneath, so it has your local files, memory, skills and connectors without opening an editor. See [Chat with Claude](#chat-with-claude). Offered only when Claude Code is installed.
- Water colour (right-click → Settings, the *Water:* items): the default blue, the Windows accent colour (followed as it changes; a very dark accent is brightened so the water stays visible), random (the idle recolour trick keeps the last colour it shows instead of going back, and water poured out by a break or a Morph, or drained for an update, refills in a new colour), or any colour from the Windows colour dialog. Stored as `WaterColor` in the settings file: `Default`, `Accent`, `Random` or `#RRGGBB`. The speech bubble's dark glass takes a faint tint of the same colour, never bright enough to hurt the white text. **Opaque water** in the same submenu draws the water solid instead of see-through, so a bright pick stays bright on a dark desktop (`OpaqueWater` in the settings file).
- Right-click menu: chat with Claude, when that is on / do something: about half the time a trick (it rearranges into another shape, throws something, hides in the backdrop, leaves a stained-glass picture as it steps aside...), else it says something (with Claude's remarks on: the next one from a stock that Claude refills in the background once it runs out, after a small terminal-like panel beside the cube has shown what it is about; else a built-in line, or a quote from your notes in the panel, with a half-hearted word on it (*Mm-hm.*); the panel slides back under the cube a few seconds after the bubble is gone, unless the cursor comes onto the cube and has it said again; rest the cursor on the panel to keep it up, drag it with the left button to move it, click it to carry it on in the chat, right-click it to send it away; it breaks when clicked away or when the cube runs into it) / do that again (the last line, with its panel, or the trick asked for since) / Settings (say things now and then, about every 30 or 10 minutes; quotes from my notes, notes folder; Claude comments on notes and Claude Code (off until turned on; each remark on another thing: a recent note, while the notes are quoted, or one of your Claude Code conversations of the last week (up to two weeks when there are none), what you and Claude wrote; each time, several times a day, up to eight of them go to Claude, up to 2,500 characters of each); show Claude activity, double-click to chat with Claude; water colour; opaque water; sounds (glass knocks and breaks, and the Claude chime); start with Windows; check for updates; open settings file) / update, when a newer version is out / help / exit.

## Settings

`%APPDATA%\DeskShardling\settings.json`, written when something is changed from the menu (edits are picked up within a few seconds):

```json
{
  "NotesFolder": "D:\\Notes",
  "Quotes": "Rare",
  "Size": 1,
  "Exclude": [ "*private*", "Work\\*", "todo.md" ]
}
```

- `Quotes`: how often it talks by itself: `Off`, `Rare` (about every 30 minutes) or `Often` (about every 10).
- `UseNotes`: quote the notes folder (`false` keeps the folder but reads nothing from it).
- `Size`: 0.5 to 2.
- `FitSize`: size itself to the free space where it settles (`true` or `false`, off by default).
- `Exclude`: wildcard patterns matched against each file's path relative to the notes folder and against its name.
- Notes: `.md`, `.markdown` (plain `.txt` files are skipped: in a notes folder they are mostly logs), UTF-8 or UTF-16 with a byte order mark; up to 2000 files of up to 1 MB, 8 folders deep.

To see what a folder would yield: `DeskShardling.exe --dump-quotes <folder> <out.txt>`.

## Run

Unzip `DeskShardling-win-x64.zip` anywhere and run `DeskShardling.exe`; nothing to install.
Windows 10 (2004) or later, 64-bit. Right-click the cube for the menu; Exit is there too.
To start it with Windows, tick *Start with Windows* under Settings in the menu (it adds the exe to your user's
Run key; if the exe is moved, the moved copy takes over on its next start).

## Updates

A minute after start and then twice a day it reads the latest release on GitHub (nothing else is
sent or downloaded). A newer version is mentioned once in a speech bubble and offered in the menu
(*Update to x.y.z*); picking it downloads the zip, swaps the exe (the old one is renamed aside and
deleted on the next start) and restarts. Meanwhile the water drains and refills with the download;
once full, the old copy breaks apart and the new one assembles in its place. If that fails, for example without write access to the
folder, it opens the download page instead. *Check for updates* asks right away. Turn checks off
with `"CheckForUpdates": false` in the settings.

## Pictures from the web

With *Mimic pictures from the web* ticked (right-click → Settings, off until ticked) the toy looks up drawings on
[Wikimedia Commons](https://commons.wikimedia.org/) by a random everyday word, straightens their lines, and keeps
about ten as small files in `%LOCALAPPDATA%\DeskShardling\figures` until each is used once. It looks for more only when
those run low, at most every 3 hours. Only the word is sent. The pictures are whatever comes up: some can't be made
out, and nobody has looked them over. `FigureHusks` in the settings.

The built-in shapes (`assets/figures.txt`, sources listed there) are made from open icon sets:
[Material Design Icons](https://github.com/Templarian/MaterialDesign) and
[MingCute](https://github.com/Richard9394/MingCute) (Apache 2.0),
[Phosphor](https://github.com/phosphor-icons/core), [Fluent](https://github.com/microsoft/fluentui-system-icons),
[Iconaut](https://github.com/iconaut-design/icons), [UIX](https://github.com/mdrakibshekh/uix-icons) and
[with icons](https://github.com/withevergrow/withicons) (MIT); their lines were straightened and cut into facets.
The licence texts are in `THIRD-PARTY-LICENSES.txt`, in the zip and inside the exe.

## Weather

Some built-in lines are about rain, heat or cold. For them, and for the stained-glass husks (those go by
the weather too), the toy looks up the weather at start and then once an hour (after a failure, 5 minutes later): the place from your IP address once a run ([geojs.io](https://www.geojs.io/)),
then the current weather there ([Open-Meteo](https://open-meteo.com/)); nothing else is sent. Rain lines come up
only while it rains; hot (30 °C or more) and cold (15 °C or less) lines go by the season when offline.
A reading more than 3 hours old no longer counts.
Having said one, it leaves a matching stained-glass picture where it stood once it moves on, so you can tell if you
missed it (break the picture with the cursor and it says the line again): an umbrella or a cloud for rain, a sun or an ice cream for heat, a snowman or a glove for cold.
Turn it off with `"CheckWeather": false` in the settings.

To release: bump `<Version>` in `DeskShardling.csproj`, `dotnet publish -c Release`, zip the exe with `THIRD-PARTY-LICENSES.txt`, and
create a GitHub release tagged `vX.Y.Z` (matching the version) with the zip attached.

## Claude Code activity

*Show Claude activity* (right-click → Settings) adds a few [hooks](https://code.claude.com/docs/en/hooks)
to Claude Code's user settings, `~/.claude/settings.json` (or `CLAUDE_CONFIG_DIR\settings.json`), one
entry like this per event:

```json
"PreToolUse": [
  { "hooks": [ { "type": "command", "command": "C:\Tools\DeskShardling.exe", "args": ["--hook"], "async": true, "timeout": 5 } ] }
]
```

for `PreToolUse`, `SubagentStart`, `SubagentStop`, `UserPromptSubmit`, `Stop`, `StopFailure` and `Notification`.
Unticking removes exactly those entries (any hook that runs `DeskShardling.exe` with `--hook`) and
leaves every other setting and hook alone. A settings file that can't be parsed is never rewritten;
comments in it are not kept when it is. If the exe is moved, the moved copy points the hooks at
itself on its next start, and hooks added by an earlier version that listened to fewer events get the
rest. New Claude Code sessions pick the hooks up; a running one usually does too.

How it works: Claude Code runs `DeskShardling.exe --hook` for each event, with the event as JSON on
stdin. That process passes it to the running cube over a named pipe (`\.\pipe\DeskShardling.Claude`,
open to the current user only) and exits; if the cube isn't running it does nothing. Nothing leaves
the machine. The hooks are async, so Claude never waits on them; each run takes about 80 ms of CPU.

What it shows:

- Claude at work (a turn under way, agents, commands run in the background), whether or not its window
  is in view: the liquid swirls like a blender's, the cube itself still, and keeps swirling through idle tricks, wanders and drags (not while dozing), until the work is done (for background commands, known for sure when the session's turn ends).
  It stops when you interrupt the turn, and while the turn waits for your answer (a question, a
  permission; an approved command counts as waiting until it is done). A turn whose window was closed
  sends no end, so one quiet for 10 minutes is taken as over.
- Background agents (subagents): every step (*Reading Settings.cs*, *Searching for "ShowQuote"*, a
  command's description, ...), with the agent's task and the project under it. Their steps never
  appear in the chat, so these always come through.
- The main session's steps, permission requests, an agent's start and end, and *Finished* when a turn
  of 20 seconds or more ends (or, if it left background agents running, once the last of them is done): only while that session's window is out of view, meaning the window of
  VS Code, Cursor, Windsurf, Windows Terminal or Claude whose title names the project folder (for
  VS Code: *file - folder - Visual Studio Code*) is minimized or less than half uncovered. When no
  window title names the project (a terminal, a multi-root workspace, or a custom `window.title`), any
  of those apps' windows in view counts, except one whose title names another session's project.
  Two Claude sessions in the same window can't be told apart.

A line stays at least a second and a run of steps updates one bubble in place (even one that has begun to fade); a line not shown
within 15 seconds is dropped. *Finished*, and anything that holds the session up until you answer (a
permission, an MCP server's form, a background session's question), are the exception: they wait until
they can be shown (the cube cuts a trip or a longer trick short to say them), steps don't replace them, and they stay up until you are back: you bring the session's window to the front,
rest the cursor on the bubble (it then goes a moment after the cursor leaves), or right-click it. Click a
line to switch to that session's window (a line from the chat window opens that chat). Nothing shows while you are away, in Do Not Disturb or a full-screen
app, or while you drag the cube. If it is lying in pieces, a line brings it back together. Until a
minute after the last line it counts as at work: quotes and the new-version notice wait, idle tricks
come a third as often, and it doesn't toss the die.

With *Sounds* ticked (Settings, on until unticked) a soft glass chime plays as one of those comes in, so you
hear it even when you aren't looking: once for several close together, and not in Do Not Disturb, a
full-screen app or with the screen locked.

To set the hooks up by hand instead (or on another account), add the entries above with your exe's
path; the menu item shows ticked once they are there.

Things to know:

- **Untick it before deleting DeskShardling.** Otherwise the hooks point at an exe that is gone and
  Claude Code reports a failed hook on every tool call; remove the entries from its settings by hand.
- The hook gets everything Claude Code passes to hooks, including your prompts. The cube reads only
  what it needs for a line and keeps nothing.
- Hooks your organization manages can switch this off: with `allowManagedHooksOnly` or
  `disableAllHooks` in managed settings, user hooks don't run, and the item shows ticked but no lines
  come.
- Claude Code running inside WSL reads its own Linux `~/.claude`, so this doesn't reach it.
- The hooks name the exe through `args`, which older Claude Code versions may not know. If one runs
  the exe bare with an event on stdin, it is passed on the same way instead of opening another cube.

## Chat with Claude

With *Double-click to chat with Claude* ticked (right-click → Settings), a double-click on the cube
opens a chat window beside it; *Chat with Claude* in the menu does the same. If the chat is already in
view (shown and at least half uncovered), the double-click shatters the cube as usual.

A click on a speech bubble with Claude's remark, or with the toy's half-hearted word on a quote from your
notes, carries it on in a new chat: the chat opens with the bubble's line as its first message (a remark under what it
was about, the note's name below), and you just reply. Claude gets the line and the note's path with your
reply, so it can read the note. While Claude is still answering, the bubble only says it can't chat right
now. A right-click sends any bubble away; so does a click on a bubble that does nothing else.

Underneath it runs the Claude Code CLI (`claude`, found on `PATH`) the way the VS Code extension does,
so it reads your user settings, `CLAUDE.md`, memory, skills, MCP servers and connectors, and can work
on any local file. It runs in auto permission mode; whatever auto mode still asks about shows as a
card with *Allow* / *Deny*. Its working folder is `%LOCALAPPDATA%\DeskShardling\Chat`.

- Replies are rendered as Markdown (raw HTML is not; links open in your browser).
- Enter sends, Shift+Enter starts a new line, Esc stops a running turn. Drop files on the window to
  add their paths. `/` lists the CLI's commands and skills.
- After a few turns the CLI may suggest a next message; it shows greyed in the empty box and Tab
  takes it.
- The input box fills with what is left of your plan's tighter usage limit (five-hour or weekly);
  rest the cursor on it for both, their reset times and the context in use. The limits are asked
  for when the window opens and again when it comes back to the front (at most once a minute, and
  only while the CLI is running), so use elsewhere shows without sending anything; asking costs no usage.
- `/rc` turns on Remote Control for the chat shown, so you can go on with it from claude.ai/code or
  the Claude app on your phone: a line gives the link, and what you type there shows here too. `/rc`
  again turns it off. It is off unless you turn it on, chat by chat. While it is on the CLI doesn't quit
  when idle; opening another chat, starting a new one or closing the toy ends the connection, and opening
  that chat here again restores it, so claude.ai doesn't miss what is said in between.
- History (the clock button) lists earlier chats, read from Claude Code's own transcripts in
  `~/.claude/projects/`; the + button starts a new one. Each time the window opens it starts blank
  (unless Claude is still answering the last chat); pick an earlier chat from the history to go on with it.
- The window follows Windows' light or dark app theme; the water colour lends its hue to a few accents.
- Out of view, the chat's steps, *Finished* and permission requests come through the cube's bubble
  like any other session (with *Show Claude activity* on).

Cost: the window (WebView2) exists only while open, and the CLI quits after 5 minutes idle; while
both run they take about 0.5 GB. Needs the WebView2 runtime, which Windows 11 has built in. The
conversation is sent to Anthropic like any Claude Code session; transcripts stay on this computer
and don't show in claude.ai's chat list, except for a chat with Remote Control on, which is stored on
Anthropic's servers and shows in claude.ai/code.

## Build

```
dotnet run                    # debug run
dotnet publish -c Release     # one self-contained exe in bin\Release\net8.0-windows\win-x64\publish
```

Requires the .NET 8 SDK. Drawing uses Direct2D and DirectComposition through
[Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) (NuGet); the chat window uses
Microsoft.Web.WebView2 (Core only) and [Markdig](https://github.com/xoofx/markdig). Their licences, and the .NET
runtime's, are in `THIRD-PARTY-LICENSES.txt`; go over it when a package is added or updated.

Resident and purely decorative, so it is built to stay light: no WPF, no layered-window copy-back,
nothing drawn while still, and in-place idle changes drawn at 30 fps.

The app icon (`assets/DeskShardling.ico`) and `assets/icon.png` are rendered by the toy's own
drawing code. After changing the look, regenerate them, then build again so the exe picks up the new icon:

```
dotnet run -- --export-icon assets
```

## Layout

- `ToyScene.cs` — shape model (shards), physics, shatter/reform state machine, behaviour, drawing.
- `ToyScene.Eyes.cs` — the eyes: placement on their face, turning that face back, expressions.
- `ToyScene.EdgeStay.cs` — giving up on plain spots that don't last, and staying at the screen's edge.
- `ToyWindow.cs` — entry point; click-through Win32 window over every monitor shown through DirectComposition (no redirection bitmap), frame loop, mouse input. While whole, the cube is drawn into a small swap chain moved by the visual's offset; while pieces fly, into a still one only as large as they go (`ToyScene.Layers.cs`), freed afterwards. Chips, drops and husks have small still layers of their own.
- `Renderer.cs` — the few Direct2D drawing operations the scene uses.
- `Geometry.cs` — small value types (rects, colours).
- `Playfield.cs` — union of monitor work areas: wall collisions, open edges between monitors.
- `Monitors.cs` — monitor work-area enumeration.
- `UserInput.cs` — last-input time and mouse-button state (away and typing detection).
- `MemoryLoad.cs` — physical memory load (GlobalMemoryStatusEx).
- `CpuLoad.cs` — CPU load per core (NtQuerySystemInformation): max of machine load and busiest core x 0.75, averaged over recent samples.
- `GpuLoad.cs` — GPU utilisation from the GPU Engine performance counters (busiest engine, as Task Manager shows it).
- `PagingLoad.cs` — pages read in from disk per second (`\Memory\Pages Input/sec` performance counter), averaged over recent samples.
- `WindowObstacles.cs` — visible top-level window rects, used only to notice the screen layout changed.
- `ScreenCapture.cs` — half-resolution screen grab into reused buffers (toy excluded) + "is this spot plain / did it change" checks.
- `NoteQuotes.cs` — scans a notes folder in the background and pulls out short quotable lines.
- `LinePack.cs`, `assets/lines_*.txt`, `tools/linepack/` — the built-in lines (and written by hand: `assets/nods_*.txt`, its words on a quote, `cutoffs_*.txt`, cut short, `refusals_*.txt`, asked too often): dealt like a deck, tagged lines when their moment holds; the packs and the scripts that made them with the Claude CLI.
- `Weather.cs` — the weather outside for the rain, hot and cold lines (IP place, then Open-Meteo, hourly).
- `ToyWindow.Quotes.cs` — when to talk, the speech bubble's placement and fading, the quote menu items.
- `ToyWindow.Claude.cs`, `ClaudeFeed.cs`, `ClaudeHooks.cs` — Claude activity: turning hook events into bubble lines and judging whether the session's window is in view; the named pipe and the `--hook` side; adding and removing the hooks in Claude Code's settings.
- `ClaudeChat.cs`, `ChatWindow.cs`, `ToyWindow.Chat.cs`, `assets/chat.html` — Chat with Claude: the CLI over stream-json (messages, permissions, usage, transcripts); the Win32 window hosting WebView2 and the Markdown rendering; wiring it to the cube; the page itself.
- `Updater.cs`, `ToyWindow.Updates.cs` — update checks against GitHub releases, the notice and the self-swap.
- `ToyWindow.Startup.cs` — the *Start with Windows* menu item (Run key, Task Manager's disable mark).
- `Settings.cs` — settings file. `FolderPicker.cs` — the Windows folder picker.
- `IconExport.cs` — renders the cube to `icon.png` and a multi-size `.ico` (`--export-icon`).
