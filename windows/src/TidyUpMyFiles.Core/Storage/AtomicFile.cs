using System.Text;

namespace TidyUpMyFiles.Core.Storage;

/// <summary>Writes a file so a reader (or a crash) never sees half of it: temp file in the same folder, then swap.</summary>
internal static class AtomicFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private const int Attempts = 10;

    public static void Write(string path, string text)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, text, Utf8NoBom);
            Swap(temp, path);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Reads without ever blocking a writer that is swapping the file. A missing file gives null.</summary>
    public static string? ReadAllText(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Utf8NoBom);
                return reader.ReadToEnd();
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
            catch (IOException) when (attempt < Attempts)
            {
                Thread.Sleep(5);
            }
        }
    }

    private static void Swap(string temp, string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // MoveFileEx with replace is one step; File.Replace leaves a moment where the file is missing.
                File.Move(temp, path, overwrite: true);

                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && attempt < Attempts)
            {
                // Another program (a backup tool, a virus scanner) briefly has the file open.
                Thread.Sleep(10 * attempt);
            }
        }
    }
}
