# Opens a copy of Hearth's Backup folder with the owner's private key: the list's signature first, then each file unlocked and checked against it,
# stopping at the first mismatch. What it unlocks is deleted when it ends, also when it fails, unless -KeepOutput is given.
[CmdletBinding()]
param(
	[Parameter(Mandatory)][string]$BackupFolder,
	# The public signing key you saved yourself, never signing-key.pem from the backup folder.
	[Parameter(Mandatory)][string]$SigningKeyFile,
	# A folder that is not there yet.
	[Parameter(Mandatory)][string]$OutputFolder,
	# A copy of the private key in a file, which is deleted at the end; left out, you are asked to paste it.
	[string]$PrivateKeyFile,
	# yyyy-MM-dd; left out, the newest night.
	[string]$Night,
	[switch]$KeepOutput
)

$ErrorActionPreference = 'Stop'
$windows = $env:OS -eq 'Windows_NT'
function Full($path) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path) }

$rsa = $null
$pem = $null
$pasted = $false
$failed = $null
try {
	$BackupFolder = Full $BackupFolder
	$SigningKeyFile = Full $SigningKeyFile
	$OutputFolder = Full $OutputFolder
	if ($PrivateKeyFile) { $PrivateKeyFile = Full $PrivateKeyFile }
	if ($SigningKeyFile.StartsWith($BackupFolder.TrimEnd('/', '\') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
		throw 'The signing key must be the one you saved yourself, not a file from the backup folder'
	}
	try { Stop-Transcript | Out-Null; Write-Host 'A transcript was running and is stopped' } catch { }

	# Windows PowerShell 5.1's compiler does not know the file's pragma numbers, and Add-Type takes that warning as an error.
	$library = @{ Path = (Join-Path $PSScriptRoot 'RestoreBackup.cs'); IgnoreWarnings = $true }
	if ($PSVersionTable.PSEdition -ne 'Core') { $library.ReferencedAssemblies = 'System.Core' }
	Add-Type @library

	if ($PrivateKeyFile) { $pem = [IO.File]::ReadAllText($PrivateKeyFile) }
	else {
		Write-Host 'Paste your private backup key, from its BEGIN line to its END line:'
		$lines = @()
		do {
			$line = [Console]::ReadLine()
			if ($null -eq $line) { throw 'No whole key was pasted' }
			$lines += $line
		} until ($line -match '-----END RSA PRIVATE KEY-----')
		$pasted = $true
		$pem = $lines -join "`n"
		$lines = $null
		try { Clear-Host; [Console]::Write("$([char]27)[3J") } catch { }
	}
	if ($windows) { $rsa = New-Object System.Security.Cryptography.RSACng }
	else { $rsa = [Security.Cryptography.RSA]::Create() }
	$rsa.ImportParameters([maas.Restore.BackupKey]::ReadPrivateKey($pem))

	$say = [Action[string]] { param($line) Write-Host $line }
	[void][maas.Restore.RestoreBackup]::Run($BackupFolder, $rsa, [IO.File]::ReadAllText($SigningKeyFile), $OutputFolder, $Night, $KeepOutput.IsPresent, $say)
}
catch {
	$reason = $_.Exception
	while ($reason.InnerException) { $reason = $reason.InnerException }
	$failed = $reason.Message
}
finally {
	if ($rsa) { $rsa.Dispose() }
	$pem = $null
	if ($PrivateKeyFile -and (Test-Path -LiteralPath $PrivateKeyFile)) {
		Remove-Item -LiteralPath $PrivateKeyFile -Force
		Write-Host "The key file $PrivateKeyFile is deleted"
	}
	if ($pasted) {
		try { Set-Clipboard -Value ' ' } catch { Write-Host 'The clipboard could not be cleared: copy any other word now' }
	}
}

if ($failed) {
	Write-Host "RESTORE STOPPED: $failed"
	exit 1
}
