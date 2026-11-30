using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;
using Microsoft.Win32;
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

            singleInstance.ListenForShowRequests(() => Dispatcher.BeginInvoke(ShowMainWindow));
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

        tray = new TrayIcon(model, ShowMainWindow, Quit);
        model.StartWatching();
        model.StartSmartTrashTimer();
        ShowMainWindow();
    }

    /// <summary>Stops watching, lets a running batch finish, then closes the activity log (in that order).</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        tray?.Dispose();
        model?.Dispose();
        singleInstance?.Dispose();
        base.OnExit(e);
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
        try
        {
            using var client = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(2000);
            using var writer = new StreamWriter(client);
            writer.WriteLine("show");
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            // The other copy is starting or stopping; nothing more to do.
        }
    }

    public void ListenForShowRequests(Action show)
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
                    if (await reader.ReadLineAsync(token).ConfigureAwait(false) == "show")
                    {
                        show();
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
