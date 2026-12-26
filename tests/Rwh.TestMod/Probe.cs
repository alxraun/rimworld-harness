// parents: @.frostline/graph/ss-computer-use.xml, @.frostline/graph/m-dpa.xml, @.frostline/graph/m-adaptation.xml
using System.Runtime.CompilerServices;
using UnityEngine;
using Verse;

namespace TestMod;

public static class Probe
{
    public static ProbeWindow Open()
    {
        var window = new ProbeWindow();
        Find.WindowStack.Add(window);
        return window;
    }

    public static void ReportError()
    {
        try { throw new InvalidOperationException("RWH_TEST_EXCEPTION"); }
        catch (InvalidOperationException error) { Log.Error(error.ToString()); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Calculate(int value)
    {
        Thread.SpinWait(2000);
        return value + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Calculate(string value) => value.Length;

    private static int Secret() => 7;

    // Detached-task gate and the thread the window is drawn on (checks runtime checks).
    public static TaskCompletionSource<bool>? Gate;
    public static volatile bool SignalSeen;
    public static volatile int MainThreadId;
    public static object? Hold;
}

public sealed class ProbeWindow : Window
{
    private static readonly Rect button = new(12, 18, 220, 90);
    private static readonly Rect textField = new(12, 130, 220, 35);

    public override Vector2 InitialSize => new(280, 220);
    // Key events reach a window only while it holds focus.
    public ProbeWindow() => focusWhenOpened = true;
    public static Vector2 ButtonLocal => button.center;
    public static Vector2 TextLocal => textField.center;

    public bool Changed { get; private set; }
    public string TextValue { get; private set; } = "Original";
    public List<string> Events { get; } = [];
    public (int X, int Y) ButtonCenter => Center(button);
    public (int X, int Y) TextCenter => Center(textField);

    private (int X, int Y) Center(Rect target) =>
        (Mathf.RoundToInt((windowRect.x + Margin + target.center.x) * Prefs.UIScale),
         Mathf.RoundToInt((windowRect.y + Margin + target.center.y) * Prefs.UIScale));

    public override void DoWindowContents(Rect inRect)
    {
        Probe.MainThreadId = Thread.CurrentThread.ManagedThreadId;
        var e = Event.current;
        if (e.type is not (EventType.Repaint or EventType.Layout or EventType.Used))
            Events.Add($"{e.type} {e.keyCode} {e.button} {e.clickCount} {e.mousePosition} {e.delta}");
        if (Widgets.ButtonInvisible(button, doMouseoverSound: false))
            Changed = !Changed;
        Widgets.DrawBoxSolid(button, Changed ? Color.green : Color.red);
        TextValue = Widgets.TextField(textField, TextValue);
    }
}
