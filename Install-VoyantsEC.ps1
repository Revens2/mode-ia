#Requires -Version 5.1
#Requires -RunAsAdministrator
# Permet au mode noir de couper les voyants d'alimentation et de charge (ASUS X1505ZA) :
# 1. installe le pilote signe PawnIO et recupere son module officiel LpcIO (empreinte verifiee)
# 2. compile VoyantsEC.cs dans Program Files (modifiable par un administrateur seulement)
# 3. cree les taches "ModeIA-VoyantsOff" et "ModeIA-VoyantsOn", que le mode noir lance sans UAC
# Avec -Toujours : a la place des taches, le service "ModeIAVoyants" garde ces voyants eteints
# en permanence (des le demarrage de Windows, et PC eteint tant que le controleur garde la main).
# Retour au mode "mode noir seulement" : relancer sans option. Retrait : -Retirer
param([switch]$Toujours, [switch]$Retirer)
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$dir = Join-Path $env:ProgramFiles 'ModeIA'
$exe = Join-Path $dir 'VoyantsEC.exe'
$marque = Join-Path $dir 'toujours' # le mode noir n'a alors rien a faire
$service = 'ModeIAVoyants'
$taches = @{ 'ModeIA-VoyantsOff' = 'off'; 'ModeIA-VoyantsOn' = 'on' }

# L'arret du service rend les voyants au controleur et libere l'executable.
if (Get-Service $service -ErrorAction SilentlyContinue) {
    Stop-Service $service
    & sc.exe delete $service | Out-Null
    Remove-Item $marque -ErrorAction SilentlyContinue
}

if ($Retirer) {
    if (Test-Path $exe) { Start-Process $exe 'on' -Wait }
    foreach ($t in $taches.Keys) { Unregister-ScheduledTask -TaskName $t -Confirm:$false -ErrorAction SilentlyContinue }
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    winget uninstall --id namazso.PawnIO -e --silent
    Write-Output 'Voyants : retire.'
    return
}

$carte = (Get-ItemProperty 'HKLM:\HARDWARE\DESCRIPTION\System\BIOS').BaseBoardProduct
if ($carte -ne 'X1505ZA') { throw "Modele non pris en charge ($carte) : les broches sont propres au X1505ZA." }

$lib = Join-Path $env:ProgramFiles 'PawnIO\PawnIOLib.dll'
if (-not (Test-Path $lib)) {
    winget install --id namazso.PawnIO -e --silent --accept-package-agreements --accept-source-agreements
    if (-not (Test-Path $lib)) { throw 'PawnIO ne s''est pas installe.' }
}

New-Item -ItemType Directory -Force $dir | Out-Null
$module = Join-Path $dir 'LpcIO.bin'
$empreinte = 'B3896A1CAB0D808FCA31FE2EBCAE045D59DAC690DA87B17C858BB8DA357EB45E'
if (-not ((Test-Path $module) -and (Get-FileHash $module).Hash -eq $empreinte)) {
    $tmp = Join-Path $env:TEMP ('modeia-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $tmp | Out-Null
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $zip = Join-Path $tmp 'modules.zip'
        Invoke-WebRequest -UseBasicParsing -OutFile $zip `
            -Uri 'https://github.com/namazso/PawnIO.Modules/releases/download/0.2.12/release_0_2_12.zip'
        if ((Get-FileHash $zip).Hash -ne '09698897CE19B92F1043A2E322CFCF0B1FE823E0B576971B178A65244FB0AF9D') {
            throw 'Archive des modules PawnIO : empreinte inattendue.'
        }
        Expand-Archive $zip (Join-Path $tmp 'x')
        Copy-Item (Join-Path $tmp 'x\LpcIO.bin') $module -Force
    } finally { Remove-Item $tmp -Recurse -Force }
    if ((Get-FileHash $module).Hash -ne $empreinte) { throw 'LpcIO.bin : empreinte inattendue.' }
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /codepage:65001 /target:winexe /platform:x64 /optimize /r:System.ServiceProcess.dll `
    "/out:$exe" (Join-Path $src 'VoyantsEC.cs')
if ($LASTEXITCODE -ne 0) { throw "Compilation echouee ($LASTEXITCODE)" }

if ($Toujours) {
    foreach ($t in $taches.Keys) { Unregister-ScheduledTask -TaskName $t -Confirm:$false -ErrorAction SilentlyContinue }
    New-Service -Name $service -BinaryPathName "`"$exe`"" -StartupType Automatic `
        -DisplayName 'Mode IA : voyants eteints' `
        -Description 'Garde les voyants d''alimentation et de charge eteints.' | Out-Null
    & sc.exe failure $service reset= 3600 actions= restart/5000/restart/30000/restart/60000 | Out-Null
    New-Item -ItemType File -Force $marque | Out-Null
    Start-Service $service
    Write-Output "Voyants : toujours eteints (service $service)"
    return
}

$moi = [Security.Principal.WindowsIdentity]::GetCurrent()
$reglages = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit (New-TimeSpan -Minutes 1) -MultipleInstances Queue -Priority 4
$planif = New-Object -ComObject Schedule.Service
$planif.Connect()
foreach ($t in $taches.Keys) {
    Register-ScheduledTask -TaskName $t -Force -Settings $reglages `
        -Action (New-ScheduledTaskAction -Execute $exe -Argument $taches[$t]) `
        -Principal (New-ScheduledTaskPrincipal -UserId $moi.Name -LogonType Interactive -RunLevel Highest) `
        -Description 'Mode noir : voyants d''alimentation et de charge.' | Out-Null
    # L'utilisateur peut lancer la tache sans UAC, pas la modifier.
    $planif.GetFolder('\').GetTask($t).SetSecurityDescriptor("D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;$($moi.User.Value))", 0)
}
Write-Output "Voyants : installe dans $dir"
