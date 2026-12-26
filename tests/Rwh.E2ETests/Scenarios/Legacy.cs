// parents: @.frostline/graph/m-help.xml
namespace Rwh.E2ETests;

// Byte-exact legacy references that previous RWH releases installed into
// .agents/skills/rwh/references/ (parents comment stripped, version rendered). Used to verify that init retires unchanged
// copies and keeps edited ones.
public static class Legacy
{
    public static readonly Dictionary<string, string> Files = new()
    {
        ["scripting"] = """
        # Live C# scripts · 1.0.0

        Use a single argument for a short query, redirected stdin for a block or `rwh exec --file scenario.csx`. Without an argument, file or redirected input the command fails immediately. The following shell example waits for game updates without advancing a paused simulation.

        ```sh
        rwh exec --json --timeout 15 <<'CS'
        var initial = Current.ProgramState;
        await RWH.WaitFrames(2);
        Console.WriteLine($"{initial} -> {Current.ProgramState}");
        CS
        ```

        The CLI reads the entire source set before execution. `--file` and `#load` in stdin or an argument resolve from the invocation directory. A nested `#load` resolves from the containing file. Absolute paths work. **Use trusted sources** because nested directives can read host files outside the project with your permissions. The game receives the collected sources only. `#r` is unsupported.

        ## Names and state

        Scripts see the installed game, active mod assemblies and Runtime. These imports apply to every call.

        ```csharp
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

        Add other namespaces explicitly. Resolve ambiguous types with a qualified name or alias. User imports and variables end with each call. Objects retained by the game, event subscriptions and changes to the game may survive. The script owns its subscriptions, background tasks and disposable resources.

        ## Thread and lifetime

        The script starts on the game thread. Ordinary `await` returns there. Keep game API access on that thread when using `Task.Run` or `ConfigureAwait(false)`.

        ```csharp
        // RWHRuntime.RWH
        CancellationToken CancellationToken { get; }
        Task WaitFrames(int count = 1);
        Task WaitTicks(int count = 1);
        ```

        `WaitFrames` counts subsequent game updates including paused UI. For a completed render use [Screenshot](computer-use.md). `WaitTicks` counts actual simulation ticks and leaves pause unchanged. Zero completes immediately after checking cancellation. A negative count throws `ArgumentOutOfRangeException`. Both waits honor cancellation even on pause. An unavailable event source cannot be replaced with elapsed wall time.

        `--timeout SECONDS` overrides the Run's exec limit. Zero disables it. The clock starts at acceptance and includes compilation and awaits. Timeout, Ctrl+C or disconnect requests cooperative cancellation. In loops check `RWH.CancellationToken.ThrowIfCancellationRequested()`. Pass the token to cancellable operations such as `await Task.Delay(500, RWH.CancellationToken)`.

        One main script including awaited work holds the slot. `EXEC_BUSY` persists while the script is running or cancelling. Detached work can outlive the call and its output can be lost. An interrupted connection leaves the outcome uncertain. Repeating a mutating script can repeat its effects.

        ## Output

        Use `Console.WriteLine` or `Console.Error.Write` explicitly. Expression results are silent. Plain output streams. With `--json`, the response contains separate `stdout` and `stderr` strings, including fragments received before timeout. Compiler diagnostics identify the source location where available. Unhandled script failures produce `SCRIPT_ERROR` or the specific Runtime error code.

        """,
        ["computer-use"] = """
        # Input and images · 1.0.0

        Use a visible session or `rwh run -- -NoWindow`. In `-Headless` an operation requiring rendering returns `CAPABILITY_UNAVAILABLE`. Other script operations remain available.

        ```csharp
        var (width, height) = RWH.Screen.Resolution;
        Console.WriteLine($"{width} x {height}");
        Console.WriteLine(await RWH.Screen.Screenshot());
        ```

        Read coordinates directly from the full PNG. Pixel (0, 0) is at the top left. X grows right, Y down. Runtime accounts for UI scale. For a crop at (800, 400), add that offset to points in the crop before clicking. Points must be inside the frame. Regions need positive dimensions and must fit entirely.

        ```csharp
        // Example for a text field whose center is at (500, 300)
        await RWH.Mouse.Click(500, 300);
        await RWH.Keyboard.Press(KeyCode.LeftControl, KeyCode.A);
        await RWH.Keyboard.Type("Νέα αποικία");
        Console.WriteLine(await RWH.Screen.Screenshot(400, 250, 300, 100));
        ```

        Each awaited input operation finishes after its events have been processed. A subsequent screenshot waits for rendering after that input. Animations and asynchronous loading can continue. A successful capture returns a project-relative numbered Run path to a readable PNG. Print the path to pass it to the host. An optional basename accepts the .png extension and rejects directory paths. Existing names raise `IOException`. Automatic names skip occupied numbers.

        ```csharp
        // RWH.Screen
        (int Width, int Height) Resolution { get; }
        Task<string> Screenshot(string? fileName = null);
        Task<string> Screenshot(int x, int y, int width, int height, string? fileName = null);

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

        Buttons are Left, Right and Middle. Positive scroll goes up under the pointer. Drag moves over several frames. Virtual pointer position persists across calls until another virtual or physical movement. The system cursor stays under human control. Press sends keys in order and releases in reverse. Type sends Unicode independently of keyboard layout. Keep holds in one script. Completion, failure and cancellation release its virtual buttons and keys.

        """,
        ["profiling"] = """
        # Dubs Performance Analyzer · 1.0.0

        Activate DPA and its dependencies as ordinary mods in the [profile](configuration.md). The first API call checks the active assembly. `DPA_UNAVAILABLE` means DPA is inactive. `DPA_INCOMPATIBLE` means its API does not match.

        ## Measure a specific method

        Use a loaded game and a target that runs during the measured phase. For example, substitute the actual mod type and signature in this script.

        ```csharp
        var target = typeof(MyMod.Worker).GetMethod("Calculate", new[] { typeof(int) });
        RWH.DPA.Start(target ?? throw new MissingMethodException());
        ```

        Exercise the behavior in the game. The measurement survives script completion, exception or cancellation. The native DPA UI and other calls share it. A second Start gives `DPA_BUSY` until the active measurement ends. In a session shared with a human, Stop also affects measurements started from the UI.

        ```csharp
        var sample = RWH.DPA.Snapshot();
        Console.WriteLine($"{sample.Mode} {sample.Cycles}");
        foreach (var row in sample.Entries.OrderByDescending(e => e.TotalMs))
            Console.WriteLine($"{row.Label}: {row.TotalCalls} calls, {row.TotalMs} ms");
        ```

        Tick counts simulation ticks, Update counts frames. A call made directly by a script can fall outside the native sampling phase. A successful Start alone cannot establish that a method was measured. Compare the observed workload with actual calls in the snapshot and any relevant DPA diagnostics in the Run's Player.log.

        ## API

        ```csharp
        // RWH.DPA, method types from System.Reflection
        void Start(Type type, DpaMode mode = DpaMode.Tick);
        void Start(MethodInfo method, DpaMode mode = DpaMode.Tick);
        void Start(IEnumerable<MethodInfo> methods, DpaMode mode = DpaMode.Tick);
        DpaSnapshot Snapshot();
        void Reset();
        Task Stop();
        ```

        Type selection uses DPA's own settings and method discovery. Pass the exact MethodInfo to select an overload. DPA controls grouping. Snapshot returns an independent copy covering up to 2000 completed cycles. Empty windows have zero cycles and no entries. Each entry carries Method, Label, TotalMs, AverageMs per cycle including idle cycles, MaxMs per cycle, TotalCalls and MaxCalls per cycle.

        `RWH.DPA.Reset()` clears measurements while retaining instrumentation. `await RWH.DPA.Stop()` ends the session's measurement and waits for profiler history and patches to be cleared. A new Start can follow immediately after successful cleanup. `DPA_CLEANUP_FAILED` means completion could not be confirmed. Previously copied snapshots remain usable.

        """,
    };
}
