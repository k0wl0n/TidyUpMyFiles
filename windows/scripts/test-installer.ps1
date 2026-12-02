# Installs an MSI for the current user, checks what it put in place, uninstalls it and checks it is all gone.
# With -WhileRunning the installed app is started in demo mode (and set to start at sign-in) before uninstalling,
# to prove the uninstaller closes it itself and removes that entry. Any earlier sign-in entry is put back.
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
    # /norestart: files still in use must fail the test (3010), not restart the machine.
    $process = Start-Process msiexec.exe -ArgumentList "$arguments /qn /norestart /l*v `"$log`"" -Wait -PassThru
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
    $earlierSignIn = (Get-ItemProperty $runKey -Name TidyUpMyFiles -ErrorAction SilentlyContinue)?.TidyUpMyFiles
    Set-ItemProperty $runKey TidyUpMyFiles "`"$app`""
    $env:TIDYUP_DEMO_HOME = Join-Path $env:TEMP "tidyup-installer-test-$PID"
    New-Item -ItemType Directory -Force $env:TIDYUP_DEMO_HOME | Out-Null
    $running = Start-Process $app -PassThru
    Remove-Item Env:TIDYUP_DEMO_HOME
    Start-Sleep -Seconds 5
    Assert-That (-not $running.HasExited) 'the installed app starts'
}

$uninstallLog = Join-Path $env:TEMP 'tidyup-uninstall.log'
Invoke-Msiexec "/x `"$msiPath`"" $uninstallLog
Assert-That (-not (Test-Path $folder)) 'the install folder is removed'
Assert-That (-not (Test-Path $shortcut)) 'the Start menu shortcut is removed'
Assert-That (-not ((Get-UserPath) -split ';' -contains "$folder\")) 'the user PATH no longer has the install folder'
Assert-That (-not (Test-Path 'HKCU:\Software\TidyUpMyFiles')) 'the installer registry key is removed'
if ($WhileRunning) {
    Assert-That $running.HasExited 'the uninstaller closed the running app'
    $forced = Select-String -Path $uninstallLog -Pattern 'RESTART MANAGER: Successfully shut down' -Quiet
    Assert-That (-not $forced) 'the app quit when asked, without Windows closing it by force'
    Assert-That ($null -eq (Get-ItemProperty $runKey -Name TidyUpMyFiles -ErrorAction SilentlyContinue)) 'the start-at-sign-in entry is removed'
    if ($earlierSignIn) { Set-ItemProperty $runKey TidyUpMyFiles $earlierSignIn }
}
Write-Host 'The installer and uninstaller work.'
exit 0
