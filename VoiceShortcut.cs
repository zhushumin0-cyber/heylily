using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Heylily
{
    internal sealed class VoiceChord
    {
        const int LeftControl = 0xA2, RightControl = 0xA3, LeftAlt = 0xA4;
        readonly HashSet<int> down = new HashSet<int>();
        bool active, interrupted;
        internal bool Active { get { return active; } }

        internal enum Change { None, Begin, Send, Cancel }

        internal Change Key(int key, bool pressed)
        {
            if (pressed ? !down.Add(key) : !down.Remove(key)) return Change.None;
            bool control = down.Contains(LeftControl) || down.Contains(RightControl);
            bool alt = down.Contains(LeftAlt);
            bool other = down.Count > (down.Contains(LeftControl) ? 1 : 0) + (down.Contains(RightControl) ? 1 : 0) + (alt ? 1 : 0);
            if (active && (!control || !alt || other))
            {
                active = false;
                interrupted = control && alt;
                return other ? Change.Cancel : Change.Send;
            }
            if (!control || !alt) interrupted = false;
            if (!pressed || active || !control || !alt || other || interrupted) return Change.None;
            active = true;
            return Change.Begin;
        }

        internal static bool SelfTest()
        {
            var chord = new VoiceChord();
            return chord.Key(LeftControl, true) == Change.None && chord.Key(LeftAlt, true) == Change.Begin
                && chord.Key(LeftAlt, true) == Change.None && chord.Key(LeftAlt, false) == Change.Send
                && chord.Key(LeftAlt, true) == Change.Begin && chord.Key(0x09, true) == Change.Cancel
                && chord.Key(0x09, false) == Change.None && chord.Key(LeftControl, false) == Change.None
                && chord.Key(LeftAlt, false) == Change.None && chord.Key(0xA5, true) == Change.None
                && chord.Key(RightControl, true) == Change.None && chord.Key(0xA5, false) == Change.None
                && chord.Key(LeftAlt, true) == Change.Begin && chord.Key(RightControl, false) == Change.Send;
        }
    }

    internal sealed class VoiceShortcut : IDisposable
    {
        readonly VoiceChord chord = new VoiceChord();
        readonly HookCallback callback;
        IntPtr hook;

        internal VoiceShortcut(Dispatcher dispatcher, Action<VoiceChord.Change> onChange, Action onEscape)
        {
            callback = delegate(int code, IntPtr message, IntPtr data)
            {
                int kind = message.ToInt32();
                if (code >= 0 && !dispatcher.HasShutdownStarted && (kind == 0x100 || kind == 0x101 || kind == 0x104 || kind == 0x105))
                {
                    int flags = Marshal.ReadInt32(data, 8);
                    if ((flags & 0x10) == 0)
                    {
                        int key = Marshal.ReadInt32(data);
                        bool pressed = kind == 0x100 || kind == 0x104;
                        var change = chord.Key(key, pressed);
                        if (key == 0x1B && pressed && onEscape != null)
                            dispatcher.BeginInvoke(DispatcherPriority.Input, onEscape);
                        if (change != VoiceChord.Change.None)
                            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
                            {
                                if (Available && (change != VoiceChord.Change.Begin || chord.Active)) onChange(change);
                            }));
                    }
                }
                return CallNextHookEx(hook, code, message, data);
            };
            hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        }

        internal bool Available { get { return hook != IntPtr.Zero; } }
        internal static bool KeysHeld
        {
            get { return GetAsyncKeyState(0xA4) < 0 && (GetAsyncKeyState(0xA2) < 0 || GetAsyncKeyState(0xA3) < 0); }
        }

        public void Dispose()
        {
            if (!Available) return;
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }

        delegate IntPtr HookCallback(int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookCallback callback, IntPtr module, uint thread);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    }
}
