using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace TidyUpMyFiles.App.Platform;

/// <summary>
/// A named event per program folder that the installer sets to make every copy running from that folder quit,
/// whichever data folder it uses (a demo copy included). Global, so it also reaches the installer's session.
/// </summary>
internal sealed class QuitSignal : IDisposable
{
    private readonly EventWaitHandle signal;
    private readonly RegisteredWaitHandle registration;

    public QuitSignal(Action quit)
    {
        signal = new EventWaitHandle(false, EventResetMode.ManualReset, NameFor(ThisProgramFolder));
        registration = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => quit(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    public static string ThisProgramFolder => Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    /// <summary>False when no copy runs from <paramref name="programFolder"/>.</summary>
    public static bool Send(string programFolder)
    {
        if (!EventWaitHandle.TryOpenExisting(NameFor(programFolder), out var existing))
        {
            return false;
        }

        using (existing)
        {
            existing.Set();
        }

        return true;
    }

    public void Dispose()
    {
        registration.Unregister(null);
        signal.Dispose();
    }

    private static string NameFor(string programFolder)
    {
        var folder = Path.GetFullPath(programFolder).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        return @"Global\TidyUpMyFiles-Quit-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..16];
    }
}
