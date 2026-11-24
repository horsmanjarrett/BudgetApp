# Builds the stand-alone app for Windows and Mac into the "dist" folder, ready to copy to a USB stick.
# Each file has .NET, the web pages and SQLite inside it: the person running it needs nothing installed.
#   .\publish.ps1                 all three
#   .\publish.ps1 -Only win-x64   just one (win-x64, osx-arm64, osx-x64)
param([string[]]$Only)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$targets = [ordered]@{
    'win-x64'   = 'BudgetApp-Windows.exe'
    'osx-arm64' = 'BudgetApp-Mac-AppleSilicon'
    'osx-x64'   = 'BudgetApp-Mac-Intel'
}
if ($Only) { foreach ($k in @($targets.Keys)) { if ($k -notin $Only) { $targets.Remove($k) } } }

$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null

foreach ($rid in $targets.Keys) {
    $out = Join-Path $PSScriptRoot "bin\publish\$rid"
    Write-Host "Building $rid..." -ForegroundColor Cyan
    dotnet publish BudgetApp.csproj -c Release -r $rid -o $out
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $rid" }
    $exe = if ($rid -like 'win-*') { 'BudgetApp.exe' } else { 'BudgetApp' }
    Copy-Item (Join-Path $out $exe) (Join-Path $dist $targets[$rid]) -Force
}

Copy-Item (Join-Path $PSScriptRoot 'README-USB.txt') $dist -Force
Write-Host "`nDone. Copy everything in $dist to the USB stick:" -ForegroundColor Green
Get-ChildItem $dist | Format-Table Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize
