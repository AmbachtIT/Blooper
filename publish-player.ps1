# Publishes Blooper Player with the analyzer next to it, self-contained (the .NET runtime is
# included), into one folder that runs on a Windows PC with nothing installed. The first song
# dropped on the player installs the rest (ffmpeg, Python, the analysis packages and models)
# into %USERPROFILE%\.blooper.
#
#   .\publish-player.ps1 [-Out dist\BlooperPlayer]
param([string]$Out = "dist\BlooperPlayer")

$ErrorActionPreference = "Stop"
$common = @("-c", "Release", "-r", "win-x64", "--self-contained", "-p:PublishReadyToRun=false", "-o", $Out)
dotnet publish src\Blooper.Player @common
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# the analyzer as its own self-contained exe in the same folder (the player's reference copies a
# framework-dependent build of it, which would need the .NET runtime installed)
dotnet publish src\Blooper.Cli @common
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Published to $Out"
