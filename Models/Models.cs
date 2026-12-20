using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace UnFreezer.Models;

public enum MouseBtn { Left, Right, Middle, X1, X2 }
public enum TriggerKind { Key, Mouse }
public enum BindMode { Toggle, Hold }
public enum OutKind { Mouse, Key }
public enum ClickKind { Single, Double, Triple }
public enum ClickAction { Click, HoldDown, Release }
public enum RepeatMode { Forever, Count, Duration }
public enum PosMode { Cursor, Fixed }
public enum RunMode { Clicker, Sequence, Macro, Keyboard }
public enum MacroKind { Move, MouseDown, MouseUp, KeyDown, KeyUp }

public class Bindable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class KeyNames
{
    public static string Vk(uint vk)
    {
        var key = KeyInterop.KeyFromVirtualKey((int)vk);
        return key == Key.None ? $"VK_{vk:X2}" : key.ToString();
    }

    public static string Mouse(MouseBtn b) => b switch
    {
        MouseBtn.Left => "Left mouse (LMB)",
        MouseBtn.Right => "Right mouse (RMB)",
        MouseBtn.Middle => "Middle mouse",
        MouseBtn.X1 => "Mouse 4 (back)",
        _ => "Mouse 5 (forward)",
    };

    public static string Mods(uint mod)
    {
        var s = "";
        if ((mod & 2) != 0) s += "Ctrl+";
        if ((mod & 1) != 0) s += "Alt+";
        if ((mod & 4) != 0) s += "Shift+";
        if ((mod & 8) != 0) s += "Win+";
        return s;
    }
}

/// <summary>Hotkey/key combo. Mod uses RegisterHotKey flags: Alt=1, Ctrl=2, Shift=4, Win=8.</summary>
public class HotkeyDef
{
    public uint Mod { get; set; }
    public uint Vk { get; set; }

    public HotkeyDef() { }
    public HotkeyDef(uint mod, uint vk) { Mod = mod; Vk = vk; }

    public override string ToString() => Vk == 0 ? "(none)" : KeyNames.Mods(Mod) + KeyNames.Vk(Vk);
}

public class RepeatCfg
{
    public RepeatMode Mode { get; set; } = RepeatMode.Forever;
    public int Count { get; set; } = 100;
    public int DurationSec { get; set; } = 60;
}

public class SequencePoint : Bindable
{
    int _index, _x, _y, _delay = 200;
    MouseBtn _btn = MouseBtn.Left;
    ClickKind _kind = ClickKind.Single;

    [System.Text.Json.Serialization.JsonIgnore]
    public int Index { get => _index; set => Set(ref _index, value); }
    public int X { get => _x; set => Set(ref _x, value); }
    public int Y { get => _y; set => Set(ref _y, value); }
    public MouseBtn Button { get => _btn; set => Set(ref _btn, value); }
    public ClickKind Kind { get => _kind; set => Set(ref _kind, value); }
    public int DelayMs { get => _delay; set => Set(ref _delay, value); }
}

public class MacroEvent
{
    public MacroKind Kind { get; set; }
    public MouseBtn Btn { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public uint Vk { get; set; }
    public int DelayMs { get; set; }

    public override string ToString() => Kind switch
    {
        MacroKind.Move => $"+{DelayMs} ms   move to ({X}, {Y})",
        MacroKind.MouseDown => $"+{DelayMs} ms   {Btn} button down at ({X}, {Y})",
        MacroKind.MouseUp => $"+{DelayMs} ms   {Btn} button up at ({X}, {Y})",
        MacroKind.KeyDown => $"+{DelayMs} ms   key down  {KeyNames.Vk(Vk)}",
        _ => $"+{DelayMs} ms   key up  {KeyNames.Vk(Vk)}",
    };
}

/// <summary>Everything a run needs. Saved in profiles.</summary>
public class Config
{
    // Clicker: interval
    public int Hours { get; set; }
    public int Minutes { get; set; }
    public int Seconds { get; set; }
    public int Millis { get; set; } = 100;
    public int RandomMs { get; set; }

    // Clicker: click
    public MouseBtn Button { get; set; } = MouseBtn.Left;
    public ClickKind Kind { get; set; } = ClickKind.Single;
    public ClickAction Action { get; set; } = ClickAction.Click;
    public int HoldMs { get; set; } = 5;
    public RepeatCfg ClickRepeat { get; set; } = new();

    // Clicker: position
    public PosMode Position { get; set; } = PosMode.Cursor;
    public int X { get; set; }
    public int Y { get; set; }
    public int Jitter { get; set; }

