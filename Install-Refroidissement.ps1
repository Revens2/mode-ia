#Requires -Version 5.1
# Installe le gardien thermique du mode IA, sans droits admin :
# 1. compile ModeIA_Refroidissement.cs (compilateur .NET fourni avec Windows)
# 2. cree la tache planifiee "ModeIA-Refroidissement" (ouverture de session, sans fenetre)
# 3. la lance tout de suite (elle s'arrete seule si le mode IA est coupe)
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$dir = Join-Path $env:LOCALAPPDATA 'ModeIA'
$exe = Join-Path $dir 'ModeIA_Refroidissement.exe'
$tache = 'ModeIA-Refroidissement'
New-Item -ItemType Directory -Force $dir | Out-Null

if (Get-ScheduledTask -TaskName $tache -ErrorAction SilentlyContinue) { Stop-ScheduledTask -TaskName $tache }
Get-Process ModeIA_Refroidissement -ErrorAction SilentlyContinue | Stop-Process -Force -PassThru | Wait-Process

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /optimize /r:System.Management.dll "/out:$exe" (Join-Path $src 'ModeIA_Refroidissement.cs')
if ($LASTEXITCODE -ne 0) { throw "Compilation echouee ($LASTEXITCODE)" }

$moi = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$reglages = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew `
    -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
Register-ScheduledTask -TaskName $tache -Force `
    -Action (New-ScheduledTaskAction -Execute $exe) `
    -Trigger (New-ScheduledTaskTrigger -AtLogOn -User $moi) `
    -Principal (New-ScheduledTaskPrincipal -UserId $moi -LogonType Interactive -RunLevel Limited) `
    -Settings $reglages -Description 'Mode IA : bride le CPU capot ferme pour eviter la coupure thermique.' | Out-Null
Start-ScheduledTask -TaskName $tache
Write-Output "Gardien thermique installe : $exe"
