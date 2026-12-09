<#
.SYNOPSIS
  Build a new White Tide version and publish it to the update feed, so the
  in-browser update button can install it.

.EXAMPLE
  .\publish-update.ps1                         # bump patch (1.1.0 -> 1.1.1) and publish
  .\publish-update.ps1 -Notes "Faster tabs"    # with release notes shown in the update prompt
  .\publish-update.ps1 -Version 1.2.0 -Installer   # set a version and also build the Setup installer
  .\publish-update.ps1 -Notes "..." -Release      # also publish a GitHub release (installer + update);
                                                 # every installed White Tide updates from the newest release

The feed is the .\updates folder (update.json + WhiteTide-<version>.zip). White Tide
checks it on start and when you click the update button. To ship updates to other PCs,
upload the contents of .\updates to any web host and set that address in
Settings > Updates > Update source (or build with -p:UpdateFeed=https://...).
#>
param(
    [string]$Version,
    [string]$Notes = "",
    [switch]$Installer,
    [switch]$Release,
    [string]$Repo = 'gangnumstyle/White-Tide'
)
if ($Release) {
    $Installer = $true
    $canPush = gh api "repos/$Repo" --jq .permissions.push 2>$null
    if ($canPush -ne 'true') { throw "The GitHub account signed in to gh can't publish releases to $Repo. Run: gh auth login" }
}
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'LiteBrowser.csproj'

# ---- version ----
$projText = Get-Content $proj -Raw
if ($projText -notmatch '<Version>([^<]+)</Version>') { throw "No <Version> in LiteBrowser.csproj" }
$current = [version]$Matches[1]
if (-not $Version) { $Version = '{0}.{1}.{2}' -f $current.Major, $current.Minor, ([Math]::Max(0, $current.Build) + 1) }
[void][version]$Version  # validates format
$projText = $projText -replace '<Version>[^<]*</Version>', "<Version>$Version</Version>"
[IO.File]::WriteAllText($proj, $projText)
Write-Host "Building White Tide $Version (was $current)..." -ForegroundColor Cyan

# ---- build ----
$out = Join-Path $root 'publish-sc'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
# Not compressed inside the exe: a compressed single-file app has to unpack itself into memory on every
# start (~70 MB more RAM). The update zip and the installer are compressed anyway.
dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# ---- package ----
$updates = Join-Path $root 'updates'
New-Item -ItemType Directory -Force $updates | Out-Null
$stage = Join-Path ([IO.Path]::GetTempPath()) "whitetide-stage-$Version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null
Copy-Item (Join-Path $out 'WhiteTide.exe') $stage
Copy-Item (Join-Path $out 'whitetide.ico') $stage
Copy-Item (Join-Path $out 'web') $stage -Recurse

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipName = "WhiteTide-$Version.zip"
$zip = Join-Path $updates $zipName
if (Test-Path $zip) { Remove-Item $zip -Force }
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item $stage -Recurse -Force

$manifest = [ordered]@{
    version   = $Version
    package   = $zipName
    sha256    = (Get-FileHash $zip -Algorithm SHA256).Hash
    notes     = $Notes
    published = (Get-Date).ToString('s')
}

# ---- optional installer (for new installs / read-only install folders) ----
if ($Installer) {
    $iscc = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw "Inno Setup (ISCC.exe) not found." }
    # Microsoft's WebView2 Runtime bootstrapper, which the installer runs on PCs that don't have the runtime
    $wv2 = Join-Path $root 'MicrosoftEdgeWebView2Setup.exe'
    if (-not (Test-Path $wv2)) { Invoke-WebRequest 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $wv2 -UseBasicParsing }
    & $iscc "/DMyAppVersion=$Version" (Join-Path $root 'whitetide-installer.iss')
    if ($LASTEXITCODE -ne 0) { throw "Installer build failed" }
    $setup = "WhiteTide-Setup-$Version.exe"
    Copy-Item (Join-Path $root "installer\$setup") $updates -Force
    $manifest.installer = $setup
}

# no byte-order mark, so any web client reads it as plain JSON
[IO.File]::WriteAllText((Join-Path $updates 'update.json'), ($manifest | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))

# keep the three newest packages
Get-ChildItem $updates -Filter 'WhiteTide-*.zip' | Sort-Object LastWriteTime -Descending | Select-Object -Skip 3 | Remove-Item -Force
Get-ChildItem $updates -Filter 'WhiteTide-Setup-*.exe' | Sort-Object LastWriteTime -Descending | Select-Object -Skip 2 | Remove-Item -Force

if ($Release) {
    $assets = @((Join-Path $updates $zipName), (Join-Path $updates $manifest.installer), (Join-Path $updates 'update.json'))
    $body = if ($Notes) { $Notes } else { "White Tide $Version" }
    $body += "`n`n**Download:** $($manifest.installer) (Windows 10/11, 64-bit). Already installed? Click the cloud icon in White Tide to update."
    gh release create "v$Version" @assets --repo $Repo --title "White Tide $Version" --notes $body --latest
    if ($LASTEXITCODE -ne 0) { throw "Creating the GitHub release failed" }
    Write-Host "Released: https://github.com/$Repo/releases/tag/v$Version" -ForegroundColor Green
}

Write-Host ""
Write-Host "Published White Tide $Version to $updates" -ForegroundColor Green
Write-Host "Open White Tide and click the update button (cloud icon) to install it."
