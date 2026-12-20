using System;
using System.Windows.Interop;
using UnFreezer.Models;
using UnFreezer.Native;

namespace UnFreezer.Core;

internal sealed class HotkeyManager : IDisposable
{
    readonly IntPtr _hwnd;
    readonly HwndSource? _src;

    public event Action<int>? Pressed;

    public HotkeyManager(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _src = HwndSource.FromHwnd(hwnd);
        _src?.AddHook(Hook);
    }

    /// <summary>Registers (or replaces) hotkey <paramref name="id"/>. Returns false if another app owns it.</summary>
    public bool Register(int id, HotkeyDef hk)
    {
        Win32.UnregisterHotKey(_hwnd, id);
        if (hk.Vk == 0) return true;
        return Win32.RegisterHotKey(_hwnd, id, hk.Mod | Win32.MOD_NOREPEAT, hk.Vk);
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY)
        {
            handled = true;
            Pressed?.Invoke(wParam.ToInt32());
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        for (int id = 1; id <= 4; id++) Win32.UnregisterHotKey(_hwnd, id);
        _src?.RemoveHook(Hook);
    }
}
