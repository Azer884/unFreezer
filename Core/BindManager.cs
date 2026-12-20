using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using UnFreezer.Models;
using UnFreezer.Native;

namespace UnFreezer.Core;

/// <summary>
/// Always-on background engine for in-game binds. Own thread + message loop + low-level hooks,
/// so it keeps working while a fullscreen game has focus and never waits on the UI thread.
/// </summary>
internal sealed class BindManager : IDisposable
{
    sealed class Worker
    {
        public CancellationTokenSource Cts = new();
        public Thread? Thread;
    }

    readonly Dictionary<BindDef, Worker> _running = new();
    readonly object _lock = new();
    readonly HashSet<uint> _keysDown = new();               // hook thread only
    volatile BindDef[] _binds = Array.Empty<BindDef>();
    volatile Action<bool, TriggerKind, uint, MouseBtn>? _capture;

    Thread? _thread;
    uint _threadId;
    MouseHook? _mouse;
    KeyboardHook? _keys;

    public volatile bool Enabled = true;
    /// <summary>True while another part of the app is capturing input (recorder, pick, hotkey box).</summary>
    public volatile bool Suspended;
    public string? Error { get; private set; }

    public void SetBinds(IEnumerable<BindDef> binds) => _binds = binds.ToArray();

    public void Start()
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = Win32.GetCurrentThreadId();
            try
            {
                _mouse = new MouseHook(OnMouse);
                _keys = new KeyboardHook(OnKey);
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                _mouse?.Dispose();
                ready.Set();
                return;
            }
            ready.Set();

