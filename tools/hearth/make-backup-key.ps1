# Makes the owner's backup key on his own computer: the private key is shown once for his password manager and paper, and never written to a file;
# only the public certificate goes into the untracked settings, where the next Deploy All run by him reads it.
[CmdletBinding()]
param(
	[string]$SettingsFile = (Join-Path $PSScriptRoot '../../appsettings.local.json'),
	# A new key in place of one already named; copies already made still open only with the old one.
	[switch]$Replace
)

$ErrorActionPreference = 'Stop'
$windows = $env:OS -eq 'Windows_NT'
$SettingsFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SettingsFile)

if ($psISE) { throw 'Run this in Windows PowerShell or PowerShell, not the ISE' }
# A transcript would keep the key on disk, and clipboard history would keep it after it is cleared.
if ($windows) {
	foreach ($policy in 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\PowerShell\Transcription', 'HKCU:\SOFTWARE\Policies\Microsoft\Windows\PowerShell\Transcription', 'HKLM:\SOFTWARE\Policies\Microsoft\PowerShellCore\Transcription', 'HKCU:\SOFTWARE\Policies\Microsoft\PowerShellCore\Transcription') {
		if ((Get-ItemProperty $policy -ErrorAction SilentlyContinue).EnableTranscripting -eq 1) { throw 'This computer records PowerShell sessions to files, so no key is made on it' }
	}
	if ((Get-ItemProperty 'HKCU:\SOFTWARE\Microsoft\Clipboard' -ErrorAction SilentlyContinue).EnableClipboardHistory -eq 1) {
		throw 'Turn off Clipboard history first: Settings, System, Clipboard. Then run this again'
	}
}
try { Stop-Transcript | Out-Null; Write-Host 'A transcript was running and is stopped' } catch { }

$settings = New-Object PSObject
if (Test-Path -LiteralPath $SettingsFile) { $settings = [IO.File]::ReadAllText($SettingsFile) | ConvertFrom-Json }
if ($settings.backupCertificate -and -not $Replace) {
	throw "A backup certificate is already named in $SettingsFile. Copies made with it open only with its key; to make a new one anyway, add -Replace"
}

$library = @{ Path = (Join-Path $PSScriptRoot 'RestoreBackup.cs') }
if ($PSVersionTable.PSEdition -ne 'Core') { $library.ReferencedAssemblies = 'System.Core' }
Add-Type @library

$rsa = $null
$pem = $null
$pasted = $null
$shown = $false
$saved = $false
try {
	# Held in memory only: neither of these keeps the key in a Windows key store.
	if ($windows) { $rsa = New-Object System.Security.Cryptography.RSACng 4096 }
	else { $rsa = [Security.Cryptography.RSA]::Create(4096) }

	$request = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest('CN=eve backup', $rsa, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
	$signer = [Security.Cryptography.X509Certificates.X509SignatureGenerator]::CreateForRSA($rsa, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
	$serial = New-Object byte[] 16
	[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($serial)
	$serial[0] = $serial[0] -band 0x7f
	$certificate = $request.Create($request.SubjectName, $signer, [DateTimeOffset]::UtcNow.AddDays(-1), [DateTimeOffset]::UtcNow.AddYears(50), $serial)

	$pem = [maas.Restore.BackupKey]::PrivateKeyPem($rsa.ExportParameters($true))
	$shown = $true
	Write-Host 'This is your private backup key. It is shown this once. Without it the copies cannot be opened.'
	Write-Host 'Select it from the BEGIN line to the END line, copy it, and save it as a note in your password manager.'
	Write-Host ''
	[Console]::WriteLine($pem)

	$answer = Read-Host 'Type print to put it on paper with your printer now, or press Enter if you have another way'
	if ($answer -eq 'print') {
		$printer = if ($windows) { Get-CimInstance Win32_Printer -Filter 'Default=TRUE' }
		if (-not $printer -or $printer.Name -match 'PDF|XPS|OneNote|Fax' -or $printer.PortName -match 'FILE:|PORTPROMPT:|nul:') {
			Write-Host 'The default printer is not a real printer, so nothing is printed; it would leave the key in a file'
		}
		else { $pem | Out-Printer; Write-Host "Sent to $($printer.Name)" }
	}

	# Nothing is named until the saved copy is shown to be the key, so nothing is ever locked to a key nobody kept.
	for ($try = 1; -not $saved; $try++) {
		Write-Host 'Now paste the key back from your password manager, to prove it was saved:'
		$lines = @()
		do {
			$line = [Console]::ReadLine()
			if ($null -eq $line) { throw 'Nothing more was typed, so no certificate is named' }
			$lines += $line
		} until ($line -match '-----END RSA PRIVATE KEY-----')
		$pasted = $lines -join "`n"
		try { $saved = [maas.Restore.BackupKey]::PrivateKeyPem([maas.Restore.BackupKey]::ReadPrivateKey($pasted)) -ceq $pem } catch { $saved = $false }
		if (-not $saved) {
			if ($try -ge 3) { throw 'What was pasted is not the key, three times over, so no certificate is named' }
			Write-Host 'That is not the key shown above. Save it again and paste it again.'
		}
	}
	if ((Read-Host 'Is it on paper too? Type yes') -ne 'yes') { throw 'Not on paper, so no certificate is named. Run this again when the printer or a pen is at hand' }

	$settings | Add-Member -NotePropertyName backupCertificate -NotePropertyValue ([Convert]::ToBase64String($certificate.RawData)) -Force
	$temporary = "$SettingsFile.tmp"
	[IO.File]::WriteAllText($temporary, ($settings | ConvertTo-Json -Depth 32), (New-Object Text.UTF8Encoding($false)))
	Move-Item -LiteralPath $temporary -Destination $SettingsFile -Force
	$thumbprint = $certificate.Thumbprint
}
finally {
	if ($rsa) { $rsa.Dispose() }
	$pem = $null
	$pasted = $null
	$lines = $null
	if ($shown) {
		try { Set-Clipboard -Value ' ' } catch { Write-Host 'The clipboard could not be cleared: copy any other word now' }
		# The screen and what scrolled above it.
		try { Clear-Host; [Console]::Write("$([char]27)[3J") } catch { }
	}
}

Write-Host "The public certificate $thumbprint is in $SettingsFile. No key file was written, and the clipboard is cleared."
Write-Host 'Run Deploy All once so eve has the certificate.'
