$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
$framework="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
if (!(Test-Path NAudio.dll)) {throw 'Missing NAudio.dll'}
& "$framework\csc.exe" /nologo /optimize+ /target:winexe /out:MenuTest.exe /main:Smoke tests\MenuTest.cs /win32icon:SnipRec.ico /lib:"$framework\WPF" /r:PresentationFramework.dll,WindowsBase.dll,PresentationCore.dll,System.Xaml.dll,System.Windows.Forms.dll,System.Drawing.dll,NAudio.dll,System.Web.Extensions.dll Bar.cs Recorder.cs Selection.cs Annotation.cs
if ($LASTEXITCODE) {throw 'Compilation failed'}


