# Live C# · {version}

## Invocation

```sh
rwh exec 'Console.WriteLine(Current.ProgramState);'
rwh exec --file scenario.csx
rwh exec --json --timeout 15 <<'CS'
await Rwh.WaitFrames(2);
Console.WriteLine(Current.ProgramState);
CS
```

```text
source           one argument | redirected stdin | --file; missing input fails immediately
--file           relative to invocation cwd or absolute
#load            argument/stdin: cwd; nested: containing file directory; absolute OK
                 trusted sources only: host reads can escape project with caller permissions
                 CLI collects all sources before execution; game receives collected files only
#r               unsupported
stdout / stderr  Console.WriteLine / Console.Error.Write; expression values silent
plain            stream output
--json           separate stdout and stderr strings, including fragments before timeout
IPC_ERROR        16 MiB per encoded message, 64 MiB combined UTF-8 output in JSON mode
                 use plain streaming for larger results. Output queue overflow fails the call
COMPILE_ERROR    diagnostics with source location when available
SCRIPT_ERROR     unhandled failure unless a specific Runtime code applies
```

## Script scope

```csharp
// Implicit imports; add others explicitly. Qualify or alias ambiguous types.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Verse;
using RimWorld;
using UnityEngine;
using RwhRuntime;
```

```text
references    installed game + active mod assemblies + Runtime
per exec      fresh compilation, imports and variables
per Run       live objects, mutations, subscriptions and detached work may persist
cleanup       script owns subscriptions, background work and disposables
mod edits     relaunch to load changes
thread        game thread on entry and ordinary await; keep game API there
              Task.Run / ConfigureAwait(false) may leave the game thread
```

## Timing and cancellation

```csharp
// RwhRuntime.Rwh
CancellationToken CancellationToken { get; }
Task WaitFrames(int count = 1); // subsequent game updates, even paused
Task WaitTicks(int count = 1);  // actual simulation ticks, preserves pause
// Both: 0 checks cancellation then returns; negative throws ArgumentOutOfRangeException.
// Cancellation works while paused. Wall time cannot substitute for missing updates or ticks.
```

```csharp
Rwh.CancellationToken.ThrowIfCancellationRequested(); // inside loops
await Task.Delay(500, Rwh.CancellationToken);          // wall time
```

```text
--timeout N    override Run limit, seconds from acceptance including compilation and awaits
0              disable timeout
EXEC_TIMEOUT   cooperative cancellation, also requested on Ctrl+C or disconnect
EXEC_BUSY      single slot held through awaited work and cancellation
detached work  may outlive exec and lose output
disconnect     outcome uncertain; check state before retrying mutations, no rollback
```

## Screen

```csharp
// Rwh.Screen
(int Width, int Height) Resolution { get; }
Task<string> Screenshot(string? fileName = null);
Task<string> Screenshot(int x, int y, int width, int height, string? fileName = null);
```

```csharp
var (width, height) = Rwh.Screen.Resolution;
Console.WriteLine($"{width} x {height}");
Console.WriteLine(await Rwh.Screen.Screenshot());
```

```text
rendering    visible or -NoWindow; -Headless: CAPABILITY_UNAVAILABLE for graphics only
coordinates  full PNG pixels, origin top left, +X right, +Y down; UI scale handled
bounds       points inside frame; positive crop dimensions, entire crop inside frame
timing       Screenshot waits for rendering after input; animations/loading may continue
output       print returned project-relative numbered Run path to readable PNG
fileName     basename with optional .png; paths rejected; collision throws IOException
automatic    skip occupied numbers
```

## Input

```csharp
// Rwh.Mouse
Task Move(int x, int y);
Task Down(MouseButton button = MouseButton.Left);
Task Up(MouseButton button = MouseButton.Left);
Task Click(int x, int y, MouseButton button = MouseButton.Left);
Task DoubleClick(int x, int y, MouseButton button = MouseButton.Left);
Task Drag(int x1, int y1, int x2, int y2, MouseButton button = MouseButton.Left);
Task Scroll(int steps);

// Rwh.Keyboard
Task Press(params KeyCode[] keys);
Task Down(KeyCode key);
Task Up(KeyCode key);
Task Type(string text);
```

```csharp
// Crop origin (400, 250), text field center (100, 50) inside crop
await Rwh.Mouse.Click(400 + 100, 250 + 50);
await Rwh.Keyboard.Press(KeyCode.LeftControl, KeyCode.A);
await Rwh.Keyboard.Type("Νέα αποικία");
Console.WriteLine(await Rwh.Screen.Screenshot(400, 250, 300, 100));
```

