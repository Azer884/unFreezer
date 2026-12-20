using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using UnFreezer.Models;
using UnFreezer.Native;

namespace UnFreezer.Core;

/// <summary>Runs clicker / sequence / macro / keyboard jobs on a background thread.</summary>
internal sealed class Engine
{
    public event Action<string>? Status;
    public event Action<string>? Finished;

    public long Actions;
    public readonly Stopwatch Elapsed = new();
    public volatile bool Running;

    CancellationTokenSource? _cts;
    bool _paused;
    readonly Random _rnd = new();

    public void Start(RunMode mode, Config cfg)
    {
        if (Running) return;
        Running = true;
        Actions = 0;
        Elapsed.Reset();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        new Thread(() => Run(mode, cfg, token))
        {
            IsBackground = true,
            Name = "unFreezer-engine",
            Priority = ThreadPriority.AboveNormal,
        }.Start();
    }

    public void Stop() => _cts?.Cancel();

    void Run(RunMode mode, Config c, CancellationToken t)
    {
        string reason = "Stopped";
        Win32.timeBeginPeriod(1);
        try
        {
            for (int s = c.StartDelaySec; s > 0; s--)
            {
                Status?.Invoke($"Starting in {s}…");
                if (!Wait(1000, t)) { reason = "Cancelled"; return; }
            }

            _paused = false;
            Elapsed.Start();
            Status?.Invoke("Running");

            reason = mode switch
            {
                RunMode.Clicker => RunClicker(c, t),
                RunMode.Sequence => RunSequence(c, t),
                RunMode.Macro => RunMacro(c, t),
                _ => RunKeyboard(c, t),
            };
        }
        catch (Exception ex)
        {
            reason = "Error: " + ex.Message;
        }
        finally
        {
            Elapsed.Stop();
            Win32.timeEndPeriod(1);
            Running = false;
            Finished?.Invoke(reason);
        }
    }

    // ---------- timing ----------

    /// <summary>Precise wait. Returns false if cancelled.</summary>
    static bool Wait(double ms, CancellationToken t) => Timing.Wait(ms, t);

    bool RepeatDone(RepeatCfg r, long done, out string reason)
    {
        reason = "Finished";
        if (r.Mode == RepeatMode.Count && done >= r.Count) return true;
        if (r.Mode == RepeatMode.Duration && Elapsed.Elapsed.TotalSeconds >= r.DurationSec)
        {
            reason = "Finished (time up)";
            return true;
        }
        return false;
    }

    // ---------- safety gate ----------

    /// <summary>Pauses while the target window is inactive; checks the fail-safe corner. False = stop.</summary>
    bool Gate(Config c, CancellationToken t, bool cornerIsTarget, out string stop)
    {
        stop = "Stopped";
        var target = c.TargetWindow;
        if (!string.IsNullOrWhiteSpace(target))
        {
            while (!t.IsCancellationRequested && !ForegroundMatches(target))
            {
                if (!_paused) { _paused = true; Status?.Invoke("Paused — target window not active"); }
                Wait(100, t);
            }
            if (_paused && !t.IsCancellationRequested) { _paused = false; Status?.Invoke("Running"); }
        }
        if (t.IsCancellationRequested) return false;

        if (c.FailSafe && !cornerIsTarget && Win32.GetCursorPos(out var p) && p.X <= 0 && p.Y <= 0)
        {
            stop = "Fail-safe: cursor in top-left corner";
            return false;
        }
        return true;
    }

    static bool ForegroundMatches(string sub) =>
        Win32.GetWindowTitle(Win32.GetForegroundWindow()).Contains(sub, StringComparison.OrdinalIgnoreCase);

    int Jit(int radius) => radius <= 0 ? 0 : _rnd.Next(-radius, radius + 1);

    void ClickN(MouseBtn b, int n, int holdMs, CancellationToken t)
    {
        for (int i = 0; i < n; i++)
        {
            InputSender.Button(b, true);
            if (holdMs > 0) Wait(holdMs, t);
            InputSender.Button(b, false);
            Interlocked.Increment(ref Actions);
            if (i < n - 1) Thread.Sleep(12);
        }
    }

    static int KindCount(ClickKind k) => k switch { ClickKind.Double => 2, ClickKind.Triple => 3, _ => 1 };

    // ---------- clicker ----------

