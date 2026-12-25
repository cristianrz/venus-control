# Builds VenusControl2.exe with the C# compiler that ships with Windows. No downloads needed.
param([switch]$Tests)
$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$refs = 'System.dll', 'System.Core.dll', 'System.Xaml.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll' | ForEach-Object { "/r:$fw\$_" }
$src = 'Hid.cs', 'Mouse.cs', 'Model.cs', 'App.cs', 'MacroPage.cs' | ForEach-Object { "$PSScriptRoot\src\$_" }
# WPF finds built-in fonts in a resource set named after the exe.
function New-FontResource($assembly) {
    $path = Join-Path ([IO.Path]::GetTempPath()) "$assembly.g.resources"
    $w = New-Object System.Resources.ResourceWriter $path
    foreach ($f in Get-ChildItem "$PSScriptRoot\assets\fonts\*.ttf") { $w.AddResource("fonts/$($f.Name.ToLower())", [IO.Stream](New-Object IO.MemoryStream (, [IO.File]::ReadAllBytes($f.FullName)))) }
    $w.Close(); "/resource:$path,$assembly.g.resources"
}
$common = @("/win32icon:$PSScriptRoot\assets\venus.ico", '/nologo', '/optimize+', '/platform:x64', "/resource:$PSScriptRoot\src\Window.xaml,Window.xaml", "/resource:$PSScriptRoot\assets\venus.ico,venus.ico") + $refs
& "$fw\csc.exe" /target:winexe "/out:$PSScriptRoot\VenusControl2.exe" /main:VenusControl.Program (New-FontResource VenusControl2) @common $src
if ($LASTEXITCODE) { throw 'Build failed' }
if ($Tests) {
    & "$fw\csc.exe" /target:exe "/out:$PSScriptRoot\tests\Tests.exe" /main:VenusControl.Tests (New-FontResource Tests) @common $src "$PSScriptRoot\tests\Tests.cs"
    if ($LASTEXITCODE) { throw 'Test build failed' }
}
'Build finished'
