# Builds the Microsoft Store package artifacts\msix\FolioEdit_<version>_x64.msix.
# The Store signs packages on ingestion, so the .msix is uploaded unsigned.
# -Register installs the unpacked layout for a local test (requires Windows Developer Mode).
[CmdletBinding()]
param([switch]$Register)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
$source = "$root\packaging\msix"
$out = "$root\artifacts\msix"
$layout = "$out\layout"

function Find-SdkTool([string]$Name) {
    $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Directory -Filter '10.*' -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object { "$($_.FullName)\x64\$Name" } |
        Where-Object { Test-Path $_ } |
        Select-Object -First 1
    if (-not $tool) { throw "$Name was not found. Install the Windows SDK (Visual Studio Installer > Individual components > Windows 11 SDK)." }
    $tool
}
function Invoke-Tool([string]$Exe, [string[]]$Arguments) {
    $log = & $Exe @Arguments 2>&1
    if ($LASTEXITCODE) { $log | Write-Host; throw "$(Split-Path $Exe -Leaf) failed with exit code $LASTEXITCODE." }
}

$makeappx = Find-SdkTool makeappx.exe
$makepri = Find-SdkTool makepri.exe
$base = ([xml](Get-Content "$root\src\Directory.Build.props" -Raw -Encoding UTF8)).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
if ($base -notmatch '^\d+\.\d+\.\d+$') { throw "Set <Version> in src\Directory.Build.props to x.y.z (found '$base')." }
$version = "$base.0"  # The Store reserves the fourth part.

$manifest = [xml](Get-Content "$source\AppxManifest.xml" -Raw -Encoding UTF8)
$identity = $manifest.Package.Identity
$identity.Version = $version

if (-not (Test-Path "$root\src\FolioEdit\drive-client.json")) {
    throw 'src\FolioEdit\drive-client.json is missing, so Google Drive would not work in this package.'
}
if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
dotnet publish "$root\src\FolioEdit\FolioEdit.csproj" -c Release -p:PublishProfile=Store
if ($LASTEXITCODE) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
foreach ($file in 'FolioEdit.exe', 'FolioEdit.dll', 'Scintilla.dll', 'Lexilla.dll', 'WebView2Loader.dll', 'coreclr.dll') {
    if (-not (Test-Path "$layout\$file")) { throw "$file is missing from the publish output." }
}

Copy-Item "$root\LICENSE" "$layout\LICENSE.txt"
Copy-Item "$source\THIRD-PARTY-NOTICES.txt" $layout
Copy-Item "$source\Assets" "$layout\Assets" -Recurse
$manifest.Save("$layout\AppxManifest.xml")

# resources.pri lets Windows pick the scale and target-size variants of each logo.
$pri = "$out\pri"
if (Test-Path $pri) { Remove-Item $pri -Recurse -Force }
New-Item "$pri\root" -ItemType Directory -Force | Out-Null
Copy-Item "$source\Assets" "$pri\root\Assets" -Recurse
Invoke-Tool $makepri @('createconfig', '/cf', "$pri\priconfig.xml", '/dq', 'ko-KR', '/pv', '10.0.0', '/o')
# The default config splits scales into separate .pri files for bundles. A single .msix needs them all in one.
$config = [xml](Get-Content "$pri\priconfig.xml" -Raw)
[void]$config.resources.RemoveChild($config.resources.packaging)
$config.Save("$pri\priconfig.xml")
Invoke-Tool $makepri @('new', '/pr', "$pri\root", '/cf', "$pri\priconfig.xml", '/mn', "$layout\AppxManifest.xml", '/of', "$layout\resources.pri", '/o')

$package = "$out\FolioEdit_$($version)_x64.msix"
Invoke-Tool $makeappx @('pack', '/d', $layout, '/p', $package, '/o')

if ($Register) {
    Add-AppxPackage -Register "$layout\AppxManifest.xml" -ForceApplicationShutdown
    $installed = Get-AppxPackage -Name $identity.Name
    Write-Host "Registered $($installed.PackageFullName). Start FolioEdit from the Start menu."
    Write-Host "Data folder: $env:LOCALAPPDATA\Packages\$($installed.PackageFamilyName)\LocalState"
}
$size = [Math]::Round((Get-Item $package).Length / 1MB, 1)
Write-Host "Package: $package ($size MB)"
