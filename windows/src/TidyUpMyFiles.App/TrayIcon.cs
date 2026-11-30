using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.App;

/// <summary>
/// The notification-area icon and its menu (the Mac app's menu bar extra): status, today's numbers, recent
/// activity, Tidy Now, Pause, Undo Last, Open and Quit. Clicking the icon opens the main window.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int MenuTextLimit = 70;

    private readonly AppModel model;
    private readonly Action showWindow;
    private readonly Action quit;
    private readonly NotifyIcon notifyIcon;
    private readonly ContextMenuStrip menu = new();
    private readonly Font boldFont;
    private readonly Icon watchingIcon;
    private readonly Icon pausedIcon;
    private readonly IntPtr pausedIconHandle;
    private long? notifiedBatch;
    private bool disposed;

    public TrayIcon(AppModel model, Action showWindow, Action quit)
    {
        this.model = model;
        this.showWindow = showWindow;
        this.quit = quit;
        var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/TidyUpMyFiles.ico"))
            ?? throw new InvalidOperationException("The app icon is missing from the program.");
        using (var stream = resource.Stream)
        {
            watchingIcon = new Icon(stream, SystemInformation.SmallIconSize);
        }

        (pausedIcon, pausedIconHandle) = WithPauseBadge(watchingIcon);
        boldFont = new Font(menu.Font, System.Drawing.FontStyle.Bold);
        menu.Opening += OnMenuOpening;
        Rebuild();
        notifyIcon = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                showWindow();
            }
        };
        notifyIcon.BalloonTipClicked += (_, _) =>
        {
            showWindow();
            model.ShowRun(notifiedBatch);
        };
        model.PropertyChanged += OnModelChanged;
        model.NotificationRequested += Notify;
        UpdateIcon();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        model.PropertyChanged -= OnModelChanged;
        model.NotificationRequested -= Notify;
        notifyIcon.Visible = false;
        notifyIcon.Dispose();
        menu.Dispose();
        boldFont.Dispose();
        pausedIcon.Dispose();
        NativeMethods.DestroyIcon(pausedIconHandle);
        watchingIcon.Dispose();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.Settings) or nameof(AppModel.Config))
        {
            UpdateIcon();
        }
    }

    private void UpdateIcon()
    {
        notifyIcon.Icon = model.Paused ? pausedIcon : watchingIcon;
        notifyIcon.Text = Shorten($"TidyUpMyFiles — {model.WatchingSummary}", 127);
    }

    /// <summary>A Windows notification after the watcher or a scheduled check tidied something.</summary>
    private void Notify(RunReport report)
    {
        notifiedBatch = report.BatchIds.Count > 0 ? report.BatchIds[0] : null;
        var (title, body) = report.NotificationText();
        notifyIcon.ShowBalloonTip(5000, Shorten(title, 63), Shorten(body, 255), ToolTipIcon.None);
    }

    private void OnMenuOpening(object? sender, CancelEventArgs e)
    {
        model.RefreshActivity();
        Rebuild();
        e.Cancel = false;
    }

    private void Rebuild()
    {
        foreach (var item in menu.Items.Cast<ToolStripItem>().ToList())
        {
            item.Dispose();
        }

        menu.Items.Clear();
        var header = Info($"TidyUpMyFiles — {model.WatchingSummary}");
        header.Font = boldFont;
        menu.Items.Add(header);
        menu.Items.Add(Info($"{model.TodayCount} tidied today · {model.Previews.Count} in preview"));
        if (model.ShowsWork)
        {
            menu.Items.Add(Info($"{model.WorkTitle}: {model.WorkDetail}"));
            if (model.Busy)
            {
                menu.Items.Add(Action("Cancel", model.CancelWork));
            }
        }

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Info("Recent activity"));
        if (model.Recent.Count == 0)
        {
            menu.Items.Add(Info("   Nothing yet."));
        }

        foreach (var record in model.Recent.Take(4))
        {
            menu.Items.Add(Info($"   {StatusMark(record.Status)}  {System.IO.Path.GetFileName(record.SourcePath)} — {record.Action} · {record.RuleName}"));
        }

        if (model.Message is { } message)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Info(message));
        }

        menu.Items.Add(new ToolStripSeparator());
        var tidyNow = Action("Tidy Now", model.RunNowAll);
        tidyNow.Enabled = !model.Busy;
        tidyNow.ToolTipText = "Run your live rules on what's already in your folders (preview-mode rules only queue files)";
        menu.Items.Add(tidyNow);
        var pause = Action(model.Paused ? "Resume" : "Pause", model.TogglePause);
        pause.ToolTipText = model.Paused ? "Resume watching your folders" : "Stop watching until you resume";
        menu.Items.Add(pause);
        var undo = Action("Undo Last", model.UndoLast);
        undo.ToolTipText = "Take back the most recent step";
        menu.Items.Add(undo);
        menu.Items.Add(new ToolStripSeparator());
        var open = Action("Open TidyUpMyFiles…", showWindow);
        open.Font = boldFont;
        menu.Items.Add(open);
        menu.Items.Add(Action("Quit", quit));
    }

    private static ToolStripMenuItem Info(string text) => new(Shorten(text, MenuTextLimit)) { Enabled = false };

    private static ToolStripMenuItem Action(string text, Action action) => new(text, image: null, (_, _) => action());

    private static string StatusMark(ActivityStatus status) => status switch
    {
        ActivityStatus.Done => "✓",
        ActivityStatus.Skipped => "↷",
        ActivityStatus.Failed => "⚠",
        ActivityStatus.Undone => "↶",
        _ => "•",
    };

    private static string Shorten(string text, int limit)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length <= limit ? line : line[..(limit - 1)] + "…";
    }

    /// <summary>The app icon with a small orange pause badge, shown while watching is paused.</summary>
    private static (Icon Icon, IntPtr Handle) WithPauseBadge(Icon source)
    {
        using var bitmap = source.ToBitmap();
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var size = bitmap.Width * 0.6f;
            var badge = new RectangleF(bitmap.Width - size, bitmap.Height - size, size, size);
            using var orange = new SolidBrush(Color.FromArgb(0xE0, 0x7A, 0x00));
            graphics.FillEllipse(orange, badge);
            var barWidth = size * 0.16f;
            var barHeight = size * 0.5f;
            var top = badge.Top + (size - barHeight) / 2;
            graphics.FillRectangle(Brushes.White, badge.Left + size * 0.3f, top, barWidth, barHeight);
            graphics.FillRectangle(Brushes.White, badge.Right - size * 0.3f - barWidth, top, barWidth, barHeight);
        }

        var handle = bitmap.GetHicon();
        return (Icon.FromHandle(handle), handle);
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(IntPtr icon);
    }
}
