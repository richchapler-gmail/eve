using System.Diagnostics;
using System.Text.Json;

namespace maas.Service;

// The device's locks read without changing anything and sent to eve's Logs, Type service, so eve reads a machine's security through read_logs
// without a person at its screen; sent when they change and once a day, since an unchanged reading is not news.
public sealed class ReadDeviceLocks(string deployExecutable, string tenantId, string subscriptionId, Func<DateTimeOffset> now) : IServiceJob
{
    private string? _lastMessage;
    private DateTimeOffset? _lastSent;

    public string Name => DeviceJobs.ReadDeviceLocks;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        string message = Message(Parse(await ReadAsync(cancellationToken)));
        if (!IsDue(_lastMessage, message, _lastSent, now()))
            return;
        var finished = await RunDeploy.RunAsync(deployExecutable, tenantId, subscriptionId, ["service-info", message], cancellationToken);
        if (finished.ExitCode != 0)
            throw new InvalidOperationException($"eve-deploy service-info exited {finished.ExitCode}: {DeployPersonRows.Reason(finished.Error) ?? DeployPersonRows.Reason(finished.Output)}");
        _lastMessage = message;
        _lastSent = now();
    }

    // The locks read now, as the status job answers them to eve.
    public static async Task<string> ReadMessageAsync(CancellationToken cancellationToken)
        => Message(Parse(await ReadAsync(cancellationToken)));

    public static bool IsDue(string? lastMessage, string message, DateTimeOffset? lastSent, DateTimeOffset now)
        => lastMessage != message || lastSent is null || now - lastSent.Value >= TimeSpan.FromDays(1);

    // Every reading works without elevation, as the service runs unelevated; one that fails is null, read as unknown, rather than failing the rest.
    public const string Script = """
        $ErrorActionPreference = 'Stop'
        function Read($block) { try { & $block } catch { $null } }
        [ordered]@{
          bitLocker = Read { (New-Object -ComObject Shell.Application).NameSpace($env:SystemDrive + '\').Self.ExtendedProperty('System.Volume.BitLockerProtection') }
          secureBoot = Read { (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot\State').UEFISecureBootEnabled }
          firewallOff = Read { @(Get-NetFirewallProfile | Where-Object { -not $_.Enabled } | ForEach-Object { $_.Name }) }
          remoteDesktopDenied = Read { (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server').fDenyTSConnections }
          remoteDesktopScopes = Read { @(Get-NetFirewallRule -Group '@FirewallAPI.dll,-28752' | Where-Object { $_.Enabled -eq 'True' } | Get-NetFirewallAddressFilter | ForEach-Object { [string]$_.RemoteAddress }) }
          administrators = Read { @(Get-LocalGroupMember -SID 'S-1-5-32-544' | ForEach-Object { $_.Name }) }
          userAccountControl = Read { (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System').EnableLUA }
          adminPrompt = Read { (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System').ConsentPromptBehaviorAdmin }
          antivirus = Read { (Get-MpComputerStatus).AntivirusEnabled }
          tamperProtected = Read { (Get-MpComputerStatus).IsTamperProtected }
          signatureAgeDays = Read { (Get-MpComputerStatus).AntivirusSignatureAge }
        } | ConvertTo-Json -Compress
        """;

    private static async Task<string> ReadAsync(CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", Script])
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("powershell.exe could not be started.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return await output;
    }

    public sealed record DeviceLocks(
        bool? DiskEncrypted,
        bool? SecureBoot,
        IReadOnlyList<string>? FirewallOff,
        bool? RemoteDesktopOpen,
        bool? RemoteDesktopAnyAddress,
        IReadOnlyList<string>? Administrators,
        bool? AdministratorAsked,
        bool? Antivirus,
        bool? TamperProtected,
        int? SignatureAgeDays);

    public static DeviceLocks Parse(string json)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        var root = document.RootElement;
        int? bitLocker = Number(root, "bitLocker");
        int? denied = Number(root, "remoteDesktopDenied");
        var scopes = Strings(root, "remoteDesktopScopes");
        int? luaEnabled = Number(root, "userAccountControl");
        int? prompt = Number(root, "adminPrompt");
        return new DeviceLocks(
            // Shell's BitLockerProtection: 1 on, 3 encrypting and 5 suspended count as encrypted; 2 off; anything else is unknown.
            bitLocker switch { 1 or 3 or 5 => true, 2 => false, _ => null },
            Number(root, "secureBoot") is int secure ? secure == 1 : null,
            Strings(root, "firewallOff"),
            denied is int d ? d == 0 : null,
            scopes is null ? null : scopes.Any(scope => scope.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("Any", StringComparer.OrdinalIgnoreCase)),
            Strings(root, "administrators"),
            // Asked means User Account Control is on and does not elevate silently, which ConsentPromptBehaviorAdmin 0 does.
            luaEnabled is null || prompt is null ? null : luaEnabled == 1 && prompt != 0,
            Boolean(root, "antivirus"),
            Boolean(root, "tamperProtected"),
            Number(root, "signatureAgeDays"));
    }

    // By the status standard: one colon, details a list by commas; the gaps first, since they are what a reader acts on, and the
    // administrators counted, not named, since an account's name is personal.
    public static string Message(DeviceLocks locks)
    {
        var gaps = new List<string>();
        var good = new List<string>();
        void Add(bool? ok, string isGood, string isGap, string what)
        {
            if (ok is null)
                gaps.Add($"{what} unknown");
            else if (ok.Value)
                good.Add(isGood);
            else
                gaps.Add(isGap);
        }
        Add(locks.DiskEncrypted, "disk encrypted", "disk not encrypted", "disk encryption");
        Add(locks.SecureBoot, "Secure Boot on", "Secure Boot off", "Secure Boot");
        Add(locks.FirewallOff is null ? null : locks.FirewallOff.Count == 0, "firewall on", $"firewall off for {string.Join(" and ", locks.FirewallOff ?? [])}", "firewall");
        if (locks.RemoteDesktopOpen == false)
            good.Add("Remote Desktop off");
        else
            Add(locks.RemoteDesktopOpen is null || locks.RemoteDesktopAnyAddress is null ? null : !locks.RemoteDesktopAnyAddress.Value,
                "Remote Desktop local only", "Remote Desktop open to any address", "Remote Desktop's reach");
        Add(locks.AdministratorAsked, "administrator commands asked", "administrator commands not asked", "administrator prompt");
        Add(locks.Antivirus is null || locks.TamperProtected is null ? null : locks.Antivirus.Value && locks.TamperProtected.Value,
            "Windows Security on", "Windows Security or tamper protection off", "Windows Security");
        if (locks.SignatureAgeDays is int age && age > 3)
            gaps.Add($"virus definitions {age} days old");
        string administrators = locks.Administrators is null ? "administrators unknown" : $"administrators {locks.Administrators.Count}";
        return $"Device locks: {string.Join(", ", gaps.Concat(good).Append(administrators))}";
    }

    private static int? Number(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    private static bool? Boolean(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    // PowerShell writes a one-element array as the element itself, so a lone string is read as a list of one.
    private static IReadOnlyList<string>? Strings(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.Array => value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToList(),
            JsonValueKind.String => [value.GetString()!],
            _ => null,
        };
    }
}
