# Build eve as a signed maas.msix with an App Installer file and install it, so the app runs without Visual Studio and updates itself on launch.
# Deploy All runs this too, with -NoInstall -NoPrompt, whenever the build number moves, and eve does on opening, with -Pull as well:
# eve-interface/Deploy/DeployDesktopPackage.cs.
# The installed app still reads appsettings.json, the deploy record and the source from this clone: eve-interface/Deploy/RepositoryFolder.cs.

param(
	# Build and sign only; the package and maas.appinstaller are left in the output folder.
	[switch]$NoInstall,

	# Never make or trust a certificate; stop instead. Deploy All runs inside the packaged app, where either would land in its private copy of the store.
	[switch]$NoPrompt,

	# Move a clean clone off a merged branch to the open one, fast-forward it to its upstream, then build only if that moved the build number past the published one.
	[switch]$Pull,

	# What -Pull follows, the person's choice on Update: latest, the open branch when there is one, or main alone.
	[ValidateSet('latest', 'main')]
	[string]$Track = 'latest',

	# Say the build Update would install, "available <build> on <branch>", and change nothing: no pull, no build.
	[switch]$Check
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'eve-interface\eve-interface.csproj'
$manifestPath = Join-Path $root 'eve-interface\Package.appxmanifest'

# Beside the clone rather than in it or in AppData: a packaged app's writes to AppData land in its own private copy, which App Installer never reads.
$output = Join-Path (Split-Path $root) 'maas-packages'
$build = Join-Path $output 'build'
New-Item -ItemType Directory -Force -Path $output | Out-Null

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'

# git on the path, or the copy Visual Studio carries.
function Find-Git {
	$found = (Get-Command git -ErrorAction SilentlyContinue).Source
	if (-not $found -and (Test-Path $vswhere)) {
		$installation = & $vswhere -nologo -latest -prerelease -property installationPath | Select-Object -First 1
		$bundled = Join-Path "$installation" 'Common7\IDE\CommonExtensions\Microsoft\TeamFoundation\Team Explorer\Git\cmd\git.exe'
		if (Test-Path $bundled) { $found = $bundled }
	}
	$found
}

# The open branch, the dated one cut from main as it is now and not yet merged; an abandoned branch holds neither, so it is never chosen.
# One list from git rather than two calls a branch, since hundreds of old branches made the look outrun its minute.
function Find-OpenBranch($git) {
	& $git -C $root for-each-ref --sort=-refname --contains=origin/main --no-merged=origin/main --format='%(refname:short)' 'refs/remotes/origin/' |
		Where-Object { $_ -match '^origin/\d{12}$' } |
		Select-Object -First 1
}

if ($Check) {
	$ErrorActionPreference = 'Continue'
	$git = Find-Git
	if (-not $git) { Write-Output "git was not found, so no newer build could be looked for."; exit 1 }
	& $git -C $root fetch --quiet --prune origin '+refs/heads/*:refs/remotes/origin/*'
	if ($LASTEXITCODE -ne 0) { Write-Output "git could not fetch, so no newer build could be looked for."; exit 1 }
	$open = Find-OpenBranch $git
	$next = if ($open -and $Track -ne 'main') { $open.Substring('origin/'.Length) } else { 'main' }
	# Offer only what Pull will move to: a clone on a branch neither main nor the open branch contains stays where it is, so its own branch is
	# what it can get, and offering another only loops Update.
	& $git -C $root merge-base --is-ancestor HEAD "origin/$next"
	if ($LASTEXITCODE -ne 0) {
		& $git -C $root merge-base --is-ancestor HEAD origin/main
		if ($LASTEXITCODE -ne 0) { $next = (& $git -C $root rev-parse --abbrev-ref HEAD).Trim() }
	}
	[xml]$offered = & $git -C $root show "origin/${next}:eve-interface/Package.appxmanifest"
	if ($LASTEXITCODE -ne 0) { Write-Output "origin/$next holds no Package.appxmanifest."; exit 1 }
	Write-Output "available $($offered.Package.Identity.Version) on $next"
	exit 0
}

# Only a fast-forward of a clean clone, so nothing of anyone's is ever merged or overwritten; anything else is said and the build goes on from what is there.
if ($Pull) {
	# git writes progress and notes to its error stream, which Windows PowerShell turns into a stopping error when eve reads the output; here a
	# failed git command is read from its exit code instead.
	$ErrorActionPreference = 'Continue'
	$git = Find-Git

	if (-not $git) {
		Write-Host "git was not found, so the clone was not pulled." -ForegroundColor Yellow
	}
	else {
		& $git -C $root fetch --quiet --prune origin '+refs/heads/*:refs/remotes/origin/*'
		if ($LASTEXITCODE -ne 0) {
			Write-Host "git could not fetch, so the clone was not pulled." -ForegroundColor Yellow
		}
		else {
			# A clean clone whose branch has merged, or been carried forward onto a newer open branch, moves to the open branch, or to main when none
			# is open or main is chosen. Main is reached from any clean branch whose commits are all on origin, so nothing is left behind.
			$open = Find-OpenBranch $git
			if ($Track -eq 'main') { & $git -C $root merge-base --is-ancestor HEAD '@{u}' }
			else {
				& $git -C $root merge-base --is-ancestor HEAD origin/main
				if ($LASTEXITCODE -ne 0 -and $open) { & $git -C $root merge-base --is-ancestor HEAD $open }
			}
			if ($LASTEXITCODE -eq 0 -and -not (& $git -C $root status --porcelain)) {
				$current = (& $git -C $root rev-parse --abbrev-ref HEAD).Trim()
				$next = if ($open -and $Track -ne 'main') { $open.Substring('origin/'.Length) } else { 'main' }
				if ($next -ne $current) {
					& $git -C $root checkout --quiet -B $next --track "origin/$next"
					if ($LASTEXITCODE -ne 0) { Write-Host "The clone could not move to $next, so it stays on $current." -ForegroundColor Yellow }
					else { Write-Host "moved the clone from $current to $next" -ForegroundColor Cyan }
				}
			}
			$behind = [int](& $git -C $root rev-list --count 'HEAD..@{u}')
			if ($behind -gt 0) {
				$changed = & $git -C $root status --porcelain
				if ($changed) {
					$named = (($changed | ForEach-Object { $_.Substring(3) }) -join ', ')
					Write-Host "The clone has uncommitted changes ($named), so $behind newer commit(s) were not pulled." -ForegroundColor Yellow
				}
				else {
					& $git -C $root merge --ff-only --quiet '@{u}'
					if ($LASTEXITCODE -ne 0) { Write-Host "The clone could not fast-forward, so it was not pulled." -ForegroundColor Yellow }
					else { Write-Host "pulled $behind commit(s)" -ForegroundColor Cyan }
				}
			}
		}
	}
}

$ErrorActionPreference = 'Stop'

[xml]$manifest = Get-Content $manifestPath
$identity = $manifest.Package.Identity
$publisher = $identity.Publisher
Write-Host "eve $($identity.Version), publisher $publisher" -ForegroundColor Cyan

$appInstaller = Join-Path $output 'maas.appinstaller'
if ($Pull -and (Test-Path (Join-Path $output 'maas.msix')) -and (Test-Path $appInstaller)) {
	[xml]$published = Get-Content $appInstaller
	if ($published.AppInstaller.Version -eq $identity.Version) {
		Write-Host "maas.msix is already build $($identity.Version)" -ForegroundColor Green
		exit 0
	}
}

# The certificate's subject must be the manifest's publisher exactly, or the package will not sign.
$codeSigning = '1.3.6.1.5.5.7.3.3'
$certificate = Get-ChildItem Cert:\CurrentUser\My |
	Where-Object { $_.Subject -eq $publisher -and $_.NotAfter -gt (Get-Date) -and ($_.EnhancedKeyUsageList.ObjectId -contains $codeSigning) } |
	Sort-Object NotAfter -Descending |
	Select-Object -First 1

if (-not $certificate -and $NoPrompt) {
	Write-Host "No signing certificate for $publisher. Run tools\publish-package.ps1 once from PowerShell to make and trust it." -ForegroundColor Red
	exit 1
}

if (-not $certificate) {
	Write-Host "creating a signing certificate for $publisher" -ForegroundColor Cyan
	$certificate = New-SelfSignedCertificate -Type Custom -Subject $publisher -KeyUsage DigitalSignature `
		-FriendlyName 'eve package signing' -CertStoreLocation 'Cert:\CurrentUser\My' -NotAfter (Get-Date).AddYears(5) `
		-TextExtension @("2.5.29.37={text}$codeSigning", '2.5.29.19={text}')
}

# Windows installs a package only when its signer is trusted on this machine; trusting it once needs an administrator, hence the prompt.
$trusted = Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Thumbprint -eq $certificate.Thumbprint
if (-not $trusted -and $NoPrompt) {
	Write-Host "The signing certificate is not trusted on this machine. Run tools\publish-package.ps1 once from PowerShell to trust it." -ForegroundColor Red
	exit 1
}

if (-not $trusted) {
	$certificateFile = Join-Path $output 'eve-signing.cer'
	Export-Certificate -Cert $certificate -FilePath $certificateFile | Out-Null
	Write-Host "trusting the signing certificate on this machine; Windows will ask for permission" -ForegroundColor Yellow
	Start-Process powershell -Verb RunAs -Wait -ArgumentList @(
		'-NoProfile', '-Command',
		"Import-Certificate -FilePath '$certificateFile' -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null")

	if (-not (Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Thumbprint -eq $certificate.Thumbprint)) {
		Write-Host "The certificate is not trusted, so the package could not be installed. Run this again and allow the prompt." -ForegroundColor Red
		exit 1
	}
}

# Packaging needs Visual Studio's MSBuild; dotnet build alone does not produce a signed MSIX.
$msbuild = & $vswhere -nologo -latest -prerelease -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) {
	Write-Host "Visual Studio's MSBuild was not found, so the package cannot be built." -ForegroundColor Red
	exit 1
}

