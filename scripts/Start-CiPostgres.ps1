<#
.SYNOPSIS
	Starts a throwaway PostgreSQL on a CI runner and exports its connection string for Bassia.
.DESCRIPTION
	Local monorepos (`bassia init`) and clones keep their state and trees in a local PostgreSQL. A hosted runner has the
	server binaries (Windows, Linux) or can install them (macOS: Homebrew on Apple silicon, a pinned prebuilt build on
	Intel, which Homebrew no longer builds bottles for) but no running server. This initialises a data
	folder under RUNNER_TEMP with trust authentication, starts it on a free port, and appends BASSIA_POSTGRES and
	BASSIA_TEST_POSTGRES to GITHUB_ENV, so later steps of the job see them.
#>
[CmdletBinding()]
param([int] $Port = 54329)

$ErrorActionPreference = 'Stop'
$exe = { param($name) if ($IsWindows) { "$name.exe" } else { $name } }

# A folder is a server install only with initdb, pg_ctl and postgres together (Homebrew's libpq has the first two, no server).
function Test-Bin([string] $dir) { (@('initdb', 'pg_ctl', 'postgres') | Where-Object { -not (Test-Path (Join-Path $dir (& $exe $_))) }).Count -eq 0 }

function Find-Bin {
	$onPath = Get-Command (& $exe 'pg_ctl') -ErrorAction SilentlyContinue
	if ($onPath -and (Test-Bin (Split-Path $onPath.Source))) { return Split-Path $onPath.Source }
	$roots = if ($IsWindows) { @('C:\Program Files\PostgreSQL') } elseif ($IsMacOS) { @('/opt/homebrew/opt', '/usr/local/opt') } else { @('/usr/lib/postgresql') }
	foreach ($root in $roots) {
		if (-not (Test-Path $root)) { continue }
		$candidate = Get-ChildItem $root -Directory | Sort-Object Name -Descending |
			ForEach-Object { Join-Path $_.FullName 'bin' } | Where-Object { Test-Bin $_ } | Select-Object -First 1
		if ($candidate) { return $candidate }
	}
	return $null
}

# Prebuilt, relocatable PostgreSQL 16 for Intel macOS (zonky's embedded-postgres binaries on Maven Central), pinned by
# SHA-256. Homebrew no longer builds bottles for Intel macOS, so `brew install` compiles PostgreSQL and its dependencies
# from source - longer than the job's time limit.
$IntelMacVersion = '16.16.0'
$IntelMacSha256 = '551a49cfc9997905b271bc49e06e5e55f2874e1606d8ff88993700520addab30'

function Install-IntelMacBin {
	$root = Join-Path ($env:RUNNER_TEMP ?? [IO.Path]::GetTempPath()) "postgresql-$IntelMacVersion"
	$bin = Join-Path $root 'bin'
	if (Test-Bin $bin) { return $bin }
	$name = "embedded-postgres-binaries-darwin-amd64-$IntelMacVersion.jar"
	$jar = Join-Path ([IO.Path]::GetTempPath()) $name
	Invoke-WebRequest "https://repo1.maven.org/maven2/io/zonky/test/postgres/embedded-postgres-binaries-darwin-amd64/$IntelMacVersion/$name" -OutFile $jar -MaximumRetryCount 3
	$sha = (Get-FileHash $jar -Algorithm SHA256).Hash.ToLowerInvariant()
	if ($sha -ne $IntelMacSha256) { throw "$name has SHA-256 $sha, not the pinned $IntelMacSha256." }
	New-Item -ItemType Directory -Force $root | Out-Null
	# The jar is a zip holding one .txz with bin/, lib/ and share/.
	[IO.Compression.ZipFile]::ExtractToDirectory($jar, $root, $true)
	tar -xJf (Join-Path $root 'postgres-darwin-x86_64.txz') -C $root
	if ($LASTEXITCODE -ne 0) { throw "Could not unpack the PostgreSQL archive in $name." }
	if (-not (Test-Bin $bin)) { throw "$name holds no initdb, pg_ctl and postgres." }
	return $bin
}

$bin = Find-Bin
if (-not $bin -and $IsMacOS -and [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'X64') {
	$bin = Install-IntelMacBin
}
elseif (-not $bin -and $IsMacOS) {
	brew install postgresql@16
	if ($LASTEXITCODE -ne 0) { throw 'brew install postgresql@16 failed' }
	$bin = Find-Bin
}
if (-not $bin) { throw 'No PostgreSQL server binaries (initdb, pg_ctl) found on this runner.' }

$data = Join-Path ($env:RUNNER_TEMP ?? [IO.Path]::GetTempPath()) 'bassia-ci-pg'
$log = "$data.log"
if (Test-Path $data) { Remove-Item $data -Recurse -Force }
& (Join-Path $bin (& $exe 'initdb')) -D $data -U postgres -A trust -E UTF8 --locale=C | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'initdb failed' }
& (Join-Path $bin (& $exe 'pg_ctl')) -D $data -l $log -o "-p $Port -c max_connections=500 -c listen_addresses=127.0.0.1 -c unix_socket_directories=" -w -t 60 start
if ($LASTEXITCODE -ne 0) { Get-Content $log -ErrorAction SilentlyContinue; throw 'pg_ctl start failed' }

$connection = "Host=127.0.0.1;Port=$Port;Username=postgres;Database=postgres"
Write-Host "PostgreSQL is up: $connection"
if ($env:GITHUB_ENV) {
	"BASSIA_POSTGRES=$connection" | Out-File -Append -Encoding utf8 $env:GITHUB_ENV
	"BASSIA_TEST_POSTGRES=$connection" | Out-File -Append -Encoding utf8 $env:GITHUB_ENV
}
