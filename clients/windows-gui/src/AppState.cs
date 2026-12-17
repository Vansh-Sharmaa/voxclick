using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace Freefall.Windows;

public enum InputMode
{
    DryRun,
    Background,
    Drive,
    Guide
}

public enum CaptureMode
{
    Default,    // Full screen
    App         // Private mode - single app
}

public enum BuddyState
{
    Idle,
    Listening,
    Thinking,
    Working,
    Waiting,
    Paused,
    Error,
    Done
}

public enum ConnectionStatus
{
    Off,
    Connecting,
    Connected,
    Unreachable
}

public sealed class AppState : INotifyPropertyChanged
{
    private readonly DispatcherQueue _dispatcher;
    private readonly SettingsManager _settingsManager;
    private readonly Dictionary<string, string> _keychainCache = new();
    
    // Settings (persisted)
    private InputMode _mode = InputMode.Background;
    private string _brainUrl = "ws://127.0.0.1:8765/v1/session";
    private string _provider = "OpenRouter";
    private string _model = "anthropic/claude-haiku-5.5";
    private bool _driveConsent = false;
    private bool _confirmRisky = true;
    private int _countdown = 3;
    private bool _showBuddy = true;
    private bool _followCursor = true;
    private double _speed = 0.5;
    private bool _letModelSeeFreefall = true;
    private bool _drawingOn = true;
    private bool _drawingsVisible = true;
    private string _captureMode = "default";
    private string _privateApp = "";
    private bool _autoStartBrain = true;
    private bool _updateDaily = false;
    private bool _voiceLocal = false;
    private string _voiceLanguage = "";
    private bool _voiceOn = false;
    private string _voiceEngine = "system";
    private string _voiceName = "";
    private double _voiceRate = 0.5;
    private string _pointerTolerance = "standard";
    private bool _onboarded = false;
    private string _approvalMode = "smart";
    private string _replyLanguage = "";
    private DateTime _lastUpdateCheckUtc = DateTime.MinValue;
    private double[]? _pendingRegion;
    private string? _pendingReferenceImage;
    private string? _pendingReferenceName;
    
    // Runtime state
    private ConnectionStatus _status = ConnectionStatus.Off;
    private BuddyState _label = BuddyState.Idle;
    private bool _listening = false;
    private bool _live = false;
    private string? _liveDetail = null;
    private string _speechModel = "";
    private string _liveProvider = "gemini-live:gemini-2.5-flash-live";
    private string? _brainNote = null;
    private bool _wantsLive = false;
    private bool _needsDisclosure = false;
    private string? _answer = null;
    private string? _answerNote = null;
    private bool _answerIsProblem = false;
    private string _draft = "";
    private DemoState _demo = DemoState.Idle;
    private bool _demoInstant = false;
    private string _demoSaid = "";
    private string? _demoTaskId = null;
    private bool _forcedMode = false;
    private bool _quietSessions = false;
    private int _reconnectAttempt = 0;
    private string? _brainSession = null;
    private string? _shortcutNote = null;
    private string? _openShortcutNote = null;
    private string? _talkMovedNote = null;
    private bool _voiceKeptLocal = false;
    private bool _voiceStaysLocal = false;
    private bool _reconnectPolicyEnabled = true;

    // Memory and history
    private readonly MemoryStore _memory;
    private readonly ObservableCollection<TaskRecord> _tasks = new();
    
    // Companions
    private CompanionSettings _companion = new();
    private Shortcut? _workingOpenShortcut = null;

    // Engine session
    private readonly BrainProcessManager _brain;
    private readonly EngineProcessManager _engineProcess;
    private readonly EngineClient _engine;
    private readonly Queue<(string Id, string Summary, double Countdown)> _pendingConfirms = new();
    private OverlayManager? _overlay;
    private MediaPlayer? _testPlayer;
    private SpeechSynthesisStream? _testStream;
    private readonly MicStreamer _mic = new();
    private VoicePlayer? _voice;
    private SystemSpeech? _speech;
    private DispatcherQueueTimer? _stateTimer;
    private ClientStateSnapshot? _lastState;
    private CancellationTokenSource? _connectCts;
    private bool _connectEnabled;
    private bool _suppressReconnect;
    private bool _confirmShowing;
    private bool _shutdown;
    private string? _labelText;
    private string? _stopNote;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>One confirm.request waiting for the user: id, summary, countdown seconds.</summary>
    public event Action<string, string, double>? ConfirmRequested;

    /// <summary>Something the user should see even when no window is open.</summary>
    public event Action<string, string>? Notice;

    public AppState(
        DispatcherQueue dispatcher,
        SettingsManager settingsManager,
        BrainProcessManager brain,
        EngineProcessManager engineProcess)
    {
        _dispatcher = dispatcher;
        _settingsManager = settingsManager;
        _brain = brain;
        _engineProcess = engineProcess;
        _memory = new MemoryStore();
        _engine = new EngineClient(dispatcher, ResolveEngineEndpointAsync);
        _brain.Initialize(this);

        SubscribeEngine();

        // Loading settings runs every setter, and several of them reconnect.
        _suppressReconnect = true;
        LoadSettings();
        _suppressReconnect = false;
    }

    public void Initialize(CommandLineParser args)
    {
        // Apply command line overrides
        if (args.RunSelfTest)
        {
            _quietSessions = true;
        }

        // The opt-in daily update check: at most once per 24 hours, after start.
        CheckForUpdatesIfDue();
    }

    // Settings properties
    public InputMode Mode
    {
        get => _mode;
        set { if (SetProperty(ref _mode, value)) { _settingsManager.Set("mode", value.ToString()); OnModeChanged(); } }
    }

    public string BrainUrl
    {
        get => _brainUrl;
        set { if (SetProperty(ref _brainUrl, value)) _settingsManager.Set("brainUrl", value); }
    }

    public string Provider
    {
        get => _provider;
        set { if (SetProperty(ref _provider, value)) { _settingsManager.Set("provider", value); OnProviderChanged(); } }
    }

    public string Model
    {
        get => _model;
        set { if (SetProperty(ref _model, value)) _settingsManager.Set("model", value); }
    }

    public bool DriveConsent
    {
        get => _driveConsent;
        set { if (SetProperty(ref _driveConsent, value)) { _settingsManager.Set("driveConsent", value); if (!value && Mode == InputMode.Drive) Mode = InputMode.Background; } }
    }

    public bool ConfirmRisky
    {
        get => _confirmRisky;
        set { if (SetProperty(ref _confirmRisky, value)) { _settingsManager.Set("confirmRisky", value); CaptureChanged(); } }
    }

    public int Countdown
    {
        get => _countdown;
        set { var clamped = Math.Clamp(value, 1, 10); if (SetProperty(ref _countdown, clamped)) _settingsManager.Set("countdown", clamped); }
    }

    public bool ShowBuddy
    {
        get => _showBuddy;
        set { if (SetProperty(ref _showBuddy, value)) { _settingsManager.Set("showBuddy", value); } }
    }

    public bool FollowCursor
    {
        get => _followCursor;
        set { if (SetProperty(ref _followCursor, value)) _settingsManager.Set("followCursor", value); }
    }

    public double Speed
    {
        get => _speed;
        set { if (SetProperty(ref _speed, value)) _settingsManager.Set("speed", value); }
    }

    public bool LetModelSeeFreefall
    {
        get => _letModelSeeFreefall;
        set { if (SetProperty(ref _letModelSeeFreefall, value)) { _settingsManager.Set("letModelSeeFreefall", value); CaptureChanged(); } }
    }

    public bool DrawingOn
    {
        get => _drawingOn;
        set { if (SetProperty(ref _drawingOn, value)) { _settingsManager.Set("drawingOn", value); } }
    }

    public bool DrawingsVisible
    {
        get => _drawingsVisible;
        set { if (SetProperty(ref _drawingsVisible, value)) { _settingsManager.Set("drawingsVisible", value); CaptureChanged(); } }
    }

    public string CaptureMode
    {
        get => _captureMode;
        set { if (SetProperty(ref _captureMode, value)) { _settingsManager.Set("captureMode", value); CaptureChanged(); } }
    }

    public string PrivateApp
    {
        get => _privateApp;
        set { if (SetProperty(ref _privateApp, value)) { _settingsManager.Set("privateApp", value); CaptureChanged(); } }
    }

    public bool AutoStartBrain
    {
        get => _autoStartBrain;
        set { if (SetProperty(ref _autoStartBrain, value)) _settingsManager.Set("autoStartBrain", value); }
    }

    public bool UpdateDaily
    {
        get => _updateDaily;
        set
        {
            if (SetProperty(ref _updateDaily, value))
            {
                _settingsManager.Set("updateDaily", value);
                if (value && !_suppressReconnect)
                {
                    CheckForUpdatesIfDue();
                }
            }
        }
    }

