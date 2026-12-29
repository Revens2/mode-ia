#Requires -Version 5.1
# Installe le mode noir (appui long sur le 9 du pave numerique), sans droits admin :
# 1. copie ToggleLidAction.ps1 dans $HOME
# 2. compile ModeNoir.cs (compilateur .NET fourni avec Windows)
# 3. cree la tache planifiee "ModeIA-ModeNoir" (ouverture de session, sans fenetre) et la lance
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$dir = Join-Path $env:LOCALAPPDATA 'ModeIA'
$exe = Join-Path $dir 'ModeNoir.exe'
$tache = 'ModeIA-ModeNoir'
New-Item -ItemType Directory -Force $dir | Out-Null
Copy-Item (Join-Path $src 'ToggleLidAction.ps1') (Join-Path $HOME 'ToggleLidAction.ps1') -Force

if (Get-ScheduledTask -TaskName $tache -ErrorAction SilentlyContinue) { Stop-ScheduledTask -TaskName $tache }
Get-Process ModeNoir -ErrorAction SilentlyContinue | Stop-Process -Force -PassThru | Wait-Process

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /codepage:65001 /target:winexe /platform:x64 /optimize /r:System.Management.dll `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$exe" (Join-Path $src 'ModeNoir.cs') (Join-Path $src 'ModeNoir_Son.cs') (Join-Path $src 'ModeNoir_Voyants.cs')
if ($LASTEXITCODE -ne 0) { throw "Compilation echouee ($LASTEXITCODE)" }

$moi = [Security.Principal.WindowsIdentity]::GetCurrent().Name
# Priorite 4 (normale) : la priorite par defaut des taches ferait ramer le clavier sous charge.
$reglages = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -Priority 4 `
    -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
Register-ScheduledTask -TaskName $tache -Force `
    -Action (New-ScheduledTaskAction -Execute $exe) `
    -Trigger (New-ScheduledTaskTrigger -AtLogOn -User $moi) `
    -Principal (New-ScheduledTaskPrincipal -UserId $moi -LogonType Interactive -RunLevel Limited) `
    -Settings $reglages -Description 'Mode noir : appui long sur le 9 du pave numerique.' | Out-Null
Start-ScheduledTask -TaskName $tache
Write-Output "Mode noir installe : $exe"
if (-not (Test-Path (Join-Path $env:ProgramFiles 'ModeIA\VoyantsEC.exe'))) {
    Write-Output 'Voyants d''alimentation et de charge : lancer Install-VoyantsEC.ps1 en administrateur (ASUS X1505ZA).'
}
