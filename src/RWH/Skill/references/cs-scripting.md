# Live C# · {version}

## Invocation

```sh
rwh exec 'Console.WriteLine(Current.ProgramState);'
rwh exec --file scenario.csx
rwh exec --json --timeout 15 <<'CS'
await RWH.WaitFrames(2);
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
using RWHRuntime;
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
// RWHRuntime.RWH
CancellationToken CancellationToken { get; }
Task WaitFrames(int count = 1); // subsequent game updates, even paused
Task WaitTicks(int count = 1);  // actual simulation ticks, preserves pause
// Both: 0 checks cancellation then returns; negative throws ArgumentOutOfRangeException.
// Cancellation works while paused. Wall time cannot substitute for missing updates or ticks.
```

```csharp
RWH.CancellationToken.ThrowIfCancellationRequested(); // inside loops
await Task.Delay(500, RWH.CancellationToken);          // wall time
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
// RWH.Screen
(int Width, int Height) Resolution { get; }
Task<string> Screenshot(string? fileName = null);
Task<string> Screenshot(int x, int y, int width, int height, string? fileName = null);
```

```csharp
var (width, height) = RWH.Screen.Resolution;
Console.WriteLine($"{width} x {height}");
Console.WriteLine(await RWH.Screen.Screenshot());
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
// RWH.Mouse
Task Move(int x, int y);
Task Down(MouseButton button = MouseButton.Left);
Task Up(MouseButton button = MouseButton.Left);
Task Click(int x, int y, MouseButton button = MouseButton.Left);
Task DoubleClick(int x, int y, MouseButton button = MouseButton.Left);
Task Drag(int x1, int y1, int x2, int y2, MouseButton button = MouseButton.Left);
Task Scroll(int steps);

// RWH.Keyboard
Task Press(params KeyCode[] keys);
Task Down(KeyCode key);
Task Up(KeyCode key);
Task Type(string text);
```

```csharp
// Crop origin (400, 250), text field center (100, 50) inside crop
await RWH.Mouse.Click(400 + 100, 250 + 50);
await RWH.Keyboard.Press(KeyCode.LeftControl, KeyCode.A);
await RWH.Keyboard.Type("Νέα αποικία");
Console.WriteLine(await RWH.Screen.Screenshot(400, 250, 300, 100));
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
// RWH.DPA, method types from System.Reflection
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
RWH.DPA.Start(target ?? throw new MissingMethodException());
```

```csharp
// Separate exec after exercising the target during the sampled phase.
var sample = RWH.DPA.Snapshot();
Console.WriteLine(sample.Cycles);
foreach (var row in sample.Entries)
    Console.WriteLine($"{row.Label} {row.TotalCalls} {row.TotalMs}");
```

```csharp
await RWH.DPA.Stop(); // also ends measurements started in the native UI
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