Write-Host "build the package" -ForegroundColor Cyan
if (Test-Path $build) { Remove-Item $build -Recurse -Force }
& $msbuild $project /restore /nologo /verbosity:minimal `
	/p:Configuration=Release /p:Platform=x64 `
	/p:GenerateAppxPackageOnBuild=true /p:AppxBundle=Never /p:UapAppxPackageBuildMode=SideloadOnly /p:AppxSymbolPackageEnabled=false `
	"/p:AppxPackageDir=$build\" `
	/p:AppxPackageSigningEnabled=true "/p:PackageCertificateThumbprint=$($certificate.Thumbprint)"

if ($LASTEXITCODE -ne 0) {
	Write-Host "The package did not build. Nothing was installed." -ForegroundColor Red
	exit $LASTEXITCODE
}

$built = Get-ChildItem $build -Recurse -Filter "*_$($identity.Version)_x64.msix" | Select-Object -First 1
if (-not $built) {
	Write-Host "The build left no $($identity.Version) x64 package under $build." -ForegroundColor Red
	exit 1
}

# One name for every build, so the App Installer file always points at the same place; the versioned build folder goes.
$package = Join-Path $output 'maas.msix'
Copy-Item $built.FullName $package -Force
Remove-Item $build -Recurse -Force

# One App Installer file at a fixed path, rewritten each time to name the newest package, so an installed eve finds it on every launch and updates.
# Updating before eve opens, with Windows' own prompt, so the build that runs is the newest one; left silent, Windows applies it at a later launch.
$appInstallerUri = ([Uri]$appInstaller).AbsoluteUri
$packageUri = ([Uri]$package).AbsoluteUri
@"
<?xml version="1.0" encoding="utf-8"?>
<AppInstaller xmlns="http://schemas.microsoft.com/appx/appinstaller/2018" Version="$($identity.Version)" Uri="$appInstallerUri">
  <MainPackage Name="$($identity.Name)" Publisher="$publisher" Version="$($identity.Version)" ProcessorArchitecture="x64" Uri="$packageUri" />
  <UpdateSettings>
    <OnLaunch HoursBetweenUpdateChecks="0" ShowPrompt="true" UpdateBlocksActivation="true" />
  </UpdateSettings>
