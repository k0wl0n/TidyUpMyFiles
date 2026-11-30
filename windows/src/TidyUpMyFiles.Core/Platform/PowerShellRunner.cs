using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>
/// Runs a rule's <c>shell</c> script with PowerShell, hidden, with the item's path in <c>$env:TIDYUP_FILE</c>.
/// The run never takes much longer than the time limit: apps the script leaves running in the background are not
/// waited for, and when the limit is reached the script and everything it started are stopped.
/// </summary>
public static class PowerShellRunner
{
    /// <summary>How long to keep reading output after the script ended or was stopped.</summary>
    private static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(2);

    /// <summary>Kept from the end of a long output, so a chatty script can't fill the memory.</summary>
    private const int MaxKeptOutput = 16_000;

    /// <summary>Makes Windows PowerShell 5.1 write UTF-8 when its output is captured (PowerShell 7 already does).</summary>
    private const string Utf8Output = "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)\n";

    /// <exception cref="ExecutionException">The script ran longer than <paramref name="timeout"/> and was stopped.</exception>
    public static (int ExitCode, string Output) Run(string script, string filePath, TimeSpan timeout)
    {
        var start = new ProcessStartInfo(PowerShellPath())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(filePath) ?? "",
        };

        // -EncodedCommand takes the script as UTF-16 base64, so quotes and newlines in it need no escaping.
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(Utf8Output + script));
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["TIDYUP_FILE"] = filePath;

        var output = new StringBuilder();
        // Nothing to dispose here, because a late end-of-stream event may still arrive after this method returns.
        var endedStreams = 0;
        var bothStreamsEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Collect(object sender, DataReceivedEventArgs line)
        {
            if (line.Data is null)
            {
                if (Interlocked.Increment(ref endedStreams) == 2)
                {
                    bothStreamsEnded.TrySetResult();
                }

                return;
            }

            lock (output)
            {
                output.AppendLine(line.Data);
                if (output.Length > MaxKeptOutput)
                {
                    output.Remove(0, output.Length - MaxKeptOutput);
                }
            }
        }

        // Everything the script starts joins this job, so the time limit can stop all of it, including apps whose
        // parent already ended. The job has no kill-on-close: when the script ends on time, apps it opened on purpose
        // (say Notepad) keep running.
        using var job = NativeMethods.CreateJobObjectW(IntPtr.Zero, null);
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += Collect;
        process.ErrorDataReceived += Collect;
        process.Start();
        var inJob = !job.IsInvalid && NativeMethods.AssignProcessToJobObject(job, process.Handle);
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        // With a time limit, WaitForExit doesn't wait for the end of the output.
        var finished = process.WaitForExit(timeout);
        if (!finished)
        {
            if (!inJob || !NativeMethods.TerminateJobObject(job, 1))
            {
                process.Kill(entireProcessTree: true);
            }

            process.WaitForExit(OutputGrace);
        }

        // An app the script left running holds a copy of the output pipes open, so the end of the output may never come.
        bothStreamsEnded.Task.Wait(OutputGrace);
        process.CancelOutputRead();
        process.CancelErrorRead();
        if (!finished)
        {
            throw new ExecutionException($"The script was stopped after {timeout.TotalSeconds:0} seconds");
        }

        lock (output)
        {
            return (process.ExitCode, output.ToString().Trim());
        }
    }

    /// <summary>PowerShell 7 (<c>pwsh.exe</c>) when it is installed, otherwise the Windows PowerShell every Windows has.</summary>
    private static string PowerShellPath()
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var folder in folders)
        {
            var trimmed = folder.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(trimmed))
            {
                continue;
            }

            var candidate = Path.Combine(trimmed, "pwsh.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    }

    private sealed class JobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public JobHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        public static extern JobHandle CreateJobObjectW(IntPtr security, string? name);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AssignProcessToJobObject(JobHandle job, IntPtr process);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool TerminateJobObject(JobHandle job, uint exitCode);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);
    }
}
