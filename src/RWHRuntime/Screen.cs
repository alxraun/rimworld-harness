// parents: @.frostline/graph/m-screen.xml
using System.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityStubs.Rendering;
using Verse;

namespace RWHRuntime;

public static partial class Rwh
{
    public static class Screen
    {
        public static (int Width, int Height) Resolution
        {
            get
            {
                if (!Game.Rendering) throw Unavailable();
                return (UnityEngine.Screen.width, UnityEngine.Screen.height);
            }
        }

        public static Task<string> Screenshot(string? fileName = null) => Capture(null, fileName);

        public static Task<string> Screenshot(int x, int y, int width, int height, string? fileName = null) =>
            Capture((x, y, width, height), fileName);

        private static RuntimeException Unavailable() =>
            new("CAPABILITY_UNAVAILABLE", "Rendered game frames are unavailable.");

        private static async Task<string> Capture((int X, int Y, int Width, int Height)? area, string? name)
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (name != null && (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
                name.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new ArgumentException("Expected a file name without a directory.", nameof(name));
            if (name != null && !name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                name += ".png";

            Validate(area, Resolution);
            var frame = new TaskCompletionSource<(byte[] Pixels, int Width, int Height)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            // The readback is valid only inside the engine's end-of-frame callback.
            Current.Root.StartCoroutine(ReadFrame(frame, CancellationToken));
            var (pixels, width, height) = await frame.Task.WaitAsync(CancellationToken);
            if (area is { } region)
            {
                Validate(region, (width, height));
                int bytes = checked(region.Width * 4);
                var result = new byte[checked(bytes * region.Height)];
                for (var row = 0; row < region.Height; row++)
                    Buffer.BlockCopy(pixels, ((row + region.Y) * width + region.X) * 4, result, row * bytes, bytes);
                (pixels, width, height) = (result, region.Width, region.Height);
            }

            var png = ImageConversion.EncodeArrayToPNG(pixels, GraphicsFormat.R8G8B8A8_UNorm, (uint)width, (uint)height);
            var directory = Path.Combine(Session.RunDirectory, "screenshots");
            Directory.CreateDirectory(directory);
            for (long index = 1; ; index++)
            {
                CancellationToken.ThrowIfCancellationRequested();
                string file = name ?? $"{index:D4}.png";
                string path = Path.Combine(directory, file);
                FileStream stream;
                try { stream = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
                catch (IOException) when (name is null && Path.Exists(path)) { continue; }
                using (stream) stream.Write(png);
                return $".rwh/runs/{Session.Run:D4}/screenshots/{file}";
            }
        }

        private static void Validate((int X, int Y, int Width, int Height)? area, (int Width, int Height) frame)
        {
            if (area is { } r && (r.X < 0 || r.Y < 0 || r.Width <= 0 || r.Height <= 0 ||
                r.X > frame.Width - r.Width || r.Y > frame.Height - r.Height))
                throw new ArgumentOutOfRangeException(nameof(area), "The region must fit in the game frame.");
        }

        private static IEnumerator ReadFrame(
            TaskCompletionSource<(byte[] Pixels, int Width, int Height)> frame, CancellationToken token)
        {
            // Yield into the next update so the capture starts after input processing,
            // even when exec ran after the current frame's late update.
            yield return null;
            if (token.IsCancellationRequested) yield break;
            yield return new WaitForEndOfFrame();
            if (token.IsCancellationRequested) yield break;
            try
            {
                if (ScreenCaptureBackend.Current is { } backend &&
                    backend.TryReadScreen(out var pixels, out int width, out int height))
                    frame.SetResult((pixels, width, height));
                else
                    frame.SetException(Unavailable());
            }
            catch (Exception ex) { frame.SetException(ex); }
        }
    }
}
