# Connects the Padline effect to a microphone, moves it to another one, or removes it.
# Padline runs this script itself (Settings). Without switches it only shows the plan.
#   install.ps1                                          show the plan, change nothing
#   install.ps1 -Install [-Microphone "part of name"]    connect or move (administrator)
#   install.ps1 -Uninstall                               restore everything (administrator)
# -AllowUnsigned turns off a Windows protection (DisableProtectedAudioDG=1) so that the audio engine
# may load libraries without a Microsoft signature. Try without it first. -Uninstall restores the value.
# Exit codes: 0 done, 1 error, 2 effect slots are taken, 3 the microphone does not support effects
param([switch]$Install, [switch]$Uninstall, [switch]$AllowUnsigned,
      [ValidateSet('', 'EFX', 'MFX', 'SFX')][string]$Slot = '', [string]$Microphone, [string]$EndpointId)
$ErrorActionPreference = 'Stop'
$clsid = '{6B0D5F52-3C1E-4F0B-9D57-2A84E17C90B6}'
$program = "$env:ProgramFiles\Padline"
$data = "$env:ProgramData\Padline"
$state = 'HKLM:\SOFTWARE\Padline'
$capture = 'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture'
$audio = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Audio'
$classes = "HKLM:\SOFTWARE\Classes\CLSID\$clsid"
$apos = "HKLM:\SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\$clsid"
$effects = '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d}'
$modes = '{d3993a3f-99c2-4402-b5ec-a92a0367664b}'
# Default, communications (calls), speech, media, movie: drivers may process each one separately
$allModes = "{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}", "{98951333-B9CD-48B1-A0A3-FF40682D73F7}", "{FC1CFC9B-B9D6-4CFA-B5E0-4BB2166878B2}",
            "{4780004E-7133-41D8-8C74-660DADD2C0EE}", "{B26FEB0D-EC94-477C-9494-D1AB8E753F6E}"

