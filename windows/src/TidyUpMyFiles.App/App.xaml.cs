using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using TidyUpMyFiles.App.Platform;
using TidyUpMyFiles.Core.Storage;

namespace TidyUpMyFiles.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The application object is never disposed; OnExit disposes these in order.")]
public partial class App : Application
{
    private SingleInstance? singleInstance;
    private AppModel? model;
    private TrayIcon? tray;
    private MainWindow? window;
    private bool quitting;
    private bool closedDown;
    private ShutdownBlocker? shutdownBlocker;

    /// <summary><c>TIDYUP_APPEARANCE=light|dark</c> forces that look (for screenshots); otherwise the system's.</summary>
    private static bool? ForcedDark => Environment.GetEnvironmentVariable("TIDYUP_APPEARANCE") switch
    {
        "light" => false,
        "dark" => true,
        _ => null,
    };

    protected override void OnStartup(StartupEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnStartup(e);
        if (InstallerCommands.TryRun(e.Args))
        {
            Shutdown(0);
            return;
        }

        ApplyTheme();
        var screenshot = ScreenshotMode.FromArguments(e.Args);
        if (screenshot is null)
        {
            singleInstance = SingleInstance.TryAcquire();
            if (singleInstance is null)
            {
                // TidyUpMyFiles is already running: show its window instead of starting a second watcher.
                SingleInstance.AskRunningCopyToShowWindow();
                Shutdown(0);
                return;
            }

            singleInstance.ListenForRequests(
                show: () => Dispatcher.BeginInvoke(ShowMainWindow),
                quit: () => Dispatcher.BeginInvoke(Quit));
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }

        model = new AppModel(AppModelOptions.ForThisUser(Dispatcher, readOnly: screenshot is not null));
        if (AppSections.Parse(Environment.GetEnvironmentVariable("TIDYUP_START_SECTION")) is { } start)
        {
            model.Section = start;
        }

        if (screenshot is not null)
        {
            // Checks must never act on real files, so the watcher stays off here.
            screenshot.Run(this, model);
            return;
        }

        // Sign-out, restart and crashes run the same ordered close as Quit, so a step is never cut off from its undo record.
        SessionEnding += (_, _) => CloseDown();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        model.PropertyChanged += OnModelChanged;
        tray = new TrayIcon(model, ShowMainWindow, Quit);
        model.StartWatching();
        model.StartSmartTrashTimer();
        ShowMainWindow();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Each step runs even if an earlier one fails.
        try
        {
            CloseDown();
        }
        finally
        {
            try
            {
                singleInstance?.Dispose();
            }
            finally
            {
                base.OnExit(e);
            }
        }
    }

    /// <summary>
    /// Stops watching, lets a running batch finish, then closes the activity log (in that order). Runs once, on the
    /// UI thread: from Quit, sign-out or shutdown (synchronously, before Windows may end the process) and crashes.
    /// </summary>
    private void CloseDown()
    {
        if (closedDown)
        {
            return;
        }

        closedDown = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        if (model is not null)
        {
            model.PropertyChanged -= OnModelChanged;
        }

        try
        {
            tray?.Dispose();
        }
        finally
        {
            model?.Dispose();
            shutdownBlocker?.Set(false);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e) => CloseDown();

    /// <summary>A crash on a background thread: the model's close is safe on any thread; the tray icon goes with the process.</summary>
    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e) => model?.Dispose();

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.ShowsWork) && model is not null)
        {
            shutdownBlocker?.Set(model.ShowsWork);
        }
    }

    public void ShowMainWindow()
    {
        if (model is null)
        {
            return;
        }

        if (window is null)
        {
            window = new MainWindow(model);
            shutdownBlocker = new ShutdownBlocker(window);
            window.Closing += (_, args) =>
            {
                // Closing the window keeps TidyUpMyFiles tidying in the background (the tray icon stays).
                if (!quitting)
                {
                    args.Cancel = true;
                    window.Hide();
                }
            };
        }

        window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }

    private void Quit()
    {
        quitting = true;
        // Release while the window still has its handle; the ordered close in OnExit waits for the step anyway.
        shutdownBlocker?.Set(false);
        window?.Close();
        Shutdown(0);
    }

    private void ApplyTheme()
    {
        var forced = ForcedDark;
        if (forced is { } dark)
        {
#pragma warning disable WPF0001 // ThemeMode is marked experimental in .NET 10; it is the supported way to get the Fluent theme.
            ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        }

        var theme = Resources.MergedDictionaries.OfType<Theme>().Single();
        theme.Apply(Resources, forced ?? Theme.SystemUsesDarkMode());
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            Dispatcher.BeginInvoke(ApplyTheme);
        }
    }
}

/// <summary>
/// Keeps one TidyUpMyFiles running per data folder: a named mutex marks the running copy, and a second launch
/// asks it through a named pipe to show its window, then quits.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly CancellationTokenSource stopListening = new();

    private SingleInstance(Mutex mutex)
    {
        this.mutex = mutex;
    }

    /// <summary>Per user and per data folder, so a demo copy (<c>TIDYUP_DEMO_HOME</c>) can run beside the real one.</summary>
    private static string Name
    {
        get
        {
            var identity = (WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName) + "|"
                + AppPaths.SupportDirectory.ToUpperInvariant();
            return "TidyUpMyFiles-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
        }
    }

    /// <summary>Null when another copy already runs.</summary>
    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: true, @"Local\" + Name, out var createdNew);
        if (createdNew)
        {
            return new SingleInstance(mutex);
        }

        mutex.Dispose();
        return null;
    }

    public static void AskRunningCopyToShowWindow()
    {
        // The running copy may bring its window to the front: this launch came from the person.
        NativeMethods.AllowSetForegroundWindow(NativeMethods.AnyProcess);
        Send("show");
    }

    /// <summary>Asks the running copy to quit; it finishes a running step first, like Quit in the tray menu.</summary>
    public static void AskRunningCopyToQuit() => Send("quit");

    private static void Send(string request)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(2000);
            using var writer = new StreamWriter(client);
            writer.WriteLine(request);
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            // The other copy is starting or stopping; nothing more to do.
        }
    }

    public void ListenForRequests(Action show, Action quit)
    {
        var token = stopListening.Token;
        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var reader = new StreamReader(server);
                    switch (await reader.ReadLineAsync(token).ConfigureAwait(false))
                    {
                        case "show":
                            show();
                            break;
                        case "quit":
                            quit();
                            return;
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException)
                {
                    // A client went away mid-message; wait for the next one.
                }
            }
        }, token);
    }

    public void Dispose()
    {
        stopListening.Cancel();
        stopListening.Dispose();
        mutex.ReleaseMutex();
        mutex.Dispose();
    }

    private static class NativeMethods
    {
        public const int AnyProcess = -1;

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AllowSetForegroundWindow(int processId);
    }
}
