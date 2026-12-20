using System;
using System.Runtime.InteropServices;
using UnFreezer.Models;
using UnFreezer.Native;

namespace UnFreezer.Core;

internal static class InputSender
{
    static readonly int Size = Marshal.SizeOf<Win32.INPUT>();

    static void Send(Win32.INPUT input) => Win32.SendInput(1, new[] { input }, Size);

    static Win32.INPUT Mouse(uint flags, uint data = 0, int dx = 0, int dy = 0)
    {
        var i = new Win32.INPUT { type = Win32.INPUT_MOUSE };
        i.u.mi = new Win32.MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Win32.OwnTag };
        return i;
    }

    public static void MoveTo(int x, int y)
    {
        int vx = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN);
        int vy = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
        int vw = Math.Max(2, Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN));
        int vh = Math.Max(2, Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN));

        x = Math.Clamp(x, vx, vx + vw - 1);
        y = Math.Clamp(y, vy, vy + vh - 1);

        int nx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1));
        int ny = (int)Math.Round((y - vy) * 65535.0 / (vh - 1));

        Send(Mouse(Win32.MOUSEEVENTF_MOVE | Win32.MOUSEEVENTF_ABSOLUTE | Win32.MOUSEEVENTF_VIRTUALDESK, 0, nx, ny));
    }

    /// <summary>Presses or releases a mouse button at the current cursor position (never moves the cursor).</summary>
    public static void Button(MouseBtn b, bool down)
    {
        switch (b)
        {
            case MouseBtn.Left: Send(Mouse(down ? Win32.MOUSEEVENTF_LEFTDOWN : Win32.MOUSEEVENTF_LEFTUP)); break;
            case MouseBtn.Right: Send(Mouse(down ? Win32.MOUSEEVENTF_RIGHTDOWN : Win32.MOUSEEVENTF_RIGHTUP)); break;
            case MouseBtn.Middle: Send(Mouse(down ? Win32.MOUSEEVENTF_MIDDLEDOWN : Win32.MOUSEEVENTF_MIDDLEUP)); break;
            case MouseBtn.X1: Send(Mouse(down ? Win32.MOUSEEVENTF_XDOWN : Win32.MOUSEEVENTF_XUP, 1)); break;
            case MouseBtn.X2: Send(Mouse(down ? Win32.MOUSEEVENTF_XDOWN : Win32.MOUSEEVENTF_XUP, 2)); break;
        }
    }

    public static void Key(uint vk, bool down) => SendKey(vk, down, scanOnly: false);

    /// <summary>Hardware-scancode key press. Needed by games that read DirectInput / raw input.</summary>
    public static void KeyScan(uint vk, bool down) => SendKey(vk, down, scanOnly: true);

    static void SendKey(uint vk, bool down, bool scanOnly)
    {
        uint flags = down ? 0u : Win32.KEYEVENTF_KEYUP;
        uint scan = Win32.MapVirtualKey(vk, Win32.MAPVK_VK_TO_VSC_EX);
        bool ext = IsExtended(vk) || (scan & 0xFF00) == 0xE000;
        if (ext) flags |= Win32.KEYEVENTF_EXTENDEDKEY;

        var i = new Win32.INPUT { type = Win32.INPUT_KEYBOARD };
        if (scanOnly && scan != 0)
        {
            i.u.ki = new Win32.KEYBDINPUT
            {
                wVk = 0,
                wScan = (ushort)(scan & 0xFF),
                dwFlags = flags | Win32.KEYEVENTF_SCANCODE,
                dwExtraInfo = Win32.OwnTag,
            };
        }
        else
        {
            i.u.ki = new Win32.KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = (ushort)(scan & 0xFF),
                dwFlags = flags,
                dwExtraInfo = Win32.OwnTag,
            };
        }
        Send(i);
    }

    public static void Modifiers(uint mod, bool down, bool scan = false)
    {
        void K(uint vk) { if (scan) KeyScan(vk, down); else Key(vk, down); }
        if ((mod & Win32.MOD_CONTROL) != 0) K(0x11);
        if ((mod & Win32.MOD_ALT) != 0) K(0x12);
        if ((mod & Win32.MOD_SHIFT) != 0) K(0x10);
        if ((mod & Win32.MOD_WIN) != 0) K(0x5B);
    }

    static bool IsExtended(uint vk) => vk is
        (>= 0x21 and <= 0x28) or 0x2C or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0x6F or 0x90 or 0xA3 or 0xA5;
}
