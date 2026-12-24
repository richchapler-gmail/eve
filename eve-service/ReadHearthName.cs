using System.Text.Json;
using maas.Data;

namespace maas.Service;

// Why this device does or does not find Hearth by name, read and nothing changed: Remote Desktop fails with one message whether the name is unknown,
// known at an old address or blocked, and each has a different mend. No address is written, only whether Hearth answers there.
public static class ReadHearthName
{
    public static async Task<string> ReadMessageAsync(CancellationToken cancellationToken)
        => Message(await RunPowerShell.ReadAsync(Script.Replace("__HEARTH__", HearthWork.DeviceName, StringComparison.Ordinal), cancellationToken));

    // Each way of asking gives "not found", "answers" or "silent", the last two by whether Remote Desktop's port opens at an address it gave.
    // usual is what Remote Desktop itself asks; the router and the neighbours are asked alone, to tell which of them knows the name.
    public const string Script = """
        $ErrorActionPreference = 'Stop'
        function Read($block) { try { & $block } catch { $null } }
        function Reach($block) {
          $addresses = @(try { & $block } catch { })
          if ($addresses.Count -eq 0) { return 'not found' }
          foreach ($address in $addresses) {
            $ip = [Net.IPAddress]$address
            $client = New-Object Net.Sockets.TcpClient($ip.AddressFamily)
            try { if ($client.ConnectAsync($ip, 3389).Wait(2000)) { return 'answers' } } catch { } finally { $client.Close() }
          }
          'silent'
        }
        function Usual($name) { [Net.Dns]::GetHostAddresses($name) | ForEach-Object { $_.ToString() } }
        $router = Read { [string](Get-NetRoute -DestinationPrefix '0.0.0.0/0' | Sort-Object { $_.RouteMetric + $_.InterfaceMetric } | Select-Object -First 1).NextHop }
        [ordered]@{
          usual = Reach { Usual '__HEARTH__' }
          local = Reach { Usual '__HEARTH__.local' }
          router = Reach { (Resolve-DnsName '__HEARTH__' -Server $router -DnsOnly -QuickTimeout).IPAddress | Where-Object { $_ } }
          neighbours = Reach { (Resolve-DnsName '__HEARTH__' -LlmnrOnly -QuickTimeout).IPAddress | Where-Object { $_ } }
          neighboursAllowed = Read { $policy = Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\DNSClient' -ErrorAction SilentlyContinue; $policy.EnableMulticast -ne 0 -or $null -eq $policy.EnableMulticast }
          localAllowed = Read { $settings = Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\Dnscache\Parameters'; $settings.EnableMDNS -ne 0 -or $null -eq $settings.EnableMDNS }
          network = Read { [string](Get-NetConnectionProfile | Where-Object { $_.IPv4Connectivity -eq 'Internet' } | Select-Object -First 1).NetworkCategory }
        } | ConvertTo-Json -Compress
        """;

    // By the status standard: one colon, details a list by commas; the way Remote Desktop asks first, since it is the one that must work.
    public static string Message(string reading)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(reading) ? "{}" : reading);
        var root = document.RootElement;
        string Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : "unknown";
        string Allowed(string name) => root.TryGetProperty(name, out var value) ? value.ValueKind switch { JsonValueKind.True => "allowed", JsonValueKind.False => "turned off", _ => "unknown" } : "unknown";
        return $"Finding Hearth by name: Hearth {Text("usual")}, Hearth.local {Text("local")}, asked of the router {Text("router")}, asked of the network {Text("neighbours")}, "
            + $"asking the network {Allowed("neighboursAllowed")}, .local names {Allowed("localAllowed")}, network {Text("network").ToLowerInvariant()}";
    }
}
