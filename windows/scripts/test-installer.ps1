# Installs an MSI for the current user, checks what it put in place, uninstalls it and checks it is all gone.
# With -WhileRunning the installed app is started (and set to start at sign-in) before uninstalling, to prove the
# uninstaller closes it and removes that entry. That runs the app on the real profile, so CI uses it, not people.
param(
    [Parameter(Mandatory)] [string] $Msi,
    [switch] $WhileRunning
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$folder = Join-Path $env:LOCALAPPDATA 'Programs\TidyUpMyFiles'
$app = Join-Path $folder 'TidyUpMyFiles.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'TidyUpMyFiles.lnk'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$msiPath = (Resolve-Path $Msi).Path

function Invoke-Msiexec([string] $arguments, [string] $log) {
    $process = Start-Process msiexec.exe -ArgumentList "$arguments /qn /l*v `"$log`"" -Wait -PassThru
    # 3010 (restart needed) would mean files were still in use, which the uninstaller must prevent.
    if ($process.ExitCode -ne 0) { throw "msiexec $arguments failed with $($process.ExitCode); see $log" }
}

function Get-UserPath { [Environment]::GetEnvironmentVariable('Path', 'User') ?? '' }

function Assert-That([bool] $condition, [string] $message) {
    if (-not $condition) { throw "FAILED: $message" }
    Write-Host "ok: $message"
}

if (Test-Path $folder) { throw "$folder already exists; uninstall TidyUpMyFiles first." }

Invoke-Msiexec "/i `"$msiPath`"" (Join-Path $env:TEMP 'tidyup-install.log')
Assert-That (Test-Path $app) 'the app is installed'
Assert-That (Test-Path (Join-Path $folder 'tidyup.exe')) 'the command-line tool is installed'
Assert-That (Test-Path $shortcut) 'the Start menu shortcut exists'
Assert-That ((Get-UserPath) -split ';' -contains "$folder\") 'the install folder is on the user PATH'
$usage = & (Join-Path $folder 'tidyup.exe') 2>&1 | Out-String
Assert-That ($usage -match 'tidyup sim') 'tidyup.exe runs'

if ($WhileRunning) {
    Set-ItemProperty $runKey TidyUpMyFiles "`"$app`""
    $running = Start-Process $app -PassThru
    Start-Sleep -Seconds 5
    Assert-That (-not $running.HasExited) 'the installed app starts'
}

Invoke-Msiexec "/x `"$msiPath`"" (Join-Path $env:TEMP 'tidyup-uninstall.log')
Assert-That (-not (Test-Path $folder)) 'the install folder is removed'
Assert-That (-not (Test-Path $shortcut)) 'the Start menu shortcut is removed'
Assert-That (-not ((Get-UserPath) -split ';' -contains "$folder\")) 'the user PATH no longer has the install folder'
Assert-That (-not (Test-Path 'HKCU:\Software\TidyUpMyFiles')) 'the installer registry key is removed'
if ($WhileRunning) {
    Assert-That $running.HasExited 'the uninstaller closed the running app'
    Assert-That ($null -eq (Get-ItemProperty $runKey -Name TidyUpMyFiles -ErrorAction SilentlyContinue)) 'the start-at-sign-in entry is removed'
    Assert-That (Test-Path (Join-Path $env:APPDATA 'TidyUpMyFiles\rules.yaml')) 'rules are kept'
}
Write-Host 'The installer and uninstaller work.'
exit 0
