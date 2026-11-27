# Builds the Android app and puts it where the budget app on this PC offers it for download
# (Settings → Phones and other devices → Download the Android app).
#
# The APK is signed with this PC's Android debug key, so keep building on this PC: Android only installs
# an update over the existing app when it's signed with the same key.

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot

dotnet publish "$here\BudgetPhone.csproj" -f net9.0-android -c Release
if ($LASTEXITCODE -ne 0) { throw "The Android build failed." }

$apk = Get-ChildItem "$here\bin\Release\net9.0-android\publish" -Filter '*-Signed.apk' | Select-Object -First 1
if (-not $apk) { throw "Couldn't find the signed APK in bin\Release\net9.0-android\publish." }

$downloads = Join-Path (Split-Path $here) 'BudgetApp\Downloads'
New-Item -ItemType Directory -Force $downloads | Out-Null
Copy-Item $apk.FullName (Join-Path $downloads 'Budget.apk') -Force
Write-Host "Done: $([math]::Round($apk.Length / 1MB, 1)) MB, ready on the PC app's Settings page."