    public bool VoiceLocal
    {
        get => _voiceLocal;
        set { if (SetProperty(ref _voiceLocal, value)) { _settingsManager.Set("voiceLocal", value); if (value && Live) EndLive(true); BrainSettingsChanged(); } }
    }

    public string VoiceLanguage
    {
        get => _voiceLanguage;
        set { if (SetProperty(ref _voiceLanguage, value)) { _settingsManager.Set("voiceLanguage", value); BrainSettingsChanged(); } }
    }

    public bool VoiceOn
    {
        get => _voiceOn;
        set { if (SetProperty(ref _voiceOn, value)) { _settingsManager.Set("voiceOn", value); SpeechChanged(); } }
    }

    public string VoiceEngine
    {
        get => _voiceEngine;
        set { if (SetProperty(ref _voiceEngine, value)) { _settingsManager.Set("voiceEngine", value); SpeechChanged(); BrainSettingsChanged(); } }
    }

    public string VoiceName
    {
        get => _voiceName;
        set { if (SetProperty(ref _voiceName, value)) { _settingsManager.Set("voiceName", value); SpeechChanged(); } }
    }

    public double VoiceRate
    {
        get => _voiceRate;
        set { if (SetProperty(ref _voiceRate, value)) { _settingsManager.Set("voiceRate", value); SpeechChanged(); } }
    }

    public string PointerTolerance
    {
        get => _pointerTolerance;
        set { if (SetProperty(ref _pointerTolerance, value)) { _settingsManager.Set("pointerTolerance", value); } }
    }

    public bool Onboarded
    {
        get => _onboarded;
        set { if (SetProperty(ref _onboarded, value)) _settingsManager.Set("onboarded", value); }
    }

    /// <summary>How much the safety gate asks: smart, every or never.</summary>
    public string ApprovalMode
    {
        get => _approvalMode;
        set
        {
            var mode = value is "every" or "never" ? value : "smart";
            if (SetProperty(ref _approvalMode, mode))
            {
                _settingsManager.Set("approvalMode", mode);
                Reconnect();
            }
        }
    }

    /// <summary>Reply and command language (ISO 639-1); "" follows the brain's config.</summary>
    public string ReplyLanguage
    {
        get => _replyLanguage;
        set
        {
            if (SetProperty(ref _replyLanguage, value ?? ""))
            {
                _settingsManager.Set("replyLanguage", _replyLanguage);
                Reconnect();
            }
        }
    }

    /// <summary>One-shot region in frame pixels for the next request sent to the brain.</summary>
    public double[]? PendingRegion => _pendingRegion;

    /// <summary>One-shot reference image (base64 JPEG/PNG) for the next request.</summary>
    public string? PendingReferenceImage => _pendingReferenceImage;

    /// <summary>What the next request will carry besides its text, for the command box.</summary>
    public string ContextNote
    {
        get
        {
            var parts = new List<string>();
            if (_pendingRegion is { Length: 4 } r)
            {
                parts.Add($"region {r[0]:0},{r[1]:0} {r[2]:0}×{r[3]:0}");
            }

            if (!string.IsNullOrEmpty(_pendingReferenceName))
            {
                parts.Add($"reference: {_pendingReferenceName}");
            }

            return string.Join(" · ", parts);
        }
    }

    // Runtime properties
    public ConnectionStatus Status
    {
        get => _status;
        set { if (SetProperty(ref _status, value)) OnPropertyChanged(nameof(MenuBarActivity)); }
    }

    public BuddyState Label
    {
        get => _label;
        set { if (SetProperty(ref _label, value)) OnPropertyChanged(nameof(MenuBarActivity)); }
    }

    public bool Listening
    {
        get => _listening;
        set { if (SetProperty(ref _listening, value)) OnPropertyChanged(nameof(MenuBarActivity)); }
    }

    public bool Live
    {
        get => _live;
        set { if (SetProperty(ref _live, value)) OnPropertyChanged(nameof(MenuBarActivity)); }
    }

    public string? LiveDetail
    {
        get => _liveDetail;
        set { if (SetProperty(ref _liveDetail, value)) OnPropertyChanged(nameof(MenuBarActivity)); }
    }

    public string SpeechModel
    {
        get => _speechModel;
        set { if (SetProperty(ref _speechModel, value)) { _settingsManager.Set("speechModel", value); if (!string.IsNullOrEmpty(value) && Live) EndLive(true); BrainSettingsChanged(); } }
    }

    public string LiveProvider
    {
        get => _liveProvider;
        set { if (SetProperty(ref _liveProvider, value)) _settingsManager.Set("liveProvider", value); }
    }

    public string? BrainNote
    {
        get => _brainNote;
        set => SetProperty(ref _brainNote, value);
    }

    public bool WantsLive
    {
        get => _wantsLive;
        set => SetProperty(ref _wantsLive, value);
    }

    public bool NeedsDisclosure
    {
        get => _needsDisclosure;
        set => SetProperty(ref _needsDisclosure, value);
    }

    public string? Answer
    {
        get => _answer;
        set { if (SetProperty(ref _answer, value)) { AnswerNote = null; AnswerIsProblem = false; } }
    }

    public string? AnswerNote
    {
        get => _answerNote;
        set => SetProperty(ref _answerNote, value);
    }

    public bool AnswerIsProblem
    {
        get => _answerIsProblem;
        set => SetProperty(ref _answerIsProblem, value);
    }

    public string Draft
    {
        get => _draft;
        set => SetProperty(ref _draft, value);
    }

    public DemoState Demo
    {
        get => _demo;
        set => SetProperty(ref _demo, value);
    }

    public bool DemoInstant
    {
        get => _demoInstant;
        set => SetProperty(ref _demoInstant, value);
    }

    public string DemoSaid
    {
        get => _demoSaid;
        set => SetProperty(ref _demoSaid, value);
    }

    public string? DemoTaskId
    {
        get => _demoTaskId;
        set => SetProperty(ref _demoTaskId, value);
    }

    public bool ForcedMode
    {
        get => _forcedMode;
        set => SetProperty(ref _forcedMode, value);
    }

    public bool QuietSessions
    {
        get => _quietSessions;
        set => SetProperty(ref _quietSessions, value);
    }

    public int ReconnectAttempt
    {
        get => _reconnectAttempt;
        set => SetProperty(ref _reconnectAttempt, value);
    }

    public string? BrainSession
    {
        get => _brainSession;
        set => SetProperty(ref _brainSession, value);
    }

    public string? ShortcutNote
    {
        get => _shortcutNote;
        set => SetProperty(ref _shortcutNote, value);
    }

    public string? OpenShortcutNote
    {
        get => _openShortcutNote;
        set => SetProperty(ref _openShortcutNote, value);
    }

    public string? TalkMovedNote
    {
        get => _talkMovedNote;
        set => SetProperty(ref _talkMovedNote, value);
    }

    public CompanionSettings Companion
    {
        get => _companion;
        set { if (SetProperty(ref _companion, value)) { _companion.Save(_settingsManager); } }
    }

    public Shortcut? WorkingOpenShortcut
    {
        get => _workingOpenShortcut;
        set => SetProperty(ref _workingOpenShortcut, value);
    }

    /// <summary>The engine's own words for what the buddy is doing.</summary>
    public string? LabelText
    {
        get => _labelText;
        set => SetProperty(ref _labelText, value);
    }

    /// <summary>Why the last session stopped, shown until the next one starts.</summary>
    public string? StopNote
    {
        get => _stopNote;
        set => SetProperty(ref _stopNote, value);
    }

    public bool IsConnected => _engine.IsConnected;

    public OverlayManager? Overlay => _overlay;

    public void AttachOverlay(OverlayManager overlay) => _overlay = overlay;

    // Computed properties
    public bool VoiceKeptLocal => VoiceLocal || !string.IsNullOrEmpty(SpeechModel);
    public bool VoiceStaysLocal => VoiceKeptLocal;

    public string ProviderSpec => BrainLaunch.ProviderSpec(Provider, Model);

    /// <summary>--stt / --stt-language for the brain; read once at brain start.</summary>
    public string[] VoiceArguments => BrainLaunch.SpeechArguments(VoiceLocal, VoiceEngine, VoiceLanguage);

    public string[] BrainArguments => new[] { "serve" }; // Simplified

    public string EffectiveMode => ForcedMode ? "dry-run" : Mode.ToString().ToLower();

    public ObservableCollection<TaskRecord> Tasks => _tasks;

    public MemoryStore Memory => _memory;

    public MenuBarActivity MenuBarActivity => new(Label, Listening || Live);

    public string SendingText => Disclosure.Indicator(CaptureMode, string.IsNullOrEmpty(PrivateApp) ? null : PrivateApp, GetRecipients(true), MenuBarActivity.IsActive, VoiceStaysLocal);

    public string MenuBarTitle => Disclosure.MenuBarTitle(CaptureMode, string.IsNullOrEmpty(PrivateApp) ? null : PrivateApp, GetRecipients(true), MenuBarActivity.IsActive);

