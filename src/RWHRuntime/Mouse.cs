// parents: @.frostline/graph/m-mouse.xml
using UnityEngine;
using UnityEngine.InputSystem;
using Waylith.Input;
using MouseDevice = UnityEngine.InputSystem.Mouse;

namespace RWHRuntime;

public enum MouseButton { Left, Right, Middle }

public static partial class Rwh
{
    public static class Mouse
    {
        public static Task Move(int x, int y) => VirtualInput.Send(Motion(x, y));
        public static Task Down(MouseButton button = MouseButton.Left) => VirtualInput.Send(Edge(button, true));
        public static Task Up(MouseButton button = MouseButton.Left) => VirtualInput.Send(Edge(button, false));
        public static Task Scroll(int steps) => VirtualInput.Send(() =>
            // The InputSystem -> Waylith bridge flips the sign: a queued +y reaches Verse as scroll down.
            // The contract is positive = up, which Verse reports as a positive scrollWheel delta.
            InputSystem.QueueMouseScroll(new Vector2(0, -steps), Position));

        public static Task Click(int x, int y, MouseButton button = MouseButton.Left) =>
            VirtualInput.Send(Motion(x, y), Edge(button, true), Edge(button, false));

        public static Task DoubleClick(int x, int y, MouseButton button = MouseButton.Left) =>
            VirtualInput.Send(Motion(x, y), Edge(button, true), Edge(button, false),
                Edge(button, true, 2), Edge(button, false));

        public static Task Drag(int x1, int y1, int x2, int y2, MouseButton button = MouseButton.Left)
        {
            var start = Motion(x1, y1);
            var end = Motion(x2, y2);
            int frames = Math.Clamp(Math.Max(Math.Abs(x1 - x2), Math.Abs(y1 - y2)) / 24, 2, 60);
            var actions = new List<Action> { start, Edge(button, true) };
            for (int i = 1; i < frames; i++)
                actions.Add(Motion(x1 + (x2 - x1) * i / frames, y1 + (y2 - y1) * i / frames));
            actions.Add(end);
            actions.Add(Edge(button, false));
            return VirtualInput.Send(actions.ToArray());
        }

        private static Vector2 Position => MouseDevice.current.position.ReadValue();

        private static Action Motion(int x, int y)
        {
            var (width, height) = Screen.Resolution;
            if ((uint)x >= width || (uint)y >= height)
                throw new ArgumentOutOfRangeException(nameof(x), "Point outside the game frame.");
            // Match WindowInputBridge.ToUnityMousePosition. The game handles UI scaling.
            return () => InputSystem.QueueMouseMove(new Vector2(x, height - 1 - y));
        }

        private static Action Edge(MouseButton button, bool down, int clicks = 1)
        {
            var device = MouseDevice.current;
            var control = button switch
            {
                MouseButton.Left => device.leftButton,
                MouseButton.Right => device.rightButton,
                MouseButton.Middle => device.middleButton,
                _ => throw new ArgumentOutOfRangeException(nameof(button))
            };
            return () => VirtualInput.Change(control, Send, down);

            void Send(bool pressed)
            {
                // ImguiDispatch reads counts from Waylith's event list and edges from Unity.
                // Leave the physical device's own click tracker untouched.
                if (pressed && clicks == 2)
                {
                    var events = (IList<InputEvent>)InputState.EventsThisFrame;
                    events.Add(new InputEvent(InputEventType.MouseDown)
                    {
                        mouseButton = (Waylith.Input.MouseButton)button,
                        MousePosition = new System.Numerics.Vector2(Position.x, Screen.Resolution.Height - 1 - Position.y),
                        clickCount = clicks
                    });
                }
                InputSystem.QueueMouseButton((int)button, pressed, Position);
            }
        }
    }
}
