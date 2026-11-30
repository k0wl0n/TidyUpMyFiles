using System.Text.RegularExpressions;

namespace TidyUpMyFiles.Core.Engine;

public enum SafetyRefusalKind
{
    SystemFolder,
    AppData,
    GitFolder,
    InstalledApp,
    IntoItself,
    DevicePath,
    CouldNotCheck,
    OutsideDemoHome,
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1710", Justification = "The interface name is SafetyRefusal, mirroring the macOS type.")]
public sealed class SafetyRefusal(SafetyRefusalKind kind, string message) : Exception(message)
{
    public SafetyRefusalKind Kind { get; } = kind;
}

/// <summary>Places TidyUpMyFiles must never read from or write to, whatever a rule says.</summary>
public sealed partial class SafetyGuard
{
    private static readonly string[] OffLimitsNames = ["$Recycle.Bin", "System Volume Information"];

    private readonly string[] systemRoots;
    private readonly string[] appDataFolders;
    private readonly string[] homeFolders;

    /// <param name="homeDirectory">The folder whose <c>AppData</c> is protected, besides the real profile's.</param>
    public SafetyGuard(string? homeDirectory = null)
        : this(homeDirectory, appDataFolders: null)
    {
    }

    /// <param name="homeDirectory">The folder whose <c>AppData</c> is protected, besides the real profile's.</param>
    /// <param name="appDataFolders">Replaces the protected AppData folders. Internal so only tests can use it.</param>
    internal SafetyGuard(string? homeDirectory, IEnumerable<string>? appDataFolders)
    {
        homeDirectory ??= PathTools.HomeDirectory;
        systemRoots = [.. WindowsPlaces().Select(PathTools.Canonical).Distinct(StringComparer.OrdinalIgnoreCase)];
        this.appDataFolders =
        [
            .. (appDataFolders ?? DefaultAppDataFolders(homeDirectory))
                .Select(PathTools.Canonical)
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];
        homeFolders =
        [
            .. new[] { homeDirectory, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) }
                .Select(PathTools.Canonical)
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static IEnumerable<string> WindowsPlaces()
    {
        string?[] places =
        [
            Environment.GetEnvironmentVariable("WINDIR"),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        ];
        return places.Where(place => !string.IsNullOrEmpty(place)).Select(place => place!);
    }

    private static IEnumerable<string> DefaultAppDataFolders(string homeDirectory)
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData");
        yield return Path.Combine(homeDirectory, "AppData");
    }

    // \\host\C$\... and \\host\ADMIN$\...: the whole machine, whatever the host name says.
    [GeneratedRegex(@"^\\\\[^\\]+\\([A-Za-z]|ADMIN)\$(\\|$)", RegexOptions.IgnoreCase)]
    private static partial Regex AdminShare();

    public void Check(string path) => Check(path, recycleBinItem: false);

    /// <summary>
    /// The same checks for an item the Recycle Bin holds (a <c>$R…</c> item the caller has already validated), so undo
    /// can take it back out: only the <c>$Recycle.Bin</c> folder itself is let through.
    /// </summary>
    internal void CheckRecycleBinItem(string path) => Check(path, recycleBinItem: true);

    private void Check(string path, bool recycleBinItem)
    {
        try
        {
            CheckCore(path, recycleBinItem);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or ArgumentException or NotSupportedException)
        {
            throw new SafetyRefusal(SafetyRefusalKind.CouldNotCheck, $"Couldn't check {path}: {exception.Message}");
        }
    }

