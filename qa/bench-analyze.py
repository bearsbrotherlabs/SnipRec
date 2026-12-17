import json
import math
import os
import struct
import subprocess
import sys

import cv2
import numpy as np


def check_faststart(mp4_path):
    """Verify moov atom appears before mdat atom for web/Discord streaming compatibility."""
    moov_pos = None
    mdat_pos = None
    size_total = os.path.getsize(mp4_path)
    with open(mp4_path, "rb") as f:
        pos = 0
        while pos + 8 <= size_total:
            f.seek(pos)
            header = f.read(8)
            if len(header) < 8:
                break
            box_size, box_type = struct.unpack(">I4s", header)
            name = box_type.decode("ascii", errors="ignore")
            if box_size == 1:
                ext = f.read(8)
                if len(ext) < 8:
                    break
                box_size = struct.unpack(">Q", ext)[0]
            elif box_size == 0:
                box_size = size_total - pos
            if name == "moov" and moov_pos is None:
                moov_pos = pos
            elif name == "mdat" and mdat_pos is None:
                mdat_pos = pos
            if box_size < 8:
                break
            pos += box_size
    if moov_pos is None or mdat_pos is None:
        return False
    return moov_pos < mdat_pos


def probe_media(mp4_path):
    raw = subprocess.check_output(
        [
            "ffprobe",
            "-v",
            "error",
            "-print_format",
            "json",
            "-show_format",
            "-show_streams",
            mp4_path,
        ],
        text=True,
    )
    return json.loads(raw)


def parse_frac(s):
    if not s or s == "0/0":
        return 0.0
    if "/" in s:
        a, b = s.split("/", 1)
        b_f = float(b)
        return float(a) / b_f if b_f else 0.0
    return float(s)


def analyze_video(mp4_path):
    cap = cv2.VideoCapture(mp4_path)
    if not cap.isOpened():
        raise RuntimeError(f"Could not open video: {mp4_path}")

    flashes = []
    bright = False
    total_frames = 0
    unique_frames = 0
    prev_motion = None
    timestamps = []

    while True:
        ok, frame = cap.read()
        if not ok:
            break
        ts = cap.get(cv2.CAP_PROP_POS_MSEC)
        timestamps.append(ts)
        total_frames += 1

        # Top-left 80x80: flash cue
        cue_roi = frame[10:70, 10:70]
        now_bright = float(cue_roi.mean()) > 180.0
        if now_bright and not bright:
            flashes.append(ts)
        bright = now_bright

        # Next 80x80 (x=80..160): motion strip for real effective FPS
        motion_roi = frame[4:76, 84:156]
        if prev_motion is None:
            unique_frames += 1
            prev_motion = motion_roi.copy()
        else:
            diff = float(np.mean(np.abs(motion_roi.astype(np.int16) - prev_motion.astype(np.int16))))
            if diff > 1.5:
                unique_frames += 1
                prev_motion = motion_roi.copy()

    cap.release()

    duration_s = (timestamps[-1] - timestamps[0]) / 1000.0 if len(timestamps) >= 2 else 0.0
    deltas = np.diff(timestamps) if len(timestamps) >= 2 else np.array([0.0])
    return {
        "total_frames": total_frames,
        "unique_frames": unique_frames,
        "duration_s": duration_s,
        "container_fps": (total_frames / duration_s) if duration_s > 0 else 0.0,
        "effective_fps": (unique_frames / duration_s) if duration_s > 0 else 0.0,
        "dup_pct": ((total_frames - unique_frames) / total_frames * 100.0) if total_frames > 0 else 0.0,
        "frame_gap_p50_ms": float(np.percentile(deltas, 50)),
        "frame_gap_p95_ms": float(np.percentile(deltas, 95)),
        "frame_gap_max_ms": float(np.max(deltas)),
        "flashes_ms": flashes,
    }


