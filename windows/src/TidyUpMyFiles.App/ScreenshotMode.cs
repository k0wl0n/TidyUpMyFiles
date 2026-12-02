using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TidyUpMyFiles.Core.AI;
using TidyUpMyFiles.Core.Engine;
using TidyUpMyFiles.Core.Model;

namespace TidyUpMyFiles.App;

/// <summary>
/// <c>--screenshot file.png</c>: draws the main window off-screen without taking focus, saves a picture and quits
/// (exit code 0, or 1 when the picture could not be saved). The watcher stays off and nothing is saved.
/// <c>TIDYUP_START_SECTION</c> picks the screen (with <c>preview</c> a read-only simulation runs first),
/// <c>TIDYUP_SHOT_DELAY</c> changes when the picture is taken, <c>TIDYUP_APPEARANCE</c> forces light or dark,
/// and <c>TIDYUP_SHOT_SCENE</c> stages a state that normally needs a click.
/// </summary>
internal sealed class ScreenshotMode(string path)
{
    public static ScreenshotMode? FromArguments(IReadOnlyList<string> arguments)
    {
        for (var index = 0; index < arguments.Count - 1; index++)
        {
            if (arguments[index] == "--screenshot")
            {
                return new ScreenshotMode(arguments[index + 1]);
            }
        }

        return null;
    }

    private static string? Scene => Environment.GetEnvironmentVariable("TIDYUP_SHOT_SCENE");

    public void Run(Application app, AppModel model)
    {
        ShotScene.Prepare(model, Scene);
        var window = new MainWindow(model)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };
        window.StageScene(Scene);
        window.Show();

        var delay = 2.0;
        if (model.Section == AppSection.Preview || Scene == "overview-results")
        {
            // A simulation only reads files, so it is safe in check mode; give it time to finish.
            model.SimulateAll();
            delay = 6.0;
        }

        if (double.TryParse(Environment.GetEnvironmentVariable("TIDYUP_SHOT_DELAY"), NumberStyles.Float, CultureInfo.InvariantCulture,
                out var overridden) && double.IsFinite(overridden) && overridden >= 0)
        {
            delay = overridden;
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(delay) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var saved = Save(window);
            window.Close();
            app.Shutdown(saved ? 0 : 1);
        };
        timer.Start();
    }

    private bool Save(Window window)
    {
        if (window.Content is not FrameworkElement content || content.ActualWidth <= 0 || content.ActualHeight <= 0)
        {
            return false;
        }

        try
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            var bitmap = new RenderTargetBitmap(
                (int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(content);
            if (IsBlank(bitmap))
            {
                // WPF draws nothing while the Windows session is locked or disconnected; an empty picture is a failure.
                return false;
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var fullPath = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            using var file = File.Create(fullPath);
            encoder.Save(file);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>True when every pixel is fully transparent (the window's background is opaque when drawn).</summary>
    private static bool IsBlank(BitmapSource bitmap)
    {
        var stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        for (var alpha = 3; alpha < pixels.Length; alpha += 4)
        {
            if (pixels[alpha] != 0)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>States that normally need a click, staged for <c>--screenshot</c> only (documentation pictures and checks).</summary>
internal static class ShotScene
{
    public static void Prepare(AppModel model, string? scene)
    {
        switch (scene)
        {
            case "report":
                StageReport(model);
                break;
            case "ai-suggestions":
                StageAISuggestions(model);
                break;
            case "tidy-explained":
                StageTidyExplained(model);
                break;
        }
    }

    /// <summary>The message after pressing Tidy when everything left is waiting on preview-mode rules (read-only simulation).</summary>
    private static void StageTidyExplained(AppModel model)
    {
        if (model.Organizer is not { } organizer)
        {
            return;
        }

        List<Core.Execution.PreviewItem> items =
            [.. model.Config.Folders.Where(folder => folder.Enabled).SelectMany(folder => organizer.Simulate(folder, reportProgress: false))];
        model.Previews = items;
        model.ExplainWaiting(items, lead: "Already tidy — nothing new to sort automatically. ");
    }

    /// <summary>The report card for the most recent run in the activity log.</summary>
    private static void StageReport(AppModel model)
    {
        if (model.Organizer?.Store is not { } store || store.Runs(limit: 1) is not [var run, ..])
        {
            return;
        }

        model.LastRun = RunReport.FromRecords([.. store.RecordsInBatch(run.Id).Reverse()], [run.Id], "Latest run");
    }

    /// <summary>Example AI suggestions for the demo Downloads folder, made locally (no model or network involved).</summary>
    private static void StageAISuggestions(AppModel model)
    {
        if (model.Config.Folders.FirstOrDefault(folder => folder.Path.EndsWith("Downloads", StringComparison.OrdinalIgnoreCase)) is not { } folder)
        {
            return;
        }

        AISuggestion[] canned =
        [
            new("kroscek transaksi Mei.xlsx", "Finance", @"~\Documents\Finance\2026", "2026-05 Transaction check.xlsx"),
            new("Laba Rugi 2026 Revised.xlsx", "Finance", @"~\Documents\Finance\2026", "2026 Profit and loss (revised).xlsx"),
            new("Infra Engineer CV.pdf", "Career", @"~\Documents\Career", null),
            new("Competency Matrix.docx", "Career", @"~\Documents\Career", null),
            new("podcast ep 12.mp3", "Podcasts", @"~\Music\Podcasts", null),
        ];
        List<FileFacts> facts = [];
        foreach (var suggestion in canned)
        {
            try
            {
                facts.Add(FileFactsReader.Read(Path.Combine(folder.FullPath, suggestion.File), FactNeeds.None));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // That demo file is missing; show the others.
            }
        }

        model.AiSuggestions = new AISorter(new OfflineProvider(), model.Settings.Ai, model.Organizer?.Guardrail).Items(canned, facts, folder);
    }

    private sealed class OfflineProvider : IAIProvider
    {
        public Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken) =>
            Task.FromResult("{\"suggestions\":[]}");
    }
}