```text
await         completes after event processing; human input stays live
MouseButton   Left | Right | Middle
pointer       persists across calls until virtual or physical movement; OS cursor stays human-controlled
Scroll        under pointer, positive up
Drag          spans multiple frames
Press         keys down in order, up in reverse
Type          Unicode, independent of layout
holds         keep Down/Up in one script; completion, failure or cancellation releases keys/buttons
```

## DPA

Enable Dubs Performance Analyzer and dependencies as ordinary [profile mods](configuration.md).

```csharp
// Rwh.DPA, method types from System.Reflection
void Start(Type type, DpaMode mode = DpaMode.Tick);
void Start(MethodInfo method, DpaMode mode = DpaMode.Tick);
void Start(IEnumerable<MethodInfo> methods, DpaMode mode = DpaMode.Tick);
DpaSnapshot Snapshot();
void Reset();
Task Stop();

enum DpaMode { Tick, Update } // simulation ticks | frames
record DpaSnapshot(DpaMode Mode, int Cycles, IReadOnlyList<DpaEntry> Entries);
record DpaEntry(MethodBase Method, string Label, double TotalMs, double AverageMs,
                double MaxMs, long TotalCalls, int MaxCalls);
// AverageMs includes idle cycles. MaxMs and MaxCalls are per-cycle maxima.
```

```csharp
// Start in a loaded game. Substitute the active mod type and overload.
var target = typeof(MyMod.Worker).GetMethod("Calculate", new[] { typeof(int) });
Rwh.DPA.Start(target ?? throw new MissingMethodException());
```

```csharp
// Separate exec after exercising the target during the sampled phase.
var sample = Rwh.DPA.Snapshot();
Console.WriteLine(sample.Cycles);
foreach (var row in sample.Entries)
    Console.WriteLine($"{row.Label} {row.TotalCalls} {row.TotalMs}");
```

```csharp
await Rwh.DPA.Stop(); // also ends measurements started in the native UI
```

```text
first call    active assembly check: DPA_UNAVAILABLE (inactive) | DPA_INCOMPATIBLE (API)
Start(Type)   DPA settings and method discovery; DPA controls grouping
Start(method) exact overload; direct script calls may miss native sampling phase
DPA_BUSY      one measurement shared with UI; survives exec success, failure and cancellation
Snapshot      independent copy, up to 2000 completed cycles; empty: 0 cycles, no entries
verify        check actual calls against workload and Player.log diagnostics
Reset         clear samples, keep instrumentation
await Stop    clear history and patches, retain copied snapshots; restart immediately on success
failure       DPA_CLEANUP_FAILED if cleanup unconfirmed
```

## Lib

`.agents/skills/rwh/lib/*.csx`: one `static class` per file, no state between exec. Load what the script uses; the path is relative to the script like any `#load`.

```csharp
#load ".agents/skills/rwh/lib/RwhGame.csx"
#load ".agents/skills/rwh/lib/RwhTime.csx"

var map = await RwhGame.Start();   // Flat map, paused
await RwhTime.Step(60);
```

```text
modules    RwhTime RwhGame RwhPawns RwhThings RwhSnapshot RwhInput RwhScreen
cells      RwhInput and RwhScreen take IntVec3 cells; Rwh.Mouse stays pixels
pause      every member leaves the game paused; time moves only via Step, Play, Run
errors     an argument failure is ArgumentException surfaced as SCRIPT_ERROR with the message; kernel codes pass through
```

### RwhTime

```csharp
void Pause();
Task Step(int ticks);                     // exact, one DoSingleTick per frame, about Normal speed
Task<Result> Play(int maxTicks, Func<bool> until = null, TimeSpeed speed = TimeSpeed.Normal, int checkEvery = 50);
IDisposable Run(TimeSpeed speed = TimeSpeed.Normal); // unpauses, Dispose pauses
string Cause();                           // what forces a pause now, or null
int Tick { get; }  int Frame { get; }  TimeSpeed Speed { get; }  bool Paused { get; }
record Result(bool Reached, int Ticks, string StalledBy = null);
```

```text
Play       fast, approximate: until is evaluated every checkEvery ticks, stops at maxTicks; Ticks is the actual count
StalledBy  a force-pausing window, LongEvent or TilePicker ends Play early with its name; null when not stalled
Run        using (RwhTime.Run(TimeSpeed.Ultrafast)) { await Rwh.WaitTicks(30); }
```

### RwhGame

