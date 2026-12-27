// parents: @.frostline/graph/p-rwh.xml

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Rwh.Protocol;

/// <summary>
/// Structured debug logging seam shared by the host, the supervisor and the game runtime.
/// Emission is gated by the RWH_DEBUG environment variable and routed through <see cref="Sink"/>,
/// which each process entry point binds to its own log file.
/// </summary>
public static class Log
{
    /// <summary>Overrides the RWH_DEBUG gate for tests. Null means "decide from the environment".</summary>
    public static bool? Enabled;

    /// <summary>Process-local destination. Null discards lines; entry points bind their own log file.</summary>
    public static Action<string>? Sink;

    static readonly bool Env = Environment.GetEnvironmentVariable("RWH_DEBUG") is "1" or "true";

    public static bool IsEnabled => Enabled ?? Env;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Debug(string @event, params (string key, object value)[] vars) => Emit("DEBUG", @event, vars);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Info(string @event, params (string key, object value)[] vars) => Emit("INFO", @event, vars);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Warning(string @event, params (string key, object value)[] vars) => Emit("WARNING", @event, vars);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Error(string @event, Exception? exception = null, params (string key, object value)[] vars)
    {
        var all = exception == null ? vars : [.. vars, ("exception", exception.GetType().Name), ("message", exception.Message)];
        Emit("ERROR", @event, all);
    }

    static void Emit(string level, string @event, (string key, object value)[] vars)
    {
        if (!IsEnabled) return;
        string payload;
        try { payload = $"[{Origin()}][{level}] {@event} {FormatVars(vars)}"; }
        catch (Exception e) { payload = $"[?][ERROR] log.format.exception VARIABLES: {{type={e.GetType().Name}}}"; }
        try { Sink?.Invoke(payload); }
        catch { /* a broken sink must never take the caller down */ }
    }

    static string FormatVars((string key, object value)[] vars)
    {
        if (vars.Length == 0) return "VARIABLES: {}";
        var sb = new StringBuilder("VARIABLES: {");
        for (int i = 0; i < vars.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(vars[i].key).Append('=').Append(Format(vars[i].value));
        }
        return sb.Append('}').ToString();
    }

    static string Format(object? value) => value switch
    {
        null => "",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        Exception e => e.GetType().Name,
        _ => value.ToString() ?? "",
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Origin()
    {
        var method = new StackFrame(3, false).GetMethod();
        if (method?.DeclaringType == null) return "?:?";
        return $"{method.DeclaringType.Name}:{method.Name}";
    }
}
