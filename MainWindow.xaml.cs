using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using UnFreezer.Core;
using UnFreezer.Models;
using UnFreezer.Native;

namespace UnFreezer;

public partial class MainWindow : Window
{
    const int HkToggle = 1, HkRecord = 2, HkPick = 3, HkStop = 4;

    readonly AppData _d;
    readonly Engine _eng = new();
    readonly MacroRecorder _rec = new();
    readonly BindManager _bm = new();
    bool _onBinds;
    bool _bindCapturing;
    ObservableCollection<BindDef>? _bindsWatched;
    System.Windows.Forms.ToolStripMenuItem? _trayBinds;
    readonly DispatcherTimer _tick;
    HotkeyManager? _hk;
    IntPtr _hwnd;
    RunMode _mode = RunMode.Clicker;
    bool _ready;
    bool _quitting;
    string _lastStatus = "Idle";

    System.Windows.Forms.NotifyIcon? _tray;
    System.Windows.Forms.ToolStripMenuItem? _trayToggle;

    // pick-on-screen state
    MouseHook? _pickMouse;
    KeyboardHook? _pickKey;
    bool _picking;

    ObservableCollection<MacroEvent>? _macroWatched;
    ObservableCollection<SequencePoint>? _seqWatched;

    public MainWindow()
    {
        _d = SettingsStore.Load();
        if (!_d.BindsSeeded)
        {
            _d.Binds.Add(new BindDef { Name = "LMB clicker" });
            _d.BindsSeeded = true;
        }
        InitializeComponent();
        _ready = true;

        Topmost = _d.Opt.AlwaysOnTop;
        SetupTray();

        _eng.Status += s => Dispatcher.InvokeAsync(() => SetStatus(s));
        _eng.Finished += r => Dispatcher.InvokeAsync(() => OnFinished(r));

        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _tick.Tick += (_, _) => UpdateStats();
        _tick.Start();

        Rebind();
        ShowPanel("Binds");

        _bm.Start();
        if (_bm.Error != null) SetStatus("Binds unavailable: " + _bm.Error);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            _hk = new HotkeyManager(_hwnd);
            _hk.Pressed += OnHotkey;
            RegisterAllHotkeys();
        };
        StateChanged += OnStateChanged;
        Closing += OnClosing;
    }

    // ------------------------------------------------------------ binding

    /// <summary>Refreshes every control from the current data (after loading a profile, picking a point, ...).</summary>
    void Rebind()
    {
        DataContext = null;
        DataContext = _d;

        SeqList.ItemsSource = _d.Cfg.Sequence;
        MacroList.ItemsSource = _d.Cfg.Macro;
        ProfileList.ItemsSource = _d.Profiles;
        BindList.ItemsSource = _d.Binds;

        if (_bindsWatched != null) _bindsWatched.CollectionChanged -= BindsChanged;
        _bindsWatched = _d.Binds;
        _bindsWatched.CollectionChanged += BindsChanged;
        BindsChanged(null, null);
        _bm.Enabled = _d.BindsEnabled;
        if (_trayBinds != null) _trayBinds.Checked = _d.BindsEnabled;

        if (_seqWatched != null) _seqWatched.CollectionChanged -= SeqChanged;
        _seqWatched = _d.Cfg.Sequence;
        _seqWatched.CollectionChanged += SeqChanged;

        if (_macroWatched != null) _macroWatched.CollectionChanged -= MacroChanged;
        _macroWatched = _d.Cfg.Macro;
        _macroWatched.CollectionChanged += MacroChanged;

        RenumberSequence();
        UpdateMacroInfo();
        RefreshHotkeyBoxes();
        UpdateStartButton();
    }

    void RefreshHotkeyBoxes()
    {
        HkToggleBox.Text = _d.Opt.HkToggle.ToString();
        HkRecordBox.Text = _d.Opt.HkRecord.ToString();
        HkPickBox.Text = _d.Opt.HkPick.ToString();
        HkStopBox.Text = _d.Opt.HkStop.ToString();
        KeyBox.Text = _d.Cfg.Key.ToString();
        TxtHints.Text =
            $"{_d.Opt.HkToggle}  start / stop\n{_d.Opt.HkRecord}  record\n{_d.Opt.HkPick}  capture position\n{_d.Opt.HkStop}  emergency stop";
        TxtRecHint.Text = $"Press {_d.Opt.HkRecord} from anywhere to start and stop recording. Then press {_d.Opt.HkToggle} to play it back.";
    }

    void RegisterAllHotkeys()
    {
        if (_hk == null) return;
        var failed = new[]
        {
            (HkToggle, _d.Opt.HkToggle), (HkRecord, _d.Opt.HkRecord),
            (HkPick, _d.Opt.HkPick), (HkStop, _d.Opt.HkStop),
        }.Where(h => !_hk.Register(h.Item1, h.Item2)).Select(h => h.Item2.ToString()).ToList();

        if (failed.Count > 0)
            SetStatus("Hotkey already used by another app: " + string.Join(", ", failed));
    }

    // ------------------------------------------------------------ navigation

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        ShowPanel((string)((RadioButton)sender).Tag);
    }

    void ShowPanel(string name)
    {
        _onBinds = name == "Binds";
        PnlBinds.Visibility = _onBinds ? Visibility.Visible : Visibility.Collapsed;
        BtnStart.Visibility = _onBinds ? Visibility.Collapsed : Visibility.Visible;
        StatsPanel.Visibility = _onBinds ? Visibility.Collapsed : Visibility.Visible;
        PnlClicker.Visibility = name == "Clicker" ? Visibility.Visible : Visibility.Collapsed;
        PnlSequence.Visibility = name == "Sequence" ? Visibility.Visible : Visibility.Collapsed;
        PnlRecorder.Visibility = name == "Recorder" ? Visibility.Visible : Visibility.Collapsed;
        PnlKeyboard.Visibility = name == "Keyboard" ? Visibility.Visible : Visibility.Collapsed;
        PnlSettings.Visibility = name == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        switch (name)
        {
            case "Clicker": _mode = RunMode.Clicker; break;
            case "Sequence": _mode = RunMode.Sequence; break;
            case "Recorder": _mode = RunMode.Macro; break;
            case "Keyboard": _mode = RunMode.Keyboard; break;
        }
        UpdateModeText();
    }

    void UpdateModeText()
    {
        if (_onBinds)
        {
            int on = _d.Binds.Count(b => b.Enabled);
            int run = _d.Binds.Count(b => b.Active);
            TxtMode.Text = _d.BindsEnabled ? $"Binds on · {on} enabled · {run} running" : "Binds are switched off";
            return;
        }
        TxtMode.Text = ModeText();
    }

    string ModeText() => _mode switch
    {
        RunMode.Clicker => "Mode: Clicker",
        RunMode.Sequence => $"Mode: Sequence ({_d.Cfg.Sequence.Count} points)",
        RunMode.Macro => $"Mode: Macro playback ({_d.Cfg.Macro.Count} events)",
        _ => $"Mode: Keyboard ({_d.Cfg.Key})",
    };

    // ------------------------------------------------------------ run control

    void BtnStart_Click(object sender, RoutedEventArgs e) => ToggleRun();

    void ToggleRun()
    {
        if (_picking) return;
        if (_rec.IsRecording) { StopRecording(); return; }
        if (_eng.Running) { _eng.Stop(); return; }
        StartRun();
    }

    void StartRun()
    {
        Keyboard.ClearFocus();
        var snapshot = SettingsStore.Clone(_d.Cfg);
        _eng.Start(_mode, snapshot);
        UpdateStartButton();
        Notify("unFreezer", "Started");
    }

    void OnFinished(string reason)
    {
        SetStatus(reason);
        UpdateStartButton();
        UpdateStats();
        Notify("unFreezer", reason);
    }

    void EmergencyStop()
    {
        if (_picking) EndPick(false, 0, 0, null);
        if (_rec.IsRecording) StopRecording();
        _eng.Stop();
        _bm.StopAll();
        SetStatus("Emergency stop");
    }

    void UpdateStartButton()
    {
        bool busy = _eng.Running || _rec.IsRecording;
        BtnStart.Content = busy ? $"■  Stop   ({_d.Opt.HkToggle})" : $"▶  Start   ({_d.Opt.HkToggle})";
        BtnStart.Style = (Style)FindResource(busy ? "BtnDanger" : "BtnPrimary");
        BtnRec.Content = _rec.IsRecording ? $"■  Stop recording ({_d.Opt.HkRecord})" : "⏺  Start recording";
    }

    void SetStatus(string s)
    {
        _lastStatus = s;
        TxtStatus.Text = s;
        if (_tray != null) _tray.Text = Truncate("unFreezer — " + s, 63);
    }

    static string Truncate(string s, int n) => s.Length <= n ? s : s[..n];

    void UpdateStats()
    {
        var el = _eng.Elapsed.Elapsed;
        TxtCount.Text = _eng.Actions.ToString("N0");
        TxtTime.Text = el.ToString(@"hh\:mm\:ss\.f");
        double cps = el.TotalSeconds > 0.25 ? _eng.Actions / el.TotalSeconds : 0;
        TxtCps.Text = cps.ToString("0.0");
        if (_trayToggle != null) _trayToggle.Text = _eng.Running ? "Stop" : "Start";
        if (_onBinds) UpdateModeText();
    }

    // ------------------------------------------------------------ hotkeys

    void OnHotkey(int id)
    {
        switch (id)
        {
            case HkToggle: ToggleRun(); break;
            case HkRecord: ToggleRecord(); break;
            case HkPick: CaptureCursor(); break;
            case HkStop: EmergencyStop(); break;
        }
    }

    void CaptureCursor()
    {
        if (!Win32.GetCursorPos(out var p)) return;
        if (_mode == RunMode.Sequence)
        {
            AddPoint(p.X, p.Y);
            SetStatus($"Added point ({p.X}, {p.Y})");
        }
        else
        {
            _d.Cfg.X = p.X; _d.Cfg.Y = p.Y;
            _d.Cfg.Position = PosMode.Fixed;
            Rebind();
            SetStatus($"Fixed position set to ({p.X}, {p.Y})");
        }
    }

    void KeyCapture_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, _ => e.Key };
        if (key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;

        uint mod = 0;
        var m = Keyboard.Modifiers;
        if (m.HasFlag(ModifierKeys.Alt)) mod |= Win32.MOD_ALT;
        if (m.HasFlag(ModifierKeys.Control)) mod |= Win32.MOD_CONTROL;
        if (m.HasFlag(ModifierKeys.Shift)) mod |= Win32.MOD_SHIFT;
        if (m.HasFlag(ModifierKeys.Windows)) mod |= Win32.MOD_WIN;
        var def = new HotkeyDef(mod, (uint)KeyInterop.VirtualKeyFromKey(key));

        switch ((string)((FrameworkElement)sender).Tag)
        {
            case "toggle": _d.Opt.HkToggle = def; _hk?.Register(HkToggle, def); break;
            case "record": _d.Opt.HkRecord = def; _hk?.Register(HkRecord, def); break;
            case "pick": _d.Opt.HkPick = def; _hk?.Register(HkPick, def); break;
            case "stop": _d.Opt.HkStop = def; _hk?.Register(HkStop, def); break;
            case "key": _d.Cfg.Key = def; break;
        }
        RefreshHotkeyBoxes();
        UpdateStartButton();
        UpdateModeText();
    }

    // ------------------------------------------------------------ pick on screen

    void BeginPick(Action<int, int> done, string hint)
    {
        if (_picking || _rec.IsRecording || _eng.Running) return;
        _picking = true;
        _bm.Suspended = true;
        SetStatus(hint + " · Esc cancels");
        int px = 0, py = 0;
        bool got = false;

        try
        {
            _pickMouse = new MouseHook((msg, x, y, injected) =>
            {
                if (injected) return false;
                if (msg == Win32.WM_LBUTTONDOWN) { px = x; py = y; got = true; return true; }
                if (msg == Win32.WM_LBUTTONUP && got)
                {
                    Dispatcher.InvokeAsync(() => EndPick(true, px, py, done));
                    return true;
                }
                return false;
            });
            _pickKey = new KeyboardHook((msg, vk, injected) =>
            {
                if (!injected && vk == 0x1B && msg == Win32.WM_KEYDOWN)
                {
                    Dispatcher.InvokeAsync(() => EndPick(false, 0, 0, null));
                    return true;
                }
                return false;
            });
        }
        catch (Exception ex)
        {
            _pickMouse?.Dispose(); _pickMouse = null;
            _picking = false;
            _bm.Suspended = _rec.IsRecording;
            SetStatus("Could not start picking: " + ex.Message);
            return;
        }
        WindowState = WindowState.Minimized;
    }

    void EndPick(bool ok, int x, int y, Action<int, int>? done)
    {
        if (!_picking) return;
        _pickMouse?.Dispose(); _pickMouse = null;
        _pickKey?.Dispose(); _pickKey = null;
        _picking = false;
        _bm.Suspended = _rec.IsRecording;
        Show();
        WindowState = WindowState.Normal;
        Activate();
        if (ok && done != null) { done(x, y); SetStatus($"Picked ({x}, {y})"); }
        else SetStatus("Idle");
    }

    void PickPos_Click(object sender, RoutedEventArgs e) =>
        BeginPick((x, y) =>
        {
            _d.Cfg.X = x; _d.Cfg.Y = y; _d.Cfg.Position = PosMode.Fixed;
            Rebind();
        }, "Click the spot to click on");

    void PickWin_Click(object sender, RoutedEventArgs e) =>
        BeginPick((x, y) =>
        {
            var h = Win32.GetAncestor(Win32.WindowFromPoint(new Win32.POINT { X = x, Y = y }), Win32.GA_ROOT);
            _d.Cfg.TargetWindow = Win32.GetWindowTitle(h);
            Rebind();
        }, "Click inside the target window");

    void ClearWin_Click(object sender, RoutedEventArgs e)
    {
        _d.Cfg.TargetWindow = "";
        Rebind();
    }

    // ------------------------------------------------------------ sequence

    void AddPoint(int x, int y)
    {
        _d.Cfg.Sequence.Add(new SequencePoint { X = x, Y = y });
    }

    void SeqChanged(object? s, NotifyCollectionChangedEventArgs e)
    {
        RenumberSequence();
        UpdateModeText();
    }

    void RenumberSequence()
    {
        for (int i = 0; i < _d.Cfg.Sequence.Count; i++) _d.Cfg.Sequence[i].Index = i + 1;
        TxtSeqEmpty.Visibility = _d.Cfg.Sequence.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void SeqAddPick_Click(object sender, RoutedEventArgs e) =>
        BeginPick((x, y) => AddPoint(x, y), "Click where the new point should be");

    void SeqAddBlank_Click(object sender, RoutedEventArgs e) => AddPoint(0, 0);

    void SeqClear_Click(object sender, RoutedEventArgs e) => _d.Cfg.Sequence.Clear();

    static SequencePoint? PointOf(object sender) => (sender as FrameworkElement)?.DataContext as SequencePoint;

    void SeqCycleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (PointOf(sender) is { } p) p.Button = (MouseBtn)(((int)p.Button + 1) % 3);
    }

    void SeqCycleKind_Click(object sender, RoutedEventArgs e)
    {
        if (PointOf(sender) is { } p) p.Kind = (ClickKind)(((int)p.Kind + 1) % 3);
    }

    void SeqPick_Click(object sender, RoutedEventArgs e)
    {
        if (PointOf(sender) is not { } p) return;
        BeginPick((x, y) => { p.X = x; p.Y = y; }, "Click the new location");
    }

    void SeqUp_Click(object sender, RoutedEventArgs e)
    {
        if (PointOf(sender) is not { } p) return;
        int i = _d.Cfg.Sequence.IndexOf(p);
        if (i > 0) _d.Cfg.Sequence.Move(i, i - 1);
    }

    void SeqDown_Click(object sender, RoutedEventArgs e)
    {
        if (PointOf(sender) is not { } p) return;
        int i = _d.Cfg.Sequence.IndexOf(p);
        if (i >= 0 && i < _d.Cfg.Sequence.Count - 1) _d.Cfg.Sequence.Move(i, i + 1);
    }

    void SeqDel_Click(object sender, RoutedEventArgs e)
    {
        if (PointOf(sender) is { } p) _d.Cfg.Sequence.Remove(p);
    }

    // ------------------------------------------------------------ recorder

    void Rec_Click(object sender, RoutedEventArgs e) => ToggleRecord();

    void ToggleRecord()
    {
        if (_picking) return;
        if (_rec.IsRecording) { StopRecording(); return; }
        if (_eng.Running) return;

        NavRecorder.IsChecked = true;
        try
        {
            var ignoreKeys = new[] { _d.Opt.HkToggle.Vk, _d.Opt.HkRecord.Vk, _d.Opt.HkPick.Vk, _d.Opt.HkStop.Vk };
            _rec.Start(_d.Cfg.Macro, _d.Cfg.RecordMoves, IsOwnWindow, ignoreKeys);
        }
        catch (Exception ex)
        {
            SetStatus("Could not start recording: " + ex.Message);
            return;
        }
        _bm.Suspended = true;
        SetStatus("Recording…");
        UpdateStartButton();
        Notify("unFreezer", "Recording started");
    }

    void StopRecording()
    {
        _rec.Stop();
        _bm.Suspended = _picking;
        SetStatus($"Recorded {_d.Cfg.Macro.Count} events");
        UpdateStartButton();
        UpdateMacroInfo();
        Notify("unFreezer", $"Recorded {_d.Cfg.Macro.Count} events");
    }

    bool IsOwnWindow(int x, int y)
    {
        if (_hwnd == IntPtr.Zero) return false;
        var root = Win32.GetAncestor(Win32.WindowFromPoint(new Win32.POINT { X = x, Y = y }), Win32.GA_ROOT);
        return root == _hwnd;
    }

    void MacroChanged(object? s, NotifyCollectionChangedEventArgs e)
    {
        UpdateMacroInfo();
        if (_rec.IsRecording && MacroList.Items.Count > 0) MacroList.ScrollIntoView(MacroList.Items[^1]);
    }

    void UpdateMacroInfo()
    {
        double total = _d.Cfg.Macro.Sum(m => (double)m.DelayMs) / 1000.0;
        TxtMacroInfo.Text = $"RECORDED MACRO — {_d.Cfg.Macro.Count} events, {total:0.0} s";
        UpdateModeText();
    }

    void MacroClear_Click(object sender, RoutedEventArgs e)
    {
        if (!_rec.IsRecording) _d.Cfg.Macro.Clear();
    }

    void MacroSave_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "unFreezer macro (*.ufm)|*.ufm", FileName = "macro.ufm" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_d.Cfg.Macro, SettingsStore.Json));
            SetStatus("Macro saved");
        }
        catch (Exception ex) { SetStatus("Save failed: " + ex.Message); }
    }

    void MacroLoad_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "unFreezer macro (*.ufm)|*.ufm|All files|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var list = JsonSerializer.Deserialize<ObservableCollection<MacroEvent>>(File.ReadAllText(dlg.FileName), SettingsStore.Json);
            if (list == null) return;
            _d.Cfg.Macro.Clear();
            foreach (var m in list) _d.Cfg.Macro.Add(m);
            SetStatus($"Loaded {list.Count} events");
        }
        catch (Exception ex) { SetStatus("Load failed: " + ex.Message); }
    }

    // ------------------------------------------------------------ binds

    void BindsChanged(object? s, NotifyCollectionChangedEventArgs? e)
    {
        _bm.SetBinds(_d.Binds);
        TxtBindsEmpty.Visibility = _d.Binds.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateModeText();
    }

    void BindsEnabled_Click(object sender, RoutedEventArgs e)
    {
        _bm.Enabled = _d.BindsEnabled;
        if (!_d.BindsEnabled) _bm.StopAll();
        if (_trayBinds != null) _trayBinds.Checked = _d.BindsEnabled;
        UpdateModeText();
    }

    void BindAdd_Click(object sender, RoutedEventArgs e)
    {
        bool key = (string)((FrameworkElement)sender).Tag == "key";
        var b = key
            ? new BindDef
            {
                Name = "Key bind",
                OutKind = OutKind.Key,
                OutKey = new HotkeyDef(0, 0x45),
                IntervalMs = 100,
                TriggerKind = TriggerKind.Mouse,
                TriggerMouse = MouseBtn.X1,
                Mode = BindMode.Hold,
            }
            : new BindDef { Name = "LMB clicker" };
        _d.Binds.Add(b);
    }

    static BindDef? BindOf(object sender) => (sender as FrameworkElement)?.DataContext as BindDef;

    void BindDelete_Click(object sender, RoutedEventArgs e)
    {
        if (BindOf(sender) is not { } b) return;
        _bm.Stop(b);
        _d.Binds.Remove(b);
    }

    void BindOutQuick_Click(object sender, RoutedEventArgs e)
    {
        if (BindOf(sender) is not { } b) return;
        b.OutKind = OutKind.Mouse;
        b.OutMouse = Enum.Parse<MouseBtn>((string)((FrameworkElement)sender).Tag);
    }

    void BindTrigger_Click(object sender, RoutedEventArgs e)
    {
        if (BindOf(sender) is { } b)
            BeginBindCapture($"Press the trigger key or mouse button for \"{b.Name}\"…", (kind, vk, btn) =>
            {
                b.TriggerKind = kind;
                if (kind == TriggerKind.Key) b.TriggerVk = vk; else b.TriggerMouse = btn;
            });
    }

    void BindOut_Click(object sender, RoutedEventArgs e)
    {
        if (BindOf(sender) is { } b)
            BeginBindCapture($"Press the key or mouse button \"{b.Name}\" should send…", (kind, vk, btn) =>
            {
                if (kind == TriggerKind.Key) { b.OutKind = OutKind.Key; b.OutKey = new HotkeyDef(0, vk); }
                else { b.OutKind = OutKind.Mouse; b.OutMouse = btn; }
            });
    }

    void BeginBindCapture(string hint, Action<TriggerKind, uint, MouseBtn> apply)
    {
        if (_picking || _rec.IsRecording || _bindCapturing) return;
        if (_bm.Error != null) { SetStatus("Binds unavailable: " + _bm.Error); return; }
        _bindCapturing = true;
        TxtBindCapture.Text = hint + "   (Esc cancels)";
        BindCaptureBanner.Visibility = Visibility.Visible;
        _bm.Capture((ok, kind, vk, btn) => Dispatcher.InvokeAsync(() =>
        {
            if (ok) apply(kind, vk, btn);
            _bindCapturing = false;
            BindCaptureBanner.Visibility = Visibility.Collapsed;
        }));
    }

    // ------------------------------------------------------------ settings

    void AlwaysOnTop_Click(object sender, RoutedEventArgs e) => Topmost = _d.Opt.AlwaysOnTop;

    void ProfileSave_Click(object sender, RoutedEventArgs e)
    {
        var name = ProfileName.Text.Trim();
        if (name.Length == 0) { SetStatus("Type a profile name first"); return; }
        var copy = SettingsStore.Clone(_d.Cfg);
        var existing = _d.Profiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing != null) existing.Cfg = copy;
        else _d.Profiles.Add(new Profile { Name = name, Cfg = copy });
        SettingsStore.Save(_d);
        SetStatus($"Profile \"{name}\" saved");
    }

    void ProfileLoad_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileList.SelectedItem is not Profile p) { SetStatus("Select a profile first"); return; }
        if (_eng.Running || _rec.IsRecording) { SetStatus("Stop first, then load a profile"); return; }
        _d.Cfg = SettingsStore.Clone(p.Cfg);
        Rebind();
        ProfileName.Text = p.Name;
        SetStatus($"Profile \"{p.Name}\" loaded");
    }

    void ProfileDelete_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileList.SelectedItem is not Profile p) return;
        _d.Profiles.Remove(p);
        SettingsStore.Save(_d);
    }

    void Admin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--elevated")
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            QuitApp();
        }
        catch (Win32Exception) { SetStatus("Elevation cancelled"); }
        catch (Exception ex) { SetStatus("Could not restart: " + ex.Message); }
    }

    // ------------------------------------------------------------ tray

    void SetupTray()
    {
        System.Drawing.Icon? icon = null;
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/unfreezer.ico"));
            if (info != null) icon = new System.Drawing.Icon(info.Stream);
        }
        catch { /* fall back to the default icon */ }

        var menu = new System.Windows.Forms.ContextMenuStrip();
        _trayToggle = new System.Windows.Forms.ToolStripMenuItem("Start", null, (_, _) => Dispatcher.InvokeAsync(ToggleRun));
        menu.Items.Add(_trayToggle);
        _trayBinds = new System.Windows.Forms.ToolStripMenuItem("Binds enabled") { Checked = _d.BindsEnabled };
        _trayBinds.Click += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            _d.BindsEnabled = !_d.BindsEnabled;
            _bm.Enabled = _d.BindsEnabled;
            if (!_d.BindsEnabled) _bm.StopAll();
            Rebind();
        });
        menu.Items.Add(_trayBinds);
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("Show unFreezer", null, (_, _) => Dispatcher.InvokeAsync(ShowFromTray)));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("Exit", null, (_, _) => Dispatcher.InvokeAsync(QuitApp)));

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = icon ?? System.Drawing.SystemIcons.Application,
            Text = "unFreezer",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => Dispatcher.InvokeAsync(ShowFromTray);
    }

    void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    void Notify(string title, string text)
    {
        if (_tray == null || !_d.Opt.TrayNotify || IsVisible && WindowState != WindowState.Minimized) return;
        _tray.ShowBalloonTip(1500, title, text, System.Windows.Forms.ToolTipIcon.None);
    }

    void OnStateChanged(object? s, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _d.Opt.MinimizeToTray && !_picking) Hide();
    }

    // ------------------------------------------------------------ shutdown

    void QuitApp()
    {
        _quitting = true;
        Close();
    }

    void OnClosing(object? s, CancelEventArgs e)
    {
        _eng.Stop();
        if (_rec.IsRecording) _rec.Stop();
        _pickMouse?.Dispose();
        _pickKey?.Dispose();
        _hk?.Dispose();
        _bm.Dispose();
        SettingsStore.Save(_d);
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        if (!_quitting) _quitting = true;
    }
}
