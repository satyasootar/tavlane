# Makes the Microsoft Store bundle from the published app folders, the files the EXE installer has:
#   windows\store\pack.ps1 -Version 1.3.0 -X64 dist\Tavlane-windows-x64 -Arm64 dist\Tavlane-windows-arm64 -Out dist\store
# Leave -Arm64 out for a bundle to try on this PC. The bundle isn't signed: the Store does that. The
# names come from identity.json (Partner Center › Product management › Product identity; not secret).
param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $X64,
    [string] $Arm64,
    [Parameter(Mandatory)] [string] $Out,
    # A release stops here while identity.json has no real names; a try on this PC goes on with -Try.
    [switch] $Try
)
$ErrorActionPreference = 'Stop'
$numbers = @(($Version -replace '-.*', '').Split('.') + '0', '0' | Select-Object -First 3)
# The Store keeps the fourth number for itself.
$four = ($numbers -join '.') + '.0'
$identity = Get-Content "$PSScriptRoot\identity.json" -Raw | ConvertFrom-Json
if ($identity.Name -like '*PLACEHOLDER*' -and -not $Try) { throw 'windows/store/identity.json still has placeholders: fill in the three names from Partner Center.' }
$makeappx = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\makeappx.exe" | Sort-Object { [version] $_.Directory.Parent.Name } | Select-Object -Last 1
if (-not $makeappx) { throw 'makeappx.exe was not found: install the Windows SDK.' }

New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$packages = Join-Path $Out 'packages'
if (Test-Path $packages) { Remove-Item $packages -Recurse -Force }
New-Item -ItemType Directory $packages | Out-Null

foreach ($part in @(@{ Arch = 'x64'; Folder = $X64 }, @{ Arch = 'arm64'; Folder = $Arm64 })) {
    if (-not $part.Folder) { continue }
    $folder = (Resolve-Path $part.Folder).Path
    if (-not (Test-Path "$folder\Tavlane.exe") -or -not (Test-Path "$folder\bin\tavlane.exe")) { throw "$folder is not a published app folder." }
    $manifest = Get-Content "$PSScriptRoot\AppxManifest.xml" -Raw -Encoding UTF8
    foreach ($name in 'Name', 'Publisher', 'PublisherDisplayName') { $manifest = $manifest.Replace("{$name}", [Security.SecurityElement]::Escape($identity.$name)) }
    $manifest = $manifest.Replace('{Version}', $four).Replace('{Arch}', $part.Arch)
    $written = Join-Path $Out "AppxManifest-$($part.Arch).xml"
    [IO.File]::WriteAllText($written, $manifest, [Text.UTF8Encoding]::new($false))

    # A list of files, so nothing is copied: the app's own, the manifest, and the logos.
    $map = [Collections.Generic.List[string]]::new()
    $map.Add('[Files]')
    $map.Add("`"$written`" `"AppxManifest.xml`"")
    foreach ($file in Get-ChildItem $folder -Recurse -File) { $map.Add("`"$($file.FullName)`" `"$($file.FullName.Substring($folder.TrimEnd('\').Length + 1))`"") }
    foreach ($file in Get-ChildItem "$PSScriptRoot\StoreLogos" -File) { $map.Add("`"$($file.FullName)`" `"StoreLogos\$($file.Name)`"") }
    $list = Join-Path $Out "files-$($part.Arch).txt"
    [IO.File]::WriteAllLines($list, $map, [Text.UTF8Encoding]::new($false))
    & $makeappx.FullName pack /o /f $list /p "$packages\Tavlane-$($part.Arch).msix" | Out-Null
    if ($LASTEXITCODE -ne 0) { & $makeappx.FullName pack /v /o /f $list /p "$packages\Tavlane-$($part.Arch).msix" | Select-Object -Last 20; throw "makeappx could not make the $($part.Arch) package." }
}
$bundle = Join-Path $Out "Tavlane-$($numbers -join '.').msixbundle"
& $makeappx.FullName bundle /o /bv $four /d $packages /p $bundle | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'makeappx could not make the bundle.' }
Write-Host "$bundle, version $four"
