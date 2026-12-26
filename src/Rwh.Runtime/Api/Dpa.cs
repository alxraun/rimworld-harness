// parents: @.frostline/graph/m-dpa.xml
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Verse;

namespace RwhRuntime;

public enum DpaMode { Tick, Update }

public sealed record DpaSnapshot(DpaMode Mode, int Cycles, IReadOnlyList<DpaEntry> Entries);

public sealed record DpaEntry(MethodBase Method, string Label, double TotalMs, double AverageMs, double MaxMs,
    long TotalCalls, int MaxCalls);

public static partial class Rwh
{
    public static class DPA
    {
        private static readonly Lazy<AnalyzerApi> session = new(AnalyzerApi.Discover);

        public static void Start(Type type, DpaMode mode = DpaMode.Tick) =>
            session.Value.Begin(() => session.Value.TypeMethods(type, false).ToArray(), mode);

        public static void Start(MethodInfo method, DpaMode mode = DpaMode.Tick) =>
            session.Value.Begin(() => [method], mode);

        public static void Start(IEnumerable<MethodInfo> methods, DpaMode mode = DpaMode.Tick) =>
            session.Value.Begin(methods.ToArray, mode);

        public static DpaSnapshot Snapshot() => session.Value.Snapshot();
        public static void Reset() => session.Value.ResetProfiles();
        public static Task Stop() => session.Value.Stop();
    }
}

// Bind only the active DPA mod, once. No compiler reference to Harmony or DPA.
internal sealed class AnalyzerApi
{
    internal static AnalyzerApi Discover()
    {
        var assembly = LoadedModManager.RunningMods
            .SelectMany(mod => mod.assemblies.loadedAssemblies)
            .FirstOrDefault(a => a.GetName().Name == "PerformanceAnalyzer");
        if (assembly is null)
            throw new RuntimeException("DPA_UNAVAILABLE", "Dubs Performance Analyzer is not active.");
        try { return new AnalyzerApi(assembly); }
        catch (Exception ex)
        {
            throw new RuntimeException("DPA_INCOMPATIBLE", $"{assembly.GetName()}: {ex.Message}");
        }
    }

    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static FieldInfo Field(Type owner, string name, Type expected, BindingFlags flags)
    {
        var field = owner.GetField(name, flags);
        return field?.FieldType == expected ? field : throw new MissingFieldException(owner.FullName, name);
    }

    private static MethodInfo Method(Type owner, string name, BindingFlags flags, Type result, params Type[] args)
    {
        var method = owner.GetMethod(name, flags, args);
        return method?.ReturnType == result ? method : throw new MissingMethodException(owner.FullName, name);
    }

    private static T Bind<T>(Type owner, string name) where T : Delegate
    {
        var invoke = typeof(T).GetMethod("Invoke")!;
        return Method(owner, name, Static, invoke.ReturnType,
            invoke.GetParameters().Select(p => p.ParameterType).ToArray()).CreateDelegate<T>();
    }

    private readonly ConstructorInfo window;
    private readonly FieldInfo running, patched, label, method, index, times, hits;
    private readonly MethodInfo category, profiles, harmony, getPatches;
    private readonly Func<bool> cleaning;
    private readonly Func<int> cycles;
    private readonly Action<bool> pause;
    private readonly Action end, resetTab, cleanup;
    private readonly Action<Type, IEnumerable<MethodInfo>> updateMethods;
    private readonly Action<string> select;
    private readonly (Type Target, string Name) tick, update;
    internal readonly Func<Type, bool, IEnumerable<MethodInfo>> TypeMethods;
    internal readonly Action ResetProfiles;

