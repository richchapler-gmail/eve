# Run the tests. Each project is built on its own first, because a file the link set misses compiles in eve-tests and fails only in its own project.
# eve-documentation/DECISIONS.md#decision-each-project-builds-on-its-own-before-the-tests
# eve-interface needs -p:Platform=x64: WinUI cannot infer a platform from AnyCPU.

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$projects = @(
	@{ Name = 'eve-interface'; Path = 'eve-interface\eve-interface.csproj'; Args = @('-p:Platform=x64') },
	@{ Name = 'eve-functions';     Path = 'eve-functions\eve-functions.csproj';         Args = @() },
	@{ Name = 'eve-deploy';        Path = 'eve-deploy\eve-deploy.csproj';               Args = @() },
	@{ Name = 'eve-service';       Path = 'eve-service\eve-service.csproj';             Args = @() },
	@{ Name = 'eve-tests';         Path = 'eve-tests\eve-tests.csproj';                 Args = @() }
)

$buildWatch = [Diagnostics.Stopwatch]::StartNew()

# All five build at the same time, each in its own process, since none references another; eve-tests links the source rather than
# referencing a project. Each output is printed whole when its build ends, so two builds' lines never interleave.
$jobs = foreach ($project in $projects) {
	Write-Host "build $($project.Name)" -ForegroundColor Cyan

	Start-Job -Name $project.Name -ArgumentList (Join-Path $root $project.Path), $project.Args -ScriptBlock {
		param($path, $buildArgs)
		$watch = [Diagnostics.Stopwatch]::StartNew()
		$output = & dotnet build $path --nologo -v quiet -c Debug @($buildArgs) 2>&1 | Out-String
		[pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output; Seconds = $watch.Elapsed.TotalSeconds }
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
