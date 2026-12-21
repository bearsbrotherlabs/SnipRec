param(
    [switch]$Visible
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$framework = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $framework 'csc.exe'
$refs = 'PresentationFramework.dll,WindowsBase.dll,PresentationCore.dll,System.Xaml.dll,System.Windows.Forms.dll,System.Drawing.dll,NAudio.dll,System.Web.Extensions.dll'

if (!(Test-Path (Join-Path $repoRoot 'NAudio.dll'))) { throw 'Missing NAudio.dll' }

$workDir = Join-Path $env:TEMP ('SnipRec-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workDir | Out-Null

try {
    # 1. Build StateMachineTest.exe in %TEMP%
    Copy-Item (Join-Path $repoRoot 'NAudio.dll') $workDir
    $testExe = Join-Path $workDir 'StateMachineTest.exe'
    & $csc /nologo /out:$testExe /main:StateMachineTest `
        /lib:"$framework\WPF" /r:$refs `
        (Join-Path $repoRoot 'tests\StateMachineTest.cs') `
        (Join-Path $repoRoot 'Bar.cs') `
        (Join-Path $repoRoot 'Selection.cs') `
        (Join-Path $repoRoot 'Recorder.cs') `
        (Join-Path $repoRoot 'Annotation.cs')
    if ($LASTEXITCODE) { throw 'StateMachineTest compilation failed' }

    # 2. Run StateMachineTest.exe on a hidden Win32 desktop (or current desktop with -Visible)
    if ($Visible) {
        & $testExe
        if ($LASTEXITCODE) { throw "StateMachineTest failed (exit $LASTEXITCODE)" }
    } else {
        Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class HiddenDesktopRunner {
    const uint GENERIC_ALL = 0x10000000;
    const uint STARTF_USESTDHANDLES = 0x00000100;
    const uint HANDLE_FLAG_INHERIT = 0x00000001;
    const uint INFINITE = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)]
    struct SECURITY_ATTRIBUTES {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO {
        public int cb;
        public string lpReserved;
        public string lpDesktop;
        public string lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDesktop(string name, IntPtr dev, IntPtr devMode, uint flags, uint access, IntPtr sa);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool CloseDesktop(IntPtr hDesktop);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CreatePipe(out IntPtr hRead, out IntPtr hWrite, ref SECURITY_ATTRIBUTES sa, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string app, string cmd, IntPtr procAttr, IntPtr threadAttr,
        bool inheritHandles, uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint WaitForSingleObject(IntPtr hHandle, uint ms);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetExitCodeProcess(IntPtr hProcess, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

    public static int Run(string exePath, string workDir, out string output) {
        string deskName = "SnipRecTest_" + Guid.NewGuid().ToString("N");
        IntPtr hDesk = CreateDesktop(deskName, IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
        if (hDesk == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)), bInheritHandle = true };
        IntPtr hRead, hWrite;
        if (!CreatePipe(out hRead, out hWrite, ref sa, 0)) {
            int err = Marshal.GetLastWin32Error();
            CloseDesktop(hDesk);
            throw new System.ComponentModel.Win32Exception(err);
        }
        SetHandleInformation(hRead, HANDLE_FLAG_INHERIT, 0);

        var si = new STARTUPINFO {
            cb = Marshal.SizeOf(typeof(STARTUPINFO)),
            lpDesktop = deskName,
            dwFlags = (int)STARTF_USESTDHANDLES,
            hStdOutput = hWrite,
            hStdError = hWrite
        };
        PROCESS_INFORMATION pi;
        bool ok = CreateProcess(exePath, "\"" + exePath + "\"", IntPtr.Zero, IntPtr.Zero, true, 0, IntPtr.Zero, workDir, ref si, out pi);
        int createErr = Marshal.GetLastWin32Error();
        CloseHandle(hWrite);

        if (!ok) {
            CloseHandle(hRead);
            CloseDesktop(hDesk);
            throw new System.ComponentModel.Win32Exception(createErr);
        }

        using (var fs = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(hRead, true), FileAccess.Read))
        using (var sr = new StreamReader(fs, Encoding.UTF8)) {
            output = sr.ReadToEnd();
        }
        WaitForSingleObject(pi.hProcess, INFINITE);
        uint code;
        GetExitCodeProcess(pi.hProcess, out code);
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        CloseDesktop(hDesk);
        return (int)code;
    }
}
'@
        $out = ''
        $code = [HiddenDesktopRunner]::Run($testExe, $workDir, [ref]$out)
        if ($out) { Write-Host $out.TrimEnd() }
        if ($code -ne 0) { throw "StateMachineTest failed on hidden desktop (exit $code)" }
    }

    # 3. Verify single-file embedded NAudio.dll loading (Program.cs) with no loose NAudio.dll
    $embedDir = Join-Path $workDir 'embed-check'
    New-Item -ItemType Directory -Path $embedDir | Out-Null
    $probeCs = Join-Path $embedDir 'EmbedProbe.cs'
    @'
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
class EmbedProbe {
    static int Main() {
        var resolver = typeof(Program).GetMethod("ResolveEmbedded", BindingFlags.Static | BindingFlags.NonPublic);
        AppDomain.CurrentDomain.AssemblyResolve += (ResolveEventHandler)Delegate.CreateDelegate(typeof(ResolveEventHandler), resolver);
        return LoadNAudio();
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int LoadNAudio() {
        var fmt = new NAudio.Wave.WaveFormat(48000, 16, 2);
        if (fmt.SampleRate != 48000) return 1;
        Console.WriteLine("PASS: embedded NAudio.dll resolved standalone");
        return 0;
    }
}
'@ | Set-Content -Path $probeCs -Encoding UTF8

    $probeExe = Join-Path $embedDir 'EmbedProbe.exe'
    & $csc /nologo /out:$probeExe /main:EmbedProbe `
        /resource:"$(Join-Path $repoRoot 'NAudio.dll'),SnipRec.NAudio.dll" `
        /r:"$(Join-Path $repoRoot 'NAudio.dll')" `
        /lib:"$framework\WPF" /r:$refs `
        $probeCs `
        (Join-Path $repoRoot 'Program.cs') `
        (Join-Path $repoRoot 'Bar.cs') `
        (Join-Path $repoRoot 'Selection.cs') `
        (Join-Path $repoRoot 'Recorder.cs') `
        (Join-Path $repoRoot 'Annotation.cs')
    if ($LASTEXITCODE) { throw 'EmbedProbe compilation failed' }

    & $probeExe
    if ($LASTEXITCODE) { throw "Embedded NAudio.dll check failed (exit $LASTEXITCODE)" }
} finally {
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $workDir
}
