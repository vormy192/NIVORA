<#
  NIVORA — build the app and the animated sakura installer.

  Output: Installer\dist\NIVORA-Setup-<version>.exe  (single file, no prerequisites)

  Usage:
    powershell -ExecutionPolicy Bypass -File Installer\build.ps1   (из папки Nivora) [-Version 1.0.0] [-Dotnet path\to\dotnet.exe]
#>
param(
  [string]$Version = "1.0.0",
  [string]$Dotnet = ""
)

$ErrorActionPreference = "Stop"
$root      = Split-Path -Parent $PSScriptRoot
$installer = $PSScriptRoot
$work      = Join-Path $installer "obj\build"
$payload   = Join-Path $work "payload"
$dist      = Join-Path $installer "dist"
$setupProj = Join-Path $installer "NivoraSetup\NivoraSetup.csproj"
$appProj   = Join-Path $root "Nivora.App\Nivora.App.csproj"

if (-not $Dotnet) {
  $local = Join-Path (Split-Path -Parent $root) ".dotnet\dotnet.exe"
  $Dotnet = if (Test-Path $local) { $local } else { "dotnet" }
}
if ($Dotnet -like "*\.dotnet\dotnet.exe") { $env:DOTNET_ROOT = Split-Path -Parent $Dotnet }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"

function Step($text) { Write-Host "`n[*] $text" -ForegroundColor Magenta }
function Run($exe, [string[]]$argList) {
  & $exe @argList
  if ($LASTEXITCODE -ne 0) { throw "Command failed ($LASTEXITCODE): $exe $($argList -join ' ')" }
}

Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $payload, $dist | Out-Null

Step "1/4  Публикация NIVORA (win-x64, self-contained, ReadyToRun)"
Run $Dotnet @("publish", $appProj, "-c", "Release", "-r", "win-x64", "--self-contained", "true",
  "-p:PublishReadyToRun=true", "-p:DebugType=none",
  "-p:Version=$Version", "-o", $payload)

Step "2/4  Сборка деинсталлятора"
$uninstOut = Join-Path $work "uninstaller"
Run $Dotnet @("build", $setupProj, "-c", "Release", "--no-incremental", "-p:EmbedPayload=false",
  "-p:Version=$Version", "-o", $uninstOut)
Copy-Item (Join-Path $uninstOut "NivoraSetup.exe") (Join-Path $payload "Uninstall NIVORA.exe") -Force

Step "3/4  Упаковка файлов"
$zip = Join-Path $work "payload.zip"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($payload, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
"{0:N1} MB -> {1:N1} MB" -f ((Get-ChildItem $payload -Recurse -File | Measure-Object Length -Sum).Sum / 1MB), ((Get-Item $zip).Length / 1MB) | Write-Host

Step "4/4  Сборка установщика"
$setupOut = Join-Path $work "setup"
Run $Dotnet @("build", $setupProj, "-c", "Release", "--no-incremental", "-p:EmbedPayload=true",
  "-p:PayloadPath=$zip", "-p:Version=$Version", "-o", $setupOut)
$final = Join-Path $dist "NIVORA-Setup-$Version.exe"
Copy-Item (Join-Path $setupOut "NivoraSetup.exe") $final -Force

Write-Host "`n[OK] Готово: $final ($('{0:N1}' -f ((Get-Item $final).Length / 1MB)) MB)" -ForegroundColor Green
