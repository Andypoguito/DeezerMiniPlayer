$ErrorActionPreference = "Stop"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"

$rootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$appProj = Join-Path $rootDir "DeezerMiniPlayer.csproj"
$setupDir = Join-Path $rootDir "Installer\DeezerMiniPlayer.Setup"
$setupProj = Join-Path $setupDir "DeezerMiniPlayer.Setup.csproj"
$publishAppDir = Join-Path $rootDir "artifacts\publish-app"
$publishUninstDir = Join-Path $rootDir "artifacts\publish-uninstaller"
$payloadZip = Join-Path $setupDir "payload.zip"
$distDir = Join-Path $rootDir "dist"

Write-Host "1/4 Publication de DeezerMiniPlayer..."
if (Test-Path $publishAppDir) { Remove-Item $publishAppDir -Recurse -Force }
dotnet publish $appProj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $publishAppDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "2/4 Generation de Uninstall.exe..."
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
if (Test-Path $publishUninstDir) { Remove-Item $publishUninstDir -Recurse -Force }
dotnet publish $setupProj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -p:AssemblyName=Uninstall -o $publishUninstDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Copy-Item (Join-Path $publishUninstDir "Uninstall.exe") (Join-Path $publishAppDir "Uninstall.exe") -Force

Write-Host "3/4 Creation de l'archive payload.zip..."
Compress-Archive -Path (Join-Path $publishAppDir "*") -DestinationPath $payloadZip -CompressionLevel Optimal -Force

Write-Host "4/4 Generation de DeezerMiniPlayer-Setup.exe..."
if (Test-Path $distDir) { Remove-Item $distDir -Recurse -Force }
New-Item -ItemType Directory -Path $distDir | Out-Null
dotnet publish $setupProj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $distDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Nettoyage des fichiers temporaires de packaging
Remove-Item $payloadZip -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $rootDir "artifacts") -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Termine ! Installeur genere dans : $(Join-Path $distDir 'DeezerMiniPlayer-Setup.exe')"
