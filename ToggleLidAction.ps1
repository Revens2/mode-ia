# -Etat On|Off : impose l'etat sans popup (mode noir). Sans argument : bascule + popup.
param([ValidateSet('', 'On', 'Off')][string]$Etat = '')

Add-Type -AssemblyName PresentationFramework

# Delai actuel de mise en veille (secondes), via powercfg
$powercfgOutput = powercfg /q SCHEME_CURRENT 238c9fa8-0aad-41ed-83f4-97be242c8f20 29f6c1db-86da-48c5-9fdb-f2b67b1f44da
$acSettingLine = $powercfgOutput | Select-String -Pattern "courant alternatif|AC Power Setting"
$acSettingHex = "0x00000000"
if ($acSettingLine -and ($acSettingLine.ToString() -match "0x([0-9a-fA-F]+)")) {
    $acSettingHex = "0x" + $Matches[1]
}

# Si le delai est 0 (Jamais), on considere que le mode IA est active (ON)
$isIaModeOn = ($acSettingHex -eq "0x00000000")

if (($Etat -eq 'On' -and $isIaModeOn) -or ($Etat -eq 'Off' -and -not $isIaModeOn)) { exit 0 }

# Codes caracteres
$e_aigu = [char]0x00E9
$e_circ = [char]0x00EA

if ($isIaModeOn) {
    # Retour au mode normal (30 min sur secteur, 15 min sur batterie)
    powercfg /change standby-timeout-ac 30
    powercfg /change standby-timeout-dc 15
    # Action a la fermeture du capot = Veille (1)
    powercfg /setacvalueindex SCHEME_CURRENT 4f971e89-eebd-4455-a8de-9e59040e7347 5ca83367-6e45-459f-a27b-476b1d01c936 1
    powercfg /setdcvalueindex SCHEME_CURRENT 4f971e89-eebd-4455-a8de-9e59040e7347 5ca83367-6e45-459f-a27b-476b1d01c936 1
    powercfg /setactive SCHEME_CURRENT

    $title = "MODE IA : OFF"
    $color = "#FF4C4C" # Rouge
    $msg = "Comportement normal r$($e_aigu)tabli."
} else {
    # Mode IA : jamais de mise en veille
    powercfg /change standby-timeout-ac 0
    powercfg /change standby-timeout-dc 0
    # Action a la fermeture du capot = Ne rien faire (0)
    powercfg /setacvalueindex SCHEME_CURRENT 4f971e89-eebd-4455-a8de-9e59040e7347 5ca83367-6e45-459f-a27b-476b1d01c936 0
    powercfg /setdcvalueindex SCHEME_CURRENT 4f971e89-eebd-4455-a8de-9e59040e7347 5ca83367-6e45-459f-a27b-476b1d01c936 0
    powercfg /setactive SCHEME_CURRENT

    # Gardien thermique : bride le CPU capot ferme (sans effet s'il tourne deja)
    schtasks /run /tn "ModeIA-Refroidissement" 2>&1 | Out-Null

    $title = "MODE IA : ON"
    $color = "#4CAF50" # Vert
    $msg = "Tes agents IA travaillent m$($e_circ)me capot ferm$($e_aigu)."
}

if ($Etat) { exit 0 }

# Fenetre WPF (fermeture auto apres 3 s)
$xaml = @"
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        WindowStyle="None" AllowsTransparency="True" Background="Transparent"
        WindowStartupLocation="CenterScreen" SizeToContent="WidthAndHeight" Topmost="True"
        FontFamily="Segoe UI" ShowInTaskbar="False">
    <Border CornerRadius="12" Background="#1A1A1A" BorderBrush="$color" BorderThickness="2" Padding="25,20,25,20" MaxWidth="350">
        <Border.Effect>
            <DropShadowEffect Color="Black" BlurRadius="15" Opacity="0.6" Direction="270" ShadowDepth="5"/>
        </Border.Effect>
        <StackPanel HorizontalAlignment="Center">
            <TextBlock Text="$title" FontSize="26" FontWeight="Black" Foreground="$color" HorizontalAlignment="Center" Margin="0,0,0,8"/>
            <TextBlock Text="$msg" FontSize="14" Foreground="#E0E0E0" TextWrapping="Wrap" TextAlignment="Center" HorizontalAlignment="Center"/>
        </StackPanel>
    </Border>
</Window>
"@

$reader = (New-Object System.Xml.XmlNodeReader ([xml]$xaml))
$window = [Windows.Markup.XamlReader]::Load($reader)

# Timer pour fermeture auto
$timer = New-Object System.Windows.Threading.DispatcherTimer
$timer.Interval = [TimeSpan]::FromSeconds(3)
$timer.Add_Tick({ $timer.Stop(); $window.Close() })
$window.Add_Loaded({ $timer.Start() })

$window.ShowDialog() | Out-Null
