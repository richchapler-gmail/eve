# Run the tests. Each project is built on its own first, because a file the link set misses compiles in eve-tests and fails only in its own project.
# decision-each-project-builds-on-its-own-before-the-tests
# eve-interface needs -p:Platform=x64: WinUI cannot infer a platform from AnyCPU.

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

# Folders names every folder whose source the project compiles, its own and the ones it links; eve-tests is always built, since the tests run from it,
# and builds eve-deploy, which it references, so eve-deploy is not a build of its own here.
$projects = @(
	@{ Name = 'eve-interface'; Path = 'eve-interface\eve-interface.csproj'; Args = @('-p:Platform=x64'); Folders = @('eve-interface') },
	@{ Name = 'eve-functions';     Path = 'eve-functions\eve-functions.csproj';         Args = @(); Folders = @('eve-functions', 'eve-interface') },
	@{ Name = 'eve-service';       Path = 'eve-service\eve-service.csproj';             Args = @(); Folders = @('eve-service', 'eve-interface') },
	@{ Name = 'eve-tests';         Path = 'eve-tests\eve-tests.csproj';                 Args = @(); Folders = @() }
)

# Given EVE_BUILD_SINCE, a commit whose builds all passed, a project none of whose folders changed since is not built again; a change outside the
# project folders, or a commit git cannot read, builds everything. decision-a-branch-builds-only-what-changed-since-mains-last-green-build
if ($env:EVE_BUILD_SINCE) {
	$changed = @(git -C $root diff --name-only $env:EVE_BUILD_SINCE HEAD 2>$null)

	if ($LASTEXITCODE -eq 0) {
		$changed = @($changed | Where-Object { $_ -and -not $_.StartsWith('eve-documentation/') -and -not $_.EndsWith('.md') })

		# Every round bumps the build number in the manifest, which alone compiles nothing differently.
		$manifest = 'eve-interface/Package.appxmanifest'
		$manifestLines = @(git -C $root diff -U0 $env:EVE_BUILD_SINCE HEAD -- $manifest | Where-Object { $_ -match '^[+-](?![+-])' })

		if (@($manifestLines | Where-Object { $_ -notmatch '^[+-]\s*Version="[\d.]+"\s*/?>?\s*$' }).Count -eq 0) {
			$changed = @($changed | Where-Object { $_ -ne $manifest })
		}
		$projectFolders = $projects | ForEach-Object { $_.Name }
		$outside = @($changed | Where-Object { $projectFolders -notcontains $_.Split('/')[0] })

		if ($outside.Count -eq 0) {
			$projects = @($projects | Where-Object {
				$folders = $_.Folders
				$_.Name -eq 'eve-tests' -or @($changed | Where-Object { $folders -contains $_.Split('/')[0] }).Count -gt 0
			})
		}
	}

	Write-Host "changed since $($env:EVE_BUILD_SINCE): building $(($projects | ForEach-Object { $_.Name }) -join ', ')" -ForegroundColor Cyan
}

# A half-finished merge is named in a second, before a build stumbles on its marks and blames something else. tools/check-merge-markers.sh is the
# same look for a cloud worker; Windows may have no bash.
$marked = @(git -C $root grep -nE '^(<<<<<<<|>>>>>>>) ')
if ($LASTEXITCODE -gt 1) {
	Write-Host 'merge markers not checked: git grep failed' -ForegroundColor Yellow
} elseif ($marked.Count -gt 0) {
	$marked | ForEach-Object { Write-Host $_ -ForegroundColor Red }
	Write-Host 'A merge is half finished: settle the lines named above and remove the marks. Nothing is built until they are gone.' -ForegroundColor Red
	exit 1
}

# A commit whose words tell GitHub to start nothing would reach main with no build and no deploy, so a branch that holds one fails here, inside the check
# main requires; beside it, a red look held no merge. tools/check-skip-marks.sh is the same look for a cloud worker.
# decision-a-merge-nothing-deploys-is-started-by-the-line
$words = @(git -C $root log --format=%B origin/main..HEAD)
if ($LASTEXITCODE -ne 0) {
	Write-Host 'skip marks not checked: git log failed' -ForegroundColor Yellow
} else {
	$skipping = @($words | Where-Object { $_ -match '\[(skip ci|ci skip|no ci|skip actions|actions skip)\]|^skip-checks:\s*true' })
	if ($skipping.Count -gt 0) {
		$skipping | ForEach-Object { Write-Host $_ -ForegroundColor Red }
		Write-Host 'These words would keep GitHub from putting the change live once merged: cut a new branch with clean ones.' -ForegroundColor Red
		exit 1
	}
}

