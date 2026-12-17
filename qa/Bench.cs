using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

class BenchForm : Form {
    public bool FlashOn;
    public int Tick;
    public BenchForm(Rectangle bounds) {
        TopMost = true;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = bounds;
        BackColor = Color.Black;
        DoubleBuffered = true;
        ShowInTaskbar = false;
    }
    protected override void OnPaint(PaintEventArgs e) {
        var g = e.Graphics;
        // Left 80x80: sync flash cue (pure black or pure white)
        using (var b = new SolidBrush(FlashOn ? Color.White : Color.Black)) {
            g.FillRectangle(b, 0, 0, 80, 80);
        }
        // Right 80x80: high-contrast 100 Hz motion strip for real-FPS detection
        g.FillRectangle(Brushes.Black, 80, 0, 80, 80);
        int x = 80 + ((Tick * 5) % 72);
        g.FillRectangle(Brushes.Lime, x, 4, 8, 72);
        // Secondary alternating block so even wrap-around ticks differ
        int c = (Tick * 37) % 256;
        using (var b = new SolidBrush(Color.FromArgb(c, 255 - c, (c * 3) % 256))) {
            g.FillRectangle(b, 80, 60, 80, 20);
        }
    }
}

class Bench {
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint uPeriod);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint uPeriod);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    static long DirBytes(string path) {
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        try {
            foreach (var f in Directory.GetFiles(path, "*", SearchOption.AllDirectories)) {
                try { total += new FileInfo(f).Length; } catch {}
            }
        } catch {}
        return total;
    }

    static double TotalProcCpuMs(DateTime benchStart, out double totalRamMb, out int ffmpegCount) {
        double cpuMs = 0;
        long ramBytes = 0;
        ffmpegCount = 0;
        var self = Process.GetCurrentProcess();
        self.Refresh();
        cpuMs += self.TotalProcessorTime.TotalMilliseconds;
        ramBytes += self.WorkingSet64;
        foreach (var p in Process.GetProcessesByName("ffmpeg")) {
            try {
                if (p.StartTime >= benchStart.AddSeconds(-1)) {
                    cpuMs += p.TotalProcessorTime.TotalMilliseconds;
                    ramBytes += p.WorkingSet64;
                    ffmpegCount++;
                }
            } catch {}
            finally { p.Dispose(); }
        }
        totalRamMb = ramBytes / (1024.0 * 1024.0);
        return cpuMs;
    }

    [STAThread]
    static void Main(string[] args) {
        SetProcessDPIAware();
        int durationSec = 180;
        int fps = 60;
        int reqW = 1920;
        int reqH = 1080;
        bool useSystem = true;
        bool useMic = true;
        string outDir = Path.GetFullPath("bench-output");

        for (int i = 0; i < args.Length; i++) {
            string a = args[i].ToLowerInvariant();
            if (a == "--duration" && i + 1 < args.Length) durationSec = int.Parse(args[++i], CultureInfo.InvariantCulture);
            else if (a == "--fps" && i + 1 < args.Length) fps = int.Parse(args[++i], CultureInfo.InvariantCulture);
            else if (a == "--width" && i + 1 < args.Length) reqW = int.Parse(args[++i], CultureInfo.InvariantCulture);
            else if (a == "--height" && i + 1 < args.Length) reqH = int.Parse(args[++i], CultureInfo.InvariantCulture);
            else if (a == "--no-system") useSystem = false;
            else if (a == "--no-mic") useMic = false;
            else if (a == "--out" && i + 1 < args.Length) outDir = Path.GetFullPath(args[++i]);
        }

        if (durationSec < 10) durationSec = 10;

        var screen = Screen.PrimaryScreen.Bounds;
        int capW = Math.Min(reqW, screen.Width) & ~1;
        int capH = Math.Min(reqH, screen.Height) & ~1;
        var capRect = new Rectangle(screen.X, screen.Y, capW, capH);

        Directory.CreateDirectory(outDir);
        Recorder.Folder = outDir;

        var form = new BenchForm(new Rectangle(capRect.X, capRect.Y, 160, 80));
        form.Show();
        Application.DoEvents();

        var tone = new SoundPlayer("bench-tone.wav");
        tone.Load();
        // Warm up audio endpoint before capture
        if (useSystem) tone.PlaySync();

        // Schedule 2 cues near start and 2 cues near end (seconds from capture start)
        var cueTimes = new List<double> { 1.5, 3.5, durationSec - 3.5, durationSec - 1.5 };
        int nextCue = 0;
        double flashEndSec = -1;

        var cpuSamples = new List<double>();
        var ramSamples = new List<double>();
        double peakDiskMb = 0;

        DateTime benchStart = DateTime.Now;
        int cores = Environment.ProcessorCount;

        timeBeginPeriod(1);
        string mp4Path = "";
        double startMs = 0;
        double endMs = 0;
        double saveMs = 0;
        double actualCaptureSec = 0;

        try {
            var rec = new Recorder();
            var swStart = Stopwatch.StartNew();
            rec.Start(capRect, fps, true, useSystem, useMic);
            startMs = swStart.Elapsed.TotalMilliseconds;

            var sw = Stopwatch.StartNew();
            double lastTickMs = -100;
            double lastSampleMs = 0;
            double prevRam;
            int ffCount;
            double prevCpuMs = TotalProcCpuMs(benchStart, out prevRam, out ffCount);

            while (sw.Elapsed.TotalSeconds < durationSec) {
                double nowMs = sw.Elapsed.TotalMilliseconds;
                double nowSec = nowMs / 1000.0;

                if (nextCue < cueTimes.Count && nowSec >= cueTimes[nextCue]) {
                    if (useSystem) tone.Play();
                    form.FlashOn = true;
                    flashEndSec = nowSec + 0.26;
                    form.Tick++;
                    form.Invalidate();
                    form.Update();
                    nextCue++;
                } else if (form.FlashOn && nowSec >= flashEndSec) {
                    form.FlashOn = false;
                    form.Tick++;
                    form.Invalidate();
                    form.Update();
                } else if (nowMs - lastTickMs >= 10.0) {
                    form.Tick++;
                    form.Invalidate();
                    form.Update();
                    lastTickMs = nowMs;
                }

                if (nowMs - lastSampleMs >= 500.0) {
                    double ramMb;
                    int ffc;
                    double curCpuMs = TotalProcCpuMs(benchStart, out ramMb, out ffc);
                    double wallDelta = nowMs - lastSampleMs;
                    double cpuPct = ((curCpuMs - prevCpuMs) / (wallDelta * cores)) * 100.0;
                    if (cpuPct < 0) cpuPct = 0;
                    if (cpuPct > 100) cpuPct = 100;
                    cpuSamples.Add(cpuPct);
                    ramSamples.Add(ramMb);
                    double diskMb = DirBytes(rec.dir) / (1024.0 * 1024.0);
                    if (diskMb > peakDiskMb) peakDiskMb = diskMb;
                    prevCpuMs = curCpuMs;
                    lastSampleMs = nowMs;
                }

                Application.DoEvents();
                Thread.Sleep(2);
            }

            actualCaptureSec = sw.Elapsed.TotalSeconds;

            var swEnd = Stopwatch.StartNew();
            rec.End();
            endMs = swEnd.Elapsed.TotalMilliseconds;

            // Measure final temp dir size right before Save() deletes it
            double preSaveDiskMb = DirBytes(rec.dir) / (1024.0 * 1024.0);
            if (preSaveDiskMb > peakDiskMb) peakDiskMb = preSaveDiskMb;

            var swSave = Stopwatch.StartNew();
            mp4Path = rec.Save();
            saveMs = swSave.Elapsed.TotalMilliseconds;
        } finally {
            timeEndPeriod(1);
            form.Close();
        }

        double avgCpu = 0, peakCpu = 0;
        foreach (var v in cpuSamples) { avgCpu += v; if (v > peakCpu) peakCpu = v; }
        if (cpuSamples.Count > 0) avgCpu /= cpuSamples.Count;

        double avgRam = 0, peakRam = 0;
        foreach (var v in ramSamples) { avgRam += v; if (v > peakRam) peakRam = v; }
        if (ramSamples.Count > 0) avgRam /= ramSamples.Count;

        double mp4Mb = File.Exists(mp4Path) ? new FileInfo(mp4Path).Length / (1024.0 * 1024.0) : 0;

        // Emit machine-readable JSON to metrics.json in outDir
        string json = string.Format(CultureInfo.InvariantCulture,
            "{{\n" +
            "  \"mp4_path\": \"{0}\",\n" +
            "  \"width\": {1},\n" +
            "  \"height\": {2},\n" +
            "  \"target_fps\": {3},\n" +
            "  \"duration_requested_s\": {4},\n" +
            "  \"duration_actual_s\": {5:F2},\n" +
            "  \"system_audio\": {6},\n" +
            "  \"mic_audio\": {7},\n" +
            "  \"logical_cores\": {8},\n" +
            "  \"start_latency_ms\": {9:F1},\n" +
            "  \"end_latency_ms\": {10:F1},\n" +
            "  \"save_mux_ms\": {11:F1},\n" +
            "  \"avg_cpu_pct\": {12:F1},\n" +
            "  \"peak_cpu_pct\": {13:F1},\n" +
            "  \"avg_ram_mb\": {14:F1},\n" +
            "  \"peak_ram_mb\": {15:F1},\n" +
            "  \"peak_temp_disk_mb\": {16:F1},\n" +
            "  \"output_mp4_mb\": {17:F2},\n" +
            "  \"expected_cues\": {18}\n" +
            "}}\n",
            mp4Path.Replace("\\", "\\\\"),
            capW, capH, fps, durationSec, actualCaptureSec,
            useSystem ? "true" : "false",
            useMic ? "true" : "false",
            cores,
            startMs, endMs, saveMs,
            avgCpu, peakCpu, avgRam, peakRam, peakDiskMb, mp4Mb,
            useSystem ? cueTimes.Count : 0
        );

        string metricsPath = Path.Combine(outDir, "metrics.json");
        File.WriteAllText(metricsPath, json);
        Console.WriteLine(metricsPath);
    }
}