def analyze_audio(mp4_path, expected_cues):
    data = subprocess.check_output(
        [
            "ffmpeg",
            "-v",
            "error",
            "-i",
            mp4_path,
            "-vn",
            "-ar",
            "48000",
            "-ac",
            "1",
            "-f",
            "f32le",
            "-",
        ]
    )
    a = np.frombuffer(data, dtype="<f4")
    if a.size == 0:
        return {"rms_dbfs": -120.0, "peak_dbfs": -120.0, "clipped_samples": 0, "tones_ms": []}

    rms = float(np.sqrt(np.mean(a * a)))
    peak = float(np.max(np.abs(a)))
    rms_db = 20.0 * math.log10(max(rms, 1e-9))
    peak_db = 20.0 * math.log10(max(peak, 1e-9))
    clipped = int(np.sum(np.abs(a) >= 0.99))

    tones = []
    if expected_cues > 0 and a.size >= 480:
        n_blocks = a.size // 480
        blocks = a[: n_blocks * 480].reshape(-1, 480)
        idx = np.arange(480) / 48000.0
        mag = np.abs(blocks @ np.exp(-2j * np.pi * 997 * idx)) / 240.0
        bg_lo = np.abs(blocks @ np.exp(-2j * np.pi * 830 * idx)) / 240.0
        bg_hi = np.abs(blocks @ np.exp(-2j * np.pi * 1170 * idx)) / 240.0
        active = ((mag > 0.015) & (mag > 2.5 * (bg_lo + bg_hi + 1e-6))).astype(int)
        if active.size >= 6:
            sustained = (np.convolve(active, np.ones(6), "valid") >= 6).astype(int)
            tones = (np.flatnonzero(np.diff(np.r_[0, sustained]) == 1) * 10.0).tolist()

    return {
        "rms_dbfs": rms_db,
        "peak_dbfs": peak_db,
        "clipped_samples": clipped,
        "tones_ms": tones,
    }


def badge(ok, warn=False):
    if ok:
        return "PASS"
    return "WARN" if warn else "FAIL"


