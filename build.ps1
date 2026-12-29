# Build ClaudeLimitWidget.exe with the C# compiler that ships with Windows. Close the widget first.
param([string]$Out = (Join-Path $PSScriptRoot 'ClaudeLimitWidget.exe'))
$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$fw\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 "/out:$Out" "/lib:$fw,$fw\WPF" `
    /r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll /r:System.Xaml.dll /r:System.Web.Extensions.dll `
    "/win32manifest:$PSScriptRoot\src\app.manifest" "$PSScriptRoot\src\LimitWidget.cs"
if ($LASTEXITCODE -ne 0) { throw "csc failed: $LASTEXITCODE" }
Get-FileHash $Out -Algorithm SHA256 | Select-Object Hash, Path