    private AnalyzerApi(Assembly assembly)
    {
        Type Profiling(string name) => assembly.GetType("Analyzer.Profiling." + name, true)!;
        var analyzer = Profiling("Analyzer");
        var gui = Profiling("GUIController");
        var mod = assembly.GetType("Analyzer.Modbase", true)!;
        var windowType = assembly.GetType("Analyzer.Window_Analyzer", true)!;
        var profiler = Profiling("Profiler");
        var categoryType = Profiling("Category");
        var entryType = Profiling("Entry");

        if (!typeof(Window).IsAssignableFrom(windowType) || !categoryType.IsEnum ||
            !Enum.IsDefined(categoryType, "Tick") || !Enum.IsDefined(categoryType, "Update"))
            throw new TypeLoadException("Expected the native DPA window and Tick/Update categories.");
        window = windowType.GetConstructor(Type.EmptyTypes) ?? throw new MissingMethodException(windowType.FullName, ".ctor");
        Method(windowType, "PreOpen", Instance, typeof(void));
        running = Field(analyzer, "currentlyProfiling", typeof(bool), Static);
        patched = Field(mod, "isPatched", typeof(bool), Static);
        cleaning = Bind<Func<bool>>(analyzer, "get_CurrentlyCleaningUp");
        cycles = Bind<Func<int>>(analyzer, "get_GetCurrentLogCount");
        pause = Bind<Action<bool>>(analyzer, "set_CurrentlyPaused");
        end = Bind<Action>(analyzer, "EndProfiling");
        cleanup = Bind<Action>(analyzer, "CleanupBackground");
        ResetProfiles = Bind<Action>(gui, "ResetProfilers");
        resetTab = Bind<Action>(gui, "ResetToSettings");
        select = Bind<Action<string>>(gui, "SwapToEntry");
        category = Method(gui, "get_CurrentCategory", Static, categoryType);
        TypeMethods = Bind<Func<Type, bool, IEnumerable<MethodInfo>>>(Profiling("Utility"), "GetTypeMethods");
        updateMethods = Bind<Action<Type, IEnumerable<MethodInfo>>>(Profiling("MethodTransplanting"), "UpdateMethods");
        var dictionary = typeof(ConcurrentDictionary<,>).MakeGenericType(typeof(string), profiler);
        profiles = Method(Profiling("ProfileController"), "get_Profiles", Static, dictionary);
        method = Field(profiler, "meth", typeof(MethodBase), Instance);
        label = Field(profiler, "label", typeof(string), Instance);
        index = Field(profiler, "currentIndex", typeof(uint), Instance);
        times = Field(profiler, "times", typeof(double[]), Instance);
        hits = Field(profiler, "hits", typeof(int[]), Instance);
        if (Field(profiler, "RECORDS_HELD", typeof(int), Static).GetRawConstantValue() is not 2000)
            throw new InvalidOperationException("Expected a 2000-cycle DPA window.");
        var harmonyType = mod.GetProperty("Harmony", Static)?.PropertyType;
        if (harmonyType?.FullName != "HarmonyLib.Harmony") throw new MissingMemberException("Modbase.Harmony");
        harmony = Method(mod, "get_Harmony", Static, harmonyType);
        getPatches = Method(harmonyType, "GetPatchedMethods", Instance, typeof(IEnumerable<MethodBase>));

        var entryName = Field(entryType, "name", typeof(string), Instance);
        (Type, string) Custom(string mode)
        {
            var type = Profiling("CustomProfilers" + mode);
            var entry = type.GetCustomAttribute(entryType) ?? throw new MissingMemberException(type.FullName, "Entry");
            return (type, (string)entryName.GetValue(entry)!);
        }
        tick = Custom("Tick");
        update = Custom("Update");
    }

    private IDictionary Profiles => (IDictionary)profiles.Invoke(null, null)!;

    internal void Begin(Func<MethodInfo[]> getTargets, DpaMode mode)
    {
        if ((bool)running.GetValue(null)! || cleaning() || stopping)
            throw new RuntimeException("DPA_BUSY", "An active DPA measurement must be stopped first.");
        var entry = mode switch
        {
            DpaMode.Tick => tick,
            DpaMode.Update => update,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        // Native type selection changes DPA's bookkeeping. Do it once, after the busy guard.
        var targets = getTargets();
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Any(t => t == null)) throw new ArgumentException("Expected non-null methods.");
        var native = (Window)window.Invoke(null);
        native.PreOpen();
        pause(false);
        updateMethods(entry.Target, targets);
        select(entry.Name);
        ResetProfiles();
    }

    internal DpaSnapshot Snapshot()
    {
        var mode = category.Invoke(null, null)!.ToString() == "Tick" ? DpaMode.Tick : DpaMode.Update;
        int count = cycles();
        var entries = new List<DpaEntry>();
        if (count != 0)
        {
            // Read completed cycles directly. DPA's GUI log is refreshed asynchronously.
            foreach (object profile in Profiles.Values)
            {
                var ms = (double[])times.GetValue(profile)!;
                var calls = (int[])hits.GetValue(profile)!;
                int next = (int)(uint)index.GetValue(profile)!;
                double total = 0, max = 0;
                long totalCalls = 0;
                int maxCalls = 0;
                for (int offset = 1; offset <= count; offset++)
                {
                    int i = (next + ms.Length - offset) % ms.Length;
                    total += ms[i];
                    totalCalls += calls[i];
                    max = Math.Max(max, ms[i]);
                    maxCalls = Math.Max(maxCalls, calls[i]);
                }
                if (totalCalls == 0) continue;
                entries.Add(new((MethodBase)method.GetValue(profile)!, (string)label.GetValue(profile)!,
                    total, total / count, max, totalCalls, maxCalls));
            }
        }
        return new(mode, count, entries.AsReadOnly());
    }

    private bool stopping;

    internal async Task Stop()
    {
        if (stopping) throw new RuntimeException("DPA_BUSY", "DPA cleanup is already in progress.");
        stopping = true;
        try
        {
            end();
            resetTab();
            ResetProfiles();
            // Native Cleanup() discards its Task. Await the very same worker directly
            // so an initially false CurrentlyCleaningUp cannot complete Stop early.
            if (!cleaning()) await Task.Run(cleanup);
            else while (cleaning()) await Task.Yield();
            // Native CleanupBackground clears profiles, IL profilers, logs and entries but
            // deliberately never resets currentLogCount while patches may still advance it.
            // History is cleared here, after the worker confirms cleanup, by the same native
            // ResetProfilers used by the UI: RefreshLogCount zeroes the counter and clears
            // Analyzer.logs, so the full-history invariant below can hold on native state.
            ResetProfiles();
            var owner = harmony.Invoke(null, null);
            var remaining = (IEnumerable<MethodBase>)getPatches.Invoke(owner, null)!;
            if (cleaning() || (bool)running.GetValue(null)! || (bool)patched.GetValue(null)! ||
                Profiles.Count != 0 || cycles() != 0 || remaining.Any())
                throw new InvalidOperationException("DPA still owns profile data or patches.");
        }
        catch (Exception ex)
        {
            throw new RuntimeException("DPA_CLEANUP_FAILED", ex.GetBaseException().Message);
        }
        finally { stopping = false; }
    }
}