</AppInstaller>
"@ | Set-Content -Path $appInstaller -Encoding utf8
Write-Host "packaged build $($identity.Version): $package" -ForegroundColor Green

# Following main, one build and done: main can move faster than builds, and the next look takes the newer one. Following the newest push, a push
# that landed during the build is packaged too, once, so Update does not land behind it. decision-an-update-of-main-packages-one-build
if ($Pull -and $git -and $Track -ne 'main' -and -not $packagedAgain) {
	$ErrorActionPreference = 'Continue'
	& $git -C $root fetch --quiet --prune origin '+refs/heads/*:refs/remotes/origin/*'
	$newer = if ($LASTEXITCODE -eq 0) { [int](& $git -C $root rev-list --count 'HEAD..@{u}') } else { 0 }
	$ErrorActionPreference = 'Stop'
	if ($newer -gt 0) {
		Write-Host "$newer newer commit(s) arrived during the build; packaging the newest" -ForegroundColor Cyan
		$packagedAgain = $true
		& $PSCommandPath @PSBoundParameters
		exit $LASTEXITCODE
	}
}

if ($NoInstall) {
	exit 0
}

# Visual Studio's Run registers the same identity unsigned, and Windows will not install a signed package over it; removing it clears this app's local settings.
$registered = Get-AppxPackage -Name $identity.Name
if ($registered -and $registered.IsDevelopmentMode) {
	Write-Host "removing the copy Visual Studio registered" -ForegroundColor Yellow
	Remove-AppxPackage -Package $registered.PackageFullName
}

Write-Host "install" -ForegroundColor Cyan
Add-AppxPackage -AppInstallerFile $appInstaller
Write-Host "eve $($identity.Version) is installed; open it from Start." -ForegroundColor Green
