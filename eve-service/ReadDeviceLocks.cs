using System.Text.Json;
using System.Text.RegularExpressions;

namespace maas.Service;

// The device's locks read without changing anything, so eve reads a machine's security without a person at its screen; SendReading sends them.
public static class ReadDeviceLocks
{
    // The locks read now, as the status job answers them to eve.
    public static async Task<string> ReadMessageAsync(CancellationToken cancellationToken)
        => Message(Parse(await RunPowerShell.ReadAsync(Script, cancellationToken)));

    // Every reading works without elevation, as the service runs unelevated; one that fails is null and its reason is kept in why, rather than failing the rest.
    // A list is handed over as one text, since PowerShell drops an empty list and a firewall wholly on would read as unknown. The shell answers only in a
    // signed-in session: platform-windows-tells-disk-encryption-only-to-a-signed-in-session
    public const string Script = """
        $ErrorActionPreference = 'Stop'
        $why = @{}
        function Read($name, $block) { try { & $block } catch { $why[$name] = [string]$_.Exception.Message; $null } }
        $locks = [ordered]@{
          bitLocker = Read 'bitLocker' { (New-Object -ComObject Shell.Application).NameSpace($env:SystemDrive + '\').Self.ExtendedProperty('System.Volume.BitLockerProtection') }
          bitLockerAtStart = Read 'bitLocker' { (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\BitLockerStatus').BootStatus }
          secureBoot = Read 'secureBoot' { (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot\State').UEFISecureBootEnabled }
          firewallOff = Read 'firewallOff' { @(Get-NetFirewallProfile | Where-Object { [string]$_.Enabled -eq 'False' } | ForEach-Object { $_.Name }) -join '|' }
          remoteDesktopDenied = Read 'remoteDesktop' { (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server').fDenyTSConnections }
          remoteDesktopScopes = Read 'remoteDesktop' { @(Get-NetFirewallRule -Group '@FirewallAPI.dll,-28752' | Where-Object { $_.Enabled -eq 'True' } | Get-NetFirewallAddressFilter | ForEach-Object { [string]$_.RemoteAddress }) -join '|' }
          administrators = Read 'administrators' { @(Get-LocalGroupMember -SID 'S-1-5-32-544' | ForEach-Object { $_.Name }) -join '|' }
          userAccountControl = Read 'adminPrompt' { (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System').EnableLUA }
          adminPrompt = Read 'adminPrompt' { (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System').ConsentPromptBehaviorAdmin }
          antivirus = Read 'antivirus' { (Get-MpComputerStatus).AntivirusEnabled }
          tamperProtected = Read 'antivirus' { (Get-MpComputerStatus).IsTamperProtected }
          signatureAgeDays = Read 'antivirus' { (Get-MpComputerStatus).AntivirusSignatureAge }
        }
        $locks.why = $why
        $locks | ConvertTo-Json -Compress
        """;

    public sealed record DeviceLocks(
        bool? DiskEncrypted,
        bool DiskReadAtStart,
        bool? SecureBoot,
        IReadOnlyList<string>? FirewallOff,
        bool? RemoteDesktopOpen,
        bool? RemoteDesktopAnyAddress,
        IReadOnlyList<string>? Administrators,
        bool? AdministratorAsked,
        bool? Antivirus,
        bool? TamperProtected,
        int? SignatureAgeDays,
        IReadOnlyDictionary<string, string> Why);

