using System.Diagnostics;
using System.Text;
using TidyUpMyFiles.Core.Execution;

namespace TidyUpMyFiles.Core.Platform;

/// <summary>Runs a rule's <c>shell</c> script with PowerShell, hidden, with the item's path in <c>$env:TIDYUP_FILE</c>.</summary>
public static class PowerShellRunner
{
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
        void Collect(object sender, DataReceivedEventArgs line)
        {
            if (line.Data is null)
            {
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

        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += Collect;
        process.ErrorDataReceived += Collect;
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new ExecutionException($"The script was stopped after {timeout.TotalSeconds:0} seconds");
        }

        // The overload without a timeout also waits until the redirected output has been read to the end.
        process.WaitForExit();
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
}
