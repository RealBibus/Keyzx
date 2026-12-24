using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Keys = System.Windows.Forms.Keys;

namespace Keyzx;

public enum SendMode
{
    Alternate,
    FreeKey,
    Random
}

/// <summary>
/// Remaps letter keys and Space to one of two configurable target keys.
/// The selected target is remembered for each physical key until its key-up event.
/// </summary>
public sealed class KeyboardRemapper : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint LLKHF_INJECTED = 0x00000010;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint INPUT_KEYBOARD = 1;
    private const int HOTKEY_VK = 0x77; // F8

    private static readonly IntPtr BlockInput = new(1);

    // Physical virtual key -> exact target key sent for that physical press.
    private readonly Dictionary<int, int> _outputByPhysicalKey = new();
    private readonly HashSet<int> _physicalKeysDown = new();
    private readonly HashSet<int> _blockedKeys = new();
    private readonly Dictionary<int, int> _outputPressCounts = new();
    private readonly LowLevelKeyboardProc _hookProc;

    private Keys _key1;
    private Keys _key2;
    private string _processName;
    private SendMode _sendMode;
    private bool _alternateToKey2;
    private IntPtr _hookId;
    private bool _paused;
    private bool _disposed;
    private bool _sendingInput;

    public KeyboardRemapper(Keys key1, Keys key2, string processName, SendMode sendMode = SendMode.Random)
    {
        ValidateSettings(key1, key2, processName);
        _key1 = key1;
        _key2 = key2;
        _processName = processName.Trim();
        _sendMode = sendMode;
        _hookProc = HookCallback;
    }

    public bool IsPaused => _paused;
    public bool IsTargetFocused { get; private set; }

    public event Action<bool, bool>? StateChanged;
    public event Action<string>? Error;

    public void UpdateSettings(Keys key1, Keys key2, string processName, SendMode sendMode)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(KeyboardRemapper));
        }

        ValidateSettings(key1, key2, processName);

        // A settings change must not leave a previously sent key held down.
        ReleaseAllOutputs();
        _outputByPhysicalKey.Clear();

        _key1 = key1;
        _key2 = key2;
        _processName = processName.Trim();
        _sendMode = sendMode;
        _alternateToKey2 = false;
        IsTargetFocused = IsTargetForeground();
        NotifyState();
    }

    public void Start()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(KeyboardRemapper));
        }

        if (_hookId != IntPtr.Zero)
        {
            return;
        }

        _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, GetModuleHandle(null), 0);
        if (_hookId == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not install the keyboard hook.");
        }

        IsTargetFocused = IsTargetForeground();
        NotifyState();
    }

    public void TogglePause() => SetPaused(!IsPaused);

    public void SetPaused(bool paused)
    {
        if (_disposed || _paused == paused)
        {
            return;
        }

        _paused = paused;
        if (_paused)
        {
            ReleaseAllOutputs();
        }

        NotifyState();
    }

    public void CheckForeground()
    {
        if (_disposed)
        {
            return;
        }

        var focused = IsTargetForeground();
        if (focused == IsTargetFocused)
        {
            return;
        }

        IsTargetFocused = focused;
        if (!focused)
        {
            ReleaseAllOutputs();
        }

        NotifyState();
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0 || _disposed || lParam == IntPtr.Zero)
        {
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        try
        {
            var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

            // SendInput events and other injected input must never be remapped.
            if (_sendingInput || (data.Flags & LLKHF_INJECTED) != 0)
            {
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            var message = wParam.ToInt32();
            var isDown = message == WM_KEYDOWN || message == WM_SYSKEYDOWN;
            var isUp = message == WM_KEYUP || message == WM_SYSKEYUP;
            if (!isDown && !isUp)
            {
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            var virtualKey = (int)data.VirtualKeyCode;
            if (virtualKey == HOTKEY_VK)
            {
                HandleHotkey(isDown, isUp);
                // F8 remains visible to the focused application.
                return CallNextHookEx(_hookId, nCode, wParam, lParam);
            }

            return isDown
                ? HandleKeyDown(virtualKey, nCode, wParam, lParam)
                : HandleKeyUp(virtualKey, nCode, wParam, lParam);
        }
        catch (Exception ex)
        {
            Error?.Invoke($"Keyboard hook error: {ex.Message}");
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }
    }

    private void HandleHotkey(bool isDown, bool isUp)
    {
        if (isDown)
        {
            // One physical F8 press toggles once; auto-repeat is ignored.
            if (_physicalKeysDown.Add(HOTKEY_VK))
            {
                TogglePause();
            }
        }
        else if (isUp)
        {
            _physicalKeysDown.Remove(HOTKEY_VK);
            _blockedKeys.Remove(HOTKEY_VK);
        }
    }

    private IntPtr HandleKeyDown(int virtualKey, int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (_disposed)
        {
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        // A repeated key-down is not a new press and must not choose a new target.
        if (!_physicalKeysDown.Add(virtualKey))
        {
            return _blockedKeys.Contains(virtualKey)
                ? BlockInput
                : CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        CheckForeground();
        if (_paused || !IsTargetFocused || !ShouldRemap(virtualKey))
        {
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        var selectedKey = SelectOutputKey();
        var outputKey = (int)selectedKey;
        if (!TrySendKey(outputKey, keyUp: false))
        {
            Error?.Invoke($"SendInput failed for {selectedKey}. Check UIPI and integrity levels.");
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        if (_sendMode == SendMode.Alternate)
        {
            _alternateToKey2 = !_alternateToKey2;
        }

        _outputByPhysicalKey[virtualKey] = outputKey;
        _blockedKeys.Add(virtualKey);
        _outputPressCounts[outputKey] = _outputPressCounts.GetValueOrDefault(outputKey) + 1;
        return BlockInput;
    }

    private IntPtr HandleKeyUp(int virtualKey, int nCode, IntPtr wParam, IntPtr lParam)
    {
        _physicalKeysDown.Remove(virtualKey);

        if (!_blockedKeys.Remove(virtualKey))
        {
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        if (_outputByPhysicalKey.Remove(virtualKey, out var outputKey))
        {
            ReleaseOutput(outputKey);
        }

        // The matching physical key-down was consumed, so consume its key-up too.
        return BlockInput;
    }

    private Keys SelectOutputKey()
    {
        return _sendMode switch
        {
            SendMode.Alternate => _alternateToKey2 ? _key2 : _key1,
            SendMode.FreeKey => IsKeyHeld(_key1) ? _key2 : _key1,
            _ => Random.Shared.Next(2) == 0 ? _key1 : _key2
        };
    }

    private bool IsKeyHeld(Keys key)
    {
        var virtualKey = (int)key;
        return _physicalKeysDown.Contains(virtualKey) || _outputPressCounts.ContainsKey(virtualKey);
    }

    private bool ShouldRemap(int virtualKey)
    {
        // The two target keys themselves always pass through unchanged.
        if (virtualKey == (int)_key1 || virtualKey == (int)_key2 || virtualKey == (int)Keys.Escape)
        {
            return false;
        }

        if (virtualKey >= (int)Keys.F1 && virtualKey <= (int)Keys.F12)
        {
            return false;
        }

        return (virtualKey >= (int)Keys.A && virtualKey <= (int)Keys.Z)
            || virtualKey == (int)Keys.Space;
    }

    private void ReleaseOutput(int outputKey)
    {
        if (!_outputPressCounts.TryGetValue(outputKey, out var count))
        {
            return;
        }

        // Several physical keys can randomly select the same target. Keep it
        // pressed until the last physical key using that target is released.
        if (count > 1)
        {
            _outputPressCounts[outputKey] = count - 1;
            return;
        }

        _outputPressCounts.Remove(outputKey);
        if (!TrySendKey(outputKey, keyUp: true))
        {
            Error?.Invoke($"Could not release {(Keys)outputKey}.");
        }
    }

    private void ReleaseAllOutputs()
    {
        foreach (var outputKey in _outputPressCounts.Keys.ToArray())
        {
            if (!TrySendKey(outputKey, keyUp: true))
            {
                Error?.Invoke($"Could not release {(Keys)outputKey}.");
            }
        }

        _outputPressCounts.Clear();
    }

    private bool TrySendKey(int virtualKey, bool keyUp)
    {
        var inputs = new[]
        {
            new INPUT
            {
                Type = INPUT_KEYBOARD,
                Data = new InputUnion
                {
                    Keyboard = new KeyboardInput
                    {
                        VirtualKey = (ushort)virtualKey,
                        Flags = keyUp ? KEYEVENTF_KEYUP : 0u
                    }
                }
            }
        };

        _sendingInput = true;
        try
        {
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == (uint)inputs.Length;
        }
        finally
        {
            _sendingInput = false;
        }
    }

    private void NotifyState() => StateChanged?.Invoke(IsPaused, IsTargetFocused);

    private bool IsTargetForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(foreground, out var processId);
        if (processId == 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            var expectedName = NormalizeProcessName(_processName);
            var actualName = NormalizeProcessName(process.ProcessName);
            return actualName.Equals(expectedName, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            // The process can exit between the window and process queries.
            return false;
        }
    }

    private static string NormalizeProcessName(string value)
    {
        var name = value.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        // Stable and lazer can expose different executable names; both are osu!.
        if (name.Equals("osu!lazer", StringComparison.OrdinalIgnoreCase)
            || name.Equals("osulazer", StringComparison.OrdinalIgnoreCase)
            || name.Equals("osu lazer", StringComparison.OrdinalIgnoreCase))
        {
            return "osu";
        }

        // Process.ProcessName commonly returns "osu" for "osu!".
        if (name.EndsWith('!'))
        {
            name = name[..^1];
        }

        return name;
    }

    private static void ValidateSettings(Keys key1, Keys key2, string processName)
    {
        if (key1 == Keys.None || key2 == Keys.None)
        {
            throw new ArgumentException("Target keys cannot be None.");
        }

        if (string.IsNullOrWhiteSpace(processName))
        {
            throw new ArgumentException("Process name cannot be empty.", nameof(processName));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }

        _disposed = true;
        ReleaseAllOutputs();
        _outputByPhysicalKey.Clear();
        _physicalKeysDown.Clear();
        _blockedKeys.Clear();
        _outputPressCounts.Clear();
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint VirtualKeyCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public HardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint Message;
        public ushort Parameter1;
        public ushort Parameter2;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint cInputs, INPUT[] pInputs, int cbSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
