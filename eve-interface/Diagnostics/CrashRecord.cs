using System;
using System.IO;

namespace maas.Diagnostics;

// An exception that ends the app, written to a file at once, since the log streams in batches and a crash loses what has not gone yet; the next session
// reads it back into the log, so a crash shows on Log.
public static class CrashRecord
{
    // Local app data, which Windows keeps inside the package's own folder for a packaged app.
    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "eve", "eve-crash.txt");

    public static void Write(Exception? exception, string caughtBy)
    {
        string text = Describe(DateTimeOffset.Now, caughtBy, exception);
        System.Diagnostics.Debug.WriteLine(text);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath, text);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static string Describe(DateTimeOffset at, string caughtBy, Exception? exception)
        => $"{at:yyyy-MM-dd HH:mm:ss zzz} · caught by {caughtBy}{Environment.NewLine}{exception?.ToString() ?? "no exception was given"}{Environment.NewLine}{Environment.NewLine}";

    // What the last session left, once: the file is renamed when it is read, so a crash is reported to the log one time.
    public static string? TakeLast()
    {
        string path = FilePath;
        try
        {
            if (!File.Exists(path))
                return null;
            string text = File.ReadAllText(path);
            File.Move(path, Path.ChangeExtension(path, ".reported.txt"), overwrite: true);
            return text.Trim();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
