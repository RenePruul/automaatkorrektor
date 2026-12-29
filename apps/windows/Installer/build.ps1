# Builds the installer into Installer\bin. Needs the .NET 10 SDK and Inno Setup 6.7 or later.
param([string] $Version, [switch] $Test)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if (-not $Version) { $Version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.Version }

$compiler = "$env:LOCALAPPDATA\Programs\Inno Setup 6", "${env:ProgramFiles(x86)}\Inno Setup 6", "$env:ProgramFiles\Inno Setup 6" |
    ForEach-Object { "$_\ISCC.exe" } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $compiler) { throw 'Inno Setup 6 was not found: https://jrsoftware.org/isdl.php' }

$output = "$PSScriptRoot\bin"
$files = "$output\files"
if (Test-Path $files) { Remove-Item $files -Recurse -Force } # A file that is no longer built must not be installed.

# With its own copy of .NET, so that the user does not have to install it.
dotnet publish "$root\App" -c Release -r win-x64 --self-contained -o $files -nologo -v quiet `
    "-p:Version=$Version" -p:DebugType=none -p:SatelliteResourceLanguages=en
if ($LASTEXITCODE) { throw 'dotnet publish failed' }

New-Item "$files\Licenses" -ItemType Directory | Out-Null
$dotnet = Split-Path (Get-Command dotnet).Source
Copy-Item "$root\..\..\LICENSE" "$files\Licenses\Automaatkorrektor.txt"
Copy-Item "$dotnet\LICENSE.txt" "$files\Licenses\dotnet.txt"
Copy-Item "$dotnet\ThirdPartyNotices.txt" "$files\Licenses\dotnet-third-party.txt"

$options = "/DVersion=$Version", "/DFiles=$files", "/O$output", '/Q'
if ($Test) { $options += '/DTest' }
& $compiler @options "$PSScriptRoot\Automaatkorrektor.iss"
if ($LASTEXITCODE) { throw 'Inno Setup failed' }

$name = if ($Test) { 'Automaatkorrektor.Test' } else { 'Automaatkorrektor' }
Get-FileHash "$output\$name-$Version-paigaldus.exe" | Format-List Path, Hash