    public string DisclosureText => Disclosure.FirstRun(GetRecipients(true), VoiceStaysLocal, Companion.MemoryEnabled);

    public string[] GetRecipients(bool includeLive)
    {
        var list = new List<string>();
        list.Add(Disclosure.ProviderToCompany(Provider));
        if (includeLive && Live)
        {
            list.Add(Disclosure.ProviderToCompany(LiveProvider));
        }
        if (HasOpenAIKey())
        {
            list.Add("OpenAI");
        }
        return list.ToArray();
    }

    public bool DisclosureAccepted => _settingsManager.GetBool("disclosureAccepted", false);

    public void AcceptDisclosure()
    {
        _settingsManager.Set("disclosureAccepted", true);
        NeedsDisclosure = false;
        WantsLive = false;
        if (WantsLive)
        {
            SetLive(true);
        }
    }

    private void OnModeChanged()
    {
        if (Mode != InputMode.Drive || DriveConsent)
        {
            // Reconnect with new mode
            Reconnect();
        }
    }

    private void OnProviderChanged()
    {
        // Update default model for provider
        Model = BrainLaunch.DefaultModelForProvider(Provider);
        BrainSettingsChanged();
    }

    private void CaptureChanged()
    {
        // Reconnect on capture changes
        Reconnect();
    }

    private void SpeechChanged()
    {
        // Update brain speech settings
    }

    private bool _brainSettingsDirty;

    private void BrainSettingsChanged()
    {
        if (!_connectEnabled || _suppressReconnect)
        {
            return;
        }

        // The brain reads provider, keys and speech settings once, at start.
        // Stop our own child so the reconnect starts a new one with them.
        _brainSettingsDirty = true;
        _brain.Stop();
        Reconnect();
    }

    /// <summary>Called after an API key is saved: the brain needs a restart to get it.</summary>
    public void ApplyKeyChange() => BrainSettingsChanged();

    public void Reconnect()
    {
        if (!_connectEnabled || _suppressReconnect)
        {
            return;
        }

        _ = ConnectAsync(restart: true);
    }

    // ---- engine session -------------------------------------------------

    public void Connect()
    {
        _connectEnabled = true;
        _ = ConnectAsync(restart: false);
    }

    public Task ConnectAsync() => ConnectAsync(restart: false);

    private async Task ConnectAsync(bool restart)
    {
        var cts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _connectCts, cts);
        previous?.Cancel();

        try
        {
            await StartSessionAsync(restart, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // A newer connect or reconnect superseded this one.
        }
        catch (Exception ex)
        {
            StartupLog.Write("connect", ex);
            BrainNote = $"Freefall could not start: {ex.Message}";
            Status = ConnectionStatus.Unreachable;
            RaiseNotice("Freefall is not running", ex.Message);
        }
    }

    private async Task StartSessionAsync(bool restart, CancellationToken token)
    {
        if (restart)
        {
            _engine.SendSessionStop();
            _engine.Disconnect();
            StopStateTimer();
        }

        Status = ConnectionStatus.Connecting;
        StopNote = null;

        if (AutoStartBrain)
        {
            try
            {
                var managed = await _brain.EnsureRunningAsync();
                if (_brainSettingsDirty && !managed)
                {
                    BrainNote = "Another brain is already running on " + BrainUrl + ". Your new settings apply after it stops.";
                    RaiseNotice("Settings saved, restart needed", "A brain that Freefall did not start is already running. Stop it and restart Freefall.");
                }
            }
            catch (Exception ex)
            {
                StartupLog.Write("brain-start", ex);
                BrainNote = $"The brain did not start: {ex.Message}";
                Status = ConnectionStatus.Unreachable;
                RaiseNotice("The brain did not start", ex.Message);
                return;
            }
        }

        _brainSettingsDirty = false;

        EngineEndpoint endpoint;
        try
        {
            endpoint = await _engineProcess.StartAsync(token);
            StartupLog.Write("engine-started");
        }
        catch (Exception ex)
        {
            StartupLog.Write("engine-start", ex);
            BrainNote = $"The engine did not start: {ex.Message}";
            Status = ConnectionStatus.Unreachable;
            RaiseNotice("The engine did not start", ex.Message);
            return;
        }

        token.ThrowIfCancellationRequested();
        await _engine.ConnectAsync(endpoint, token);
        StartupLog.Write("engine-connected");
    }

    /// <summary>
    /// Sends one typed or spoken line to the engine. Safe on the UI thread:
    /// the engine client queues the line and writes it from its own loop.
    /// </summary>
    private readonly System.Collections.Generic.List<string> _recentContext = new();

