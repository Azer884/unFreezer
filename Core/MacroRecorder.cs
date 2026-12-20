using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using UnFreezer.Models;
using UnFreezer.Native;

namespace UnFreezer.Core;

/// <summary>Records global mouse + keyboard activity into a collection. Runs on the UI thread via LL hooks.</summary>
internal sealed class MacroRecorder
{
    MouseHook? _mouse;
    KeyboardHook? _keys;
    ObservableCollection<MacroEvent>? _target;
    Func<int, int, bool>? _ignoreAt;
    HashSet<uint> _ignoreKeys = new();
    readonly HashSet<uint> _down = new();
    readonly Stopwatch _sw = new();
    long _last, _lastMove;
    int _lastX = int.MinValue, _lastY = int.MinValue;
    bool _moves;

    public bool IsRecording { get; private set; }

    /// <param name="ignoreAt">Return true for screen points that belong to unFreezer itself.</param>
    /// <param name="ignoreKeys">Virtual keys (the app's own hotkeys) to leave out.</param>
    public void Start(ObservableCollection<MacroEvent> target, bool recordMoves,
                      Func<int, int, bool> ignoreAt, IEnumerable<uint> ignoreKeys)
    {
        if (IsRecording) return;
        _target = target;
        _moves = recordMoves;
        _ignoreAt = ignoreAt;
        _ignoreKeys = new HashSet<uint>(ignoreKeys);
        _down.Clear();
        _target.Clear();
        _lastX = _lastY = int.MinValue;
        _last = _lastMove = 0;
        _sw.Restart();

        _mouse = new MouseHook(OnMouse);
        try { _keys = new KeyboardHook(OnKey); }
        catch { _mouse.Dispose(); _mouse = null; throw; }
        IsRecording = true;
    }

    public void Stop()
    {
        if (!IsRecording) return;
        _mouse?.Dispose(); _mouse = null;
        _keys?.Dispose(); _keys = null;
        IsRecording = false;
        _sw.Stop();

        if (_target == null) return;
        // Drop stray modifier presses left over from pressing/releasing the record hotkey.
        while (_target.Count > 0 && IsModifier(_target[0])) _target.RemoveAt(0);
        while (_target.Count > 0 && IsModifier(_target[^1])) _target.RemoveAt(_target.Count - 1);
        if (_target.Count > 0) _target[0].DelayMs = 0;
    }

    static bool IsModifier(MacroEvent e) =>
        e.Kind is MacroKind.KeyDown or MacroKind.KeyUp && e.Vk is (>= 0x10 and <= 0x12) or (>= 0xA0 and <= 0xA5) or 0x5B or 0x5C;

    void Add(MacroKind kind, MouseBtn btn, int x, int y, uint vk)
    {
        long now = _sw.ElapsedMilliseconds;
        _target!.Add(new MacroEvent { Kind = kind, Btn = btn, X = x, Y = y, Vk = vk, DelayMs = (int)(now - _last) });
        _last = now;
    }

    bool OnMouse(int msg, int x, int y, int xButton, bool injected)
    {
        if (injected || _ignoreAt!(x, y)) return false;

        switch (msg)
        {
            case Win32.WM_MOUSEMOVE:
                if (!_moves || (x == _lastX && y == _lastY)) break;
                long now = _sw.ElapsedMilliseconds;
                if (now - _lastMove < 12) break;
                _lastMove = now; _lastX = x; _lastY = y;
                Add(MacroKind.Move, MouseBtn.Left, x, y, 0);
                break;
            case Win32.WM_LBUTTONDOWN: Add(MacroKind.MouseDown, MouseBtn.Left, x, y, 0); break;
            case Win32.WM_LBUTTONUP: Add(MacroKind.MouseUp, MouseBtn.Left, x, y, 0); break;
            case Win32.WM_RBUTTONDOWN: Add(MacroKind.MouseDown, MouseBtn.Right, x, y, 0); break;
            case Win32.WM_RBUTTONUP: Add(MacroKind.MouseUp, MouseBtn.Right, x, y, 0); break;
            case Win32.WM_MBUTTONDOWN: Add(MacroKind.MouseDown, MouseBtn.Middle, x, y, 0); break;
            case Win32.WM_MBUTTONUP: Add(MacroKind.MouseUp, MouseBtn.Middle, x, y, 0); break;
            case Win32.WM_XBUTTONDOWN: Add(MacroKind.MouseDown, xButton == 2 ? MouseBtn.X2 : MouseBtn.X1, x, y, 0); break;
            case Win32.WM_XBUTTONUP: Add(MacroKind.MouseUp, xButton == 2 ? MouseBtn.X2 : MouseBtn.X1, x, y, 0); break;
        }
        return false;
    }

    bool OnKey(int msg, uint vk, bool injected)
    {
        if (injected || _ignoreKeys.Contains(vk)) return false; // injected = our own playback

        if (msg is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN)
        {
            if (_down.Add(vk)) Add(MacroKind.KeyDown, MouseBtn.Left, 0, 0, vk); // skip auto-repeat
        }
        else if (msg is Win32.WM_KEYUP or Win32.WM_SYSKEYUP)
        {
            if (_down.Remove(vk)) Add(MacroKind.KeyUp, MouseBtn.Left, 0, 0, vk);
        }
        return false;
    }
}
