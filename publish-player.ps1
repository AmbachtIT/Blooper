# Publishes Blooper Player as one file, dist\BlooperPlayer.exe, with the analyzer and the .NET
# runtime in it: it runs on a Windows PC with nothing installed. The first song dropped on the
# player installs the rest (ffmpeg, Python, the analysis packages and models) into
# %USERPROFILE%\.blooper.
#
#   .\publish-player.ps1 [-Out dist] [-Version 1.0.0]
param([string]$Out = "dist", [string]$Version = "1.0.0")

$ErrorActionPreference = "Stop"
dotnet publish src\Blooper.Player -c Release -r win-x64 --self-contained "-p:Version=$Version" -p:DebugType=none -o $Out
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Published $(Join-Path $Out 'BlooperPlayer.exe')"
