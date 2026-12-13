using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NaPovtore;

public partial class MainWindow
{
    const int WmHotkey = 0x0312, WmEnable = 0x000A;
    const int KeyId = 0x4E30;
    const uint ModAlt = 0x0001, NoRepeat = 0x4000;
    // VK_OEM_3 is the Ё / backtick key on the standard RU and US layouts.
    // Only the top row is used. Numpad digits stay available.
    static readonly (uint Key, string Label)[] GlobalBindings =
        [(0xC0, "Ё"), (0x31, "1"), (0x32, "2"), (0x33, "3"), (0x34, "4")];

    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(nint handle, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(nint handle, int id);

    nint keyWindow;
    readonly bool[] registered = new bool[GlobalBindings.Length];
    bool registrationAttempted;
    bool modalOpen;
    long lastVolumeStep;
    int lastVolumeKey;

    void InitializeGlobalKeys()
    {
        keyWindow = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(keyWindow)!.AddHook(GlobalKeyMessage);
        RefreshGlobalKeys();
    }

    void ReleaseGlobalKeys()
    {
        for (int i = 0; i < registered.Length; i++)
        {
            if (registered[i]) UnregisterHotKey(keyWindow, KeyId + i);
            registered[i] = false;
        }
        registrationAttempted = false;
        lastVolumeKey = 0;
    }

    void RefreshGlobalKeys()
    {
        if (closed || modalOpen)
        {
            ReleaseGlobalKeys();
            return;
        }
        if (registrationAttempted) return;
        registrationAttempted = true;
        var unavailable = new List<string>();
        for (int i = 0; i < GlobalBindings.Length; i++)
        {
            var binding = GlobalBindings[i];
            uint modifiers = ModAlt | (i < 3 ? NoRepeat : 0);
            registered[i] = RegisterHotKey(keyWindow, KeyId + i, modifiers, binding.Key);
            if (!registered[i]) unavailable.Add($"Alt + {binding.Label}");
        }
        if (unavailable.Count > 0)
            Notify(eva ? $"他のアプリで使用中のキー  {string.Join(", ", unavailable)}" :
                $"Не удалось назначить {string.Join(", ", unavailable)}. Проверь, не заняты ли эти сочетания в другой программе.");
    }

    nint GlobalKeyMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmEnable)
        {
            // Let the file picker, login window and other modal dialogs accept normal text.
            modalOpen = wParam == 0;
            RefreshGlobalKeys();
            return 0;
        }
        // The low four bits identify Alt, Ctrl, Shift and Win in WM_HOTKEY.
        if (message != WmHotkey || closed || ((uint)lParam & 0xF) != ModAlt) return 0;
        int index = (int)wParam - KeyId;
        if ((uint)index >= registered.Length || !registered[index] || (uint)(lParam >> 16) != GlobalBindings[index].Key) return 0;
        handled = true;
        RunGlobalCommand(index);
        return 0;
    }

    internal void RunGlobalCommand(int index)
    {
        switch (index)
        {
            case 0:
                // Never open a file dialog over another app on a stray key press.
                if (current != null) TogglePlay(this, new RoutedEventArgs());
                break;
            case 1: Move(-1); break;
            case 2: Move(1); break;
            case 3:
            case 4:
                // Cap auto-repeat so a held key cannot jump straight to 300%.
                long now = Environment.TickCount64;
                if (index == lastVolumeKey && now - lastVolumeStep < 90) break;
                lastVolumeKey = index;
                lastVolumeStep = now;
                Volume.Step(index == 3 ? 1 : -1);
                break;
        }
    }
}