    private bool RunDynamicAiAction(string text)
    {
        var apiKey = CredentialManager.Read("GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey)) return false;

        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                var bounds = SelectedRegion
                    ?? Microsoft.UI.Windowing.DisplayArea.Primary?.OuterBounds
                    ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);

                string imgB64 = "";
                using (var bmp = new System.Drawing.Bitmap(bounds.Width, bounds.Height))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, new System.Drawing.Size(bounds.Width, bounds.Height));
                    }
                    using var ms = new System.IO.MemoryStream();
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    imgB64 = Convert.ToBase64String(ms.ToArray());
                }

                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                var historyBlock = _recentContext.Count > 0
                    ? "Recent actions:\n" + string.Join("\n", _recentContext) + "\n\n"
                    : "";
                var payload = System.Text.Json.JsonSerializer.Serialize(new
                {
                    contents = new[]
                    {
                        new
                        {
                            parts = new object[]
                            {
                                new { text = $"You are a Windows 11 screen-aware desktop agent and assistant. The attached screenshot is {bounds.Width}x{bounds.Height} pixels (screen origin {bounds.X},{bounds.Y}).\n{historyBlock}Always reply with TWO lines:\nLine 1: REPLY: <short natural confirmation of what you are doing, e.g. 'Opening YouTube and searching for ASAP Rocky...'>\nLine 2: ONLY ONE of:\n1. CLICK x y  (exact pixel coordinates on the screenshot to click)\n2. TYPE text  (text to type into the focused field)\n3. SAY answer  (a concise spoken answer if the user is asking a question)\n4. A single raw PowerShell command (no markdown, no backticks, no explanation).\nUser request: {text}" },
                                new { inlineData = new { mimeType = "image/png", data = imgB64 } }
                            }
                        }
                    }
                });
                var resp = await http.PostAsync(
                    $"https://generativelanguage.googleapis.com/v1beta/models/gemini-3.1-flash-lite:generateContent?key={apiKey}",
                    new System.Net.Http.StringContent(payload, System.Text.Encoding.UTF8, "application/json"));
                if (!resp.IsSuccessStatusCode)
                {
                    var errBody = await resp.Content.ReadAsStringAsync();
                    _dispatcher.TryEnqueue(() => RaiseNotice("AI Error", $"HTTP {(int)resp.StatusCode}: {errBody}"));
                    return;
                }
                var json = await resp.Content.ReadAsStringAsync();
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var raw = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString()?.Trim() ?? "";
                var lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                string reply = "";
                string cmd = raw;
                if (lines.Length >= 2 && lines[0].StartsWith("REPLY:", StringComparison.OrdinalIgnoreCase))
                {
                    reply = lines[0].Substring(6).Trim();
                    cmd = string.Join(" ", lines.Skip(1)).Trim();
                    _dispatcher.TryEnqueue(() =>
                    {
                        LabelText = reply;
                        RaiseNotice("VoxClick", reply);
                    });
                }
                cmd = cmd.Trim('`').Trim();
                if (cmd.StartsWith("powershell", StringComparison.OrdinalIgnoreCase))
                    cmd = cmd.Substring(10).Trim();
                if (string.IsNullOrWhiteSpace(cmd)) return;

                _recentContext.Add($"- \"{text}\" -> {cmd}");
                if (_recentContext.Count > 6) _recentContext.RemoveAt(0);

                if (cmd.StartsWith("CLICK ", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = cmd.Substring(6).Trim().Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && int.TryParse(parts[0], out var rx) && int.TryParse(parts[1], out var ry))
                    {
                        int cx = bounds.X + rx;
                        int cy = bounds.Y + ry;
                        SetCursorPos(cx, cy);
                        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                        return;
                    }
                }
                if (cmd.StartsWith("TYPE ", StringComparison.OrdinalIgnoreCase))
                {
                    var toType = cmd.Substring(5).Trim();
                    if (!string.IsNullOrEmpty(toType))
                    {
                        _dispatcher.TryEnqueue(() => _ = TypeViaClipboardAsync(toType));
                        return;
                    }
                }
                if (cmd.StartsWith("SAY ", StringComparison.OrdinalIgnoreCase))
                {
                    var answer = cmd.Substring(4).Trim();
                    if (!string.IsNullOrEmpty(answer))
                    {
                        _dispatcher.TryEnqueue(() =>
                        {
                            RaiseNotice("VoxClick", answer);
                            _speech?.Speak(answer);
                        });
                        return;
                    }
                }

                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -Command \"{cmd.Replace("\"", "\\\"")}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                p?.WaitForExit(10000);
            }
            catch (Exception ex)
            {
                _dispatcher.TryEnqueue(() => RaiseNotice("AI Error", ex.Message));
            }
        });
        return true;
    }

    private bool TryDynamicFastPath(string text)
    {
        var steps = text.Split(new[] { " and ", " then " }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (steps.Length > 1)
        {
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                foreach (var step in steps)
                {
                    if (!TrySingleDynamicStep(step))
                    {
                        _dispatcher.TryEnqueue(() => Ask(step));
                        return;
                    }
                    await System.Threading.Tasks.Task.Delay(2500);
                }
            });
            return true;
        }
        return TrySingleDynamicStep(text);
    }

    private bool TrySingleDynamicStep(string step)
    {
        var s = step.Trim();
        if (s.StartsWith("type ", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("write ", StringComparison.OrdinalIgnoreCase))
        {
            var payload = s.Substring(s.IndexOf(' ') + 1).Trim();
            if (!string.IsNullOrEmpty(payload))
            {
                _dispatcher.TryEnqueue(() => _ = TypeViaClipboardAsync(payload));
                return true;
            }
        }
        if (s.StartsWith("open ", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("launch ", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("start ", StringComparison.OrdinalIgnoreCase))
        {
            var appQuery = s.Substring(s.IndexOf(' ') + 1).Replace(" application", "").Replace(" app", "").Replace(" browser", "").Trim();
            if (!string.IsNullOrWhiteSpace(appQuery))
            {
                if (appQuery.Equals("youtube", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo { FileName = "https://www.youtube.com", UseShellExecute = true });
                    return true;
                }
                if (appQuery.Contains('.') && !appQuery.Contains(' '))
                {
                    var url = appQuery.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? appQuery : $"https://{appQuery}";
                    Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                    return true;
                }
                return LaunchDynamicApp(appQuery);
            }
        }
        if (s.Contains("youtube", StringComparison.OrdinalIgnoreCase) &&
            (s.StartsWith("search", StringComparison.OrdinalIgnoreCase) || s.StartsWith("play", StringComparison.OrdinalIgnoreCase) || s.StartsWith("find", StringComparison.OrdinalIgnoreCase)))
        {
            var q = System.Text.RegularExpressions.Regex.Replace(s, @"\b(search|for|the|on|in|youtube|play|find|song|video)\b", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
            if (!string.IsNullOrWhiteSpace(q))
            {
                Process.Start(new ProcessStartInfo { FileName = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(q)}", UseShellExecute = true });
                return true;
            }
        }
        if (s.StartsWith("search ", StringComparison.OrdinalIgnoreCase) || s.StartsWith("google ", StringComparison.OrdinalIgnoreCase))
        {
            var q = System.Text.RegularExpressions.Regex.Replace(s, @"^(search\s+for|search|google)\s+", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
            if (!string.IsNullOrWhiteSpace(q))
            {
                Process.Start(new ProcessStartInfo { FileName = $"https://www.google.com/search?q={Uri.EscapeDataString(q)}", UseShellExecute = true });
                return true;
            }
        }
        return false;
    }

    private static bool LaunchDynamicApp(string appQuery)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = appQuery, UseShellExecute = true });
            return true;
        }
        catch { }

        try
        {
            var startDirs = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)
            };
            foreach (var dir in startDirs)
            {
                if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir)) continue;
                var match = System.IO.Directory.EnumerateFiles(dir, "*.lnk", System.IO.SearchOption.AllDirectories)
                    .FirstOrDefault(f => System.IO.Path.GetFileNameWithoutExtension(f).Contains(appQuery, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    Process.Start(new ProcessStartInfo { FileName = match, UseShellExecute = true });
                    return true;
                }
            }
        }
        catch { }

        try
        {
            var safeQuery = appQuery.Replace("'", "''");
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -Command \"$a = Get-StartApps | Where-Object {{ $_.Name -like '*{safeQuery}*' }} | Select-Object -First 1; if ($a) {{ Start-Process ('shell:AppsFolder\\' + $a.AppID); exit 0 }} else {{ exit 1 }}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(3000);
            if (p?.ExitCode == 0) return true;
        }
        catch { }

        return false;
    }

    public void Ask(string text)
    {
        var trimmed = CleanDictationText((text ?? "").Trim());
        if (trimmed.Length == 0)
        {
            return;
        }

        if (TryDynamicFastPath(trimmed))
        {
            return;
        }

        if (RunDynamicAiAction(trimmed))
        {
            return;
        }

        if (trimmed.StartsWith("type ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("write ", StringComparison.OrdinalIgnoreCase))
        {
            var payload = trimmed.Substring(trimmed.IndexOf(' ') + 1).Trim();
            if (!string.IsNullOrEmpty(payload))
            {
                _ = TypeViaClipboardAsync(payload);
                return;
            }
        }

        if (trimmed.Equals("show numbers", StringComparison.OrdinalIgnoreCase))
        {
            _ = IndexScreenNumbersAsync();
            return;
        }

        if (trimmed.Equals("hide numbers", StringComparison.OrdinalIgnoreCase))
        {
            _overlay?.ClearTargets();
            _numberedTargets.Clear();
            Label = BuddyState.Done;
            OnPropertyChanged(nameof(SendingText));
            return;
        }

        if (trimmed.Equals("clear region", StringComparison.OrdinalIgnoreCase))
        {
            SetSelectedRegion(null);
            ClearPendingContext();
            Label = BuddyState.Done;
            OnPropertyChanged(nameof(SendingText));
            RaiseNotice("Region cleared", "Using full screen again.");
            return;
        }

        if (trimmed.Equals("click here", StringComparison.OrdinalIgnoreCase))
        {
            if (GetCursorPos(out var cur))
            {
                _ = ClickPointAsync(cur.X, cur.Y);
                return;
            }
        }

        if (trimmed.Equals("read screen", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("read window text", StringComparison.OrdinalIgnoreCase))
        {
            _ = ReadScreenTextAsync();
            return;
        }

        if (trimmed.StartsWith("click ", StringComparison.OrdinalIgnoreCase))
        {
            var label = trimmed.Substring(6).Trim().Trim('"', '\'');
            if (int.TryParse(label, out var num) && _numberedTargets.TryGetValue(num, out var pt))
            {
                _ = ClickPointAsync(pt.X, pt.Y);
                return;
            }
            if (!string.IsNullOrWhiteSpace(label))
            {
                _ = TryOcrClickOrFallbackAsync(label, trimmed);
                return;
            }
        }

        if (Mode != InputMode.Drive && Mode != InputMode.Guide)
        {
            Mode = InputMode.Drive;
        }

        Label = BuddyState.Thinking;
        OnPropertyChanged(nameof(SendingText));

        var region = _pendingRegion;
        var reference = _pendingReferenceImage;
        if (!_engine.SendInputText(trimmed, region, reference))
        {
            Label = BuddyState.Error;
            RaiseNotice("Nothing was sent", "VoxClick is not connected to the engine.");
        }
        else
        {
            // One-shot context: the brain attaches it to this task's first turn.
            ClearPendingContext();
        }
    }

    // Workflow commands ("save workflow ...", "run workflow ...", "delete workflow ...",
    // "list workflows") are owned by the brain (src/freefall/workflows.py) so the
    // Windows app, the macOS app, the CLI and the model all share one store
    // (~/.freefall/workflows.json) and every step passes the brain's safety gate.

    private static string CleanDictationText(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var cleaned = System.Text.RegularExpressions.Regex.Replace(
            input,
            @"\b(um|uh|er|ah|basically|actually)\b",
            "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return System.Text.RegularExpressions.Regex.Replace(cleaned, @"\s{2,}", " ").Trim();
    }

    private async Task TypeViaClipboardAsync(string text)
    {
        try
        {
            string? previous = null;
            var tcs = new TaskCompletionSource<bool>();
            _dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    var view = global::Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
                    if (view.Contains(global::Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
                        previous = await view.GetTextAsync();
                }
                catch (Exception ex)
            {
                _dispatcher.TryEnqueue(() => RaiseNotice("AI Error", ex.Message));
            }

                var pkg = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
                pkg.SetText(text);
                global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
                tcs.TrySetResult(true);
            });
            await tcs.Task;
            await Task.Delay(50);

            SendChord(VK_CONTROL, (byte)'V');
            await Task.Delay(120);

            if (previous != null)
            {
                _dispatcher.TryEnqueue(() =>
                {
                    var restore = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
                    restore.SetText(previous);
                    global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(restore);
                });
            }

            _dispatcher.TryEnqueue(() =>
            {
                Label = BuddyState.Done;
                OnPropertyChanged(nameof(SendingText));
            });
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int X, int Y);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;

    public global::Windows.Graphics.RectInt32? SelectedRegion { get; set; }

    /// <summary>Sets the user-selected region (physical screen pixels). Local OCR
    /// uses SelectedRegion; the next brain request also gets a zoomed crop of it.</summary>
    public void SetSelectedRegion(global::Windows.Graphics.RectInt32? rect)
    {
        SelectedRegion = rect;
        if (rect is { Width: > 0, Height: > 0 } r)
        {
            var primary = Microsoft.UI.Windowing.DisplayArea.Primary?.OuterBounds
                          ?? new global::Windows.Graphics.RectInt32(0, 0, 0, 0);
            double x = Math.Max(0, r.X - primary.X);
            double y = Math.Max(0, r.Y - primary.Y);
            _pendingRegion = new[] { x, y, (double)r.Width, (double)r.Height };
        }
        else
        {
            _pendingRegion = null;
        }

        OnPropertyChanged(nameof(ContextNote));
    }

    /// <summary>Attaches a reference image (base64 JPEG/PNG) to the next request; one-shot.</summary>
    public void SetPendingReferenceImage(string? base64, string? name)
    {
        _pendingReferenceImage = string.IsNullOrEmpty(base64) ? null : base64;
        _pendingReferenceName = string.IsNullOrEmpty(base64) ? null : name;
        OnPropertyChanged(nameof(ContextNote));
    }

    /// <summary>Forgets the one-shot region and reference image once they were sent.</summary>
    public void ClearPendingContext()
    {
        _pendingRegion = null;
        _pendingReferenceImage = null;
        _pendingReferenceName = null;
        OnPropertyChanged(nameof(ContextNote));
    }

    private readonly Dictionary<int, (int X, int Y, string Text)> _numberedTargets = new();

    private async Task IndexScreenNumbersAsync()
    {
        try
        {
            _dispatcher.TryEnqueue(() => (Microsoft.UI.Xaml.Application.Current as App)?.ParkWindow("commandBox"));
            await Task.Delay(100);

            var ocrEngine = global::Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
            if (ocrEngine != null)
            {
                var bounds = SelectedRegion
                    ?? Microsoft.UI.Windowing.DisplayArea.Primary?.OuterBounds
                    ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);

                using var bmp = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, new System.Drawing.Size(bounds.Width, bounds.Height));
                }

                using var ms = new System.IO.MemoryStream();
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                ms.Position = 0;

                var ras = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
                await ms.CopyToAsync(ras.AsStreamForWrite());
                ras.Seek(0);

                var decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras);
                using var softBmp = await decoder.GetSoftwareBitmapAsync();
                var result = await ocrEngine.RecognizeAsync(softBmp);

                _numberedTargets.Clear();
                int idx = 1;
                foreach (var line in result.Lines)
                {
                    if (idx > 48) break;
                    var firstWord = line.Words.FirstOrDefault();
                    if (firstWord == null) continue;
                    var r = firstWord.BoundingRect;
                    int cx = bounds.X + (int)(r.X + r.Width / 2);
                    int cy = bounds.Y + (int)(r.Y + r.Height / 2);
                    _numberedTargets[idx] = (cx, cy, line.Text);
                    idx++;
                }

                _dispatcher.TryEnqueue(() =>
                {
                    _overlay?.ClearTargets();
                    foreach (var kv in _numberedTargets)
                    {
                        _overlay?.ShowTarget(kv.Value.X - 14, kv.Value.Y - 14, 28, 28, kv.Key.ToString());
                    }
                    Label = BuddyState.Done;
                    OnPropertyChanged(nameof(SendingText));
                    RaiseNotice("Numbers ready", $"Indexed {_numberedTargets.Count} targets. Say \"click 1\"..\"click {_numberedTargets.Count}\".");
                    (Microsoft.UI.Xaml.Application.Current as App)?.RestoreWindow("commandBox");
                });
            }
        }
        catch { }
    }

    private async Task ReadScreenTextAsync()
    {
        try
        {
            _dispatcher.TryEnqueue(() => (Microsoft.UI.Xaml.Application.Current as App)?.ParkWindow("commandBox"));
            await Task.Delay(100);

            var ocrEngine = global::Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
            if (ocrEngine != null)
            {
                var bounds = SelectedRegion
                    ?? Microsoft.UI.Windowing.DisplayArea.Primary?.OuterBounds
                    ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);

                using var bmp = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, new System.Drawing.Size(bounds.Width, bounds.Height));
                }

                using var ms = new System.IO.MemoryStream();
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                ms.Position = 0;

                var ras = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
                await ms.CopyToAsync(ras.AsStreamForWrite());
                ras.Seek(0);

                var decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras);
                using var softBmp = await decoder.GetSoftwareBitmapAsync();
                var result = await ocrEngine.RecognizeAsync(softBmp);
                var text = string.Join(Environment.NewLine, result.Lines.Select(l => l.Text));

                _dispatcher.TryEnqueue(() =>
                {
                    var pkg = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
                    pkg.SetText(text);
                    global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
                    Label = BuddyState.Done;
                    OnPropertyChanged(nameof(SendingText));
                    RaiseNotice("Screen text copied", $"Copied {result.Lines.Count} lines to clipboard.");
                    (Microsoft.UI.Xaml.Application.Current as App)?.RestoreWindow("commandBox");
                });
            }
        }
        catch { }
    }

    private async Task ClickPointAsync(int cx, int cy)
    {
        _dispatcher.TryEnqueue(() => (Microsoft.UI.Xaml.Application.Current as App)?.ParkWindow("commandBox"));
        await Task.Delay(80);

        var slower = (Microsoft.UI.Xaml.Application.Current as App)?.GetService<SettingsManager>()?.GetBool("SlowerMouse", false) ?? false;
        if (slower)
        {
            await Task.Delay(120);
        }

        SetCursorPos(cx, cy);
        _dispatcher.TryEnqueue(() =>
            _overlay?.DrawCircle(cx, cy, 18, Microsoft.UI.ColorHelper.FromArgb(255, 59, 130, 246), 3));
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(300);
        _dispatcher.TryEnqueue(() => _overlay?.ClearDrawings());

        _dispatcher.TryEnqueue(() =>
        {
            _overlay?.ClearTargets();
            Label = BuddyState.Done;
            OnPropertyChanged(nameof(SendingText));
            (Microsoft.UI.Xaml.Application.Current as App)?.RestoreWindow("commandBox");
        });
    }

    private async Task TryOcrClickOrFallbackAsync(string label, string originalCommand)
    {
        try
        {
            _dispatcher.TryEnqueue(() => (Microsoft.UI.Xaml.Application.Current as App)?.ParkWindow("commandBox"));
            await Task.Delay(100);

            var ocrEngine = global::Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
            if (ocrEngine != null)
            {
                var bounds = SelectedRegion
                    ?? Microsoft.UI.Windowing.DisplayArea.Primary?.OuterBounds
                    ?? new global::Windows.Graphics.RectInt32(0, 0, 1920, 1080);

                using var bmp = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, new System.Drawing.Size(bounds.Width, bounds.Height));
                }

                using var ms = new System.IO.MemoryStream();
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                ms.Position = 0;

                var ras = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
                await ms.CopyToAsync(ras.AsStreamForWrite());
                ras.Seek(0);

                var decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras);
                using var softBmp = await decoder.GetSoftwareBitmapAsync();
                var result = await ocrEngine.RecognizeAsync(softBmp);

                foreach (var line in result.Lines)
                {
                    if (line.Text.Contains(label, StringComparison.OrdinalIgnoreCase))
                    {
                        var word = line.Words.FirstOrDefault(w =>
                            w.Text.Contains(label, StringComparison.OrdinalIgnoreCase)) ?? line.Words.FirstOrDefault();
                        if (word != null)
                        {
                            var r = word.BoundingRect;
                            int cx = bounds.X + (int)(r.X + r.Width / 2);
                            int cy = bounds.Y + (int)(r.Y + r.Height / 2);
                            SetCursorPos(cx, cy);
                            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);

                            _dispatcher.TryEnqueue(() =>
                            {
                                Label = BuddyState.Done;
                                OnPropertyChanged(nameof(SendingText));
                                (Microsoft.UI.Xaml.Application.Current as App)?.RestoreWindow("commandBox");
                            });
                            return;
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall through to engine
        }

        _dispatcher.TryEnqueue(() =>
        {
            Label = BuddyState.Thinking;
            OnPropertyChanged(nameof(SendingText));
            if (!_engine.SendInputText(originalCommand))
            {
                Label = BuddyState.Error;
                RaiseNotice("Nothing was sent", "VoxClick is not connected to the engine.");
            }
        });
    }

    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const byte VK_CONTROL = 0x11;
    private const byte VK_SHIFT = 0x10;
    private const byte VK_MENU = 0x12;
    private const byte VK_LWIN = 0x5B;

    private static void SendChord(params byte[] keys)
    {
        foreach (var k in keys) keybd_event(k, 0, 0, UIntPtr.Zero);
        for (int i = keys.Length - 1; i >= 0; i--) keybd_event(keys[i], 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    public void StopSession()
    {
        _engine.SendSessionStop();
    }

    public void ActivateTask(string taskId) => _engine.SendTaskActivate(taskId);

    public void DismissTask(string taskId) => _engine.SendTaskDismiss(taskId);

    public void FinishTask(string taskId) => _engine.SendTaskFinish(taskId);

    public void InsertAnswer(string text) => _engine.SendAnswerInsert(text);

    public void StartAudio() => _engine.SendAudioStart();

    public void SendAudio(byte[] pcm) => _engine.SendAudioChunk(pcm);

    public void EndAudio() => _engine.SendAudioEnd();

    /// <summary>Push to talk: the user holds the talk key. In Live the mic is already open.</summary>
    public async void StartListening()
    {
        StopSpeaking();
        if (Listening || Live)
        {
            return;
        }

        if (!_engine.IsConnected)
        {
            Connect();
        }

        _mic.Chunk -= SendAudio;
        _mic.Chunk += SendAudio;
        if (!await _mic.StartAsync())
        {
            RaiseNotice("Microphone unavailable", "Windows could not open a microphone.");
            return;
        }

        StartAudio();
        Listening = true;
        Label = BuddyState.Listening;
    }

    public void StopListening()
    {
        if (!Listening || Live)
        {
            return;
        }

        // Stopping flushes the last partial chunk, so the final syllable still
        // reaches the brain before the audio ends.
        _mic.Stop();
        Listening = false;
        EndAudio();
        Label = BuddyState.Thinking;
    }

    /// <summary>Silences Freefall at once: the talk key, a stop, a takeover.</summary>
    public void StopSpeaking()
    {
        _speech?.Stop();
        _voice?.Flush();
    }

    private void Speak(string text)
    {
        if (!VoiceOn || Live)
        {
            return;
        }

        _speech ??= new SystemSpeech { Voice = FindVoice(VoiceName), Rate = VoiceRate };
        _speech.Speak(text);
    }

    private async Task<bool> EnsureVoiceAsync()
    {
        if (_voice != null)
        {
            return true;
        }

        var player = new VoicePlayer();
        if (!await player.StartAsync())
        {
            player.Dispose();
            return false;
        }

        _voice = player;
        return true;
    }

    /// <summary>Answers one confirm.request. Nothing else ever replies to one.</summary>
    public void AnswerConfirm(string id, bool accept)
    {
        _engine.SendConfirmReply(id, accept);

        if (_pendingConfirms.Count > 0 && _pendingConfirms.Peek().Id == id)
        {
            _pendingConfirms.Dequeue();
        }

        _confirmShowing = false;
        ShowNextConfirm();
    }

    public void Shutdown()
    {
        if (_shutdown)
        {
            return;
        }

        _shutdown = true;
        _connectEnabled = false;
        _connectCts?.Cancel();
        StopStateTimer();

        _engine.SendShutdown();
        // Give the writer loop a moment to put the line on the wire.
        Task.Delay(150).Wait();
        _engine.Dispose();
        _engineProcess.Stop();
        _brain.Stop();

        _testPlayer?.Dispose();
        _testPlayer = null;
        _testStream?.Dispose();
        _testStream = null;

        _mic.Dispose();
        _voice?.Dispose();
        _voice = null;
        _speech?.Dispose();
        _speech = null;

        Status = ConnectionStatus.Off;
    }

    /// <summary>
    /// Speaks a sample line through Windows speech synthesis. The engine owns
    /// real spoken replies; this only proves the local voice works.
    /// </summary>
    public async void PlayTestReply()
    {
        try
        {
            var synthesizer = new SpeechSynthesizer();
            var voice = FindVoice(VoiceName);
            if (voice != null)
            {
                synthesizer.Voice = voice;
            }

            var stream = await synthesizer.SynthesizeTextToStreamAsync(
                "Freefall is ready. This is what a spoken reply sounds like.");

            _testPlayer?.Dispose();
            _testStream?.Dispose();
            _testStream = stream;
            _testPlayer = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.Speech };
            _testPlayer.SetStreamSource(stream);
            _testPlayer.Play();
        }
        catch (Exception ex)
        {
            // Reported rather than faked: Windows.Media.SpeechSynthesis can be
            // unusable in an unpackaged app, and there is no fallback voice.
            RaiseNotice("No test reply", $"Windows speech synthesis is unavailable: {ex.Message}");
        }
    }

    private static VoiceInformation? FindVoice(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        try
        {
            return SpeechSynthesizer.AllVoices
                .FirstOrDefault(v => string.Equals(v.DisplayName, name, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    public async void SetLive(bool on)
    {
        if (on == Live)
        {
            return;
        }

        if (!on)
        {
            WantsLive = false;
            EndLive(true);
            return;
        }

        if (VoiceKeptLocal || VoiceStaysLocal)
        {
            WantsLive = false;
            RaiseNotice("Live is off", "Live needs a cloud voice model. Turn off Voice stays on this PC first.");
            return;
        }

        if (!DisclosureAccepted)
        {
            WantsLive = true;
            NeedsDisclosure = true;
            return;
        }

        var provider = LiveProtocolProvider();
        if (provider == null)
        {
            RaiseNotice("Live is unavailable", $"The engine speaks Gemini and OpenAI live models; {LiveProvider} is neither.");
            return;
        }

        if (Listening)
        {
            StopListening();
        }

        _mic.Chunk -= SendAudio;
        _mic.Chunk += SendAudio;
        if (!await _mic.StartAsync())
        {
            RaiseNotice("Microphone unavailable", "Windows could not open a microphone.");
            return;
        }

        if (!_engine.SendLiveStart(provider, VoiceOn))
        {
            _mic.Stop();
            RaiseNotice("Live is unavailable", "Freefall is not connected to the engine.");
            return;
        }

        Live = true;
        LiveDetail = "Starting";
    }

    public void EndLive(bool notify)
    {
        if (Live)
        {
            _engine.SendLiveStop();
        }

        Live = false;
        LiveDetail = null;
        if (!Listening)
        {
            _mic.Stop();
        }
    }

    private string? LiveProtocolProvider()
    {
        var vendor = LiveProvider.Split(':')[0].ToLowerInvariant();
        if (vendor.Contains("gemini"))
        {
            return "gemini";
        }

        return vendor.Contains("openai") ? "openai" : null;
    }

    // ---- engine events --------------------------------------------------

    private void SubscribeEngine()
    {
        _engine.StatusChanged += status => Status = status;

        _engine.HelloOk += hello =>
        {
            if (hello.Protocol != 1)
            {
                BrainNote = $"The engine speaks protocol {hello.Protocol}; this GUI speaks 1.";
                RaiseNotice("Engine mismatch", BrainNote!);
                return;
            }

            SendSessionStart();
        };

        _engine.SessionCreated += created =>
        {
            BrainSession = created.Session;
            BrainNote = string.IsNullOrEmpty(created.Provider) ? created.Brain : $"{created.Brain} · {created.Provider}";
            SendMemory();
            StartStateTimer();
            SendState(force: true);
            // The agent may speak at any moment of a session; open the output
            // now so its first words are not lost to a starting graph.
            _ = EnsureVoiceAsync();
        };

        _engine.Buddy += buddy =>
        {
            if (Enum.TryParse<BuddyState>(buddy.State, ignoreCase: true, out var state))
            {
                Label = state;
                Listening = state == BuddyState.Listening;
            }

            LabelText = buddy.Detail;
        };

        _engine.TaskUpdated += ApplyTask;
        _engine.Ink += ApplyInk;
        _engine.Say += text =>
        {
            Answer = text;
            Speak(text);
        };
        _engine.Confirm += QueueConfirm;

        _engine.Error += error =>
        {
            BrainNote = $"{error.Code}: {error.Message}";
            Label = BuddyState.Error;
            RaiseNotice("Freefall error", error.Message);
        };

        _engine.AudioOut += pcm => _voice?.Play(pcm);

        _engine.Live += ApplyLive;
        _engine.Label += text => LabelText = text;
        _engine.Clock += data => Debug.WriteLine($"[engine] clock {data}");

        _engine.Stopped += ApplyStopped;

        _engine.Disclosure += disclosure =>
            Debug.WriteLine($"[engine] disclosure {disclosure.Scope} {disclosure.Target} {string.Join(",", disclosure.Recipients)}");

        _engine.Log += log => Debug.WriteLine($"[engine {log.Level}] {log.Message}");
        _engine.Unhandled += message => Debug.WriteLine($"[engine] {message}");
    }

    private void SendSessionStart()
    {
        var @private = CaptureMode == "app" && !string.IsNullOrWhiteSpace(PrivateApp) ? PrivateApp : null;
        _engine.SendSessionStart(
            BrainLaunch.SessionUrl(BrainUrl),
            ProtocolMode(),
            @private,
            DriveConsent,
            ApprovalMode,
            string.IsNullOrEmpty(ReplyLanguage) ? null : ReplyLanguage);
    }

    private string ProtocolMode()
    {
        if (ForcedMode)
        {
            return "dry-run";
        }

        var requested = Mode switch
        {
            InputMode.DryRun => "dry-run",
            InputMode.Background => "background",
            InputMode.Drive => "drive",
            _ => "guide"
        };

        return BrainLaunch.EffectiveMode(requested, Provider, DriveConsent);
    }

    private void SendMemory()
    {
        var text = _memory.Context();
        if (text.Length > 2000)
        {
            text = text[..2000];
        }

        _engine.SendData("memory.set", new { text });
    }

    private async Task<EngineEndpoint?> ResolveEngineEndpointAsync()
    {
        var running = _engineProcess.TryGetHandshake();
        if (running != null)
        {
            return running;
        }

        // The engine went away (it exits after a shutdown, or it crashed):
        // start it again so the client's backoff reconnect has something to
        // connect to.
        try
        {
            return await _engineProcess.StartAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[engine] cannot restart: {ex.Message}");
            return null;
        }
    }

    private void StartStateTimer()
    {
        if (_stateTimer != null)
        {
            return;
        }

        _stateTimer = _dispatcher.CreateTimer();
        _stateTimer.Interval = TimeSpan.FromMilliseconds(500);
        _stateTimer.Tick += (_, _) => SendState(force: false);
        _stateTimer.Start();
    }

    private void StopStateTimer()
    {
        _stateTimer?.Stop();
        _stateTimer = null;
    }

    private void SendState(bool force)
    {
        if (!_engine.IsConnected)
        {
            return;
        }

        var target = CaptureMode == "app" && !string.IsNullOrWhiteSpace(PrivateApp) ? PrivateApp : null;
        var snapshot = ClientStateProbe.Read(target, DriveConsent);
        if (!force && snapshot.SameAs(_lastState))
        {
            return;
        }

        _lastState = snapshot;
        _engine.SendState(snapshot.Held, snapshot.FrontmostApp, new[] { snapshot.X, snapshot.Y }, snapshot.AxFocus, snapshot.DriveConsent);
    }

    private void ApplyTask(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("task_id", out var idValue))
        {
            return;
        }

        var id = idValue.ValueKind == JsonValueKind.String ? idValue.GetString() : idValue.ToString();
        if (string.IsNullOrEmpty(id))
        {
            return;
        }

        var title = JsonString(data, "title") ?? "";
        var state = JsonString(data, "state") ?? "";

        var record = _tasks.FirstOrDefault(t => t.Id == id);
        if (record == null)
        {
            record = new TaskRecord { Id = id!, Run = title, Mode = ProtocolMode() };
            _tasks.Insert(0, record);
        }

        record.Title = title;
        record.State = state;
        record.Notes = ReadNotes(data);
        if (state is "done" or "stopped")
        {
            record.Ended ??= DateTime.Now;
        }

        // Memory keeps the user's own tasks only.
        if (state == "done" && JsonString(data, "origin") != "model")
        {
            _memory.Record(title);
        }

        OnPropertyChanged(nameof(Tasks));
    }

    private static List<string> ReadNotes(JsonElement data)
    {
        var notes = new List<string>();
        if (!data.TryGetProperty("notes", out var value))
        {
            return notes;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var single = value.GetString();
            if (!string.IsNullOrEmpty(single))
            {
                notes.Add(single);
            }

            return notes;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    notes.Add(item.GetString() ?? "");
                }
            }
        }

        return notes;
    }

    private void ApplyInk(JsonElement data)
    {
        if (_overlay == null || !DrawingOn || data.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var shape = JsonString(data, "shape");
        var color = ParseColor(JsonString(data, "color")) ?? Microsoft.UI.Colors.Orange;
        data.TryGetProperty("params", out var parameters);

        switch (shape)
        {
            case "clear":
                _overlay.ClearDrawings();
                break;
            case "circle":
                _overlay.DrawCircle(JsonNumber(parameters, "x"), JsonNumber(parameters, "y"), JsonNumber(parameters, "r", 12), color);
                break;
            case "rect":
                _overlay.ShowTarget(
                    JsonNumber(parameters, "x"),
                    JsonNumber(parameters, "y"),
                    JsonNumber(parameters, "w"),
                    JsonNumber(parameters, "h"),
                    JsonString(parameters, "label") ?? "");
                break;
            case "arrow":
                _overlay.DrawArrow(
                    JsonNumber(parameters, "x1"),
                    JsonNumber(parameters, "y1"),
                    JsonNumber(parameters, "x2"),
                    JsonNumber(parameters, "y2"),
                    color);
                break;
            case "line":
                _overlay.DrawLine(
                    JsonNumber(parameters, "x1"),
                    JsonNumber(parameters, "y1"),
                    JsonNumber(parameters, "x2"),
                    JsonNumber(parameters, "y2"),
                    color);
                break;
            default:
                Debug.WriteLine($"[engine] ink shape not drawn: {shape}");
                break;
        }
    }

    private void ApplyLive(string kind, JsonElement data)
    {
        switch (kind)
        {
            case "state":
                Live = JsonBool(data, "on");
                LiveDetail = JsonString(data, "error") ?? JsonString(data, "provider");
                break;
            case "transcript":
                var text = JsonString(data, "text");
                if (!string.IsNullOrEmpty(text))
                {
                    LiveDetail = text;
                }

                break;
            case "activity":
                Listening = JsonString(data, "who") == "user" && JsonBool(data, "active");
                break;
            default:
                Debug.WriteLine($"[engine] live kind not handled: {kind}");
                break;
        }
    }

    private void ApplyStopped(string reason)
    {
        StopStateTimer();
        StopSpeaking();
        Listening = false;
        _mic.Stop();
        EndLive(notify: false);
        Label = reason == "error" ? BuddyState.Error : BuddyState.Paused;
        StopNote = StopReasonText(reason);
        RaiseNotice("Freefall stopped", StopNote!);
    }

    private static string StopReasonText(string reason) => reason switch
    {
        "esc-twice" => "Stopped: you pressed Esc twice.",
        "takeover" => "Stopped: you took over.",
        "brain" => "Stopped: the brain ended the session.",
        "shutdown" => "Stopped: the engine shut down.",
        "error" => "Stopped after an error.",
        _ => $"Stopped: {reason}"
    };

    private void QueueConfirm(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var id = JsonString(data, "confirm_id");
        if (string.IsNullOrEmpty(id))
        {
            RaiseNotice("Freefall asked for permission", "The request carried no id, so it was refused.");
            return;
        }

        _pendingConfirms.Enqueue((
            id!,
            JsonString(data, "summary") ?? "Freefall wants to do something.",
            JsonNumber(data, "countdown_s")));
        ShowNextConfirm();
    }

    private void ShowNextConfirm()
    {
        if (_confirmShowing)
        {
            return;
        }

        if (_pendingConfirms.Count == 0)
        {
            _confirmShowing = false;
            return;
        }

        if (ConfirmRequested == null)
        {
            // Nothing can ask the user, and a request is never accepted unseen.
            while (_pendingConfirms.Count > 0)
            {
                var pending = _pendingConfirms.Dequeue();
                _engine.SendConfirmReply(pending.Id, accept: false);
            }

            return;
        }

        var next = _pendingConfirms.Peek();
        _confirmShowing = true;
        ConfirmRequested(next.Id, next.Summary, next.Countdown);
    }

    private void RaiseNotice(string title, string message) => Notice?.Invoke(title, message);

    private static string? JsonString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double JsonNumber(JsonElement element, string name, double fallback = 0)
        => element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : fallback;

    private static bool JsonBool(JsonElement element, string name, bool fallback = false)
        => element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : fallback;

    private static global::Windows.UI.Color? ParseColor(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var hex = text.Trim().TrimStart('#');
        if (hex.Length != 6 && hex.Length != 8)
        {
            return null;
        }

        try
        {
            var alpha = hex.Length == 8 ? Convert.ToByte(hex.Substring(6, 2), 16) : (byte)255;
            return global::Windows.UI.Color.FromArgb(
                alpha,
                Convert.ToByte(hex[..2], 16),
                Convert.ToByte(hex.Substring(2, 2), 16),
                Convert.ToByte(hex.Substring(4, 2), 16));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public void LoadSettings()
    {
        Mode = Enum.TryParse(_settingsManager.Get("mode"), out InputMode m) ? m : InputMode.Background;
        BrainUrl = _settingsManager.Get("brainUrl", "ws://127.0.0.1:8765/v1/session");
        Provider = _settingsManager.Get("provider", "OpenRouter");
        Model = _settingsManager.Get("model", "anthropic/claude-haiku-5.5");
        DriveConsent = _settingsManager.GetBool("driveConsent", false);
        ConfirmRisky = _settingsManager.GetBool("confirmRisky", true);
        Countdown = _settingsManager.GetInt("countdown", 3);
        ShowBuddy = _settingsManager.GetBool("showBuddy", true);
        FollowCursor = _settingsManager.GetBool("followCursor", true);
        Speed = _settingsManager.GetDouble("speed", 0.5);
        LetModelSeeFreefall = _settingsManager.GetBool("letModelSeeFreefall", true);
        DrawingOn = _settingsManager.GetBool("drawingOn", true);
        DrawingsVisible = _settingsManager.GetBool("drawingsVisible", true);
        CaptureMode = _settingsManager.Get("captureMode", "default");
        PrivateApp = _settingsManager.Get("privateApp", "");
        AutoStartBrain = _settingsManager.GetBool("autoStartBrain", true);
        UpdateDaily = _settingsManager.GetBool("updateDaily", false);
        VoiceLocal = _settingsManager.GetBool("voiceLocal", false);
        VoiceLanguage = _settingsManager.Get("voiceLanguage", "");
        VoiceOn = _settingsManager.GetBool("voiceOn", false);
        VoiceEngine = _settingsManager.Get("voiceEngine", "system");
        VoiceName = _settingsManager.Get("voiceName", "");
        VoiceRate = _settingsManager.GetDouble("voiceRate", 0.5);
        PointerTolerance = _settingsManager.Get("pointerTolerance", "standard");
        Onboarded = _settingsManager.GetBool("onboarded", false);
        ApprovalMode = _settingsManager.Get("approvalMode", "smart");
        ReplyLanguage = _settingsManager.Get("replyLanguage", "");
        if (DateTime.TryParse(
                _settingsManager.Get("lastUpdateCheckUtc", ""),
                null,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var lastUpdate))
        {
            _lastUpdateCheckUtc = lastUpdate.ToUniversalTime();
        }
        
        Companion = CompanionSettings.Load(_settingsManager);
    }

    /// <summary>
    /// The opt-in daily update check: at most once per 24 hours. A signed newer
    /// release is announced, never installed without the user asking.
    /// </summary>
    private async void CheckForUpdatesIfDue()
    {
        if (!UpdateDaily || _shutdown)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (now - _lastUpdateCheckUtc < TimeSpan.FromHours(24))
        {
            return;
        }

        _lastUpdateCheckUtc = now;
        _settingsManager.Set("lastUpdateCheckUtc", now.ToString("o"));
        try
        {
            var check = await UpdateService.CheckAsync();
            if (check.Available && !_shutdown)
            {
                _dispatcher.TryEnqueue(() => RaiseNotice(
                    "Update available",
                    $"VoxClick {check.Version} is available. Open Settings > Preferences to install it."));
            }
        }
        catch
        {
            // A failed background check is not worth interrupting the user.
        }
    }

    public bool HasOpenAIKey()
    {
        // Check Windows Credential Manager, then the environment of this process.
        return !string.IsNullOrEmpty(CredentialManager.Read("OPENAI_API_KEY") ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY"));
    }

    public bool HasProviderKey(string provider)
    {
        var envVar = KeyEnvFor(provider);
        return !string.IsNullOrEmpty(CredentialManager.Read(envVar) ?? Environment.GetEnvironmentVariable(envVar));
    }

    public static string KeyEnvFor(string provider)
    {
        return provider.ToLower() switch
        {
            "openai" => "OPENAI_API_KEY",
            "anthropic" => "ANTHROPIC_API_KEY",
            "gemini" => "GEMINI_API_KEY",
            "openrouter" => "OPENROUTER_API_KEY",
            "deepseek" => "DEEPSEEK_API_KEY",
            "vercel" => "AI_GATEWAY_API_KEY",
            _ => provider.ToUpper() + "_API_KEY"
        };
    }

    public string[] KeyAccountsForBrain => BrainLaunch.BrainKeyAccounts(Provider, LiveProvider);

    public string MissingKey
    {
        get
        {
            var provider = BrainLaunch.ProviderForName(Provider);
            var keyAccount = provider?.KeyAccount;
            if (keyAccount != null && !HasProviderKey(keyAccount))
            {
                return $"{provider.Name} needs a key. Paste it in Settings > Models.";
            }
            return null;
        }
    }

    public string ExternalBrainNote => BrainLaunch.ExternalBrainNote(BrainUrl, Provider, HasProviderKey(BrainLaunch.ProviderForName(Provider)?.KeyAccount ?? ""));

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private static readonly string[] DisclosureTriggers =
    {
        nameof(Label), nameof(Listening), nameof(Live), nameof(CaptureMode),
        nameof(PrivateApp), nameof(Provider), nameof(LiveProvider)
    };

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        _dispatcher.TryEnqueue(() =>
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

            // SendingText and MenuBarTitle are computed from the settings and
            // the activity above, so they change with them.
            if (propertyName != null && DisclosureTriggers.Contains(propertyName))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SendingText)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MenuBarTitle)));
            }
        });
    }
}

