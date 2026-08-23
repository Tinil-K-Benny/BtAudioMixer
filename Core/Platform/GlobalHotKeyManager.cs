using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace BtAudioMixer.Core.Platform
{
    public sealed class GlobalHotKeyManager : IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const int WM_HOTKEY = 0x0312;

        private readonly HwndSource _source;
        private readonly HashSet<int> _registeredIds = new();

        public event Action<int>? HotKeyPressed;

        public GlobalHotKeyManager(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;
            _source = HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("Window handle not yet available; construct after the window is shown.");
            _source.AddHook(WndProc);
        }

        public bool Register(int id, ModifierKeys modifiers, Key key)
        {
            Unregister(id);
            uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            bool success = RegisterHotKey(_source.Handle, id, (uint)modifiers, vk);
            if (success)
            {
                _registeredIds.Add(id);
            }
            return success;
        }

        public void Unregister(int id)
        {
            if (_registeredIds.Remove(id))
            {
                UnregisterHotKey(_source.Handle, id);
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY)
            {
                HotKeyPressed?.Invoke(wParam.ToInt32());
                handled = true;
            }

            return IntPtr.Zero;
        }

        public static string Format(ModifierKeys modifiers, Key key)
        {
            var parts = new List<string>();
            if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            parts.Add(key.ToString());
            return string.Join("+", parts);
        }

        public static bool TryParse(string? text, out ModifierKeys modifiers, out Key key)
        {
            modifiers = ModifierKeys.None;
            key = Key.None;

            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return false;
            }

            for (int i = 0; i < parts.Length - 1; i++)
            {
                switch (parts[i].ToUpperInvariant())
                {
                    case "CTRL": modifiers |= ModifierKeys.Control; break;
                    case "ALT": modifiers |= ModifierKeys.Alt; break;
                    case "SHIFT": modifiers |= ModifierKeys.Shift; break;
                    case "WIN": modifiers |= ModifierKeys.Windows; break;
                    default: return false;
                }
            }

            return Enum.TryParse(parts[^1], ignoreCase: true, out key) && key != Key.None;
        }

        public void Dispose()
        {
            foreach (var id in _registeredIds.ToList())
            {
                UnregisterHotKey(_source.Handle, id);
            }

            _registeredIds.Clear();
            _source.RemoveHook(WndProc);
        }
    }
}
