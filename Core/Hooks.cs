using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using UnFreezer.Native;

namespace UnFreezer.Core;

/// <summary>Return true to swallow the event. <paramref name="injected"/> is true only for events unFreezer itself sent.</summary>
internal delegate bool MouseCallback(int msg, int x, int y, bool injected);

/// <summary>Like <see cref="MouseCallback"/> but also reports which X button (1 or 2) for WM_XBUTTON messages.</summary>
internal delegate bool MouseCallbackEx(int msg, int x, int y, int xButton, bool own);

/// <summary>Return true to swallow the event. <paramref name="injected"/> is true only for events unFreezer itself sent.</summary>
internal delegate bool KeyCallback(int msg, uint vk, bool injected);

/// <summary>Low-level mouse hook. Must be created on a thread with a message loop.</summary>
internal sealed class MouseHook : IDisposable
{
    readonly Win32.HookProc _proc;
    readonly MouseCallbackEx _cb;
    IntPtr _hook;

    public MouseHook(MouseCallback cb) : this((m, x, y, _, own) => cb(m, x, y, own)) { }

    public MouseHook(MouseCallbackEx cb)
    {
        _cb = cb;
        _proc = Proc;
        _hook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _proc, Win32.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            try
            {
                var s = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
                bool own = s.dwExtraInfo == Win32.OwnTag;
                int xb = (int)((s.mouseData >> 16) & 0xFFFF);
                if (_cb((int)wParam, s.pt.X, s.pt.Y, xb, own)) return (IntPtr)1;
            }
            catch { /* never let a callback bug break the hook chain */ }
        }
        return Win32.CallNextHookEx(_hook, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }
}

/// <summary>Low-level keyboard hook. Must be created on a thread with a message loop.</summary>
internal sealed class KeyboardHook : IDisposable
{
    readonly Win32.HookProc _proc;
    readonly KeyCallback _cb;
    IntPtr _hook;

    public KeyboardHook(KeyCallback cb)
    {
        _cb = cb;
        _proc = Proc;
        _hook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _proc, Win32.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            try
            {
                var s = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);
                bool own = s.dwExtraInfo == Win32.OwnTag;
                if (_cb((int)wParam, s.vkCode, own)) return (IntPtr)1;
            }
            catch { }
        }
        return Win32.CallNextHookEx(_hook, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }
}
