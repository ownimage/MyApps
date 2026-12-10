using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MyHid.PCServer;

public partial class MainWindow : Window
{
    private Configuration _config = null!;
    private InputOutput _output = null!;
    private InputRouter _router = null!;
    private PeerLink _peer = null!;
    private PhoneServer _phone = null!;
    private Tunnel _tunnel = null!;
    private X509Certificate2 _certificate = null!;
    private WindowsCapture? _mouse;
    private MidiCapture _midi = null!;
    private HwndSource _source = null!;
    private readonly ConcurrentQueue<InputFrame> _midiQueue = new();
    private readonly DispatcherTimer _captureTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(10) };
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Mutex _singleInstance;
    private bool _mouseRemote, _midiRemote, _ready, _closing, _closed, _serverStarted;
    private readonly MidiLearn _learn = new();
    private Dictionary<string, MidiBinding> _mappings = new(StringComparer.OrdinalIgnoreCase);
    private string? _selectedMapping;
    private bool _recordKey, _refreshingMappings, _refreshingApplications;
    private string _mappingApplication = "";
    private IReadOnlyList<MidiApplicationOption> _applicationChoices = [];
    private MouseMode _activeMouseMode;
    private long _nextDevices, _nextReconnect;
    private string _lastMidi = "";
    private int _queuedMidi;
    private int _midiOverflow;
    private readonly bool _firstInstance;

    public MainWindow()
    {
        _singleInstance = new(true, "Local\\MyHID-PCServer", out _firstInstance);
        InitializeComponent();
        Rotate.ItemsSource = Translate.ItemsSource = new[] { "Left", "Right", "Middle", "Back (MB4)", "Forward (MB5)" };
        Rotate.SelectedIndex = 3;
        Translate.SelectedIndex = 4;
        MidiActions.ItemsSource = new[]
        {
            new ActionOption("Press", MidiAction.Press),
            new ActionOption("Key down", MidiAction.Down),
            new ActionOption("Key up", MidiAction.Up),
            new ActionOption("Follow MIDI note", MidiAction.Follow),
            new ActionOption("Toggle", MidiAction.Toggle),
            new ActionOption("Sequence", MidiAction.Sequence)
        };
        MidiApplication.DropDownOpened += (_, _) =>
        {
            _recordKey = false;
            ApplicationSearchBox.Clear();
            RefreshMidiApplications();
            _ = Dispatcher.BeginInvoke(() => { if (MidiApplication.IsDropDownOpen) ApplicationSearchBox.Focus(); });
        };
        MidiApplication.DropDownClosed += (_, _) => ApplicationSearchBox.Clear();
        MidiKeys.DropDownOpened += (_, _) => _recordKey = false;
        MidiActions.DropDownOpened += (_, _) => _recordKey = false;
        SourceInitialized += (_, _) => WindowsTheme.Apply(this);
        Loaded += Start;
        Closing += ShutDown;
    }

    private async void Start(object sender, RoutedEventArgs args)
    {
        if (!_firstInstance)
        {
            MessageBox.Show("MyHID PCServer is already running.", Title);
            _closed = true;
            Close();
            return;
        }

        try
        {
            _config = new(Configuration.StateFolder, Configuration.AppConfigPath());
            _output = new(Log);
            _router = new(_config, _output, _learn);
            _peer = new(_config, _router, Log);
            _certificate = PeerLink.Certificate(Configuration.StateFolder);
            _phone = new(_config, _peer, _router, _output, _certificate, Log);
            _tunnel = new(url => Dispatcher.InvokeAsync(() =>
            {
                PhoneOrigin.Text = url;
                Say("Cloudflare tunnel ready. Create a phone invitation using this URL.");
            }), Log);
            _source = (HwndSource)PresentationSource.FromVisual(this);
            _source.AddHook(PanicHook);
            if (!RegisterHotKey(_source.Handle, 1, 0x4007, 0x51)) Log("Could not register Ctrl+Alt+Shift+Q.");
            _mouse = new(_source, Publish);
            _midi = new(frame =>
            {
                if (Interlocked.Increment(ref _queuedMidi) <= 1024) _midiQueue.Enqueue(frame);
                else
                {
                    Interlocked.Decrement(ref _queuedMidi);
                    Interlocked.Exchange(ref _midiOverflow, 1);
                }
            });
            LoadSettings();
            _captureTimer.Tick += (_, _) => Guard(CaptureTick);
            _statusTimer.Tick += (_, _) => Guard(RefreshStatus);
            _captureTimer.Start();
            _statusTimer.Start();
            _ready = true;
            await _phone.Start();
            _serverStarted = true;
            Say("Listeners are running. Ctrl+Alt+Shift+Q stops capture and pauses replay.");
        }
        catch (Exception ex) { Say(ex.Message); }
    }

    private void LoadSettings()
    {
        string ip = LanIp();
        PhoneOrigin.Text = $"http://{ip}:{PhoneServer.Port}";
        _config.Read(root =>
        {
            var capture = root["capture"];
            var oldRemote = Configuration.Bool(capture?["remote"]);
            MouseDestination.SelectedIndex = Configuration.Bool(capture?["mouseRemote"], oldRemote) ? 1 : 0;
            MidiDestination.SelectedIndex = Configuration.Bool(capture?["midiRemote"], oldRemote) ? 1 : 0;
            ShowBackgroundMidiApplications.IsChecked = Configuration.Bool(capture?["midiShowBackground"]);
            MouseModeBox.SelectedIndex = (int)Math.Clamp(Configuration.Number(capture?["mode"], 0), 0, 3);
            RefreshMouseDevices(Configuration.Text(capture?["filter"]), Configuration.Bool(capture?["exactMouseFilter"]));
            Rotate.SelectedIndex = (int)Math.Clamp(Configuration.Number(capture?["rotate"], 4), 1, 5) - 1;
            Translate.SelectedIndex = (int)Math.Clamp(Configuration.Number(capture?["translate"], 5), 1, 5) - 1;
            PassButtons.IsChecked = Configuration.Bool(capture?["passButtons"]);
            RefreshMidi(Configuration.Text(capture?["midi"]));
            EnableAxes.IsChecked = Configuration.Bool(root["hid"]?["enabled"], true);
            EnableReplay.IsChecked = Configuration.Bool(root["replay"], true);
            DebugKeys.IsChecked = Configuration.Bool(root["debugKeys"]);
            MaxPresses.Text = Configuration.Number(root["hid"]?["max_presses_per_frame"], 3).ToString();
            MinInterval.Text = Configuration.Number(root["hid"]?["min_press_interval_ms"], 10).ToString();
            _mappings = MidiMappings.Read(root["midiMappings"]);
            return 0;
        });
        _output.Enable(EnableReplay.IsChecked == true);
        _output.Debug = DebugKeys.IsChecked == true;
        _router.Refresh();
        RefreshMidiApplications();
        RefreshMappingList(null);
    }

    private void CaptureTick()
    {
        if (_mouseRemote && _activeMouseMode == MouseMode.Gated && !_peer.Connected)
        {
            _mouse!.Configure(MouseMode.Off, 4, 5, false, "");
            _activeMouseMode = MouseMode.Off;
            Say("Gated capture stopped after the paired PC disconnected. Apply settings to resume.");
        }
        _mouse?.Tick();
        if (_mouse?.Probe.Poll(Environment.TickCount64) is { } mouseResult) ShowMouseProbeResult(mouseResult);
        bool overflow = Interlocked.Exchange(ref _midiOverflow, 0) != 0;
        while (_midiQueue.TryDequeue(out var frame))
        {
            Interlocked.Decrement(ref _queuedMidi);
            if (!overflow) Publish(frame);
        }
        if (overflow)
        {
            Publish(new("resetMidi"));
            Log("MIDI input queue filled. Released held MIDI outputs.");
        }
        UpdateMidiLearning();
    }

    private void RefreshStatus()
    {
        _router.Refresh();
        long now = Environment.TickCount64;
        if (now >= _nextDevices)
        {
            _nextDevices = now + 1000;
            RefreshMidi(MidiDevice.SelectedItem as string ?? "");
            if (MouseTab.IsSelected && !MouseFilter.IsDropDownOpen) RefreshMouseDevices();
        }
        if (_serverStarted && now >= _nextReconnect)
        {
            _nextReconnect = now + 3000;
            _peer.Reconnect();
        }
        Overview.Text = $"LAN {LanIp()}   ·   PC port {PeerLink.Port}   ·   Phone port {PhoneServer.Port}   ·   {_router.Current.Name}";
        MouseStatus.Text = $"Mouse reports: {_mouse?.Reports ?? 0:N0}\n{_mouse?.LastDevice}\n{_mouse?.LastReport}";
        MidiStatus.Text = _lastMidi.Length == 0 ? _midi.Status : $"{_midi.Status}  |  {_lastMidi}";
        PairingStatus.Text = $"PC: {_peer.Status}";
        PhoneStatus.Text = $"Phone: {(_phone.Connected ? "Connected" : _phone.Paired ? "Paired" : "Unpaired")}";
        TunnelButton.Content = _tunnel.Running ? "Stop Cloudflare tunnel" : "Start Cloudflare tunnel";
    }

    private void RefreshMidi(string selected)
    {
        var devices = MidiCapture.Devices();
        var names = new[] { "" }.Concat(devices.Select(device => device.Name).Distinct()).ToList();
        if (!names.Contains(selected)) names.Add(selected);
        if (MidiDevice.ItemsSource is not IEnumerable<string> previous || !previous.SequenceEqual(names))
            MidiDevice.ItemsSource = names;
        MidiDevice.SelectedItem = selected;
        _midi.Refresh(devices);
    }

    private sealed record MouseChoice(string Label, string Filter, bool Exact);
    private static readonly MouseChoice AllMice = new("All mice", "", false);

    private void RefreshMouseDevices(string? filter = null, bool exact = false)
    {
        if (_mouse is null) return;
        var selected = MouseFilter.SelectedItem as MouseChoice ?? AllMice;
        filter ??= selected.Filter;
        if (filter == selected.Filter) exact |= selected.Exact;
        var devices = _mouse.Devices();
        var choices = new List<MouseChoice> { AllMice };
        choices.AddRange(devices.Select((device, index) => new MouseChoice($"{index + 1}. {device.Name}", device.Path, true)));
        if (filter.Length > 0)
        {
            var matching = choices.Skip(1).Where(choice => MouseProbe.MatchesDevice(choice.Filter, filter, exact)).ToArray();
            if (matching.Length == 1) selected = matching[0];
            else
            {
                selected = new(exact ? $"Disconnected mouse ({filter})" : $"Saved hardware filter ({filter})", filter, exact);
                choices.Add(selected);
            }
        }
        else selected = AllMice;

        if (MouseFilter.ItemsSource is not IEnumerable<MouseChoice> previous || !previous.SequenceEqual(choices))
            MouseFilter.ItemsSource = choices;
        MouseFilter.SelectedItem = selected;
    }

    private void RefreshMiceClick(object sender, RoutedEventArgs args) => Guard(() => RefreshMouseDevices());
    private void IdentifyMouseClick(object sender, RoutedEventArgs args) => BeginMouseProbe(MouseProbeKind.Identify);
    private void LearnRotateClick(object sender, RoutedEventArgs args) => BeginMouseProbe(MouseProbeKind.Rotate);
    private void LearnTranslateClick(object sender, RoutedEventArgs args) => BeginMouseProbe(MouseProbeKind.Translate);

    private void BeginMouseProbe(MouseProbeKind kind) => Guard(() =>
    {
        if (_activeMouseMode != MouseMode.Off)
            throw new InvalidOperationException("Stop mouse capture before identifying a mouse or learning a button.");
        RefreshMouseDevices();
        var selected = MouseFilter.SelectedItem as MouseChoice ?? AllMice;
        _mouse!.Probe.Begin(kind, selected.Filter, selected.Exact, Environment.TickCount64);
        MouseProbeStatus.Text = kind == MouseProbeKind.Identify
            ? "Move the mouse you want to select."
            : "Press the middle, Back or Forward button on the selected mouse.";
        CancelMouseProbe.Visibility = Visibility.Visible;
    });

    private void CancelMouseProbeClick(object sender, RoutedEventArgs args) => CancelMouseIdentification();

    private void CancelMouseIdentification()
    {
        _mouse?.Probe.Cancel();
        MouseProbeStatus.Text = "";
        CancelMouseProbe.Visibility = Visibility.Collapsed;
    }

    private void ShowMouseProbeResult(MouseProbe.Result result)
    {
        CancelMouseProbe.Visibility = Visibility.Collapsed;
        if (result.Path is null)
        {
            MouseProbeStatus.Text = result.Kind == MouseProbeKind.Identify
                ? "No mouse movement detected. Try Identify mouse again."
                : "No supported button detected. Try learning the button again.";
            return;
        }
        if (result.Kind == MouseProbeKind.Identify)
        {
            RefreshMouseDevices(result.Path, exact: true);
            MouseProbeStatus.Text = $"Identified {(MouseFilter.SelectedItem as MouseChoice)?.Label}. Apply mouse settings to use it.";
            return;
        }
        var target = result.Kind == MouseProbeKind.Rotate ? Rotate : Translate;
        var other = result.Kind == MouseProbeKind.Rotate ? Translate : Rotate;
        if (other.SelectedIndex == result.Button - 1)
        {
            MouseProbeStatus.Text = "That button is already assigned to the other mode.";
            return;
        }
        target.SelectedIndex = result.Button - 1;
        MouseProbeStatus.Text = $"Learned {target.SelectedItem}. Apply mouse settings to use it.";
    }

    private void Publish(InputFrame frame)
    {
        if (frame.Kind == "midi") _lastMidi = DescribeMidi(frame);
        if (_learn.Observe(frame)) return;
        bool remote = frame.Kind is "midi" or "resetMidi" ? _midiRemote : _mouseRemote;
        if (remote) _peer.Publish(frame);
        else _router.Receive("local", frame);
    }

    private static string DescribeMidi(InputFrame frame)
    {
        int channel = (frame.A & 15) + 1;
        string kind = (frame.A >> 4) switch
        {
            8 => "Note Off", 9 => frame.C == 0 ? "Note Off" : "Note On", 10 => "Polyphonic Pressure",
            11 => "Control Change", 12 => "Program Change", 13 => "Channel Pressure", 14 => "Pitch Bend", _ => "System"
        };
        return frame.A >= 240 ? $"MIDI system  {frame.A:X2} {frame.B:X2} {frame.C:X2}" :
            $"MIDI {kind}  ·  channel {channel}  ·  {frame.A:X2} {frame.B:X2} {frame.C:X2}";
    }

    private void ApplyMouseClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        var mode = (MouseMode)MouseModeBox.SelectedIndex;
        bool remote = MouseDestination.SelectedIndex == 1;
        bool passButtons = PassButtons.IsChecked == true;
        int rotate = Rotate.SelectedIndex + 1, translate = Translate.SelectedIndex + 1;
        var mouse = MouseFilter.SelectedItem as MouseChoice ?? AllMice;
        if (rotate == translate) throw new ArgumentException("Choose different buttons for rotate and translate.");
        if (mode == MouseMode.Mirror && !remote) throw new ArgumentException("Mirror mode needs the paired PC as its destination.");
        if (mode == MouseMode.Gated && remote && !_peer.Connected) throw new ArgumentException("Connect the paired PC before enabling Gated mode.");
        CaptureTick();
        _mouse!.Configure(mode, rotate, translate, passButtons, mouse.Filter, mouse.Exact);
        MouseProbeStatus.Text = "";
        CancelMouseProbe.Visibility = Visibility.Collapsed;
        _activeMouseMode = mode;
        _mouseRemote = remote;
        if (remote) _peer.Reconnect();
        _config.Change(root =>
        {
            var capture = Configuration.Object(root, "capture");
            capture["mouseRemote"] = remote;
            capture["mode"] = (int)mode;
            capture["filter"] = mouse.Filter;
            capture["exactMouseFilter"] = mouse.Exact;
            capture["rotate"] = rotate;
            capture["translate"] = translate;
            capture["passButtons"] = passButtons;
        });
        Say(remote && !_peer.Connected ? "Mouse settings applied. Waiting for the paired PC." : "Mouse settings applied.");
    });

    private void ApplyMidiClick(object sender, RoutedEventArgs args) => Guard(ApplyMidiInput);

    private void ApplyMidiInput()
    {
        CaptureTick();
        Publish(new("resetMidi"));
        _midiRemote = MidiDestination.SelectedIndex == 1;
        string midi = MidiDevice.SelectedItem as string ?? "";
        _midi.Configure(midi);
        if (_midiRemote) _peer.Reconnect();
        _config.Change(root =>
        {
            var capture = Configuration.Object(root, "capture");
            capture["midiRemote"] = _midiRemote;
            capture["midi"] = midi;
        });
        Say(_midiRemote && !_peer.Connected ? "MIDI settings applied. Waiting for the paired PC." : "MIDI settings applied.");
    }

    private void StopMouse()
    {
        _mouse?.Configure(MouseMode.Off, 4, 5, false, "");
        CancelMouseIdentification();
        _activeMouseMode = MouseMode.Off;
        MouseModeBox.SelectedIndex = 0;
    }

    private void StopMidi()
    {
        CancelMidiLearning();
        _midi?.Configure("");
        CaptureTick();
        Publish(new("resetMidi"));
        MidiDevice.SelectedIndex = 0;
    }

    private void StopMouseClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        StopMouse();
        Say("Mouse capture stopped.");
    });

    private void StopMidiClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        StopMidi();
        Say("MIDI capture stopped.");
    });

    private async void SimulateMidiClick(object sender, RoutedEventArgs args)
    {
        if (!_ready) return;
        Publish(new("midi", 0x90, 60, 100));
        await Task.Delay(250);
        if (!_closing) Publish(new("midi", 0x80, 60, 0));
    }

    private void TestPeerClick(object sender, RoutedEventArgs args) => Guard(() =>
        Say(_peer.Connected ? "Paired PC is connected and exchanging heartbeats." : "Paired PC is disconnected."));

    private void SimulateMouseClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        Publish(new("axis", 1, 200, 200, 120));
        Publish(new("axis"));
    });

    private void InvitePcClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        RequireServer();
        var invite = _peer.Invitation(LanIp(), _certificate);
        Clipboard.SetText(invite);
        Say("Invitation copied. Paste it on the other PC within five minutes.");
    });

    private async void PairPcClick(object sender, RoutedEventArgs args)
    {
        PairPcButton.IsEnabled = false;
        try
        {
            RequireServer();
            await _peer.Connect(PeerTicket.Text);
            PeerTicket.Clear();
            Say("PC paired. Select Paired PC on the Mouse or MIDI tab to send input there.");
        }
        catch (Exception ex) { Say(ex.Message); }
        finally { PairPcButton.IsEnabled = true; }
    }

    private void RemovePcClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        _peer.Remove();
        Say("PC pairing removed. Remove the saved pairing on the other PC before pairing it again.");
    });

    private void InvitePhoneClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        RequireServer();
        if (!Uri.TryCreate(PhoneOrigin.Text.Trim(), UriKind.Absolute, out var origin) ||
            origin.Scheme is not ("http" or "https") || origin.UserInfo.Length > 0 ||
            origin.PathAndQuery != "/" || origin.Fragment.Length > 0)
            throw new ArgumentException("Enter a server origin such as the LAN address or an HTTPS tunnel URL.");
        var invitation = _phone.Invite(origin.GetLeftPart(UriPartial.Authority));
        Open($"http://127.0.0.1:{PhoneServer.Port}/phone-qr#{Uri.EscapeDataString(invitation)}");
        Say("Phone invitation open in the browser. Scan it within five minutes.");
    });

    private void RemovePhoneClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        _phone.Remove();
        Say("Phone pairing removed.");
    });

    private void ToggleTunnelClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        RequireServer();
        if (_tunnel.Running)
        {
            _tunnel.Stop();
            PhoneOrigin.Text = $"http://{LanIp()}:{PhoneServer.Port}";
            Say("Cloudflare tunnel stopped.");
        }
        else _tunnel.Start();
    });

    private void OutputClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        if (_ready) SaveOutput();
    });

    private void SaveOutput()
    {
        _output.Enable(EnableReplay.IsChecked == true);
        _output.Debug = DebugKeys.IsChecked == true;
        _config.Change(root =>
        {
            root["replay"] = EnableReplay.IsChecked == true;
            root["debugKeys"] = DebugKeys.IsChecked == true;
            Configuration.Object(root, "hid")["enabled"] = EnableAxes.IsChecked == true;
        });
        _router.Refresh();
    }

    private void SaveServerClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        if (!int.TryParse(MaxPresses.Text, out int max) || max is < 1 or > 20 ||
            !double.TryParse(MinInterval.Text, out double interval) || !double.IsFinite(interval) || interval is < 0 or > 1000)
            throw new ArgumentException("Enter a press limit of 1–20 and an interval of 0–1,000 ms.");
        _config.Change(root =>
        {
            var hid = Configuration.Object(root, "hid");
            hid["max_presses_per_frame"] = max;
            hid["min_press_interval_ms"] = interval;
        });
        _router.Refresh();
        Say("Server settings saved.");
    });

    private void EditLayoutsClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        RequireServer();
        Open(_phone.CreateEditorAddress());
        Say("PhoneButtons layout editor opened in the browser.");
    });

    private void RefreshMidiAppsClick(object sender, RoutedEventArgs args) => Guard(RefreshMidiApplications);

    private void RefreshMidiApplications()
    {
        if (_config is null) return;
        var saved = _config.Read(root => (root["midiApplications"] as JsonObject)?.Select(p => p.Key).ToArray() ?? []);
        _applicationChoices = RunningApplications.List(saved.Append(_mappingApplication).Where(n => n.Length > 0));
        FilterMidiApplications();
    }

    private void FilterMidiApplications()
    {
        if (_applicationChoices.Count == 0 || ApplicationSearchBox is null) return;
        var choices = RunningApplications.Filter(_applicationChoices, ApplicationSearchBox.Text,
            ShowBackgroundMidiApplications.IsChecked == true, _mappingApplication);
        _refreshingApplications = true;
        try
        {
            MidiApplication.ItemsSource = choices;
            MidiApplication.SelectedValue = _mappingApplication;
            ApplicationSearchEmpty.Visibility = choices.All(app => app.Name.Length == 0) && ApplicationSearchBox.Text.Trim().Length > 0
                ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _refreshingApplications = false; }
    }

    private void MidiAppSearchChanged(object sender, TextChangedEventArgs args) => FilterMidiApplications();

    private void ClearMidiAppSearchClick(object sender, RoutedEventArgs args)
    {
        ApplicationSearchBox.Clear();
        ApplicationSearchBox.Focus();
    }

    private void MidiAppSearchKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Down or Key.Enter or Key.Escape)) return;
        args.Handled = true;
        if (args.Key != Key.Escape)
        {
            var first = MidiApplication.Items.OfType<MidiApplicationOption>().FirstOrDefault(app => app.Name.Length > 0);
            if (first is not null) MidiApplication.SelectedItem = first;
            if (args.Key == Key.Down && first is not null)
            {
                (MidiApplication.ItemContainerGenerator.ContainerFromItem(first) as ComboBoxItem)?.Focus();
                return;
            }
        }
        ApplicationSearchBox.Clear();
        MidiApplication.IsDropDownOpen = false;
        MidiApplication.Focus();
    }

    private void ShowBackgroundMidiAppsClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        _config.Change(root => Configuration.Object(root, "capture")["midiShowBackground"] = ShowBackgroundMidiApplications.IsChecked == true);
        FilterMidiApplications();
    });

    private void MidiApplicationChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_ready || _refreshingApplications || MidiApplication.SelectedItem is not MidiApplicationOption option) return;
        string name = option.Name;
        CancelMidiLearning();
        _mappingApplication = name;
        _mappings = _config.Read(root => MidiMappings.Read(name.Length == 0 ? root["midiMappings"] : root["midiApplications"]?[name]));
        RefreshMappingList(null);
        LearnStatus.Text = name.Length == 0 ? "Default mappings for all applications." :
            "Edit a default to override it for this application. Remove an override to restore the default.";
    }

    private sealed record ActionOption(string Label, MidiAction Action);
    private sealed record MappingRow(string Selector, string Label);

    private void AddMidiMappingClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        CancelMidiLearning();
        if (MidiDevice.SelectedItem is string { Length: > 0 } device && _midi.Selected != device)
            ApplyMidiInput();
        CaptureTick();
        Publish(new("resetMidi"));
        _learn.Begin();
        _selectedMapping = null;
        MidiList.SelectedItem = null;
        MappingEditor.Visibility = Visibility.Collapsed;
        CancelLearnButton.Visibility = Visibility.Visible;
        LearnStatus.Text = "Play a MIDI note, move a controller, or press a program button.";
    });

    private void UpdateMidiLearning()
    {
        if (_learn.Learned is not { } learned || _selectedMapping == learned) return;
        _selectedMapping = learned;
        LoadMappingEditor(null);
        _recordKey = true;
        LearnStatus.Text = $"Learned {learned}. Press a keyboard key or choose one from the Key list.";
    }

    private void CaptureMappingKey(object sender, KeyEventArgs args)
    {
        UpdateMidiLearning();
        if (!_recordKey || _selectedMapping is null) return;
        Key key = args.Key switch
        {
            Key.System => args.SystemKey, Key.ImeProcessed => args.ImeProcessedKey, Key.DeadCharProcessed => args.DeadCharProcessedKey,
            _ => args.Key
        };
        args.Handled = true;
        if (args.IsRepeat || key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin || KeyInterop.VirtualKeyFromKey(key) == 0) return;
        SetMidiKey(MidiMappings.KeyId(key));
        SetMidiModifiers(Keyboard.Modifiers);
        _recordKey = false;
        if (MidiActions.SelectedValue is MidiAction.Sequence) AppendMidiSequenceClick(this, new RoutedEventArgs());
        else Guard(SaveMidiMapping);
    }

    private void LoadMappingEditor(MidiBinding? binding)
    {
        var (key, modifiers) = MidiMappings.Split(binding?.Key ?? "");
        SetMidiKey(key);
        if (binding is null) MidiKeys.SelectedIndex = -1;
        SetMidiModifiers(modifiers);
        MidiActions.SelectedValue = binding?.Action ?? MidiAction.Press;
        MidiSequence.Text = string.Join(Environment.NewLine, (binding?.Keys ?? []).Select(MidiMappings.FormatChord));
        MidiSequenceDelay.Text = (binding?.DelayMs ?? 100).ToString();
        MappingEditor.Visibility = Visibility.Visible;
    }

    private void SetMidiKey(string key)
    {
        var options = MidiMappings.KeyOptions.ToList();
        if (!options.Any(option => option.Key == key))
            options.Insert(0, new(MidiMappings.FormatKey(key), key));
        MidiKeys.ItemsSource = options;
        MidiKeys.SelectedValue = key;
    }

    private void SetMidiModifiers(ModifierKeys modifiers)
    {
        MidiCtrl.IsChecked = modifiers.HasFlag(ModifierKeys.Control);
        MidiAlt.IsChecked = modifiers.HasFlag(ModifierKeys.Alt);
        MidiShift.IsChecked = modifiers.HasFlag(ModifierKeys.Shift);
        MidiWin.IsChecked = modifiers.HasFlag(ModifierKeys.Windows);
    }

    private void SaveMidiMappingClick(object sender, RoutedEventArgs args) => Guard(SaveMidiMapping);

    private string SelectedMidiChord()
    {
        if (MidiKeys.SelectedValue is not string key) return "";
        var modifiers = ModifierKeys.None;
        if (MidiCtrl.IsChecked == true) modifiers |= ModifierKeys.Control;
        if (MidiAlt.IsChecked == true) modifiers |= ModifierKeys.Alt;
        if (MidiShift.IsChecked == true) modifiers |= ModifierKeys.Shift;
        if (MidiWin.IsChecked == true) modifiers |= ModifierKeys.Windows;
        return MidiMappings.Join(key, modifiers);
    }

    private void MidiActionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (MidiSequencePanel is not null)
            MidiSequencePanel.Visibility = MidiActions.SelectedItem is ActionOption { Action: MidiAction.Sequence } ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AppendMidiSequenceClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        string chord = SelectedMidiChord();
        if (chord.Length == 0) throw new InvalidOperationException("Choose a key or chord first.");
        MidiSequence.Text = MidiSequence.Text.TrimEnd() + (MidiSequence.Text.Trim().Length > 0 ? Environment.NewLine : "") + MidiMappings.FormatChord(chord);
        MidiActions.SelectedValue = MidiAction.Sequence;
        LearnStatus.Text = "Key added to sequence. Select Save mapping when finished.";
    });

    private void SaveMidiMapping()
    {
        if (_selectedMapping is not { } selector || MidiActions.SelectedValue is not MidiAction action)
            throw new InvalidOperationException("Choose the key and action first.");
        string chord = SelectedMidiChord();
        string[]? keys = null;
        int delay = 100;
        if (action == MidiAction.Sequence)
        {
            keys = MidiSequence.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(MidiMappings.NormalizeChord).ToArray();
            if (keys.Length is 0 or > 128 || keys.Any(k => InputOutput.BindingIdentity(k).Length == 0))
                throw new InvalidOperationException("Enter 1-128 valid keys or chords, one per line.");
            if (!int.TryParse(MidiSequenceDelay.Text, out delay) || delay is < 0 or > 10000)
                throw new InvalidOperationException("Enter a sequence delay from 0 to 10000 ms.");
            chord = keys[0];
        }
        if (chord.Length == 0) throw new InvalidOperationException("Choose a key or at least one modifier.");
        var bindings = new Dictionary<string, MidiBinding>(_mappings, StringComparer.OrdinalIgnoreCase)
        {
            [selector] = new(chord, action, keys, delay)
        };
        StoreMidiMappings(bindings);
        CancelMidiLearning();
        RefreshMappingList(selector);
        LearnStatus.Text = "Mapping saved.";
    }

    private void StoreMidiMappings(Dictionary<string, MidiBinding> mappings)
    {
        _config.Change(root =>
        {
            if (_mappingApplication.Length == 0) root["midiMappings"] = MidiMappings.Write(mappings);
            else Configuration.Object(root, "midiApplications")[_mappingApplication] = MidiMappings.Write(mappings);
        });
        _mappings = mappings;
        _router.Refresh();
    }

    private void RefreshMappingList(string? selection)
    {
        _refreshingMappings = true;
        var effective = _mappingApplication.Length == 0 ? _mappings : _config.Read(root => MidiMappings.ForApplication(root, _mappingApplication));
        var rows = effective.OrderBy(mapping => mapping.Key).Select(mapping =>
        {
            string chord = MidiMappings.FormatChord(mapping.Value.Key);
            string action = mapping.Value.Action switch
            {
                MidiAction.Down => "Key down", MidiAction.Up => "Key up",
                MidiAction.Follow => "Follow MIDI note", MidiAction.Toggle => "Toggle",
                MidiAction.Sequence => $"Sequence ({mapping.Value.Keys?.Length ?? 1} steps, {mapping.Value.DelayMs} ms)", _ => "Press"
            };
            string inherited = _mappingApplication.Length > 0 && !_mappings.ContainsKey(mapping.Key) ? " (default)" : "";
            return new MappingRow(mapping.Key, $"{mapping.Key}  →  {chord}  ·  {action}{inherited}");
        }).ToArray();
        MidiList.ItemsSource = rows;
        MidiList.SelectedItem = rows.FirstOrDefault(row => row.Selector == selection);
        _refreshingMappings = false;
        MappingSelected(MidiList, null);
    }

    private void MappingSelected(object sender, SelectionChangedEventArgs? args)
    {
        if (_refreshingMappings || MidiList is null || MappingEditor is null) return;
        var row = MidiList.SelectedItem as MappingRow;
        RemoveMappingButton.IsEnabled = row is not null && _mappings.ContainsKey(row.Selector);
        if (row is null)
        {
            MappingEditor.Visibility = Visibility.Collapsed;
            _selectedMapping = null;
            return;
        }
        CancelMidiLearning();
        _selectedMapping = row.Selector;
        LoadMappingEditor(_mappingApplication.Length == 0 ? _mappings[row.Selector] :
            _config.Read(root => MidiMappings.ForApplication(root, _mappingApplication)[row.Selector]));
    }

    private void RemoveMidiMappingClick(object sender, RoutedEventArgs args) => Guard(() =>
    {
        if (MidiList.SelectedItem is not MappingRow row) return;
        var bindings = new Dictionary<string, MidiBinding>(_mappings, StringComparer.OrdinalIgnoreCase);
        bindings.Remove(row.Selector);
        StoreMidiMappings(bindings);
        RefreshMappingList(null);
        LearnStatus.Text = "Mapping removed.";
    });

    private void RecordMidiKeyClick(object sender, RoutedEventArgs args)
    {
        _recordKey = true;
        CancelLearnButton.Visibility = Visibility.Visible;
        LearnStatus.Text = "Press a keyboard key or chord.";
    }

    private void CancelMidiLearnClick(object sender, RoutedEventArgs args)
    {
        CancelMidiLearning();
        MappingSelected(MidiList, null);
        LearnStatus.Text = "";
    }

    private void CancelMidiLearning()
    {
        _learn.Cancel();
        _recordKey = false;
        CancelLearnButton.Visibility = Visibility.Collapsed;
    }

    private void TabChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_ready || args.OriginalSource != sender || sender is not TabControl tabs) return;
        if (tabs.SelectedItem != MidiTab && (_learn.Active || _recordKey)) CancelMidiLearnClick(this, args);
        if (tabs.SelectedItem != MouseTab && _mouse?.Probe.Active == true) CancelMouseIdentification();
    }
    private nint PanicHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (WindowsTheme.IsThemeMessage(message)) _ = Dispatcher.InvokeAsync(() => WindowsTheme.Apply(this));
        if (message == 0x0312 && wParam == 1)
        {
            Guard(() => { StopMouse(); StopMidi(); });
            EnableReplay.IsChecked = false;
            Guard(SaveOutput);
            Say("Capture stopped and replay paused.");
            handled = true;
        }
        return 0;
    }

    private async void ShutDown(object? sender, CancelEventArgs args)
    {
        if (_closed) return;
        args.Cancel = true;
        if (_closing) return;
        _closing = true;
        _captureTimer.Stop();
        _statusTimer.Stop();
        try
        {
            _output?.Enable(false);
            _mouse?.Dispose();
            _midi?.Dispose();
            _peer?.Disconnect();
            _tunnel?.Dispose();
            if (_source is not null) UnregisterHotKey(_source.Handle, 1);
            if (_phone is not null) await _phone.Stop();
        }
        catch (Exception ex) { Say(ex.Message); }
        finally
        {
            _certificate?.Dispose();
            _singleInstance.ReleaseMutex();
            _singleInstance.Dispose();
            _closed = true;
            _ = Dispatcher.InvokeAsync(Close);
        }
    }

    private void Log(string text)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            Activity.Items.Insert(0, $"{DateTime.Now:T}  {text}");
            if (Activity.Items.Count > 100) Activity.Items.RemoveAt(100);
        });
    }

    private void Guard(Action action)
    {
        try
        {
            if (!_ready) throw new InvalidOperationException("PCServer is still starting.");
            action();
        }
        catch (Exception ex) { Say(ex.Message); }
    }

    private void RequireServer()
    {
        if (!_serverStarted) throw new InvalidOperationException("PCServer listeners are unavailable.");
    }

    private void Say(string text) => Status.Text = text;
    private static void Open(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    private static string LanIp() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
        .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address.Address))
            .Select(address => (Address: address.Address, Preferred: adapter.GetIPProperties().GatewayAddresses
                .Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork))))
        .OrderByDescending(candidate => candidate.Preferred).Select(candidate => candidate.Address.ToString()).FirstOrDefault() ?? "127.0.0.1";

    [System.Runtime.InteropServices.DllImport("user32", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [System.Runtime.InteropServices.DllImport("user32")]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}