            while (Win32.GetMessage(out var m, IntPtr.Zero, 0, 0) > 0)
            {
                Win32.TranslateMessage(ref m);
                Win32.DispatchMessage(ref m);
            }
            _mouse.Dispose();
            _keys.Dispose();
        })
        { IsBackground = true, Name = "unFreezer-binds" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(3000);
    }

    // ------------------------------------------------------------ capture

    /// <summary>Swallows the next physical key or mouse-button press and reports it. Esc cancels.</summary>
    public void Capture(Action<bool, TriggerKind, uint, MouseBtn> done) => _capture = done;

    public void CancelCapture() => _capture = null;

    // ------------------------------------------------------------ hooks

    bool OnKey(int msg, uint vk, bool own)
    {
        if (own) return false;
        bool down = msg is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN;
        bool up = msg is Win32.WM_KEYUP or Win32.WM_SYSKEYUP;
        if (!down && !up) return false;

        var cap = _capture;
        if (cap != null && down)
        {
            _capture = null;
            if (vk == 0x1B) cap(false, TriggerKind.Key, 0, MouseBtn.Left);
            else cap(true, TriggerKind.Key, vk, MouseBtn.Left);
            return true;
        }

        bool first = down ? _keysDown.Add(vk) : _keysDown.Remove(vk);   // false for auto-repeat
        Dispatch(TriggerKind.Key, vk, MouseBtn.Left, down, up, first);
        return false;
    }

    bool OnMouse(int msg, int x, int y, int xButton, bool own)
    {
        if (own) return false;

        MouseBtn btn;
        bool down;
        switch (msg)
        {
            case Win32.WM_LBUTTONDOWN: btn = MouseBtn.Left; down = true; break;
            case Win32.WM_LBUTTONUP: btn = MouseBtn.Left; down = false; break;
            case Win32.WM_RBUTTONDOWN: btn = MouseBtn.Right; down = true; break;
            case Win32.WM_RBUTTONUP: btn = MouseBtn.Right; down = false; break;
            case Win32.WM_MBUTTONDOWN: btn = MouseBtn.Middle; down = true; break;
            case Win32.WM_MBUTTONUP: btn = MouseBtn.Middle; down = false; break;
            case Win32.WM_XBUTTONDOWN: btn = xButton == 2 ? MouseBtn.X2 : MouseBtn.X1; down = true; break;
            case Win32.WM_XBUTTONUP: btn = xButton == 2 ? MouseBtn.X2 : MouseBtn.X1; down = false; break;
            default: return false;
        }

        var cap = _capture;
        if (cap != null && down)
        {
            _capture = null;
            cap(true, TriggerKind.Mouse, 0, btn);
            return true;
        }

        Dispatch(TriggerKind.Mouse, 0, btn, down, !down, down);
        return false;
    }

    void Dispatch(TriggerKind kind, uint vk, MouseBtn btn, bool down, bool up, bool first)
    {
        foreach (var b in _binds)
        {
            if (b.TriggerKind != kind) continue;
            if (kind == TriggerKind.Key ? b.TriggerVk != vk : b.TriggerMouse != btn) continue;

            if (down && first)
            {
                if (!b.Enabled || !Enabled || Suspended) continue;
                if (b.Mode == BindMode.Toggle)
                {
                    if (IsRunning(b)) Stop(b); else Begin(b);
                }
                else Begin(b);
            }
            else if (up && b.Mode == BindMode.Hold)
            {
                Stop(b);   // always honour release, even if suspended meanwhile
            }
        }
    }

    // ------------------------------------------------------------ workers

    bool IsRunning(BindDef b) { lock (_lock) return _running.ContainsKey(b); }

    void Begin(BindDef b)
    {
        lock (_lock)
        {
            if (_running.ContainsKey(b)) return;
            var w = new Worker();
            _running[b] = w;
            var token = w.Cts.Token;
            w.Thread = new Thread(() => RunBind(b, w, token))
            {
                IsBackground = true,
                Name = "unFreezer-bind",
                Priority = ThreadPriority.AboveNormal,
            };
            b.Active = true;
            w.Thread.Start();
        }
    }

    public void Stop(BindDef b)
    {
        lock (_lock)
        {
            if (_running.TryGetValue(b, out var w)) w.Cts.Cancel();
        }
    }

    public void StopAll()
    {
        lock (_lock)
        {
            foreach (var w in _running.Values) w.Cts.Cancel();
        }
    }

    static bool ForegroundMatches(string sub) =>
        Win32.GetWindowTitle(Win32.GetForegroundWindow()).Contains(sub, StringComparison.OrdinalIgnoreCase);

    static void Press(BindDef b, bool down)
    {
        if (b.OutKind == OutKind.Mouse)
        {
            InputSender.Button(b.OutMouse, down);
            return;
        }
        var k = b.OutKey;
        if (down)
        {
            InputSender.Modifiers(k.Mod, true, scan: true);
            InputSender.KeyScan(k.Vk, true);
        }
        else
        {
            InputSender.KeyScan(k.Vk, false);
            InputSender.Modifiers(k.Mod, false, scan: true);
        }
    }

    void RunBind(BindDef b, Worker self, CancellationToken t)
    {
        Win32.timeBeginPeriod(1);
        var rnd = new Random();
        bool held = false;
        try
        {
            while (!t.IsCancellationRequested)
            {
                var target = b.TargetWindow;
                if (!string.IsNullOrWhiteSpace(target) && !ForegroundMatches(target))
                {
                    Timing.Wait(50, t);
                    continue;
                }

                var cycle = Stopwatch.StartNew();
                Press(b, true);
                held = true;
                if (b.HoldMs > 0) Timing.Wait(b.HoldMs, t);
                Press(b, false);
                held = false;

                double wait = Math.Max(1, b.IntervalMs) + (b.RandomMs > 0 ? (rnd.NextDouble() * 2 - 1) * b.RandomMs : 0);
                wait = Math.Max(1, wait) - cycle.Elapsed.TotalMilliseconds;
                Timing.Wait(Math.Max(0, wait), t);
            }
        }
        catch { /* keep the app alive; bind just stops */ }
        finally
        {
            if (held) Press(b, false);
            Win32.timeEndPeriod(1);
            lock (_lock)
            {
                if (_running.TryGetValue(b, out var cur) && cur == self) _running.Remove(b);
            }
            b.Active = false;
        }
    }

    public void Dispose()
    {
        StopAll();
        if (_threadId != 0) Win32.PostThreadMessage(_threadId, Win32.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread?.Join(1500);
    }
}