public record MenuBarActivity(BuddyState Label, bool MicrophoneOpen)
{
    public BuddyState DisplayLabel => Label == BuddyState.Idle || Label == BuddyState.Listening ? (MicrophoneOpen ? BuddyState.Listening : BuddyState.Idle) : Label;
    public bool IsActive => MicrophoneOpen || Label == BuddyState.Thinking || Label == BuddyState.Working || Label == BuddyState.Waiting;
}

public enum DemoState
{
    Idle,
    Running,
    Done,
    Failed
}

public class TaskRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Run { get; set; } = "";
    public string Title { get; set; } = "";
    public string State { get; set; } = ""; // active, queued, done, stopped
    public DateTime Started { get; set; } = DateTime.Now;
    public DateTime? Ended { get; set; }
    public string Mode { get; set; } = "";
    public List<string> Notes { get; set; } = new();
    public List<StepRecord> Steps { get; set; } = new();
    public double Duration => (Ended ?? DateTime.Now).Subtract(Started).TotalSeconds;
    public bool Landed => State == "done";
}

public class StepRecord
{
    public string Id { get; set; } = "";
    public string Line { get; set; } = "";
    public string Text { get; set; } = "";
    public string Status { get; set; } = ""; // done, active, waiting, todo, failed
    public bool Ok { get; set; } = true;
    public string Via { get; set; } = "";
    public double? See { get; set; }
    public double? Send { get; set; }
    public double? Think { get; set; }
    public double? Act { get; set; }
    public double? App { get; set; }
    public double? Check { get; set; }
    public double? WaitedMs { get; set; }
    public double TotalMs => new[] { See, Send, Think, Act, App, Check }.Where(x => x.HasValue).Sum(x => x.Value);
}

