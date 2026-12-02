# Builds the Windows downloads in windows/artifacts: per architecture an MSI installer and a zip (both with
# TidyUpMyFiles.exe + tidyup.exe), plus SHA256SUMS.txt. Set $env:VERSION first (for example 1.2.0).
param([string[]] $Architectures = @('x64', 'arm64'))

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$version = $env:VERSION
if (-not $version) { throw 'Set $env:VERSION (for example 1.2.0) before running this script.' }

$windowsRoot = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $windowsRoot 'artifacts'
$stagingRoot = Join-Path $artifacts 'staging'
Remove-Item -Recurse -Force $artifacts -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $stagingRoot | Out-Null

# MSI versions are numbers only, so 1.2.0-beta.1 installs as 1.2.0.
$msiVersion = ($version -split '[-+]')[0]
$installer = Join-Path $windowsRoot 'installer/TidyUpMyFiles.Installer.wixproj'

$projects = @(
    'src/TidyUpMyFiles.App/TidyUpMyFiles.App.csproj',
    'src/TidyUpMyFiles.Cli/TidyUpMyFiles.Cli.csproj'
)

foreach ($architecture in $Architectures) {
    $runtime = "win-$architecture"
    $staging = Join-Path $stagingRoot $runtime
    foreach ($project in $projects) {
        dotnet publish (Join-Path $windowsRoot $project) -c Release -r $runtime --self-contained `
            -p:PublishSingleFile=true -p:Version=$version -o $staging
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $project ($runtime)" }
    }
    Get-ChildItem $staging -Include *.pdb -Recurse | Remove-Item -Force

    $installerOutput = Join-Path $stagingRoot "msi-$architecture"
    dotnet build $installer -c Release --no-incremental -p:Platform=$architecture -p:RestoreLockedMode=true `
        -p:ProductVersion=$msiVersion -p:PayloadDir=$staging -o $installerOutput
    if ($LASTEXITCODE -ne 0) { throw "building the installer failed ($runtime)" }
    Copy-Item (Join-Path $installerOutput 'TidyUpMyFiles.msi') `
        (Join-Path $artifacts "TidyUpMyFiles-$version-windows-$architecture.msi")

    $zip = Join-Path $artifacts "TidyUpMyFiles-$version-windows-$architecture.zip"
    Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $zip
}

Remove-Item -Recurse -Force $stagingRoot
$checksums = Get-ChildItem $artifacts | Where-Object Extension -in '.zip', '.msi' | Sort-Object Name | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $($_.Name)"
}
Set-Content -Path (Join-Path $artifacts 'SHA256SUMS.txt') -Value $checksums -Encoding ascii
Get-ChildItem $artifacts | Select-Object Name, Length