    // Safety / start
    public int StartDelaySec { get; set; }
    public bool FailSafe { get; set; } = true;
    public string TargetWindow { get; set; } = "";

    // Sequence
    public ObservableCollection<SequencePoint> Sequence { get; set; } = new();
    public RepeatCfg SeqRepeat { get; set; } = new() { Mode = RepeatMode.Count, Count = 1 };

    // Macro
    public ObservableCollection<MacroEvent> Macro { get; set; } = new();
    public double MacroSpeed { get; set; } = 1.0;
    public bool RecordMoves { get; set; } = true;
    public RepeatCfg MacroRepeat { get; set; } = new() { Mode = RepeatMode.Count, Count = 1 };

    // Keyboard
    public HotkeyDef Key { get; set; } = new(0, 0x41);
    public int KeyIntervalMs { get; set; } = 100;
    public int KeyHoldMs { get; set; } = 20;
    public int KeyRandomMs { get; set; }
    public RepeatCfg KeyRepeat { get; set; } = new();
}


/// <summary>One in-game bind: a trigger (key or mouse button) that starts an auto-clicking / auto-pressing output.</summary>
public class BindDef : Bindable
{
    string _name = "New bind";
    bool _enabled = true, _active;
    TriggerKind _tk = TriggerKind.Key;
    uint _tvk = 0x78;   // F9 (F6-F8 are app hotkeys)
    MouseBtn _tm = MouseBtn.X1;
    BindMode _mode = BindMode.Toggle;
    OutKind _ok = OutKind.Mouse;
    MouseBtn _om = MouseBtn.Left;
    HotkeyDef _okey = new(0, 0x45);
    int _interval = 50, _random, _hold = 5;
    string _target = "";

    public string Name { get => _name; set => Set(ref _name, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    public TriggerKind TriggerKind { get => _tk; set { if (Set(ref _tk, value)) Raise(nameof(TriggerText)); } }
    public uint TriggerVk { get => _tvk; set { if (Set(ref _tvk, value)) Raise(nameof(TriggerText)); } }
    public MouseBtn TriggerMouse { get => _tm; set { if (Set(ref _tm, value)) Raise(nameof(TriggerText)); } }
    public BindMode Mode { get => _mode; set => Set(ref _mode, value); }

    public OutKind OutKind { get => _ok; set { if (Set(ref _ok, value)) Raise(nameof(OutText)); } }
    public MouseBtn OutMouse { get => _om; set { if (Set(ref _om, value)) Raise(nameof(OutText)); } }
    public HotkeyDef OutKey { get => _okey; set { if (Set(ref _okey, value)) Raise(nameof(OutText)); } }

    /// <summary>Time between clicks / presses, in ms.</summary>
    public int IntervalMs { get => _interval; set => Set(ref _interval, value); }
    public int RandomMs { get => _random; set => Set(ref _random, value); }
    public int HoldMs { get => _hold; set => Set(ref _hold, value); }
    public string TargetWindow { get => _target; set => Set(ref _target, value); }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Active { get => _active; set => Set(ref _active, value); }

    [System.Text.Json.Serialization.JsonIgnore]
    public string TriggerText => TriggerKind == TriggerKind.Mouse ? KeyNames.Mouse(TriggerMouse) : KeyNames.Vk(TriggerVk);

    [System.Text.Json.Serialization.JsonIgnore]
    public string OutText => OutKind == OutKind.Mouse ? KeyNames.Mouse(OutMouse) : OutKey.ToString();
}

public class Options
{
    public HotkeyDef HkToggle { get; set; } = new(0, 0x75);        // F6
    public HotkeyDef HkRecord { get; set; } = new(0, 0x76);        // F7
    public HotkeyDef HkPick { get; set; } = new(0, 0x77);          // F8
    public HotkeyDef HkStop { get; set; } = new(2 | 4, 0x7B);      // Ctrl+Shift+F12
    public bool AlwaysOnTop { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool TrayNotify { get; set; } = true;
}

public class Profile
{
    public string Name { get; set; } = "";
    public Config Cfg { get; set; } = new();
    public override string ToString() => Name;
}

public class AppData
{
    public Config Cfg { get; set; } = new();
    public Options Opt { get; set; } = new();
    public ObservableCollection<Profile> Profiles { get; set; } = new();
    public ObservableCollection<BindDef> Binds { get; set; } = new();
    public bool BindsEnabled { get; set; } = true;
    public bool BindsSeeded { get; set; }
}
