# Runs on Windows in both repositories. The Kotlin workflow checks out this
# repository at a reviewed commit and builds the peer CLI from that checkout.
param(
    [Parameter(Mandatory)][string]$KotlinZip,
    [string]$DotnetCli,
    [string]$Simulator
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$work = Join-Path ([IO.Path]::GetTempPath()) ("mc-compare-" + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
if (!$Simulator) {
    $archive = Join-Path $work 'simulator.zip'
    $uri = 'https://github.com/plcmanjp/melsec-mc-simulator/releases/download/v1.1.0/MelsecSimulator-1.1.0-win-x64.zip'
    Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $archive
    if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne '14c94ab9774e43e7df38e12dc79a45efe9e5cc1a40e13a0d3d4e2cd97b9d8d7f') {
        throw 'Unexpected simulator package digest'
    }
    Expand-Archive -LiteralPath $archive -DestinationPath "$work/simulator"
    $Simulator = "$work/simulator/vplc.exe"
}
if (!$DotnetCli) {
    dotnet publish "$PSScriptRoot/../src/Cli" -c Release -p:UseAppHost=false -o "$work/dotnet"
    if ($LASTEXITCODE) { throw 'Peer CLI build failed' }
    $DotnetCli = "$work/dotnet/melsec-cli.dll"
}
Expand-Archive -LiteralPath $KotlinZip -DestinationPath "$work/kotlin"
$kotlin = Join-Path "$work/kotlin" ([IO.Path]::GetFileNameWithoutExtension($KotlinZip))
if (!(Test-Path -LiteralPath "$kotlin/lib") -or !(Test-Path -LiteralPath $DotnetCli)) {
    throw 'Expected the extracted Kotlin and .NET CLI distributions'
}
$result = python -B "$PSScriptRoot/compare_clients.py" $Simulator $kotlin $DotnetCli
if ($LASTEXITCODE) { throw 'MC CLI comparison failed' }
$report = $result | ConvertFrom-Json
if (!$report.ok -or $report.checks -ne 32 -or $report.results.Count -ne 32 -or
    $report.reads -ne 64 -or $report.writeRequests -ne 0) {
    throw 'Incomplete MC CLI comparison'
}
$summary = 'MC JSON CLI comparison passed. 32 matching request and response pairs, 64 reads, 0 writes. TCP and UDP, 3E and 4E, Binary and ASCII.'
Write-Output $summary
if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $summary -Encoding UTF8 }