```csharp
Task<Map> Start(RwhGame.MapKind kind = RwhGame.MapKind.Flat, int? seed = null, IntVec2? size = null, bool incidents = false);
Task<Map> Load(string save = null);       // null: newest
void Save(string name);
IReadOnlyList<string> Saves { get; }      // newest first
void ExitToMenu();
enum RwhGame.MapKind { Flat, Natural }
```

```text
Flat       64x64 soil, nothing on it; RwhFlat generator and RwhBarren biome registered in DefDatabase
Natural    vanilla Base_Player map, no colonists
seed       same seed, same map; incidents false silences the storyteller (DebugSettings.enableStoryteller)
Start      replaces a running game unsaved; a Flat save loads without a prior Start
Save       throws IOException when the file was not written (see Player.log)
```

### RwhPawns

```csharp
IReadOnlyList<Pawn> List();               // player colonists on the map
Pawn Get(string nameOrId);                // LabelShort, full name or id; an error lists candidates
string Info(Pawn pawn);                   // job, queue, carry, inventory, mood, hediffs, work
string Info(IEnumerable<Pawn> pawns);     // one line each
Pawn Spawn(PawnKindDef kind = null, IntVec3 cell = default, Faction faction = null); // Colonist of the player
void Remove(Pawn pawn);
void Heal(Pawn pawn);
void SetWork(Pawn pawn, WorkTypeDef work, int priority); // 1 highest, 0 off; turns on manual priorities; throws when incapable
Job NextJob<TJobGiver>(Pawn pawn) where TJobGiver : ThinkNode_JobGiver, new(); // query only, nothing starts
void SetJob(Pawn pawn, Job job);          // current job and queue dropped
void ClearJob(Pawn pawn);                 // job and queue ended
```

```text
NextJob    RwhPawns.NextJob<JobGiver_Haul>(pawn) is null without a stockpile; other factions: map.mapPawns.AllPawnsSpawned
```

### RwhThings

```csharp
Thing Spawn(ThingDef def, IntVec3 cell, int count = 1, ThingDef stuff = null, Rot4? rotation = null);
Thing Spawn(string defName, IntVec3 cell, int count = 1, string stuff = null, Rot4? rotation = null); // close matches on a miss
void Remove(Thing thing);
IEnumerable<Thing> Find(string defName = null, IntVec3? cell = null, ThingDef def = null); // spawned only
Thing Get(int thingId);                   // also inside inventories, carry slots and building containers
IEnumerable<Thing> Held();                // everything off the grid
string Info(Thing thing);                 // id, def, stuff, count, pos, rot, spawned, holder, forbidden, reserved
```

```csharp
var steel = RwhThings.Spawn(ThingDefOf.Steel, pawn.Position + new IntVec3(2, 0, 0), 75);
var same = RwhThings.Get(steel.thingIDNumber);  // next exec, also once carried
```

```text
Spawn      count above the stack limit throws; pawn defs point to RwhPawns.Spawn
move       never thing.Position = (the thing grid desyncs silently): Remove and Spawn again
```

### RwhSnapshot

```csharp
RwhSnapshot.Token Take();
IReadOnlyList<Change> Diff(RwhSnapshot.Token before);
enum RwhSnapshot.ChangeKind { Added, Removed, Moved, Count, Holder, Forbidden, Job, Downed }
record Change(int Id, string Def, ChangeKind Kind, string From, string To, bool IsPawn);
```

```text
Take       spawned and held things and pawns of the map; the Token is valid for this exec
RwhSnapshot.Diff  only changed entries, one per thing or pawn, by priority Holder, Count, Forbidden, Downed, Job, Moved:
           a hauled stack is Holder, not Removed; empty list: nothing changed
IsPawn     pawn movement and job switches; filter with Where(c => !c.IsPawn)
```

### RwhInput and RwhScreen

```csharp
// RwhInput
Task Click(IntVec3 cell, MouseButton button = MouseButton.Left);
Task Drag(IntVec3 from, IntVec3 to);
Task Hover(IntVec3 cell);

// RwhScreen
void Jump(IntVec3 cell);
Task<string> Shot(IntVec3? cell = null, IntVec2? size = null, string fileName = null); // crop of size pixels, default 3 cells
```

```csharp
RwhScreen.Jump(cell);
await RwhInput.Click(cell);
Console.WriteLine(await RwhScreen.Shot(cell));
```

```text
Headless   Click, Drag, Hover and Shot: CAPABILITY_UNAVAILABLE; Jump works
```
