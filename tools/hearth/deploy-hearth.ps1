# Deploy Hearth: puts back on a fresh Windows 11 Pro machine everything first done to Hearth by hand, as rows that each check, change only what
# differs, and say what they did, so a rebuild after theft or failure is one run and a run against a healthy Hearth changes nothing.
# Run from an elevated Windows PowerShell after Windows' first screens; -Check says what differs and changes nothing. See README.md.

param(
	# Say what each row would change, and change nothing.
	[switch]$Check,

	# Run only these rows, by name, such as Machine,Look.
	[string[]]$Only = @(),

	# Where eve's code is, as owner/name on GitHub; Service installs from its main and follows it. Never written here, since it names a person.
	[string]$Repository = '',

	# eve's web address, beside which is the one door Hearth calls out to.
	[string]$WebInterface = 'https://eveapim.azure-api.net/eve/',

	# eve-deploy.exe, when eve-service is installed, so the run's outcome reaches eve's Logs as an INFO row of Type service.
	[string]$DeployExecutable = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$MachineName = 'Hearth'
$TimeZone = 'Central Standard Time'
$EveFolder = Join-Path $env:ProgramData 'eve\Hearth'
# Windows keeps an accent as ABGR; this is eve's amber, RGB 0xE8A33C. Unsigned, as the registry reads back, or it differs on every run.
$AccentAbgr = [Convert]::ToUInt32('FF3CA3E8', 16)
# eve's own administrator account on Hearth, so the owner's Microsoft account need not stay signed in on it.
$AccountName = 'eve'
$AccountSecret = Join-Path $EveFolder 'eve-account.secret'
# eve-service talks to the internet, so it runs as an account of its own that is not an administrator: a hole in it is not the whole machine.
# `decision-hearth-s-service-runs-as-an-account-of-its-own-that-is-no-administrator`
$ServiceAccountName = 'eve-service'
$ServiceFolder = Join-Path $env:ProgramData 'eve\Service'
$ServiceBuildFolder = Join-Path $env:ProgramData 'eve\ServiceBuild'
$ServiceExecutable = Join-Path $ServiceFolder 'service\eve-service.exe'
$ServiceTaskName = 'eve'
# eve's picture, which comes with each build of eve-service, and what shows a new one, where only administrators can write.
$Picture = Join-Path $ServiceFolder 'service\kitchen-table.jpg'
$PictureFolder = Join-Path $env:ProgramData 'eve\Picture'
$PictureScript = Join-Path $PictureFolder 'show-picture.ps1'
$PictureTaskName = 'eve picture'
$CertificatePath = Join-Path $ServiceFolder 'device-certificate.cer'

# Everything kept on Hearth, and the owner's group over it, which eve-service lets in by this name (ClosedFolder.Administrators).
$StorageFolder = Join-Path $env:SystemDrive 'Hearth'
$StorageName = 'Storage'
$StorageAdministrators = 'Hearth Administrators'
$StorageRule = 'eve-storage'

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

# One status part per row: "Look unchanged", "Look: TaskbarAl 0, AccentColor 4282165224", or under -Check "Look would change: ...".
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
	# Wi-Fi at full power and never turned off: Hearth may have no cable, and it is asked for by others rather than asking.
	$wireless = '19cbb8fa-5279-450e-9fac-8a3d5fedd0c1'
	$saving = '12bbebe6-58d6-4636-95bb-3217ef867c1a'
	$query = powercfg /query SCHEME_CURRENT $wireless $saving 2>$null | Select-String 'Current AC Power Setting Index: (0x[0-9a-f]+)'
	if ($query -and [Convert]::ToInt32($query.Matches[0].Groups[1].Value, 16) -ne 0) {
		if (-not $Check) { powercfg /setacvalueindex SCHEME_CURRENT $wireless $saving 0; powercfg /setactive SCHEME_CURRENT }
		$changes += 'Wi-Fi at full power'
	}
	foreach ($card in @(Get-NetAdapter -Physical | Where-Object { "$($_.PhysicalMediaType)" -like '*802.11*' })) {
		$power = Get-NetAdapterPowerManagement -Name $card.Name -ErrorAction SilentlyContinue
		if ($power -and "$($power.AllowComputerToTurnOffDevice)" -eq 'Enabled') {
			# Without a restart of the card, which would cut off whoever runs this from away; it takes hold at the next one.
			if (-not $Check) { $power.AllowComputerToTurnOffDevice = 'Disabled'; $power | Set-NetAdapterPowerManagement -NoRestart }
			$changes += "$($card.Name) never turned off to save power"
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
	# Widgets and the weather have no setting here: Windows guards both their own and their policy against scripts, and Lean removes their app.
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
	Write-Outcome $outcome
}

# A program run to its end, quiet unless it fails; one that does ends the row with the last it said rather than going on without what it makes.
function Invoke-Program([string]$Program, [string[]]$Arguments) {
	$said = @(& $Program @Arguments)
	if ($LASTEXITCODE -ne 0) { throw "$Program $($Arguments[0]) exited $LASTEXITCODE, $($said | Select-Object -Last 1)" }
}

# main's newest commit whose newest build and test and newest deploy both succeeded, as eve-service's own updates ask (GitHubMain.Verdict).
function Get-PassedCommit {
	$headers = @{ 'User-Agent' = 'deploy-hearth' }
	# GitHub's own runner shares its address with many others and must sign its reads; Hearth's own are few enough not to.
	if ($env:GITHUB_TOKEN) { $headers['Authorization'] = "Bearer $env:GITHUB_TOKEN" }
	$api = "https://api.github.com/repos/$Repository"
	foreach ($commit in @(Invoke-RestMethod -Uri "$api/commits?sha=main&per_page=10" -Headers $headers | ForEach-Object { $_ })) {
		# Each check by name, since main's housekeeping adds runs to a commit until these two would fall off a page of them all.
		$passed = @('build-and-test', 'deploy-eve' | Where-Object {
			$runs = @((Invoke-RestMethod -Uri "$api/commits/$($commit.sha)/check-runs?check_name=$_&per_page=100" -Headers $headers).check_runs)
			$newest = $runs | Sort-Object id -Descending | Select-Object -First 1
			$newest -and $newest.conclusion -eq 'success'
		})
		if ($passed.Count -eq 2) { return $commit.sha }
	}
	throw 'none of the ten newest commits on main has passed its checks, run again later'
}

# A folder emptied and made again for SYSTEM and administrators alone. By cmd, whose rmdir removes a link rather than what it points to, since the
# service's account can write in its own folder and this runs as administrator.
function New-LockedFolder([string]$Path) {
	if (Test-Path $Path) { Invoke-Program 'cmd' @('/c', "rmdir /s /q `"$Path`"") }
	New-Item -ItemType Directory -Path $Path | Out-Null
	Invoke-Program 'icacls' @($Path, '/inheritance:r', '/grant:r', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F', '/Q')
}

# eve-service built from main where only administrators can write, then put in a folder of its own; returns the build.
function Install-ServiceFolder {
	# What Reach just installed is on the machine's path, not yet on this window's.
	$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
	foreach ($program in 'git', 'dotnet') { if (-not (Get-Command $program -ErrorAction SilentlyContinue)) { throw "$program missing, run the row Reach first" } }
	$commit = Get-PassedCommit
	New-LockedFolder $ServiceBuildFolder
	$source = Join-Path $ServiceBuildFolder 'source'
	$built = Join-Path $ServiceBuildFolder 'service'
	Invoke-Program 'git' @('clone', '--quiet', "https://github.com/$Repository.git", $source)
	Invoke-Program 'git' @('-C', $source, 'checkout', '--quiet', '--detach', $commit)
	Invoke-Program 'dotnet' @('publish', (Join-Path $source 'eve-service\eve-service.csproj'), '-c', 'Release', '-o', $built, '--disable-build-servers', '-nologo', '-v', 'quiet')
	# Only where eve's code and door are: no tenant, subscription or eve-deploy, since Hearth holds no Azure sign-in.
	$settings = @{ Eve = @{ Repository = $Repository; WebInterface = $WebInterface } } | ConvertTo-Json
	[IO.File]::WriteAllText((Join-Path $built 'appsettings.json'), $settings)
	$manifest = [IO.File]::ReadAllText((Join-Path $source 'eve-interface\Package.appxmanifest'))
	$build = [regex]::Match($manifest, '<Identity[^>]*\sVersion="([0-9.]+)"').Groups[1].Value
	Get-Process -Name 'eve-service' -ErrorAction SilentlyContinue | Stop-Process -Force
	New-LockedFolder $ServiceFolder
	# Nothing in it is secret, and a check run without administrator rights reads it.
	Invoke-Program 'icacls' @($ServiceFolder, '/grant', '*S-1-5-32-545:(OI)(CI)RX', '/Q')
	Copy-Item $built (Split-Path $ServiceExecutable) -Recurse
	[IO.File]::WriteAllText((Join-Path $ServiceFolder 'installed-commit.txt'), $commit)
	[IO.File]::WriteAllText((Join-Path $ServiceFolder 'installed-build.txt'), $build)
	Invoke-Program 'cmd' @('/c', "rmdir /s /q `"$ServiceBuildFolder`"")
	return $build
}

# Windows starts a task for an account with nobody signed in only if it may log on as a batch job, which administrators may and others may not.
function Grant-BatchLogon([string]$Sid) {
	New-LockedFolder $ServiceBuildFolder
	$rights = Join-Path $ServiceBuildFolder 'rights.inf'
	$database = Join-Path $ServiceBuildFolder 'rights.sdb'
	Invoke-Program 'secedit' @('/export', '/areas', 'USER_RIGHTS', '/cfg', $rights, '/quiet')
	$held = [regex]::Match([IO.File]::ReadAllText($rights), '(?m)^SeBatchLogonRight = (.*?)\s*$').Groups[1].Value
	if ($held -notlike "*$Sid*") {
		$granted = @($held, "*$Sid" | Where-Object { $_ }) -join ','
		[IO.File]::WriteAllText($rights, "[Unicode]`r`nUnicode=yes`r`n[Version]`r`nsignature=`"`$CHICAGO$`"`r`nRevision=1`r`n[Privilege Rights]`r`nSeBatchLogonRight = $granted`r`n", [Text.Encoding]::Unicode)
		Invoke-Program 'secedit' @('/configure', '/db', $database, '/cfg', $rights, '/areas', 'USER_RIGHTS', '/quiet')
	}
	Invoke-Program 'cmd' @('/c', "rmdir /s /q `"$ServiceBuildFolder`"")
}

# The task that starts eve-service with Windows, before anyone signs in, and again within five minutes should it ever stop: a start while it
# runs ends at once. The account's password is made here, given to Task Scheduler alone and kept nowhere, so nobody can sign in as it.
function Register-ServiceTask {
	$bytes = New-Object byte[] 24
	[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
	$plain = [Convert]::ToBase64String($bytes) + 'aA1!'
	$password = ConvertTo-SecureString $plain -AsPlainText -Force
	if (Get-LocalUser -Name $ServiceAccountName -ErrorAction SilentlyContinue) { Set-LocalUser -Name $ServiceAccountName -Password $password }
	else { New-LocalUser -Name $ServiceAccountName -FullName $ServiceAccountName -Description "Runs eve's service, no administrator" -Password $password -PasswordNeverExpires -AccountNeverExpires -UserMayNotChangePassword | Out-Null }
	# It replaces its own program when it updates, so it may change its own folder and nothing else of the machine's.
	$account = (Get-LocalUser -Name $ServiceAccountName).SID.Value
	Invoke-Program 'icacls' @($ServiceFolder, '/grant:r', "*${account}:(OI)(CI)M", '/T', '/Q')
	Grant-BatchLogon $account
	$action = New-ScheduledTaskAction -Execute $ServiceExecutable -WorkingDirectory (Split-Path $ServiceExecutable)
	$triggers = @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date).Date -RepetitionInterval (New-TimeSpan -Minutes 5)))
	$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -StartWhenAvailable
	Register-ScheduledTask -TaskName $ServiceTaskName -Action $action -Trigger $triggers -Settings $settings -User $ServiceAccountName -Password $plain -RunLevel Limited -Force | Out-Null
	$plain = $null
}

# Starts the task and sees the service running, since Task Scheduler answers a start before it has tried it.
function Start-EveService {
	Start-ScheduledTask -TaskName $ServiceTaskName
	$until = (Get-Date).AddSeconds(30)
	while (-not (Get-Process -Name 'eve-service' -ErrorAction SilentlyContinue)) {
		if ((Get-Date) -gt $until) { throw ('eve-service did not start, Task Scheduler says 0x{0:X}' -f (Get-ScheduledTaskInfo -TaskName $ServiceTaskName).LastTaskResult) }
		Start-Sleep -Seconds 1
	}
}

# What the service's last pass said of one job, or nothing before its first pass.
function Get-ServiceFailure([string]$Job) {
	$path = Join-Path $ServiceFolder 'service-state.json'
	if (-not (Test-Path $path)) { return $null }
	try { $failed = @((Get-Content $path -Raw | ConvertFrom-Json).jobs | Where-Object { $_.name -eq $Job -and -not $_.succeeded }) } catch { return $null }
	if ($failed.Count -gt 0) { return $failed[0].detail }
	return $null
}

function Invoke-Service {
	$changes = @()
	$installed = Test-Path $ServiceExecutable
	$task = Get-ScheduledTask -TaskName $ServiceTaskName -ErrorAction SilentlyContinue
	if (-not $installed) {
		if (-not $Check) {
			if ($Repository -notmatch '^[\w.-]+/[\w.-]+$') { throw "say where eve's code is with -Repository owner/name" }
			$changes += "build $(Install-ServiceFolder) installed"
		}
		else { $changes += 'eve-service installed' }
	}
	if (-not $installed -or -not $task) {
		if (-not $Check) { Register-ServiceTask; Start-EveService }
		$changes += "started with Windows as $ServiceAccountName, no administrator"
	}
	elseif (-not (Get-Process -Name 'eve-service' -ErrorAction SilentlyContinue)) {
		if (-not $Check) { Start-EveService }
		$changes += 'started again'
	}
	$waitsForName = [Environment]::MachineName -ne $MachineName
	# The key is made on the service's first pass; a start, a TPM key and a pass take well under two minutes.
	$until = (Get-Date).AddMinutes(2)
	while (-not $Check -and -not $waitsForName -and -not (Test-Path $CertificatePath) -and -not (Get-ServiceFailure 'Make Device Key') -and (Get-Date) -lt $until) { Start-Sleep -Seconds 2 }
	$outcome = Format-Row 'Service' $changes
	if (Test-Path $CertificatePath) {
		Write-Outcome $outcome
		Write-Host ''
		Write-Host "Hearth's key is made. The line below is its public half, safe to copy: on the laptop, put it between the quotes after trustedDeviceCertificate in appsettings.local.json. eve takes it from there within the day, sooner after her next update."
		Write-Host ''
		Write-Host ([Convert]::ToBase64String([IO.File]::ReadAllBytes($CertificatePath)))
		return
	}
	if ($waitsForName) { $outcome += " | No key yet: this machine is not named $MachineName until it restarts, then run this again" }
	elseif ($Check) { $outcome += ' | No key yet' }
	else {
		$reason = Get-ServiceFailure 'Make Device Key'
		if (-not $reason) { $reason = 'eve-service has not said why, run this again in a few minutes' }
		$chip = $null
		try { $chip = Get-Tpm } catch { }
		if (-not $chip -or -not $chip.TpmPresent) { $reason = "Windows sees no security chip, turn on the TPM in the startup menu, $reason" }
		elseif (-not $chip.TpmReady) { $reason = "the security chip is not ready, $reason" }
		Write-Outcome $outcome
		throw "no key made: $reason"
	}
	Write-Outcome $outcome
}

# Hearth's storage opened in File Explorer from the owner's own computer on the home network, his to change. The owner is whoever runs this. The group is not
# Windows' own administrators, whose rights it drops for a local account that comes over the network.
function Invoke-Storage {
	if (-not (Test-Path $StorageFolder)) {
		if ($Check) { Write-Outcome 'Storage would change: shared once eve-service has made it'; return }
		throw 'eve-service has not made it yet, run this again in a few minutes'
	}
	$changes = @()
	if (-not (Get-LocalGroup -Name $StorageAdministrators -ErrorAction SilentlyContinue)) {
		if (-not $Check) { New-LocalGroup -Name $StorageAdministrators -Description 'The owner, over everything Hearth keeps' | Out-Null }
		$changes += "group $StorageAdministrators made"
	}
	$owner = [Security.Principal.WindowsIdentity]::GetCurrent().User
	$members = @(Get-LocalGroupMember -Name $StorageAdministrators -ErrorAction SilentlyContinue | ForEach-Object { "$($_.SID)" })
	if ($members -notcontains "$owner") {
		if (-not $Check) { Add-LocalGroupMember -Name $StorageAdministrators -Member "$owner" }
		$changes += 'owner added'
	}
	$group = Get-LocalGroup -Name $StorageAdministrators -ErrorAction SilentlyContinue
	$rights = (Get-Acl $StorageFolder).GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
	if (-not $group -or -not @($rights | Where-Object { "$($_.IdentityReference)" -eq "$($group.SID)" })) {
		if (-not $Check) { Invoke-Program 'icacls' @($StorageFolder, '/grant', "*$($group.SID):(OI)(CI)F") }
		$changes += 'folder open to it'
	}
	# Hearth was first set up with the share called Shelf, so that name and its rule go.
	if (Get-SmbShare -Name 'Shelf' -ErrorAction SilentlyContinue) {
		if (-not $Check) { Remove-SmbShare -Name 'Shelf' -Force }
		$changes += 'no longer shared as Shelf'
	}
	if (Get-NetFirewallRule -Name 'eve-shelf' -ErrorAction SilentlyContinue) {
		if (-not $Check) { Remove-NetFirewallRule -Name 'eve-shelf' }
		$changes += 'its old firewall rule gone'
	}
	if (-not (Get-SmbShare -Name $StorageName -ErrorAction SilentlyContinue)) {
		if (-not $Check) { New-SmbShare -Name $StorageName -Path $StorageFolder -FullAccess "$env:COMPUTERNAME\$StorageAdministrators" -EncryptData $true -CachingMode None -Description 'What Hearth keeps' | Out-Null }
		$changes += "shared as $StorageName"
	}
	if (-not (Get-NetFirewallRule -Name $StorageRule -ErrorAction SilentlyContinue)) {
		if (-not $Check) { New-NetFirewallRule -Name $StorageRule -DisplayName "Hearth's storage, home network only" -Direction Inbound -Action Allow -Protocol TCP -LocalPort 445 -RemoteAddress LocalSubnet -Profile Any | Out-Null }
		$changes += 'home network only'
	}
	Write-Outcome (Format-Row 'Storage' $changes)
}

# What puts a new picture on the desktop, run as the owner, since Windows keeps its own copy of a desktop picture until that account sets it again.
# It remembers the picture it last showed, so one the owner chooses himself stays until eve draws another.
$ShowPicture = @'
$ErrorActionPreference = 'Stop'
$picture = '{picture}'
# Away for a moment while eve-service puts a new build in; the next hour finds it.
if (-not (Test-Path $picture)) { exit 0 }
$hash = (Get-FileHash $picture -Algorithm SHA256).Hash
$kept = 'HKCU:\Software\eve'
if (-not (Test-Path $kept)) { New-Item -Path $kept -Force | Out-Null }
if ((Get-Item $kept).GetValue('ShownPicture') -eq $hash) { exit 0 }
Add-Type -Namespace Eve -Name Desktop -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern int SystemParametersInfo(int action, int parameter, string value, int flags);'
if ([Eve.Desktop]::SystemParametersInfo(0x14, 0, $picture, 3) -eq 0) { exit 1 }
New-ItemProperty -Path $kept -Name 'ShownPicture' -Value $hash -PropertyType String -Force | Out-Null
'@.Replace('{picture}', $Picture)

# eve's picture on the desktop and the lock screen. The lock screen takes a newer file by itself; the desktop is asked at sign-in and once an hour.
function Invoke-Picture {
	$changes = @()
	if (-not (Test-Path $Picture)) {
		if ($Check) { Write-Outcome 'Picture would change: shown once eve-service has brought it'; return }
		throw 'eve-service has not brought it yet, run this again after its next build'
	}
	$lockScreen = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\PersonalizationCSP'
	$changes += Set-Value $lockScreen 'LockScreenImagePath' $Picture 'String'
	$changes += Set-Value $lockScreen 'LockScreenImageUrl' $Picture 'String'
	$changes += Set-Value $lockScreen 'LockScreenImageStatus' 1
	if (-not (Test-Path $PictureScript) -or [IO.File]::ReadAllText($PictureScript) -ne $ShowPicture) {
		if (-not $Check) {
			New-LockedFolder $PictureFolder
			Invoke-Program 'icacls' @($PictureFolder, '/grant', '*S-1-5-32-545:(OI)(CI)RX', '/Q')
			[IO.File]::WriteAllText($PictureScript, $ShowPicture)
		}
		$changes += 'what shows a new one written'
	}
	# With no window, which would flash over whatever is open every hour.
	$powerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
	$arguments = "--headless `"$powerShell`" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$PictureScript`""
	$task = Get-ScheduledTask -TaskName $PictureTaskName -ErrorAction SilentlyContinue
	if (-not $task -or $task.Actions[0].Arguments -ne $arguments) {
		if (-not $Check) {
			$owner = [Security.Principal.WindowsIdentity]::GetCurrent().Name
			$action = New-ScheduledTaskAction -Execute (Join-Path $env:SystemRoot 'System32\conhost.exe') -Argument $arguments
			$triggers = @((New-ScheduledTaskTrigger -AtLogOn -User $owner), (New-ScheduledTaskTrigger -Once -At (Get-Date).Date -RepetitionInterval (New-TimeSpan -Hours 1)))
			$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 5)
			$principal = New-ScheduledTaskPrincipal -UserId $owner -LogonType Interactive -RunLevel Limited
			Register-ScheduledTask -TaskName $PictureTaskName -Action $action -Trigger $triggers -Settings $settings -Principal $principal -Force | Out-Null
		}
		$changes += 'looked for every hour'
	}
	$kept = Get-Item 'HKCU:\Software\eve' -ErrorAction SilentlyContinue
	if (-not $kept -or $kept.GetValue('ShownPicture') -ne (Get-FileHash $Picture -Algorithm SHA256).Hash) {
		if (-not $Check) { Invoke-Program 'powershell.exe' @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $PictureScript) }
		$changes += 'on the desktop'
	}
	Write-Outcome (Format-Row 'Picture' $changes)
}

$rows = [ordered]@{ Machine = ${function:Invoke-Machine}; Look = ${function:Invoke-Look}; Lean = ${function:Invoke-Lean}; Locks = ${function:Invoke-Locks}; Account = ${function:Invoke-Account}; Reach = ${function:Invoke-Reach}; Service = ${function:Invoke-Service}; Storage = ${function:Invoke-Storage}; Picture = ${function:Invoke-Picture} }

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
