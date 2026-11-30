using System.Runtime.ExceptionServices;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>
/// Runs work on a thread of its own in a single-threaded COM apartment, which the shell's COM objects need.
/// Callers on thread-pool threads keep working, and exceptions come back to the caller.
/// </summary>
internal static class StaThread
{
    public static T Run<T>(string name, Func<T> work)
    {
        T? result = default;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
#pragma warning disable CA1031 // Anything left unhandled on this thread would end the app; it goes back to the caller.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        })
        {
            IsBackground = true,
            Name = name,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result!;
    }

    public static void Run(string name, Action work) => Run(name, () =>
    {
        work();
        return true;
    });
}
