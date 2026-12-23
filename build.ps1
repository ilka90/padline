# Builds dist\Padline.exe with the C# compiler that ships with Windows.
$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
New-Item -ItemType Directory -Force "$PSScriptRoot\dist" | Out-Null
$refs = 'WPF\PresentationCore', 'WPF\PresentationFramework', 'WPF\WindowsBase', 'WPF\UIAutomationTypes', 'WPF\UIAutomationProvider',
        'System.Xaml', 'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms', 'System.Runtime.Serialization', 'System.Xml' |
        ForEach-Object { "/r:$fw\$_.dll" }
$sources = Get-ChildItem "$PSScriptRoot\src\*.cs" | ForEach-Object { $_.FullName }
& "$fw\csc.exe" /nologo /codepage:65001 /optimize+ /platform:x64 /target:winexe /warn:3 `
    "/out:$PSScriptRoot\dist\Padline.exe" "/win32icon:$PSScriptRoot\assets\padline.ico" "/resource:$PSScriptRoot\assets\padline.ico,padline.ico" "/win32manifest:$PSScriptRoot\app.manifest" `
    "/resource:$PSScriptRoot\src\Theme.xaml,Theme.xaml" "/resource:$PSScriptRoot\src\MainWindow.xaml,MainWindow.xaml" `
    $refs $sources
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# Padline runs the installer from its own folder
Copy-Item "$PSScriptRoot\install.ps1" "$PSScriptRoot\dist\install.ps1" -Force
Write-Output "Built dist\Padline.exe"