    string RunClicker(Config c, CancellationToken t)
    {
        double baseMs = (((c.Hours * 60.0) + c.Minutes) * 60 + c.Seconds) * 1000 + c.Millis;
        if (baseMs < 1) baseMs = 1;
        bool corner = c.Position == PosMode.Fixed && c.X <= 0 && c.Y <= 0;
        long cycles = 0;
        int lastJx = 0, lastJy = 0;

        try
        {
            while (true)
            {
                if (RepeatDone(c.ClickRepeat, cycles, out var done)) return done;
                if (!Gate(c, t, corner, out var stop)) return stop;

                var cycle = Stopwatch.StartNew();

                if (c.Position == PosMode.Fixed)
                {
                    InputSender.MoveTo(c.X + Jit(c.Jitter), c.Y + Jit(c.Jitter));
                }
                else if (c.Jitter > 0 && Win32.GetCursorPos(out var cur))
                {
                    int jx = Jit(c.Jitter), jy = Jit(c.Jitter);
                    InputSender.MoveTo(cur.X - lastJx + jx, cur.Y - lastJy + jy);
                    lastJx = jx; lastJy = jy;
                }

                switch (c.Action)
                {
                    case ClickAction.Click:
                        ClickN(c.Button, KindCount(c.Kind), c.HoldMs, t);
                        break;
                    case ClickAction.HoldDown:
                        InputSender.Button(c.Button, true);
                        Interlocked.Increment(ref Actions);
                        break;
                    case ClickAction.Release:
                        InputSender.Button(c.Button, false);
                        Interlocked.Increment(ref Actions);
                        break;
                }
                cycles++;

                double wait = baseMs + (c.RandomMs > 0 ? (_rnd.NextDouble() * 2 - 1) * c.RandomMs : 0);
                wait = Math.Max(1, wait) - cycle.Elapsed.TotalMilliseconds;
                if (!Wait(Math.Max(0, wait), t)) return "Stopped";
            }
        }
        finally
        {
            if (c.Action == ClickAction.HoldDown) InputSender.Button(c.Button, false);
        }
    }

    // ---------- sequence ----------

    string RunSequence(Config c, CancellationToken t)
    {
        var pts = c.Sequence.ToList();
        if (pts.Count == 0) return "Sequence is empty — add a point first";
        bool corner = pts.Any(p => p.X <= 0 && p.Y <= 0);
        long loops = 0;

        while (true)
        {
            if (RepeatDone(c.SeqRepeat, loops, out var done)) return done;
            foreach (var p in pts)
            {
                if (!Gate(c, t, corner, out var stop)) return stop;
                InputSender.MoveTo(p.X + Jit(c.Jitter), p.Y + Jit(c.Jitter));
                ClickN(p.Button, KindCount(p.Kind), c.HoldMs, t);
                if (!Wait(Math.Max(0, p.DelayMs), t)) return "Stopped";
            }
            loops++;
            if (!Wait(1, t)) return "Stopped";
        }
    }

    // ---------- macro playback ----------

    string RunMacro(Config c, CancellationToken t)
    {
        var events = c.Macro.ToList();
        if (events.Count == 0) return "Macro is empty — record one first";
        double speed = Math.Clamp(c.MacroSpeed <= 0 ? 1 : c.MacroSpeed, 0.05, 50);
        bool corner = events.Any(e => e.Kind is MacroKind.Move or MacroKind.MouseDown or MacroKind.MouseUp
                                      && e.X <= 0 && e.Y <= 0);
        var keys = new HashSet<uint>();
        var buttons = new HashSet<MouseBtn>();
        long loops = 0;

        try
        {
            while (true)
            {
                if (RepeatDone(c.MacroRepeat, loops, out var done)) return done;
                foreach (var e in events)
                {
                    if (!Wait(e.DelayMs / speed, t)) return "Stopped";
                    if (!Gate(c, t, corner, out var stop)) return stop;

                    switch (e.Kind)
                    {
                        case MacroKind.Move:
                            InputSender.MoveTo(e.X, e.Y);
                            break;
                        case MacroKind.MouseDown:
                            InputSender.MoveTo(e.X, e.Y);
                            InputSender.Button(e.Btn, true);
                            buttons.Add(e.Btn);
                            Interlocked.Increment(ref Actions);
                            break;
                        case MacroKind.MouseUp:
                            InputSender.MoveTo(e.X, e.Y);
                            InputSender.Button(e.Btn, false);
                            buttons.Remove(e.Btn);
                            break;
                        case MacroKind.KeyDown:
                            InputSender.Key(e.Vk, true);
                            keys.Add(e.Vk);
                            break;
                        case MacroKind.KeyUp:
                            InputSender.Key(e.Vk, false);
                            keys.Remove(e.Vk);
                            break;
                    }
                }
                loops++;
                if (!Wait(1, t)) return "Stopped";
            }
        }
        finally
        {
            foreach (var b in buttons) InputSender.Button(b, false);
            foreach (var k in keys) InputSender.Key(k, false);
        }
    }

    // ---------- keyboard ----------

    string RunKeyboard(Config c, CancellationToken t)
    {
        var key = c.Key;
        if (key.Vk == 0) return "No key chosen";
        double baseMs = Math.Max(1, c.KeyIntervalMs);
        long presses = 0;

        while (true)
        {
            if (RepeatDone(c.KeyRepeat, presses, out var done)) return done;
            if (!Gate(c, t, false, out var stop)) return stop;

            var cycle = Stopwatch.StartNew();
            InputSender.Modifiers(key.Mod, true);
            InputSender.Key(key.Vk, true);
            if (c.KeyHoldMs > 0) Wait(c.KeyHoldMs, t);
            InputSender.Key(key.Vk, false);
            InputSender.Modifiers(key.Mod, false);
            Interlocked.Increment(ref Actions);
            presses++;

            double wait = baseMs + (c.KeyRandomMs > 0 ? (_rnd.NextDouble() * 2 - 1) * c.KeyRandomMs : 0);
            wait = Math.Max(1, wait) - cycle.Elapsed.TotalMilliseconds;
            if (!Wait(Math.Max(0, wait), t)) return "Stopped";
        }
    }
}
