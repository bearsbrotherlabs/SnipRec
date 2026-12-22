$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$framework="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
if (!(Test-Path NAudio.dll)) {throw 'Missing NAudio.dll'}
& "$framework\csc.exe" /nologo /optimize+ /target:winexe /out:SnapJaw.exe /win32icon:SnapJaw.ico /resource:NAudio.dll,SnapJaw.NAudio.dll /lib:"$framework\WPF" /r:PresentationFramework.dll,WindowsBase.dll,PresentationCore.dll,System.Xaml.dll,System.Windows.Forms.dll,System.Drawing.dll,NAudio.dll,System.Web.Extensions.dll Program.cs Bar.cs Recorder.cs Selection.cs Annotation.cs
if ($LASTEXITCODE) {throw 'Compilation failed'}
