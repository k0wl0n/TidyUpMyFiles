using System.Runtime.ExceptionServices;
using System.Windows;

namespace TidyUpMyFiles.App.Tests;

public sealed class ShutdownBlockerTests
{
    private static void OnStaThread(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    [Fact]
    public void ReleasingAfterTheWindowClosed_DoesNotThrow()
    {
        OnStaThread(() =>
        {
            var window = new Window { ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
            window.Show();
            var blocker = new ShutdownBlocker(window);
            blocker.Set(true);
            window.Close();

            blocker.Set(false);

            Assert.False(blocker.IsBlocking);
        });
    }

    [Fact]
    public void WithoutAWindowHandle_NothingIsBlockedOrCreated()
    {
        OnStaThread(() =>
        {
            var window = new Window();
            var blocker = new ShutdownBlocker(window);

            blocker.Set(true);

            Assert.False(blocker.IsBlocking);
            Assert.Equal(IntPtr.Zero, new System.Windows.Interop.WindowInteropHelper(window).Handle);
        });
    }
}
