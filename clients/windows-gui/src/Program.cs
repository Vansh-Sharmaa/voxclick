using VoxClick.Windows;
using VoxClick.Windows.UI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

internal sealed class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        StartupLog.Write("main");
        try
        {
            // A hand-written entry point replaces the one the XAML compiler generates,
            // and that one also sets up the WinRT wrappers every XAML type needs.
            WinRT.ComWrappersSupport.InitializeComWrappers();
        }
        catch (Exception ex)
        {
            StartupLog.Write("main:comwrappers", ex);
            return 1;
        }

        if (args.Contains("--doctor"))
        {
            return RunDoctor();
        }

        // Ensure single instance
        using var mutex = new System.Threading.Mutex(true, "Global\\VoxClick-SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            // Another instance is running - bring it to foreground
            BringExistingInstanceToForeground();
            return 0;
        }

        try
        {
            // Parse command line arguments
            var parsedArgs = CommandLineParser.Parse(args);

            if (parsedArgs.ShowHelp)
            {
                PrintHelp();
                return 0;
            }

            if (args.Contains("--doctor"))
            {
                return RunDoctor();
                /*var settings = new SettingsManager();
                var endpoint = ModelEndpoints.Resolve(
                    settings.Get("Provider", settings.Get("provider", "")),
                    settings.Get("Model", settings.Get("model", "")),
                    settings.Get("BaseUrl", settings.Get("baseUrl", "")),
                    settings.Get("ApiKey", ""),
                    account => CredentialManager.Read(account),
                    name => Environment.GetEnvironmentVariable(name));
                var brainPort = ProviderCatalog.BrainPort;
                var brainControlFile = BrainControl.ControlFilePath(brainPort);
                var brainControlAvailable = System.IO.File.Exists(brainControlFile);
                var engineBinary = EngineProcessManager.LocateBinary();
                var python = BrainRuntime.Resolve()?.Python;
                var info = new
                {
                    app = "VoxClick",
                    os = Environment.OSVersion.ToString(),
                    dotnet = Environment.Version.ToString(),
                    hasGeminiKey = !string.IsNullOrEmpty(CredentialManager.Read("GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY")),
                    provider = endpoint.Label,
                    protocol = endpoint.Protocol.ToString(),
                    model = endpoint.Model,
                    baseUrl = endpoint.BaseUrl,
                    apiKeySaved = !string.IsNullOrEmpty(endpoint.ApiKey),
                    modelUsable = endpoint.Usable,
                    unusableReason = endpoint.UnusableReason,
                    voiceStt = endpoint.Protocol == ModelProtocol.Gemini ? "gemini-live (when key set)" : "on-device (local)",
                    localAppData = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxClick"),
                    runtime = new
                    {
                        python,
                        brainControlAvailable,
                        brainControlFile,
                        engineBinary,
                        engineBinaryAvailable = engineBinary != null
                    },
                    checks = new
                    {
                        modelConfiguration = endpoint.Usable ? "ok" : "needs_attention",
                        pythonRuntime = python != null ? "ok" : "not_found",
                        brainControlChannel = brainControlAvailable ? "ok" : "not_running_or_unavailable",
                        engineBinary = engineBinary != null ? "ok" : "not_found"
                    }
                };
                var json = System.Text.Json.JsonSerializer.Serialize(info, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                if (AttachConsole(0xFFFFFFFF))
                {
                    Console.WriteLine(json);
                    return endpoint.Usable && engineBinary != null && python != null ? 0 : 1;
                }

                var reportPath = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "VoxClick",
                    "doctor.json");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(reportPath)!);
                System.IO.File.WriteAllText(reportPath, json);
                return endpoint.Usable && engineBinary != null && python != null ? 0 : 1;*/
            }

            if (parsedArgs.RunSelfTest)
            {
                Console.Error.WriteLine("--self-test is not implemented on Windows yet.");
                return 2;
            }

            // Run the app
            var builder = Host.CreateApplicationBuilder(args);

            // AppState and the window managers need a real DispatcherQueue, and
            // GetForCurrentThread returns null until Application.Start runs, so
            // everything that touches the UI is resolved inside its callback.
            DispatcherQueue? uiDispatcher = null;

            builder.Services.AddSingleton<SettingsManager>();
            builder.Services.AddSingleton<BrainProcessManager>();
            builder.Services.AddSingleton<EngineProcessManager>();
            builder.Services.AddSingleton(sp => new AppState(
                uiDispatcher ?? throw new InvalidOperationException("AppState was resolved before the UI dispatcher existed."),
                sp.GetRequiredService<SettingsManager>(),
                sp.GetRequiredService<BrainProcessManager>(),
                sp.GetRequiredService<EngineProcessManager>()));
            builder.Services.AddSingleton<SystemTrayManager>();
            builder.Services.AddSingleton<OverlayManager>();
            builder.Services.AddSingleton<OnboardingManager>();

            using var host = builder.Build();

            AppState? appState = null;

            // Run the message loop
            Application.Start((p) =>
            {
                // A windowed app has no console, and an exception in here is
                // stowed by XAML, so the file is the only place it can be read.
                var step = "dispatcher";
                var skip = (Environment.GetEnvironmentVariable("VOXCLICK_SKIP") ?? string.Empty)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                try
                {
                    uiDispatcher = DispatcherQueue.GetForCurrentThread()
                        ?? throw new InvalidOperationException("No dispatcher on the application thread.");
                    System.Threading.SynchronizationContext.SetSynchronizationContext(
                        new DispatcherQueueSynchronizationContext(uiDispatcher));

                    step = "app";
                    StartupLog.Write(step);
                    // The UI speaks the reply language when one is chosen, else
                    // the OS language; a missing map stays English.
                    var replyLanguage = host.Services.GetRequiredService<SettingsManager>().Get("replyLanguage", "");
                    Loc.Use(string.IsNullOrWhiteSpace(replyLanguage)
                        ? System.Globalization.CultureInfo.CurrentUICulture.Name
                        : replyLanguage);
                    var app = new App();
                    app.Initialize(host.Services);

                    step = "state";
                    StartupLog.Write(step);
                    appState = host.Services.GetRequiredService<AppState>();
                    appState.Initialize(parsedArgs);
                    // The command box renders its own inline approval card;
                    // showing ConfirmWindow too would double every prompt.
                    var inlineConfirm = !skip.Contains("ui") && !parsedArgs.Background;
                    appState.InlineConfirmEnabled = inlineConfirm;

                    step = "tray";
                    StartupLog.Write(step);
                    if (!skip.Contains("tray"))
                    {
                        var trayManager = host.Services.GetRequiredService<SystemTrayManager>();
                        trayManager.Initialize(appState);
                        appState.Notice += trayManager.ShowBalloon;
                        if (!inlineConfirm)
                        {
                            appState.ConfirmRequested += (id, summary, countdown) =>
                                ConfirmWindow.Show(appState, id, summary, countdown);
                        }
                    }

                    step = "overlay";
                    StartupLog.Write(step);
                    if (!skip.Contains("overlay"))
                    {
                        var overlayManager = host.Services.GetRequiredService<OverlayManager>();
                        overlayManager.Initialize(appState);
                        appState.AttachOverlay(overlayManager);
                        try { _ = new NotchDockWindow(appState); } catch (Exception ex) { StartupLog.Write("notch-dock", ex); }
                    }

                    step = "onboarding";
                    StartupLog.Write(step);
                    if (!skip.Contains("onboarding"))
                    {
                        var onboarding = host.Services.GetRequiredService<OnboardingManager>();
                        onboarding.Initialize(appState);
                        onboarding.ShowIfNeeded();
                    }

                    step = "connect";
                    StartupLog.Write(step);
                    if (!skip.Contains("connect"))
                    {
                        appState.Connect();
                    }

                    if (!skip.Contains("ui") && !parsedArgs.Background)
                    {
                        app.GetOrCreateWindow("commandBox", () => new CommandBoxWindow(appState));
                    }

                    RegisterShowSignal(uiDispatcher, app, appState);

                    step = "running";
                    StartupLog.Write(step);
                }
                catch (Exception ex)
                {
                    StartupLog.Write(step, ex);
                    throw;
                }
            });

            // Application.Start returned, so the app is quitting.
            appState?.Shutdown();

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Fatal error: {ex}");
            return 1;
        }
    }

    private static int RunDoctor()
    {
        var settings = new SettingsManager();
        var savedProvider = settings.Get("provider", "");
        if (string.IsNullOrWhiteSpace(savedProvider)) savedProvider = settings.Get("Provider", "");
        var savedModel = settings.Get("model", "");
        if (string.IsNullOrWhiteSpace(savedModel)) savedModel = settings.Get("Model", "");
        var savedBaseUrl = settings.Get("baseUrl", "");
        if (string.IsNullOrWhiteSpace(savedBaseUrl)) savedBaseUrl = settings.Get("BaseUrl", "");
        var endpoint = ModelEndpoints.Resolve(
            savedProvider,
            savedModel,
            savedBaseUrl,
            settings.Get("ApiKey", ""),
            account => CredentialManager.Read(account),
            name => Environment.GetEnvironmentVariable(name));
        var brainControlFile = BrainControl.ControlFilePath(ProviderCatalog.BrainPort);
        var brainControlAvailable = System.IO.File.Exists(brainControlFile);
        var engineBinary = EngineProcessManager.LocateBinary();
        var python = BrainRuntime.Resolve()?.Python;
        var info = new
        {
            app = "VoxClick",
            os = Environment.OSVersion.ToString(),
            dotnet = Environment.Version.ToString(),
            hasGeminiKey = !string.IsNullOrEmpty(CredentialManager.Read("GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY")),
            provider = endpoint.Label,
            protocol = endpoint.Protocol.ToString(),
            model = endpoint.Model,
            baseUrl = endpoint.BaseUrl,
            apiKeySaved = !string.IsNullOrEmpty(endpoint.ApiKey),
            modelUsable = endpoint.Usable,
            unusableReason = endpoint.UnusableReason,
            voiceStt = endpoint.Protocol == ModelProtocol.Gemini ? "gemini-live (when key set)" : "on-device (local)",
            localAppData = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxClick"),
            runtime = new { python, brainControlAvailable, brainControlFile, engineBinary, engineBinaryAvailable = engineBinary != null },
            checks = new
            {
                modelConfiguration = endpoint.Usable ? "ok" : "needs_attention",
                pythonRuntime = python != null ? "ok" : "not_found",
                brainControlChannel = brainControlAvailable ? "ok" : "not_running_or_unavailable",
                engineBinary = engineBinary != null ? "ok" : "not_found"
            }
        };
        var json = System.Text.Json.JsonSerializer.Serialize(info, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        if (AttachConsole(0xFFFFFFFF)) Console.WriteLine(json);
        else
        {
            var reportPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxClick", "doctor.json");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(reportPath)!);
            System.IO.File.WriteAllText(reportPath, json);
        }
        return endpoint.Usable && engineBinary != null && python != null ? 0 : 1;
    }

    private const string ShowSignalName = "Local\\VoxClick-ShowCommandBox";
    private static EventWaitHandle? _showSignal;
    private static RegisteredWaitHandle? _showWait;

    private static void RegisterShowSignal(DispatcherQueue dispatcher, App app, AppState state)
    {
        try
        {
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
            _showWait = ThreadPool.RegisterWaitForSingleObject(
                _showSignal,
                (_, _) => dispatcher.TryEnqueue(() =>
                    app.GetOrCreateWindow("commandBox", () => new CommandBoxWindow(state))),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch { }
    }

    private static void BringExistingInstanceToForeground()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowSignalName, out var signal))
            {
                using (signal) { signal.Set(); }
                return;
            }
        }
        catch { }

        // Find existing VoxClick window and activate it
        var processes = Process.GetProcessesByName("VoxClick");
        foreach (var proc in processes)
        {
            if (proc.Id != Process.GetCurrentProcess().Id)
            {
                try
                {
                    // Try to find the window and show it
                    IntPtr hWnd = proc.MainWindowHandle;
                    if (hWnd != IntPtr.Zero)
                    {
                        ShowWindow(hWnd, SW_RESTORE);
                        SetForegroundWindow(hWnd);
                    }
                }
                catch
                {
                    // Ignore
                }
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);

    private static void PrintHelp()
    {
        Console.WriteLine("VoxClick for Windows - Voice and screen agent");
        Console.WriteLine();
        Console.WriteLine("Usage: VoxClick [options]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --help              Show this help");
        Console.WriteLine("  --background        Start in the tray (used at login; no window)");
        Console.WriteLine("  --self-test <dir>   Run self-test (internal)");
        Console.WriteLine("  --doctor            Print runtime and model diagnostics as JSON");
        Console.WriteLine();
        Console.WriteLine("The app runs in the system tray. Click the tray icon to open the command box.");
        Console.WriteLine("Hold the talk shortcut (default: Ctrl+Space) to speak a command.");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private const int SW_RESTORE = 9;
}

/// <summary>
/// Where a failure that has no console goes: the app runs from the tray, so a
/// startup or UI exception is only visible if it is written down.
/// </summary>
internal static class StartupLog
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private static readonly LogQueue Queue = new(2048, WriteToDisk);
    private static readonly object WriteGate = new();
    private static readonly bool VerboseTranscripts =
        Environment.GetEnvironmentVariable("VOXCLICK_VERBOSE_LOG") is "1" or "true" or "on" ||
        Environment.GetEnvironmentVariable("VOXCLICK_LATENCY") is "1" or "true" or "on";

    public static void Write(string step, Exception? ex = null)
    {
        var line = ex is null
            ? $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} reached {step}\n"
            : $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} failed at {step}\n{Describe(ex)}\n";
        Enqueue(line);
    }

    /// <summary>Text that is not a failure by itself, such as what a child process printed.</summary>
    public static void Note(string step, string text)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {step}\n{text}\n";
        Enqueue(line);
    }

    /// <summary>
    /// Transcript and command text are private user content: they are written
    /// only when verbose logging is explicitly enabled, otherwise just a length
    /// is recorded so latency traces still make sense.
    /// </summary>
    public static void Transcript(string step, string text)
    {
        Note(step, RedactForLog(text));
    }

    internal static string RedactForLog(string? text) => RedactForLog(text, VerboseTranscripts);

    internal static string RedactForLog(string? text, bool verbose)
    {
        var value = text ?? string.Empty;
        return verbose ? value : $"(redacted, {value.Length} chars)";
    }

    private static void Enqueue(string line)
    {
        Queue.Enqueue(line);
    }

    private static void WriteToDisk(string line)
    {
        try { Append(AppPaths.DataDirectory, line); return; }
        catch { }
        try { Append(AppContext.BaseDirectory, line); }
        catch { }
    }

    private static string Describe(Exception ex)
    {
        var text = new System.Text.StringBuilder();
        for (var current = ex; current is not null; current = current.InnerException)
        {
            text.AppendLine($"{current.GetType().FullName}: {current.Message}");
            text.AppendLine(current.StackTrace ?? "(no stack)");
            text.AppendLine();
        }
        return text.ToString();
    }

    private static void Append(string dir, string line)
    {
        lock (WriteGate)
        {
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, "startup-error.log");
            try
            {
                var info = new System.IO.FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                {
                    var rotated = path + ".1";
                    try { System.IO.File.Delete(rotated); } catch { }
                    System.IO.File.Move(path, rotated);
                }
            }
            catch { }
            System.IO.File.AppendAllText(path, line);
        }
    }
}

