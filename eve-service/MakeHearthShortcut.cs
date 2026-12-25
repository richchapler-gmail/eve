using maas.Data;

namespace maas.Service;

// A Remote Desktop file named Hearth on the owner's desktop, which asks for her by the name that answers every time, so no address is looked up.
// Made once: one he changed or deleted is his, and is never put back.
public sealed class MakeHearthShortcut(string desktopFolder, string installFolder) : IServiceJob
{
    public const string FileName = HearthWork.DeviceName + ".rdp";
    public const string MadeFile = "hearth-shortcut-made.txt";

    // Any machine on the home network can answer to the name, so nothing of the laptop's is handed over, no sign-in is kept in the file, and one that
    // cannot prove itself brings a warning. What Remote Desktop shares when a line is left out is turned off by name.
    public static IReadOnlyList<string> Lines { get; } =
    [
        $"full address:s:{HearthWork.DeviceName}.local",
        "authentication level:i:2",
        "enablecredsspsupport:i:1",
        "redirectclipboard:i:0",
        "redirectprinters:i:0",
        "redirectcomports:i:0",
        "redirectsmartcards:i:0",
        "redirectwebauthn:i:0",
        "redirectlocation:i:0",
        "audiocapturemode:i:0",
        "drivestoredirect:s:",
        "devicestoredirect:s:",
        "camerastoredirect:s:",
        "usbdevicestoredirect:s:",
    ];

    public string Name => DeviceJobs.MakeHearthShortcut;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        string made = Path.Combine(installFolder, MadeFile);
        if (File.Exists(made))
            return;
        // A desktop Windows does not name yet, as before he has signed in, is asked for again at the next pass.
        if (desktopFolder.Length == 0 || !Directory.Exists(desktopFolder))
            return;
        string shortcut = Path.Combine(desktopFolder, FileName);
        if (!File.Exists(shortcut))
            await File.WriteAllLinesAsync(shortcut, Lines, cancellationToken);
        await File.WriteAllTextAsync(made, DateTimeOffset.UtcNow.ToString("O"), cancellationToken);
    }
}