public class CompanionSettings
{
    public Shortcut Talk { get; set; } = new() { Key = "Space", Modifiers = "Ctrl" };
    public Shortcut? Stop { get; set; }
    public Shortcut? Open { get; set; } = new() { Key = "Space", Modifiers = "Ctrl+Shift" };
    public string? MicrophoneUid { get; set; }
    public bool MemoryEnabled { get; set; } = true;

    /// <summary>A detached copy, so replacing one shortcut still raises a
    /// change notification for the whole Companion object.</summary>
    public CompanionSettings Clone() => new()
    {
        Talk = Talk,
        Stop = Stop,
        Open = Open,
        MicrophoneUid = MicrophoneUid,
        MemoryEnabled = MemoryEnabled
    };

    public void Save(SettingsManager settings)
    {
        settings.Set("companionTalk", JsonSerializer.Serialize(Talk));
        settings.Set("companionStop", JsonSerializer.Serialize(Stop));
        settings.Set("companionOpen", JsonSerializer.Serialize(Open));
        settings.Set("companionMicrophoneUid", MicrophoneUid);
        settings.Set("companionMemoryEnabled", MemoryEnabled);
    }

    public static CompanionSettings Load(SettingsManager settings)
    {
        var cs = new CompanionSettings();
        if (settings.TryGet("companionTalk", out string? talkJson) && talkJson != null)
        {
            var talk = JsonSerializer.Deserialize<Shortcut>(talkJson);
            if (talk != null && !string.IsNullOrEmpty(talk.Key)) cs.Talk = talk;
        }
        if (settings.TryGet("companionStop", out string? stopJson) && stopJson != null)
            cs.Stop = JsonSerializer.Deserialize<Shortcut>(stopJson);
        if (settings.TryGet("companionOpen", out string? openJson) && openJson != null)
        {
            // Older builds saved "null" here because the default was unset;
            // an empty result means "use the default Ctrl+Shift+Space".
            var open = JsonSerializer.Deserialize<Shortcut>(openJson);
            if (open != null && !string.IsNullOrEmpty(open.Key)) cs.Open = open;
        }
        cs.MicrophoneUid = settings.Get("companionMicrophoneUid");
        cs.MemoryEnabled = settings.GetBool("companionMemoryEnabled", true);
        return cs;
    }
}

public class Shortcut
{
    public string Key { get; set; } = "";
    public string Modifiers { get; set; } = "";
    public string Display => $"{Modifiers}+{Key}".TrimStart('+');
    public uint KeyCode { get; set; }
    public uint CarbonModifiers { get; set; }
}