    private void CheckCore(string path, bool recycleBinItem)
    {
        var stripped = PathTools.StripDevicePrefix(path);
        if (PathTools.HasDevicePrefix(stripped))
        {
            throw new SafetyRefusal(SafetyRefusalKind.DevicePath, $"{path} is a device path");
        }

        if (AdminShare().IsMatch(stripped))
        {
            throw new SafetyRefusal(SafetyRefusalKind.SystemFolder, $"{stripped} is an administrative share");
        }

        var canonical = PathTools.Canonical(stripped);
        if (canonical == Path.GetPathRoot(canonical) || systemRoots.Any(root => IsSameOrInside(canonical, root)))
        {
            throw new SafetyRefusal(SafetyRefusalKind.SystemFolder, $"{canonical} is a system folder");
        }

        var names = ComponentsOf(Path.GetFullPath(stripped)).Concat(ComponentsOf(canonical)).ToList();
        var offLimits = recycleBinItem ? OffLimitsNames.Where(name => name != "$Recycle.Bin") : OffLimitsNames;
        if (names.Any(name => offLimits.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
            throw new SafetyRefusal(SafetyRefusalKind.SystemFolder, $"{canonical} is a system folder");
        }

        // AppData\Local\Temp lies inside the real AppData, so a demo home there is exempt from the real-profile AppData rule only.
        var inDemoHome = PathTools.IsDemoHomeInsideTemp && IsSameOrInside(canonical, PathTools.Canonical(PathTools.HomeDirectory));
        var protectedAppData = inDemoHome
            ? appDataFolders.Where(folder => IsSameOrInside(folder, PathTools.Canonical(PathTools.HomeDirectory)))
            : appDataFolders;
        if (protectedAppData.Any(folder => IsSameOrInside(canonical, folder)))
        {
            throw new SafetyRefusal(SafetyRefusalKind.AppData, $"{canonical} is inside AppData");
        }

        if (names.Any(name => name.Equals(".git", StringComparison.OrdinalIgnoreCase)))
        {
            throw new SafetyRefusal(SafetyRefusalKind.GitFolder, $"{canonical} is inside a .git folder");
        }

        // Demo mode is a sandbox: a real folder there would have its files moved into the throwaway home.
        if (PathTools.IsDemoHome && PathTools.Canonical(PathTools.HomeDirectory) is var demoHome && !IsSameOrInside(canonical, demoHome))
        {
            throw new SafetyRefusal(SafetyRefusalKind.OutsideDemoHome, $"Demo mode only works inside {demoHome}");
        }

        // Recycled .exe and .dll files sit side by side in the bin, so for a bin item only the item itself is looked at.
        var isInstalledApp = recycleBinItem
            ? Directory.Exists(canonical) && HoldsAnInstalledApp(canonical)
            : IsInsideAnInstalledApp(canonical);
        if (isInstalledApp)
        {
            throw new SafetyRefusal(SafetyRefusalKind.InstalledApp, $"{canonical} is an installed app or inside one");
        }
    }

    /// <summary>Also refuses to move a folder into itself (or into something inside it).</summary>
    public void CheckMove(string source, string destinationFolder)
    {
        Check(source);
        Check(destinationFolder);
        bool intoItself;
        try
        {
            intoItself = PathTools.SamePath(source, destinationFolder) || PathTools.IsInside(destinationFolder, source);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new SafetyRefusal(
                SafetyRefusalKind.CouldNotCheck,
                $"Couldn't check {source}: {exception.Message}");
        }

        if (intoItself)
        {
            throw new SafetyRefusal(
                SafetyRefusalKind.IntoItself,
                "A folder can't be moved, copied or packed into itself");
        }
    }

    public bool IsAllowed(string path) => Refusal(path) is null;

    /// <summary>Why <paramref name="path"/> may not be used, or null when it may.</summary>
    public SafetyRefusal? Refusal(string path)
    {
        try
        {
            Check(path);
            return null;
        }
        catch (SafetyRefusal refusal)
        {
            return refusal;
        }
    }

    private static bool IsSameOrInside(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(root.EndsWith('\\') ? root : root + "\\", StringComparison.OrdinalIgnoreCase);

    private static string[] ComponentsOf(string fullPath) =>
        fullPath[(Path.GetPathRoot(fullPath)?.Length ?? 0)..].Split('\\', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Checks the folder itself and every folder above it, stopping before the drive root, the home
    /// folder and the home folder's children (Downloads, Desktop, ...), which hold loose files.
    /// </summary>
    private bool IsInsideAnInstalledApp(string canonical)
    {
        var folder = Directory.Exists(canonical) ? canonical : Path.GetDirectoryName(canonical);
        while (folder is not null && !IsOpenEndedFolder(folder))
        {
            if (HoldsAnInstalledApp(folder))
            {
                return true;
            }

            folder = Path.GetDirectoryName(folder);
        }

        return false;
    }

    private bool IsOpenEndedFolder(string folder)
    {
        if (folder == Path.GetPathRoot(folder))
        {
            return true;
        }

        var parent = Path.GetDirectoryName(folder);
        return homeFolders.Any(home =>
            folder.Equals(home, StringComparison.OrdinalIgnoreCase)
            || string.Equals(parent, home, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HoldsAnInstalledApp(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return false;
        }

        return Directory.EnumerateFiles(folder, "*.exe").Any() && Directory.EnumerateFiles(folder, "*.dll").Any();
    }
}