def main():
    if len(sys.argv) < 2:
        sys.exit("Usage: bench-analyze.py <metrics.json> [idle.json]")

    with open(sys.argv[1], "r", encoding="utf-8-sig") as f:
        m = json.load(f)

    idle = None
    if len(sys.argv) >= 3 and os.path.exists(sys.argv[2]):
        with open(sys.argv[2], "r", encoding="utf-8-sig") as f:
            idle = json.load(f)

    mp4 = m["mp4_path"]
    probe = probe_media(mp4)
    v_stream = next((s for s in probe.get("streams", []) if s.get("codec_type") == "video"), None)
    a_stream = next((s for s in probe.get("streams", []) if s.get("codec_type") == "audio"), None)

    faststart = check_faststart(mp4)
    vid = analyze_video(mp4)
    aud = analyze_audio(mp4, m.get("expected_cues", 0)) if a_stream else None

    v_codec = v_stream.get("codec_name") if v_stream else "none"
    pix_fmt = v_stream.get("pix_fmt") if v_stream else "none"
    a_codec = a_stream.get("codec_name") if a_stream else "none"
    a_rate = int(a_stream.get("sample_rate", 0)) if a_stream else 0
    a_ch = int(a_stream.get("channels", 0)) if a_stream else 0
    bitrate_mbps = float(probe.get("format", {}).get("bit_rate", 0)) / 1_000_000.0

    web_compat = (
        v_codec == "h264"
        and pix_fmt == "yuv420p"
        and faststart
        and (a_stream is None or (a_codec == "aac" and a_rate == 48000 and a_ch == 2))
    )

    target_fps = m["target_fps"]
    eff_ratio = vid["effective_fps"] / target_fps if target_fps else 0.0

    # Compute A/V sync start vs end
    sync_summary = "N/A (system audio off)"
    sync_status = "PASS"
    drift_ms = None
    lags = []
    if aud and m.get("expected_cues", 0) > 0:
        flashes = vid["flashes_ms"]
        tones = aud["tones_ms"]
        if len(flashes) == len(tones) and len(flashes) >= 2:
            lags = [round(t - fl, 1) for t, fl in zip(tones, flashes)]
            half = len(lags) // 2
            start_lag = float(np.mean(lags[:half]))
            end_lag = float(np.mean(lags[half:]))
            drift_ms = round(end_lag - start_lag, 1)
            max_abs = max(abs(x) for x in lags)
            sync_status = badge(max_abs <= 85 and abs(drift_ms) <= 40, warn=(max_abs <= 120))
            sync_summary = (
                f"lags={lags} ms | start={start_lag:+.1f} ms, end={end_lag:+.1f} ms, drift={drift_ms:+.1f} ms"
            )
        else:
            sync_status = "WARN"
            sync_summary = f"cue mismatch: flashes={len(flashes)}, tones={len(tones)}"

    print("\n================ SnipRec Benchmark Scorecard ================")
    print(f"Clip      : {mp4}")
    print(
        f"Config    : {m['width']}x{m['height']} @ {target_fps} fps | "
        f"{m['duration_actual_s']:.1f}s | sys={m['system_audio']} mic={m['mic_audio']} | "
        f"{m['logical_cores']} logical cores"
    )
    print("-------------------------------------------------------------")

    if idle and idle.get("running"):
        idle_ok = idle["cpu_pct"] < 1.0 and idle["ram_mb"] < 100.0
        print(
            f"[{badge(idle_ok, warn=True)}] Idle Tray     : "
            f"CPU={idle['cpu_pct']:.2f}% | RAM={idle['ram_mb']:.1f} MB | Handles={idle['handles']}"
        )
    else:
        print("[INFO] Idle Tray     : SnipRec.exe not running in tray (skipped)")

    fps_ok = eff_ratio >= 0.90
    fps_warn = eff_ratio >= 0.70
    print(
        f"[{badge(fps_ok, warn=fps_warn)}] Real FPS      : "
        f"{vid['effective_fps']:.1f} / {target_fps} fps unique ({vid['dup_pct']:.1f}% dup) | "
        f"p95 gap={vid['frame_gap_p95_ms']:.1f} ms, max={vid['frame_gap_max_ms']:.1f} ms"
    )

    print(f"[{sync_status}] A/V Sync      : {sync_summary}")

    if aud:
        aud_ok = aud["clipped_samples"] == 0 and aud["rms_dbfs"] > -80.0
        print(
            f"[{badge(aud_ok, warn=True)}] Audio Health  : "
            f"RMS={aud['rms_dbfs']:.1f} dBFS | Peak={aud['peak_dbfs']:.1f} dBFS | "
            f"Clipped={aud['clipped_samples']}"
        )

    cpu_ok = m["avg_cpu_pct"] < 35.0
    cpu_warn = m["avg_cpu_pct"] < 60.0
    print(
        f"[{badge(cpu_ok, warn=cpu_warn)}] Active Load   : "
        f"CPU avg={m['avg_cpu_pct']:.1f}% peak={m['peak_cpu_pct']:.1f}% | "
        f"RAM avg={m['avg_ram_mb']:.1f} MB peak={m['peak_ram_mb']:.1f} MB"
    )

    mux_ok = m["save_mux_ms"] < 5000.0
    print(
        f"[{badge(mux_ok, warn=True)}] Latency/Disk  : "
        f"start={m['start_latency_ms']:.0f} ms | stop={m['end_latency_ms']:.0f} ms | "
        f"mux/save={m['save_mux_ms'] / 1000.0:.2f}s | temp={m['peak_temp_disk_mb']:.1f} MB -> MP4={m['output_mp4_mb']:.2f} MB ({bitrate_mbps:.2f} Mbps)"
    )

    print(
        f"[{badge(web_compat)}] Web/Discord   : "
        f"video={v_codec}/{pix_fmt} | audio={a_codec}/{a_rate}Hz/{a_ch}ch | faststart={faststart}"
    )
    print("=============================================================\n")

    report = {
        "metrics": m,
        "idle": idle,
        "video": vid,
        "audio": aud,
        "compat": {
            "video_codec": v_codec,
            "pix_fmt": pix_fmt,
            "audio_codec": a_codec,
            "audio_rate": a_rate,
            "audio_channels": a_ch,
            "faststart": faststart,
            "bitrate_mbps": round(bitrate_mbps, 3),
            "web_compat": web_compat,
        },
        "sync": {
            "lags_ms": lags,
            "drift_ms": drift_ms,
            "status": sync_status,
        },
    }
    report_path = os.path.join(os.path.dirname(sys.argv[1]), "report.json")
    with open(report_path, "w", encoding="utf-8") as f:
        json.dump(report, f, indent=2)
    print(f"Full report saved to: {report_path}")


if __name__ == "__main__":
    main()