function Open-Fx([string]$id) {
    # Only the rights that administrators already have on this key
    [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64').OpenSubKey("$capture\$id\FxProperties",
        [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [System.Security.AccessControl.RegistryRights]'SetValue, ReadKey')
}
# Creates missing keys by itself; the value type follows the .NET type
function Set-Value([string]$key, [string]$name, $value) {
    [Microsoft.Win32.Registry]::SetValue($key.Replace('HKLM:', 'HKEY_LOCAL_MACHINE'), $name, $value)
}
# Removes our values, and only if the slot still holds our effect
function Remove-FromMicrophone($s) {
    if (-not $s.EndpointId) { return }
    $fx = Open-Fx $s.EndpointId
    if (-not $fx) { return }
    if ($fx.GetValue($s.Values[0]) -eq $clsid) {
        foreach ($name in $s.Values) { if ($fx.GetValueNames() -contains $name) { $fx.DeleteValue($name) } }
    }
    $fx.Close()
}
function Restart-Audio { Restart-Service AudioEndpointBuilder -Force; Start-Service Audiosrv }
function Test-Admin { ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }

if (($Install -or $Uninstall) -and -not (Test-Admin)) { throw 'Run this as administrator.' }
$old = Get-ItemProperty $state -ErrorAction SilentlyContinue

if ($Uninstall) {
    if ($old) {
        Remove-FromMicrophone $old
        if ($old.ProtectionChanged -eq 1) {
            if ($old.ProtectionBefore -gt 1) { Remove-ItemProperty $audio DisableProtectedAudioDG -ErrorAction SilentlyContinue }
            else { Set-ItemProperty $audio DisableProtectedAudioDG $old.ProtectionBefore -Type DWord }
        }
    }
    foreach ($k in $classes, $apos, $state) { if (Test-Path $k) { Remove-Item $k -Recurse } }
    Restart-Audio
    foreach ($d in $program, $data) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
    Write-Output 'Padline effect removed.'
    exit 0
}

# Find the microphone
$found = @(foreach ($k in Get-ChildItem "HKLM:\$capture") {
    if ((Get-ItemProperty $k.PSPath).DeviceState -ne 1) { continue }
    $p = Get-ItemProperty "$($k.PSPath)\Properties"
    $title = $p.'{a45c254e-df1c-4efd-8020-67d146a850e0},2' + ' (' + $p.'{b3f8fa53-0004-438e-9003-51a46e139bfc},6' + ')'
    if ($EndpointId) { $match = $k.PSChildName -eq $EndpointId } else { $match = $title -like "*$Microphone*" }
    if ($match) { [pscustomobject]@{ Id = $k.PSChildName; Title = $title } }
})
if ($found.Count -ne 1) { $found | Format-Table | Out-String | Write-Output; throw 'Choose one microphone with -Microphone "part of its name".' }
$mic = $found[0]
$fxPath = "HKLM:\$capture\$($mic.Id)\FxProperties"
if (-not (Test-Path $fxPath)) { Write-Warning 'This microphone does not support effects.'; exit 3 }

# The first slot that no other effect uses, closest to the device
$fxKey = Get-Item $fxPath
$values = $null
foreach ($name in 'EFX', 'MFX', 'SFX') {
    if ($Slot -and $Slot -ne $name) { continue }
    $n = @{ SFX = 5; MFX = 6; EFX = 7 }[$name]
    $current = $fxKey.GetValue("$effects,$n")
    if ($current -eq $clsid -or ($null -eq $current -and $null -eq $fxKey.GetValue("$modes,$n"))) {
        $Slot = $name; $values = "$effects,$n", "$modes,$n"; break
    }
}
if (-not $values) { Write-Warning 'Other effects use every suitable slot of this microphone.'; exit 2 }

$protection = (Get-ItemProperty $audio).DisableProtectedAudioDG
if ($null -eq $protection) { $protection = 2 } # 2 means that the value did not exist
$changed = [int][bool]$AllowUnsigned
if ($old.EndpointId) { $protection = if ($old.ProtectionBefore -gt 1) { 2 } else { $old.ProtectionBefore }; $changed = $changed -bor $old.ProtectionChanged }

Write-Output "Microphone:  $($mic.Title)"
if ($old.EndpointId) { Write-Output "Now used:    $($old.Microphone)" }
Write-Output "Effect slot: $Slot"
Write-Output "Files:       $program\PadlineApo.dll, $data\mix.bin"
Write-Output "Protection:  $(if ($AllowUnsigned) { 'DisableProtectedAudioDG will be set to 1' } else { 'unchanged' })"
Write-Output 'Audio in all apps stops for a few seconds while the audio services restart.'
if (-not $Install) { Write-Output 'Nothing was changed.'; exit 0 }

try {
    # Files. The library folder is writable by administrators only, because the audio service loads it.
    $dll = "$PSScriptRoot\PadlineApo.dll", "$PSScriptRoot\dist\PadlineApo.dll" | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $dll) { throw 'PadlineApo.dll was not found next to this script.' }
    New-Item -ItemType Directory -Force $program | Out-Null
    $target = "$program\PadlineApo.dll"
    $same = (Test-Path $target) -and (Get-FileHash $target).Hash -eq (Get-FileHash $dll).Hash
    if (-not $same) {
        # A library in use cannot be overwritten, but it can be renamed
        if (Test-Path $target) { Move-Item $target "$program\PadlineApo.$([guid]::NewGuid().ToString('N')).old" }
        Copy-Item $dll $target
    }
    if ($PSCommandPath -ne "$program\install.ps1") { Copy-Item $PSCommandPath "$program\install.ps1" -Force }
    if (-not $old.EndpointId -or -not (Test-Path "$data\mix.bin")) {
        if (Test-Path $data) { Remove-Item $data -Recurse -Force }
        New-Item -ItemType Directory $data | Out-Null
        icacls $data /setowner '*S-1-5-32-544' /q | Out-Null
        icacls $data /inheritance:r /grant '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' /q | Out-Null
        [IO.File]::WriteAllBytes("$data\mix.bin", (New-Object byte[] (64 + 32768 * 8)))
        icacls "$data\mix.bin" /grant '*S-1-5-32-545:(R,W)' '*S-1-5-19:(R,W)' /q | Out-Null
    }
    reg export "HKLM\$capture\$($mic.Id)" "$program\microphone-backup.reg" /y | Out-Null

    if ($old.EndpointId) { Remove-FromMicrophone $old }
    # Remember what to undo before changing the microphone
    Set-Value $state 'Microphone' $mic.Title
    Set-Value $state 'EndpointId' $mic.Id
    Set-Value $state 'Values' ([string[]]$values)
    Set-Value $state 'ProtectionBefore' ([int]$protection)
    Set-Value $state 'ProtectionChanged' ([int]$changed)

    Set-Value $classes '' 'Padline'
    Set-Value "$classes\InprocServer32" '' $target
    Set-Value "$classes\InprocServer32" 'ThreadingModel' 'Both'
    Set-Value $apos 'FriendlyName' 'Padline'
    Set-Value $apos 'Copyright' 'MIT License'
    Set-Value $apos 'APOInterface0' '{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}'
    $numbers = @{ MajorVersion = 1; MinorVersion = 0; Flags = 15; MinInputConnections = 1; MaxInputConnections = 1
                  MinOutputConnections = 1; MaxOutputConnections = 1; MaxInstances = -1; NumAPOInterfaces = 1 }
    foreach ($n in $numbers.Keys) { Set-Value $apos $n $numbers[$n] }
    $fx = Open-Fx $mic.Id
    $fx.SetValue($values[0], $clsid, 'String')
    $fx.SetValue($values[1], [string[]]$allModes, 'MultiString')
    $fx.Close()
    if ($AllowUnsigned) { Set-ItemProperty $audio DisableProtectedAudioDG 1 -Type DWord }
    Restart-Audio
    Remove-Item "$program\*.old" -ErrorAction SilentlyContinue
}
catch { Write-Warning "Failed, undoing: $_"; & $PSCommandPath -Uninstall; exit 1 }
Write-Output 'Padline effect installed.'
exit 0
