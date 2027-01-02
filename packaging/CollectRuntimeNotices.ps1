param(
    [Parameter(Mandatory=$true)][string]$DotnetPath,
    [Parameter(Mandatory=$true)][string]$InnoSetupPath
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$assets = Get-Content -LiteralPath (Join-Path $root 'src/DaoGuide/obj/project.assets.json') -Raw | ConvertFrom-Json
$output = Join-Path $root 'artifacts/0.3.1/portable'
if (-not (Test-Path -LiteralPath (Join-Path $output 'DaoGuide.exe') -PathType Leaf)) {
    throw 'Publish the self-contained win-x64 executable first.'
}
$notice = [Collections.Generic.List[string]]::new()
$notice.Add('DAO Guide -- third-party runtime and installer notices')
$notice.Add('This file identifies redistributed components; it does not license DAO Guide itself.')
$notice.Add('Copyright (c) 2027 DAO Guide. Microsoft runtime terms and scope: https://github.com/dotnet/core/blob/main/license-information-windows.md')
$notice.Add('.NET Library License: https://dotnet.microsoft.com/en-us/dotnet_library_license.htm')
$notice.Add('Windows SDK License: https://learn.microsoft.com/en-us/legal/windows-sdk/license')
$notice.Add('Windows SDK REDIST: https://learn.microsoft.com/en-us/legal/windows-sdk/redist')
$notice.Add('Microsoft privacy: https://privacy.microsoft.com/privacystatement')
$notice.Add('Read the accompanying RUNTIME-TERMS.txt and applicable official terms before accepting.')
function Add-Notice([string]$name, [string]$file) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required notice not found: $name" }
    $notice.Add("`n===== $name =====`n")
    $notice.Add([IO.File]::ReadAllText($file))
}
$frameworks = @($assets.project.frameworks.PSObject.Properties | ForEach-Object { $_.Value })
$download = @($frameworks | ForEach-Object { $_.downloadDependencies })
foreach ($spec in @(
    @{ Name = 'Microsoft.NETCore.App.Runtime.win-x64'; Files = @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT') },
    @{ Name = 'Microsoft.WindowsDesktop.App.Runtime.win-x64'; Files = @('LICENSE') }
)) {
    $match = @($download | Where-Object { $_.name -eq $spec.Name })
    if ($match.Count -ne 1 -or $match[0].version -notmatch '^\[([0-9]+\.[0-9]+\.[0-9]+), \1\]$') {
        throw "Cannot determine exact restored runtime: $($spec.Name)."
    }
    $version = $Matches[1]
    $relative = Join-Path ($spec.Name.ToLowerInvariant()) $version
    $locations = @($assets.packageFolders.PSObject.Properties.Name | ForEach-Object { Join-Path $_ $relative } | Where-Object { Test-Path -LiteralPath $_ -PathType Container })
    if ($locations.Count -ne 1) { throw "Missing or ambiguous restored package: $($spec.Name) $version" }
    foreach ($file in $spec.Files) {
        Add-Notice "$($spec.Name) $version -- $file" (Join-Path $locations[0] $file)
    }
}
$dotnetRoot = Split-Path -Parent (Get-Item -LiteralPath $DotnetPath).FullName
$innoRoot = Split-Path -Parent (Get-Item -LiteralPath $InnoSetupPath).FullName
Add-Notice '.NET distribution and host -- license' (Join-Path $dotnetRoot 'LICENSE.txt')
Add-Notice '.NET distribution and host -- third-party notices' (Join-Path $dotnetRoot 'ThirdPartyNotices.txt')
Add-Notice 'Inno Setup (installer only)' (Join-Path $innoRoot 'license.txt')
[IO.File]::WriteAllText((Join-Path $output 'THIRD-PARTY-NOTICES.txt'), ($notice -join "`n"), [Text.UTF8Encoding]::new($false))

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'RuntimeTerms.txt') -Destination (Join-Path $output 'RUNTIME-TERMS.txt') -Force
