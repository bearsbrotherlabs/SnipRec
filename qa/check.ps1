# Plays short tones and captures a test square, system sound and microphone.
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\.."
$d=New-Item -ItemType Directory -Path (Join-Path $env:TEMP ("SnipRec-sync-"+[guid]::NewGuid()))
Copy-Item NAudio.dll $d.FullName
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /r:System.Drawing.dll,System.Windows.Forms.dll,NAudio.dll /out:$d/Check.exe Recorder.cs qa\Check.cs
if($LASTEXITCODE){throw 'Compile failed'}
Push-Location $d.FullName
try {
    ffmpeg -v error -f lavfi -i "sine=frequency=997:duration=0.26" -af volume=0.55 qa-tone.wav
    if($LASTEXITCODE){throw 'Tone generation failed'}
    .\Check.exe
    if($LASTEXITCODE){throw 'Capture failed'}
    $clips=(Get-ChildItem test-output\*.mp4 | Sort-Object Name).FullName
    python "$PSScriptRoot\check-sync.py" $clips
    if($LASTEXITCODE){throw 'Timing check failed'}
} finally {Pop-Location}