    public static DeviceLocks Parse(string json)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        var root = document.RootElement;
        int? bitLocker = Number(root, "bitLocker");
        // 0 is the shell saying it does not know, so what Windows recorded when it started answers in its place.
        bool shellAnswered = bitLocker is > 0;
        int? denied = Number(root, "remoteDesktopDenied");
        var scopes = Strings(root, "remoteDesktopScopes");
        int? luaEnabled = Number(root, "userAccountControl");
        int? prompt = Number(root, "adminPrompt");
        return new DeviceLocks(
            // Shell's BitLockerProtection: 1 on, 3 encrypting and 5 suspended count as encrypted; 2 off and 4 decrypting do not; anything else is unknown.
            shellAnswered
                ? bitLocker switch { 1 or 3 or 5 => true, 2 or 4 => false, _ => null }
                : Number(root, "bitLockerAtStart") switch { 1 => true, 0 => false, _ => null },
            !shellAnswered,
            Number(root, "secureBoot") is int secure ? secure == 1 : null,
            Strings(root, "firewallOff"),
            denied is int d ? d == 0 : null,
            scopes is null ? null : scopes.Any(scope => scope.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("Any", StringComparer.OrdinalIgnoreCase)),
            Strings(root, "administrators"),
            // Asked means User Account Control is on and does not elevate silently, which ConsentPromptBehaviorAdmin 0 does.
            luaEnabled is null || prompt is null ? null : luaEnabled == 1 && prompt != 0,
            Boolean(root, "antivirus"),
            Boolean(root, "tamperProtected"),
            Number(root, "signatureAgeDays"),
            Reasons(root));
    }

    // By the status standard: one colon, details a list by commas; the gaps first, since they are what a reader acts on, and the
    // administrators counted, not named, since an account's name is personal.
    public static string Message(DeviceLocks locks)
    {
        var gaps = new List<string>();
        var good = new List<string>();
        void Add(bool? ok, string isGood, string isGap, string what, string reading)
        {
            if (ok is null)
                gaps.Add($"{what} unknown because {locks.Why.GetValueOrDefault(reading, "Windows gave no answer")}");
            else if (ok.Value)
                good.Add(isGood);
            else
                gaps.Add(isGap);
        }
        string when = locks.DiskReadAtStart ? " when Windows started" : "";
        Add(locks.DiskEncrypted, $"disk encrypted{when}", $"disk not encrypted{when}", "disk encryption", "bitLocker");
        Add(locks.SecureBoot, "Secure Boot on", "Secure Boot off", "Secure Boot", "secureBoot");
        Add(locks.FirewallOff is null ? null : locks.FirewallOff.Count == 0, "firewall on", $"firewall off for {string.Join(" and ", locks.FirewallOff ?? [])}", "firewall", "firewallOff");
        if (locks.RemoteDesktopOpen == false)
            good.Add("Remote Desktop off");
        else
            Add(locks.RemoteDesktopOpen is null || locks.RemoteDesktopAnyAddress is null ? null : !locks.RemoteDesktopAnyAddress.Value,
                "Remote Desktop local only", "Remote Desktop open to any address", "Remote Desktop's reach", "remoteDesktop");
        Add(locks.AdministratorAsked, "administrator commands asked", "administrator commands not asked", "administrator prompt", "adminPrompt");
        Add(locks.Antivirus is null || locks.TamperProtected is null ? null : locks.Antivirus.Value && locks.TamperProtected.Value,
            "Windows Security on", "Windows Security or tamper protection off", "Windows Security", "antivirus");
        if (locks.SignatureAgeDays is int age && age > 3)
            gaps.Add($"virus definitions {age} days old");
        string administrators = locks.Administrators is null ? $"administrators unknown because {locks.Why.GetValueOrDefault("administrators", "Windows gave no answer")}" : $"administrators {locks.Administrators.Count}";
        return $"Device locks: {string.Join(", ", gaps.Concat(good).Append(administrators))}";
    }

    private static int? Number(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    private static bool? Boolean(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    // The script joins a list by |, which no name or address holds; an empty text is a list read and found empty.
    private static IReadOnlyList<string>? Strings(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Split('|', StringSplitOptions.RemoveEmptyEntries)
            : null;

    // Windows' first sentence alone, without the marks the status standard keeps for its own parts and without a path, which can name a person.
    private static IReadOnlyDictionary<string, string> Reasons(JsonElement root)
    {
        var reasons = new Dictionary<string, string>();
        if (!root.TryGetProperty("why", out var why) || why.ValueKind != JsonValueKind.Object)
            return reasons;
        foreach (var reason in why.EnumerateObject().Where(reason => reason.Value.ValueKind == JsonValueKind.String))
        {
            string said = Regex.Replace(reason.Value.GetString()!, @"[A-Za-z]+:\\[^\s'""]*|[A-Za-z]+\\[^\s'""]*", "a path");
            said = Regex.Replace(Regex.Split(said, @"[.\r\n]")[0], @"[^\w\s'-]", " ");
            said = Regex.Replace(said, @"\s+", " ").Trim();
            if (said.Length > 0)
                reasons[reason.Name] = said.Length <= 80 ? said : said[..80].TrimEnd();
        }
        return reasons;
    }
}
