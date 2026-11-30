namespace TidyUpMyFiles.Core.Engine;

public enum SafetyRefusalKind
{
    SystemFolder,
    AppData,
    GitFolder,
    InstalledApp,
    IntoItself,
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1710", Justification = "The interface name is SafetyRefusal, mirroring the macOS type.")]
public sealed class SafetyRefusal(SafetyRefusalKind kind, string message) : Exception(message)
{
    public SafetyRefusalKind Kind { get; } = kind;
}

/// <summary>Places TidyUpMyFiles must never read from or write to, whatever a rule says.</summary>
public sealed class SafetyGuard
{
    private static readonly string[] OffLimitsNames = ["$Recycle.Bin", "System Volume Information"];

    private readonly string[] systemRoots;
    private readonly string[] appDataFolders;

    /// <param name="homeDirectory">The folder whose <c>AppData</c> is protected, besides the real profile's.</param>
    /// <param name="appDataFolders">Replaces the protected AppData folders (tests use this).</param>
    public SafetyGuard(string? homeDirectory = null, IEnumerable<string>? appDataFolders = null)
    {
        homeDirectory ??= PathTools.HomeDirectory;
        systemRoots = [.. WindowsPlaces().Select(PathTools.Canonical).Distinct(StringComparer.OrdinalIgnoreCase)];
        this.appDataFolders =
        [
            .. (appDataFolders ?? DefaultAppDataFolders(homeDirectory))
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

    public void Check(string path)
    {
        var canonical = PathTools.Canonical(path);
        if (canonical == Path.GetPathRoot(canonical) || systemRoots.Any(root => IsSameOrInside(canonical, root)))
        {
            throw new SafetyRefusal(SafetyRefusalKind.SystemFolder, $"{canonical} is a system folder");
        }

        var names = ComponentsOf(Path.GetFullPath(path)).Concat(ComponentsOf(canonical)).ToList();
        if (names.Any(name => OffLimitsNames.Contains(name, StringComparer.OrdinalIgnoreCase)))
        {
            throw new SafetyRefusal(SafetyRefusalKind.SystemFolder, $"{canonical} is a system folder");
        }

        if (appDataFolders.Any(folder => IsSameOrInside(canonical, folder)))
        {
            throw new SafetyRefusal(SafetyRefusalKind.AppData, $"{canonical} is inside AppData");
        }

        if (names.Any(name => name.Equals(".git", StringComparison.OrdinalIgnoreCase)))
        {
            throw new SafetyRefusal(SafetyRefusalKind.GitFolder, $"{canonical} is inside a .git folder");
        }

        if (HoldsAnInstalledApp(canonical))
        {
            throw new SafetyRefusal(SafetyRefusalKind.InstalledApp, $"{canonical} is an installed app");
        }
    }

    /// <summary>Also refuses to move a folder into itself (or into something inside it).</summary>
    public void CheckMove(string source, string destinationFolder)
    {
        Check(source);
        Check(destinationFolder);
        if (PathTools.SamePath(source, destinationFolder) || PathTools.IsInside(destinationFolder, source))
        {
            throw new SafetyRefusal(
                SafetyRefusalKind.IntoItself,
                "A folder can't be moved, copied or packed into itself");
        }
    }

    public bool IsAllowed(string path)
    {
        try
        {
            Check(path);
            return true;
        }
        catch (SafetyRefusal)
        {
            return false;
        }
    }

    private static bool IsSameOrInside(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(root.EndsWith('\\') ? root : root + "\\", StringComparison.OrdinalIgnoreCase);

    private static string[] ComponentsOf(string fullPath) =>
        fullPath[(Path.GetPathRoot(fullPath)?.Length ?? 0)..].Split('\\', StringSplitOptions.RemoveEmptyEntries);

    private static bool HoldsAnInstalledApp(string path)
    {
        if (!Directory.Exists(path))
        {
            return false;
        }

        try
        {
            return Directory.EnumerateFiles(path, "*.exe").Any() && Directory.EnumerateFiles(path, "*.dll").Any();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
