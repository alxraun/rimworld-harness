// parents: @.frostline/graph/m-readiness.xml, @.frostline/graph/m-adaptation.xml
using UnityStubs.Rendering;
using Verse;
using Verse.Steam;
using Waylith;

namespace RwhRuntime;

internal static class Game
{
    internal static bool Initialized { get; private set; }
    internal static bool Adapted { get; private set; }
    internal static bool Headless { get; private set; }
    internal static bool Rendering { get; private set; }
    internal static string[]? OrderedMods { get; private set; }

    private static UIRoot? lastUi;

    internal static void OnBoot()
    {
        Initialized = true;
        OrderedMods = LoadedModManager.RunningMods.Select(m => m.PackageId).ToArray();
        Headless = EngineApplication.Instance.Headless;
        if (!Headless)
        {
            Current.Root.StartCoroutine(VerifyRendering());
        }
    }

    private static System.Collections.IEnumerator VerifyRendering()
    {
        while (!Rendering)
        {
            var backend = ScreenCaptureBackend.Current;
            backend?.RequestCapture();
            yield return new UnityEngine.WaitForEndOfFrame();
            Rendering = backend != null && backend.TryReadScreen(out _, out int w, out int h) && w > 0 && h > 0;
            if (!Rendering)
                for (int i = 0; i < 30; i++) yield return null;
        }
    }

    internal static void AfterUpdate()
    {
        VirtualInput.AfterUpdate();
        if (Current.Root?.uiRoot is { } ui && ui != lastUi)
        {
            lastUi = ui;
            try
            {
                if (ui is UIRoot_Entry && !SteamManager.Initialized) DismissSteamNotice();
                Adapted = true;
            }
            catch (Exception ex)
            {
                Adapted = false;
                Session.Log($"Runtime adaptation failed: {ex}");
            }
        }
        GameScheduler.Frame();
    }

    private static void DismissSteamNotice()
    {
        // UIRoot_Entry.Init wires Quit to button A. Ignore just closes the box.
        var notice = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().FirstOrDefault(
            box => box.GetType() == typeof(Dialog_MessageBox)
                && box.text.ToString() == "SteamClientMissing".Translate().ToString()
                && box.buttonAText == "Quit".Translate().ToString()
                && box.buttonBText == "Ignore".Translate().ToString()
                && box.buttonBAction == null && box.buttonCText == null);
        if (notice is null) return;
        notice.Close(doCloseSound: false);
        if (notice.IsOpen) throw new InvalidOperationException("SteamClientMissing remained open.");
        Session.Log("SteamClientMissing: closed the recognized Steam notice via Ignore.");
    }

    internal static void Shutdown() => Root.Shutdown();
    internal static Task ReleaseInput() => VirtualInput.Release();
}