# A type eve-deploy needs from a file eve-linked-source.props does not link is found in a second, before any build, and by workers with no .NET.
# decision-a-missed-link-is-caught-without-dotnet
# Windows' Store alias answers to python without being Python, so a candidate counts only once it runs.
$python = @('python', 'python3') | Where-Object {
	(Get-Command $_ -ErrorAction SilentlyContinue) -and $(try { & $_ -c 'import sys' 2>$null; $LASTEXITCODE -eq 0 } catch { $false })
} | Select-Object -First 1

if ($python) {
	& $python (Join-Path $root 'tools\check-linked-source.py') $root
	if ($LASTEXITCODE -ne 0) {
		Write-Host 'eve-deploy will not compile: add the files named above to eve-linked-source.props. Nothing is built until it does.' -ForegroundColor Red
		exit 1
	}
} else {
	Write-Host 'linked source not checked: no Python found' -ForegroundColor Yellow
}

$buildWatch = [Diagnostics.Stopwatch]::StartNew()

# The projects build at the same time, each in its own process, since none references another listed here; eve-tests references eve-deploy,
# which no other job builds. Each output is printed whole when its build ends, so two builds' lines never interleave.
$jobs = foreach ($project in $projects) {
	Write-Host "build $($project.Name)" -ForegroundColor Cyan

	Start-Job -Name $project.Name -ArgumentList (Join-Path $root $project.Path), $project.Args -ScriptBlock {
		param($path, $buildArgs)
		$watch = [Diagnostics.Stopwatch]::StartNew()
		$log = Join-Path ([IO.Path]::GetTempPath()) ("eve-build-{0}.log" -f [IO.Path]::GetFileNameWithoutExtension($path))
		$output = & dotnet build $path --nologo -v quiet -c Debug "-flp:PerformanceSummary;Verbosity=quiet;LogFile=$log" @($buildArgs) 2>&1 | Out-String
		$exitCode = $LASTEXITCODE

		# The five slowest targets of the build, from MSBuild's own summary, so the next cut is chosen from a measurement rather than a guess.
		$slowest = ''
		if (Test-Path $log) {
			$section = ''
			$targets = foreach ($line in Get-Content $log) {
				if ($line -match '^\s*(Target|Task|Project Evaluation|Project) Performance Summary') { $section = $Matches[1]; continue }
				if ($section -eq 'Target' -and $line -match '^\s*(\d+) ms\s+(\S+)\s+(\d+) calls') { [pscustomobject]@{ Ms = [int]$Matches[1]; Name = $Matches[2] } }
			}
			$slowest = (@($targets | Sort-Object Ms -Descending | Select-Object -First 5) | ForEach-Object { "{0} {1:N1}s" -f $_.Name, ($_.Ms / 1000) }) -join ', '
		}
		[pscustomobject]@{ ExitCode = $exitCode; Output = $output; Seconds = $watch.Elapsed.TotalSeconds; Slowest = $slowest }
	}
}

$failed = @()

foreach ($job in $jobs) {
	$result = Receive-Job -Job $job -Wait -AutoRemoveJob

	if ($result -and $result.Output -and $result.Output.Trim()) { Write-Host $result.Output.TrimEnd() }

	if (-not $result -or $result.ExitCode -ne 0) {
		$failed += $job.Name
		Write-Host "$($job.Name) does not compile" -ForegroundColor Red
	}
	else {
		Write-Host ("{0} built: elapsed {1:N1}s" -f $job.Name, $result.Seconds) -ForegroundColor Green
		if ($result.Slowest) { Write-Host "$($job.Name) slowest targets: $($result.Slowest)" }
	}
}

if ($failed.Count -gt 0) {
	Write-Host "$($failed -join ', ') does not compile. Nothing is tested until it does." -ForegroundColor Red
	exit 1
}

$buildWatch.Stop()
Write-Host ("builds: {0:N1}s" -f $buildWatch.Elapsed.TotalSeconds) -ForegroundColor Green

$testWatch = [Diagnostics.Stopwatch]::StartNew()

# THE ANALYZE GROUP IS NOT PART OF THIS. It spends nothing, but it needs the live Data Explorer database,
# and a suite that needs a cloud cannot be run on every change.
# Only added when the caller has not brought a filter of their own, so `.\test.ps1 --filter ...` still means
# exactly what it says.
$testArgs = @($args)

if (-not ($testArgs -contains '--filter')) {
	$testArgs += @('--filter', 'Category!=analyze')
}

& dotnet test (Join-Path $root 'eve-tests\eve-tests.csproj') -c Debug --no-build @testArgs

$testExit = $LASTEXITCODE

$testWatch.Stop()

Write-Host ("tests: {0:N1}s" -f $testWatch.Elapsed.TotalSeconds) -ForegroundColor Green
Write-Host ("total: {0:N1}s" -f ($buildWatch.Elapsed.TotalSeconds + $testWatch.Elapsed.TotalSeconds)) -ForegroundColor Green

exit $testExit
