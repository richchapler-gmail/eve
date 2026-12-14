# Run the tests. Each project is built on its own first, because a file the link set misses compiles in eve-tests and fails only in its own project.
# eve-documentation/DECISIONS.md#decision-each-project-builds-on-its-own-before-the-tests
# eve-interface needs -p:Platform=x64: WinUI cannot infer a platform from AnyCPU.

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$projects = @(
	@{ Name = 'eve-interface'; Path = 'eve-interface\eve-interface.csproj'; Args = @('-p:Platform=x64') },
	@{ Name = 'eve-functions';     Path = 'eve-functions\eve-functions.csproj';         Args = @() },
	@{ Name = 'eve-deploy';        Path = 'eve-deploy\eve-deploy.csproj';               Args = @() },
	@{ Name = 'eve-gateway';       Path = 'eve-gateway\eve-gateway.csproj';             Args = @() }
)

$buildWatch = [Diagnostics.Stopwatch]::StartNew()

foreach ($project in $projects) {
	$path = Join-Path $root $project.Path
	Write-Host "build $($project.Name)" -ForegroundColor Cyan

	& dotnet build $path --nologo -v quiet -c Debug @($project.Args)

	if ($LASTEXITCODE -ne 0) {
		Write-Host "$($project.Name) does not compile. Nothing is tested until it does." -ForegroundColor Red
		exit $LASTEXITCODE
	}
}

Write-Host "build eve-tests" -ForegroundColor Cyan
& dotnet build (Join-Path $root 'eve-tests\eve-tests.csproj') --nologo -v quiet -c Debug

if ($LASTEXITCODE -ne 0) {
	Write-Host "eve-tests does not compile. Nothing is tested until it does." -ForegroundColor Red
	exit $LASTEXITCODE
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