/// <summary>
/// Single-reader bounded log queue: concurrent writers never block the caller,
/// and under a flood the oldest queued lines are dropped so latency stays flat.
/// </summary>
internal sealed class LogQueue
{
    private readonly System.Threading.Channels.Channel<string> _channel;
    private readonly Task _reader;

    public LogQueue(int capacity, Action<string> write)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _channel = System.Threading.Channels.Channel.CreateBounded<string>(
            new System.Threading.Channels.BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest,
            });
        _reader = Task.Run(() => ReadLoop(write));
    }

    public bool Enqueue(string line) => _channel.Writer.TryWrite(line);

    public void Complete() => _channel.Writer.TryComplete();

    public Task Completion => _reader;

    private async Task ReadLoop(Action<string> write)
    {
        await foreach (var line in _channel.Reader.ReadAllAsync())
        {
            try { write(line); } catch { }
        }
    }
}

public class CommandLineParser
{    public bool ShowHelp { get; private set; }
    public bool RunSelfTest { get; private set; }
    public string? SelfTestPath { get; private set; }
    /// <summary>Launched at login: start in the tray without opening the command box.</summary>
    public bool Background { get; private set; }

    public static CommandLineParser Parse(string[] args)
    {
        var parser = new CommandLineParser();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--help":
                case "-h":
                    parser.ShowHelp = true;
                    break;
                case "--background":
                    parser.Background = true;
                    break;
                case "--self-test":
                    parser.RunSelfTest = true;
                    if (i + 1 < args.Length)
                    {
                        parser.SelfTestPath = args[++i];
                    }
                    break;
            }
        }
        return parser;
    }
}
