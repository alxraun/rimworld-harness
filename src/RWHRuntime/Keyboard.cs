// parents: @.frostline/graph/m-keyboard.xml
using System.Reflection;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace RWHRuntime;

public static partial class Rwh
{
    public static class Keyboard
    {
        private delegate bool ResolveKey(KeyCode key, out ButtonControl? control);
        private static readonly ResolveKey resolve = typeof(Input)
            .GetMethod("TryGetKeyControl", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<ResolveKey>();

        public static Task Down(KeyCode key) => VirtualInput.Send(Edge(key, true));
        public static Task Up(KeyCode key) => VirtualInput.Send(Edge(key, false));

        public static Task Press(params KeyCode[] keys)
        {
            ArgumentNullException.ThrowIfNull(keys);
            if (keys.Length == 0) throw new ArgumentException("Expected one or more keys.", nameof(keys));
            return VirtualInput.Send(keys.Select(k => Edge(k, true))
                .Concat(keys.Reverse().Select(k => Edge(k, false))).ToArray());
        }

        public static Task Type(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            return VirtualInput.Send(() =>
            {
                foreach (char c in text) InputSystem.QueueTextInput(c);
            });
        }

        private static Action Edge(KeyCode key, bool down)
        {
            if (!resolve(key, out var control) || control is not KeyControl target)
                throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown keyboard key.");
            return () => VirtualInput.Change(target, state => InputSystem.QueueKeyChange(target.keyCode, state), down);
        }
    }
}
