# Builds the installer, dist\BlooperSetup.exe: publishes the player as one file (publish-player.ps1) and packs
# it with Inno Setup (installer\blooper.iss). Inno Setup need not be installed: a fixed version is downloaded
# once, as a NuGet package, into obj\innosetup.
#
#   .\publish-installer.ps1 [-Out dist] [-Version 1.0.0]
param([string]$Out = "dist", [string]$Version = "1.0.0")

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$inno = "6.7.3"
$innoSha256 = "f780898e402ff80612cc8d9fcb8c6e02932bd1cb4c900ffdaa31f9341cfb49f4"

& "$PSScriptRoot\publish-player.ps1" -Out $Out -Version $Version
$Out = (Resolve-Path $Out).ProviderPath

$tools = Join-Path $PSScriptRoot "obj\innosetup\$inno"
$iscc = Join-Path $tools "tools\ISCC.exe"
if (-not (Test-Path $iscc)) {
    New-Item -ItemType Directory -Force $tools | Out-Null
    $package = Join-Path $tools "package.zip"
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/tools.innosetup/$inno/tools.innosetup.$inno.nupkg" -OutFile $package -UseBasicParsing
    if ((Get-FileHash $package -Algorithm SHA256).Hash -ne $innoSha256) { throw "The Inno Setup package is not the one expected (checksum)." }
    Expand-Archive $package $tools -Force
}
& $iscc /Qp "/DVersion=$Version" "/DSource=$Out\BlooperPlayer.exe" "/DOut=$Out" "$PSScriptRoot\installer\blooper.iss"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Built $(Join-Path $Out 'BlooperSetup.exe')"
