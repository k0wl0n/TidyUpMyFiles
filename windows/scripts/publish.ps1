# Builds the Windows downloads: one zip per architecture (TidyUpMyFiles.exe + tidyup.exe) and
# SHA256SUMS.txt, in windows/artifacts. Set $env:VERSION first (for example 1.2.0).
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$version = $env:VERSION
if (-not $version) { throw 'Set $env:VERSION (for example 1.2.0) before running this script.' }

$windowsRoot = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $windowsRoot 'artifacts'
$stagingRoot = Join-Path $artifacts 'staging'
Remove-Item -Recurse -Force $artifacts -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $stagingRoot | Out-Null

$projects = @(
    'src/TidyUpMyFiles.App/TidyUpMyFiles.App.csproj',
    'src/TidyUpMyFiles.Cli/TidyUpMyFiles.Cli.csproj'
)

foreach ($architecture in 'x64', 'arm64') {
    $runtime = "win-$architecture"
    $staging = Join-Path $stagingRoot $runtime
    foreach ($project in $projects) {
        dotnet publish (Join-Path $windowsRoot $project) -c Release -r $runtime --self-contained `
            -p:PublishSingleFile=true -p:Version=$version -o $staging
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $project ($runtime)" }
    }
    Get-ChildItem $staging -Include *.pdb -Recurse | Remove-Item -Force
    $zip = Join-Path $artifacts "TidyUpMyFiles-$version-windows-$architecture.zip"
    Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $zip
}

Remove-Item -Recurse -Force $stagingRoot
$checksums = Get-ChildItem $artifacts -Filter *.zip | Sort-Object Name | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $($_.Name)"
}
Set-Content -Path (Join-Path $artifacts 'SHA256SUMS.txt') -Value $checksums -Encoding ascii
Get-ChildItem $artifacts | Select-Object Name, Length
