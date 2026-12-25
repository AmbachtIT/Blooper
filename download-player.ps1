# Downloads the latest BlooperPlayer.exe from GitHub into the current directory, replacing an older one.
#
#   .\download-player.ps1
#
# The repository is private, so it needs a GitHub login with access to it: the GitHub CLI's
# (run "gh auth login" once), or a token in the environment variable GH_TOKEN or GITHUB_TOKEN.
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"  # the progress bar makes Windows PowerShell download many times slower
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$repository = "AmbachtIT/Blooper"
$name = "BlooperPlayer.exe"

$token = if ($env:GH_TOKEN) { $env:GH_TOKEN } else { $env:GITHUB_TOKEN }
if (-not $token -and (Get-Command gh -ErrorAction SilentlyContinue)) {
    try { $token = gh auth token --hostname github.com 2>$null } catch { }  # not logged in
}
$headers = @{ "User-Agent" = "download-player"; "X-GitHub-Api-Version" = "2022-11-28" }
if ($token) { $headers["Authorization"] = "Bearer $token" }

try {
    $release = Invoke-RestMethod "https://api.github.com/repos/$repository/releases/latest" -Headers $headers
}
catch {
    $status = [int]$_.Exception.Response.StatusCode
    if ($status -notin 401, 403, 404) { throw }
    throw "GitHub gives no access to $repository (HTTP $status). Log in with 'gh auth login' (https://cli.github.com), or set GH_TOKEN to a token that can read the repository."
}
$asset = $release.assets | Where-Object { $_.name -eq $name }
if (-not $asset) { throw "Release $($release.tag_name) has no $name." }

$target = Join-Path (Get-Location).ProviderPath $name
$partial = Join-Path $env:TEMP "BlooperPlayer-$([guid]::NewGuid()).partial"  # not here: -OutFile fails in a folder with [ ] in its name
Write-Host "Downloading $name $($release.tag_name) ($([math]::Round($asset.size / 1MB)) MB)..."
try {
    $headers["Accept"] = "application/octet-stream"
    Invoke-WebRequest $asset.url -Headers $headers -OutFile $partial -UseBasicParsing
    if ($asset.digest -like "sha256:*" -and (Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $asset.digest.Substring(7)) {
        throw "The download is damaged (its checksum is wrong). Try again."
    }
    try { Move-Item -LiteralPath $partial $target -Force }
    catch { throw "Could not replace $target. Is Blooper Player running? Close it and try again. ($($_.Exception.Message))" }
}
finally {
    if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial }
}
Write-Host "Saved $target"
