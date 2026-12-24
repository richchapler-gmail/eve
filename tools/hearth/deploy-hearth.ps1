# Deploy Hearth: puts back on a fresh Windows 11 Pro machine everything first done to Hearth by hand, as rows that each check, change only what
# differs, and say what they did, so a rebuild after theft or failure is one run and a run against a healthy Hearth changes nothing.
# Run from an elevated Windows PowerShell after Windows' first screens; -Check says what differs and changes nothing. See README.md.

param(
	# Say what each row would change, and change nothing.
	[switch]$Check,

	# Run only these rows, by name, such as Machine,Look.
	[string[]]$Only = @(),

	# eve-deploy.exe, when eve-service is installed, so the run's outcome reaches eve's Logs as an INFO row of Type service.
	[string]$DeployExecutable = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$MachineName = 'Hearth'
$TimeZone = 'Central Standard Time'
$EveFolder = Join-Path $env:ProgramData 'eve\Hearth'
$Wallpaper = Join-Path $EveFolder 'lamp.png'
# Windows keeps an accent as ABGR; this is eve's amber, RGB 0xE8A33C. Unsigned, as the registry reads back, or it differs on every run.
$AccentAbgr = [Convert]::ToUInt32('FF3CA3E8', 16)
# eve's own administrator account on Hearth, so the owner's Microsoft account need not stay signed in on it.
$AccountName = 'eve'
$AccountSecret = Join-Path $EveFolder 'eve-account.secret'

# The 32 apps removed by hand on 2026-12-23; Claude, Edge and WebView2, Terminal, Notepad, Photos, Paint, Snipping Tool, Calculator, the Store
# and OneDrive stay, since Claude needs Edge's engine and the Store updates what stays.
$RemovedApps = @(
	'Microsoft.OutlookForWindows', 'MSTeams', 'Microsoft.Copilot', 'Microsoft.BingNews', 'Microsoft.BingWeather',
	'MicrosoftWindows.Client.WebExperience', 'Microsoft.GamingApp', 'Microsoft.XboxGamingOverlay', 'Microsoft.XboxGameOverlay',
	'Microsoft.XboxIdentityProvider', 'Microsoft.XboxSpeechToTextOverlay', 'Microsoft.MicrosoftSolitaireCollection', 'Clipchamp.Clipchamp',
	'Microsoft.Todos', 'Microsoft.Whiteboard', 'Microsoft.YourPhone', 'MicrosoftWindows.CrossDevice', 'Microsoft.MicrosoftOfficeHub',
	'Microsoft.MicrosoftJournal', 'Microsoft.MicrosoftStickyNotes', 'Microsoft.Windows.DevHome', 'Microsoft.PowerAutomateDesktop',
	'Microsoft.WindowsFeedbackHub', 'Microsoft.GetHelp', 'Microsoft.Messaging', 'Microsoft.OneConnect', 'Microsoft.ZuneMusic',
	'Microsoft.WindowsAlarms', 'Microsoft.WindowsCamera', 'Microsoft.WindowsSoundRecorder', 'MicrosoftCorporationII.MicrosoftFamily',
	'MicrosoftCorporationII.QuickAssist'
)

# What winget installs for eve's own building and for Claude; the owner signs in to Claude himself.
$Installed = @('Anthropic.Claude', 'Git.Git', 'Microsoft.DotNet.SDK.8')

$script:Outcomes = New-Object System.Collections.Generic.List[string]
$script:Refused = New-Object System.Collections.Generic.List[string]

function Write-Outcome([string]$Line) {
	$script:Outcomes.Add($Line)
	Write-Host $line
}

# A registry value set only when it differs; returns its description when it did, or would have under -Check.
function Set-Value([string]$Path, [string]$Name, $Value, [string]$Type = 'DWord') {
	$current = $null
	# A value not there yet reads as nothing, and strict mode refuses a property of nothing, so it is looked for before it is read.
	$held = $null
	if (Test-Path $Path) { $held = Get-ItemProperty -Path $Path -Name $Name -ErrorAction SilentlyContinue }
	if ($held) { $current = $held.$Name }
	if ($null -ne $current -and "$current" -eq "$Value") { return $null }
	if (-not $Check) {
		# Windows guards some of its settings against scripts; one refused is named and fails its row, and the rest are still set.
		try {
			if (-not (Test-Path $Path)) { New-Item -Path $Path -Force | Out-Null }
			New-ItemProperty -Path $Path -Name $Name -Value $Value -PropertyType $Type -Force | Out-Null
		}
		catch { $script:Refused.Add("$Name, $($_.Exception.Message)"); return $null }
	}
	return "$Name $Value"
}

# One status part per row: "Look unchanged", "Look: TaskbarAl 0, lamp drawn", or under -Check "Look would change: ...".
function Format-Row([string]$Row, [object[]]$Changes) {
	$made = @($Changes | Where-Object { $_ })
	if ($made.Count -eq 0) { return "$Row unchanged" }
	if ($Check) { return "$Row would change: " + ($made -join ', ') }
	return "${Row}: " + ($made -join ', ')
}

function Invoke-Machine {
	$changes = @()
	if ($env:COMPUTERNAME -ne $MachineName) {
		if (-not $Check) { Rename-Computer -NewName $MachineName -Force | Out-Null }
		$changes += "name $MachineName after a restart"
	}
	if ((Get-TimeZone).Id -ne $TimeZone) {
		if (-not $Check) { Set-TimeZone -Id $TimeZone }
		$changes += 'time zone Central'
	}
	$timeService = Get-Service w32time
	if ($timeService.StartType -ne 'Automatic' -or $timeService.Status -ne 'Running') {
		if (-not $Check) { Set-Service w32time -StartupType Automatic; Start-Service w32time; w32tm /resync /force | Out-Null }
		$changes += 'clock sync on'
	}
	# Never sleep or hibernate on power: Hearth is reached from away and has no one to wake it.
	foreach ($setting in 'standby-timeout-ac', 'hibernate-timeout-ac') {
		$name = @{ 'standby-timeout-ac' = 'STANDBYIDLE'; 'hibernate-timeout-ac' = 'HIBERNATEIDLE' }[$setting]
		$query = powercfg /query SCHEME_CURRENT SUB_SLEEP $name | Select-String 'Current AC Power Setting Index: (0x[0-9a-f]+)'
		if (-not $query -or [Convert]::ToInt32($query.Matches[0].Groups[1].Value, 16) -ne 0) {
			if (-not $Check) { powercfg /change $setting 0 }
			$changes += "$setting never"
		}
	}
	# Active hours 6 AM to midnight, so updates restart Hearth only between midnight and 6 AM.
	$update = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate'
	$changes += Set-Value $update 'SetActiveHours' 1
	$changes += Set-Value $update 'ActiveHoursStart' 6
	$changes += Set-Value $update 'ActiveHoursEnd' 0
	# Privacy choices off: no advertising id, no tailored experiences, no activity history, required diagnostics only.
	$changes += Set-Value 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo' 'DisabledByGroupPolicy' 1
	$changes += Set-Value 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableTailoredExperiencesWithDiagnosticData' 1
	$changes += Set-Value 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableWindowsConsumerFeatures' 1
	$changes += Set-Value 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' 'PublishUserActivities' 0
	$changes += Set-Value 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection' 'AllowTelemetry' 1
	Write-Outcome (Format-Row 'Machine' $changes)
}

function Invoke-Look {
	$changes = @()
	if (-not (Test-Path $Wallpaper)) {
		if (-not $Check) {
			New-Item -ItemType Directory -Path $EveFolder -Force | Out-Null
			& (Join-Path $PSScriptRoot 'draw-lamp.ps1') -Path $Wallpaper
		}
		$changes += 'lamp drawn'
	}
	$personalize = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
	$changes += Set-Value $personalize 'AppsUseLightTheme' 0
	$changes += Set-Value $personalize 'SystemUsesLightTheme' 0
	$changes += Set-Value $personalize 'ColorPrevalence' 0
	$changes += Set-Value 'HKCU:\Software\Microsoft\Windows\DWM' 'AccentColor' $AccentAbgr
	$changes += Set-Value 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent' 'AccentColorMenu' $AccentAbgr
	$advanced = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
	$changes += Set-Value $advanced 'TaskbarAl' 0
	$changes += Set-Value $advanced 'ShowTaskViewButton' 0
	$changes += Set-Value 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Search' 'SearchboxTaskbarMode' 0
	# Widgets and the weather on the taskbar are off by policy, since their own setting is guarded against scripts.
	$changes += Set-Value 'HKLM:\SOFTWARE\Policies\Microsoft\Dsh' 'AllowNewsAndInterests' 0
	$changes += Set-Value 'HKCU:\Control Panel\Desktop' 'WallPaper' $Wallpaper 'String'
	$lockScreen = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\PersonalizationCSP'
	$changes += Set-Value $lockScreen 'LockScreenImagePath' $Wallpaper 'String'
	$changes += Set-Value $lockScreen 'LockScreenImageUrl' $Wallpaper 'String'
	$changes += Set-Value $lockScreen 'LockScreenImageStatus' 1
	if (-not $Check -and @($changes | Where-Object { $_ }).Count -gt 0) {
		Add-Type -Namespace Eve -Name Desktop -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int SystemParametersInfo(int action, int parameter, string value, int flags);'
		[Eve.Desktop]::SystemParametersInfo(0x14, 0, $Wallpaper, 3) | Out-Null
	}
	Write-Outcome (Format-Row 'Look' $changes)
}

function Invoke-Lean {
	$changes = @()
	$kept = @()
	$everyProvisioned = @(Get-AppxProvisionedPackage -Online)
	foreach ($app in $RemovedApps) {
		$installed = @(Get-AppxPackage -AllUsers -Name $app -ErrorAction SilentlyContinue)
		# Provisioned packages are what a new account receives; removing them keeps every later account lean too.
		$provisioned = @($everyProvisioned | Where-Object { $_.DisplayName -eq $app })
		if ($installed.Count -eq 0 -and $provisioned.Count -eq 0) { continue }
		if (-not $Check) {
			# Provisioned first, since removing an app for every account takes its provisioned package with it, and removing that again fails.
			$reason = ''
			foreach ($package in $provisioned) { try { Remove-AppxProvisionedPackage -Online -PackageName $package.PackageName | Out-Null } catch { $reason = $_.Exception.Message.Trim() } }
			foreach ($package in $installed) { try { Remove-AppxPackage -Package $package.PackageFullName -AllUsers } catch { $reason = $_.Exception.Message.Trim() } }
			if (@(Get-AppxPackage -AllUsers -Name $app -ErrorAction SilentlyContinue).Count -gt 0) { $kept += "$app $reason".Trim(); continue }
		}
		$changes += $app
	}
	$outcome = Format-Row 'Lean' $changes
	if ($kept.Count -gt 0) { $outcome += ' | Still installed: ' + ($kept -join ', ') }
	Write-Outcome $outcome
}

function Invoke-Locks {
	$changes = @()
	$changes += Set-Value 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server' 'fDenyTSConnections' 0
	$changes += Set-Value 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp' 'UserAuthentication' 1
	# Remote Desktop answers the home network alone; Claude, Edge and Remote Desktop stay as the way back in.
	foreach ($rule in @(Get-NetFirewallRule -Group '@FirewallAPI.dll,-28752')) {
		$scope = [string]($rule | Get-NetFirewallAddressFilter).RemoteAddress
		if ($rule.Enabled -ne 'True' -or $scope -ne 'LocalSubnet') {
			if (-not $Check) { $rule | Set-NetFirewallRule -Enabled True -RemoteAddress LocalSubnet }
			$changes += "$($rule.DisplayName) home network only"
		}
	}
	foreach ($firewall in @(Get-NetFirewallProfile | Where-Object { -not $_.Enabled })) {
		if (-not $Check) { Set-NetFirewallProfile -Name $firewall.Name -Enabled True }
		$changes += "firewall $($firewall.Name) on"
	}
	# Windows asks before administrator commands, on the secure desktop.
	$system = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
	$changes += Set-Value $system 'EnableLUA' 1
	$changes += Set-Value $system 'ConsentPromptBehaviorAdmin' 5
	$changes += Set-Value $system 'PromptOnSecureDesktop' 1
	$outcome = Format-Row 'Locks' $changes
	# Disk encryption and Secure Boot are read, never turned on here: the recovery key goes to the owner's Microsoft account through the
	# wizard, and Secure Boot is a firmware setting, before which encryption must be suspended or Hearth stops at start for the key.
	$volume = Get-BitLockerVolume -MountPoint $env:SystemDrive -ErrorAction SilentlyContinue
	if (-not $volume -or $volume.ProtectionStatus -ne 'On') { $outcome += ' | Disk not encrypted: turn on BitLocker, key saved to the Microsoft account' }
	$secureBoot = $false
	try { $secureBoot = Confirm-SecureBootUEFI } catch { }
	if (-not $secureBoot) { $outcome += ' | Secure Boot off: a firmware setting, BitLocker suspended first' }
	Write-Outcome $outcome
}

function Invoke-Account {
	$changes = @()
	$account = Get-LocalUser -Name $AccountName -ErrorAction SilentlyContinue
	if (-not $account) {
		if (-not $Check) {
			# A password no person ever sees: 32 random characters, kept only as a machine-bound DPAPI blob that SYSTEM and administrators may read.
			$bytes = New-Object byte[] 24
			[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
			$plain = [Convert]::ToBase64String($bytes)
			$account = New-LocalUser -Name $AccountName -FullName $AccountName -Description "eve's own account on Hearth" -Password (ConvertTo-SecureString $plain -AsPlainText -Force) -PasswordNeverExpires -AccountNeverExpires
			Add-Type -AssemblyName System.Security
			New-Item -ItemType Directory -Path $EveFolder -Force | Out-Null
			$sealed = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($plain), $null, 'LocalMachine')
			[IO.File]::WriteAllBytes($AccountSecret, $sealed)
			$plain = $null
			icacls $AccountSecret /inheritance:r /grant:r '*S-1-5-18:F' '*S-1-5-32-544:F' | Out-Null
		}
		$changes += "account $AccountName made"
	}
	elseif (-not $account.Enabled) {
		if (-not $Check) { Enable-LocalUser -Name $AccountName }
		$changes += "account $AccountName enabled"
	}
	# Administrators by its well-known SID, since the group's name is translated on a Windows set up in another language.
	$administrators = Get-LocalGroup -SID 'S-1-5-32-544'
	# Get-LocalGroupMember throws on a group holding a deleted account's SID, so membership is then judged by the add itself.
	$isMember = $false
	try { $isMember = $account -and @(Get-LocalGroupMember -Group $administrators | Where-Object { $_.SID -eq $account.SID }).Count -gt 0 } catch { }
	if (-not $isMember) {
		$added = $true
		if (-not $Check) {
			try { Add-LocalGroupMember -Group $administrators -Member $AccountName }
			catch [Microsoft.PowerShell.Commands.MemberExistsException] { $added = $false }
		}
		if ($added) { $changes += "$AccountName an administrator" }
	}
	$outcome = Format-Row 'Account' $changes
	if ($account -and -not (Test-Path $AccountSecret)) { $outcome += " | $AccountName's password not kept on Hearth: made by hand, so eve cannot sign in as it" }
	Write-Outcome $outcome
}

function Invoke-Reach {
	$changes = @()
	$winget = Get-Command winget -ErrorAction SilentlyContinue
	if (-not $winget) {
		Write-Outcome 'Reach: winget missing, update App Installer from the Store and run again'
		return
	}
	$missing = @()
	foreach ($package in $Installed) {
		winget list --id $package --exact --accept-source-agreements | Out-Null
		if ($LASTEXITCODE -eq 0) { continue }
		if (-not $Check) { winget install --id $package --exact --silent --accept-package-agreements --accept-source-agreements | Out-Null }
		if (-not $Check -and $LASTEXITCODE -ne 0) { $missing += $package; continue }
		$changes += $package
	}
	$outcome = Format-Row 'Reach' $changes
	if ($missing.Count -gt 0) { $outcome += ' | Not installed: ' + ($missing -join ', ') + ', run again' }
	# eve-service's scheduled task is named eve. Nothing here installs it on Hearth yet: that is Eve Remote's piece.
	if (-not (Get-ScheduledTask -TaskName 'eve' -ErrorAction SilentlyContinue)) { $outcome += ' | eve-service not installed: eve cannot reach this machine yet' }
	Write-Outcome $outcome
}

$rows = [ordered]@{ Machine = ${function:Invoke-Machine}; Look = ${function:Invoke-Look}; Lean = ${function:Invoke-Lean}; Locks = ${function:Invoke-Locks}; Account = ${function:Invoke-Account}; Reach = ${function:Invoke-Reach} }

$elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $elevated -and -not $Check) { throw 'Deploy Hearth changes the machine, so it runs from Windows PowerShell opened as administrator, or with -Check' }

$failed = 0
foreach ($name in $rows.Keys) {
	if ($Only.Count -gt 0 -and $Only -notcontains $name) { continue }
	$script:Refused.Clear()
	try { & $rows[$name] }
	catch { $failed++; Write-Outcome "$name failed: $($_.Exception.Message)" }
	if ($script:Refused.Count -gt 0) { $failed++; Write-Outcome "$name refused by Windows: $($script:Refused -join ', ')" }
}

if ($DeployExecutable -and (Test-Path $DeployExecutable)) {
	$mode = 'Deploy Hearth'
	if ($Check) { $mode = 'Deploy Hearth Check' }
	& $DeployExecutable service-info ("$mode | " + ($script:Outcomes -join ' | ')) | Out-Null
}
if ($failed -gt 0) { exit 1 }
