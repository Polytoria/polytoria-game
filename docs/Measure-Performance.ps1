#Requires -Version 7.3
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.

# Compare two built projects using identical fixtures. See performance.md for setup.
[CmdletBinding()]
param(
	[Parameter(Mandatory)] [string] $Godot,
	[Parameter(Mandatory)] [string] $BaselineProject,
	[string] $Project = (Join-Path $PSScriptRoot '../Polytoria'),
	[ValidateSet('all', 'cpu', 'render')] [string] $Suite = 'all',
	[ValidateRange(1, 99)] [int] $Rounds = 9,
	[string] $OutputDirectory = (Join-Path $PSScriptRoot "../temp/perf/$(Get-Date -Format 'yyyyMMdd-HHmmss')")
)

$ErrorActionPreference = 'Stop'
$Godot = (Get-Command $Godot -CommandType Application).Source
$roots = @{
	baseline = (Resolve-Path -LiteralPath $BaselineProject).Path
	optimized = (Resolve-Path -LiteralPath $Project).Path
}
if ($roots.baseline -eq $roots.optimized) { throw 'Specify two different Godot project directories.' }
foreach ($fixture in Get-ChildItem (Join-Path $roots.optimized 'scripts/datamodeltest') -Filter '*.cs') {
	$original = Join-Path $roots.baseline "scripts/datamodeltest/$($fixture.Name)"
	if ((Get-FileHash $original).Hash -ne (Get-FileHash $fixture.FullName).Hash) {
		throw "Benchmark code differs in $($fixture.Name). Copy the fixture and rebuild both projects."
	}
}
$directory = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$culture = [System.Globalization.CultureInfo]::InvariantCulture

function Invoke-PerformanceRun([string] $Mode, [int] $Pair, [string] $Build) {
	$path = Join-Path $directory "$Mode-$Pair-$Build"
	$arguments = @('--path', $roots[$Build], '--log-file', "$path.godot.log", '-rmswignore')
	if ($Mode -eq 'render') {
		$arguments += @('--windowed', '--resolution', '640x360', '--position', '60,60',
			'--audio-driver', 'Dummy', '--disable-vsync', '-dmtest', '-benchmark', 'render')
	} else {
		$arguments += @('--headless', '-dmtest', '-benchmark')
	}
	Write-Host "$Mode $Pair/$Rounds $Build"
	& $Godot @arguments > "$path.txt" 2>&1
	$lines = Get-Content -LiteralPath "$path.txt"
	if ($LASTEXITCODE -ne 0 -or $lines -match '^(ERROR:|SCRIPT ERROR:)' -or $lines -notcontains 'Benchmarks completed') {
		throw "Benchmark failed. See $path.txt"
	}

	$results = [ordered]@{}
	foreach ($line in $lines -match '^BENCH ') {
		if ($line -notmatch '^BENCH (\S+) (\d+) (\d+\.\d+) (\d+)$') { throw "Invalid sample $line" }
		$results.Add($Matches[1], @{
			iterations = [int] $Matches[2]
			time = [double]::Parse($Matches[3], $culture)
			bytes = [long] $Matches[4]
		})
	}
	if (!$results.Count) { throw "No samples in $path.txt" }
	# Fail on mismatched fixtures, data, engine or video drivers even if both exits were successful.
	$checks = $lines -match '^(Godot Engine |D3D12 |OpenGL API |Vulkan |Video adapter:|Model bytes |Interpolation SHA256 |Binding matches |Recolored viewport samples )'
	return @{ samples = $results; fingerprint = ($checks + @($results.Keys)) -join '|' }
}

function Get-SampleMedian([double[]] $Values) {
	[Array]::Sort($Values)
	$middle = $Values.Length -shr 1
	if ($Values.Length % 2 -eq 1) { return $Values[$middle] }
	return ($Values[$middle - 1] + $Values[$middle]) / 2
}

$previousTiering = $env:DOTNET_TieredCompilation
try {
	$env:DOTNET_TieredCompilation = '0'
	$modes = if ($Suite -eq 'all') { 'cpu', 'render' } else { $Suite }
	$rows = foreach ($mode in $modes) {
		$expected = $null
		foreach ($pair in 1..$Rounds) {
			$order = if ($pair % 2) { 'baseline', 'optimized' } else { 'optimized', 'baseline' }
			$measurements = @{}
			foreach ($build in $order) {
				$run = Invoke-PerformanceRun $mode $pair $build
				if ($null -eq $expected) { $expected = $run.fingerprint }
				if ($run.fingerprint -cne $expected) { throw "Mismatched benchmark output in $mode $pair $build" }
				$measurements[$build] = $run.samples
			}
			foreach ($name in $measurements.baseline.Keys) {
				$a = $measurements.baseline[$name]
				$b = $measurements.optimized[$name]
				if ($a.iterations -ne $b.iterations) { throw "Iteration count changed for $name" }
				[pscustomobject]@{
					case = $name
					pair = $pair
					iterations = $a.iterations
					baseline_ms = $a.time.ToString('F4', $culture)
					optimized_ms = $b.time.ToString('F4', $culture)
					baseline_bytes = $a.bytes
					optimized_bytes = $b.bytes
				}
			}
		}
	}
} finally {
	$env:DOTNET_TieredCompilation = $previousTiering
}

$rows | Export-Csv (Join-Path $directory 'samples.csv') -UseQuotes AsNeeded
$summary = foreach ($group in $rows | Group-Object case) {
	$before = Get-SampleMedian $group.Group.baseline_ms
	$after = Get-SampleMedian $group.Group.optimized_ms
	[pscustomobject]@{
		case = $group.Name
		baseline_ms = $before.ToString('0.0000#', $culture)
		optimized_ms = $after.ToString('0.0000#', $culture)
		speedup = if ($after -gt 0) { ($before / $after).ToString('F2', $culture) }
		baseline_bytes = (Get-SampleMedian $group.Group.baseline_bytes).ToString($culture)
		optimized_bytes = (Get-SampleMedian $group.Group.optimized_bytes).ToString($culture)
	}
}
$summary | Export-Csv (Join-Path $directory 'summary.csv') -UseQuotes AsNeeded
Write-Host "Results in $directory"
$summary | Format-Table -AutoSize
