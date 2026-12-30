# Builds ClaudeUsageWidget.exe with the C# compiler that comes with Windows.
param([string]$Out = (Join-Path $PSScriptRoot 'ClaudeUsageWidget.exe'))
$ErrorActionPreference = 'Stop'
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$src = Join-Path $PSScriptRoot 'src'
& "$net\csc.exe" /nologo /target:winexe /optimize+ /warn:4 `
    "/out:$Out" `
    "/win32manifest:$src\app.manifest" "/win32icon:$src\app.ico" `
    "/resource:$src\Widget.xaml,Widget.xaml" `
    "/resource:$src\Settings.xaml,Settings.xaml" `
    "/lib:$net,$net\WPF" `
    /r:System.dll /r:System.Core.dll /r:System.Xaml.dll /r:System.Web.Extensions.dll `
    /r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll `
    "$src\ClaudeUsageWidget.cs"
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
Write-Host "Built $Out"
