"""Voice warnings (voice/*.wav): Kokoro-82M stock voice bf_emma, a medium robot tint, then make-audio.py's onboard-computer finish.

Kokoro-82M (https://huggingface.co/hexgrad/Kokoro-82M) is Apache-2.0 and runs locally; nothing is sent anywhere.
Needs: pip install kokoro-onnx (Python 3.12), and kokoro-v1.0.onnx + voices-v1.0.bin from
https://github.com/thewh1teagle/kokoro-onnx/releases (model-files-v1.0).
    python tools/make-voice.py <folder with kokoro-v1.0.onnx and voices-v1.0.bin>
Approved 20 Dec 2026: voice bf_emma, robot amount 0.35 (option B, medium).
"""
import sys, tempfile, wave
from pathlib import Path
import numpy as np
from kokoro_onnx import Kokoro

ROOT = Path(__file__).resolve().parent.parent
VOICE, AMOUNT = "bf_emma", 0.35
LINES = {  # name: (text, make-audio.py mood, speed)
    "insufficient": ("Insufficient subspace charge.", "firm", 1.0),
    "emergency": ("Emergency braking!", "urgent", 1.12),
    "obstacle": ("Obstacle detected!", "urgent", 1.12),
}

# make-audio.py's helpers, without running its main().
_src = (ROOT / "tools" / "make-audio.py").read_text(encoding="utf-8")
_ns = {"__file__": str(ROOT / "tools" / "make-audio.py"), "__name__": "make_audio"}
exec(compile(_src.rsplit("\nmain()", 1)[0], "make-audio.py", "exec"), _ns)
SR, read, write, computer, fft_eq, highpass_mask, peak = (_ns[k] for k in ("SR", "read", "write", "computer", "fft_eq", "highpass_mask", "peak"))
TAU = 2 * np.pi


def robot(st, a):
    """Robot tint, 0 (none) to 1 (strong): ring modulation at 70 Hz, a 3.5 ms metallic comb, 12 kHz sample-and-hold grit."""
    x = st[0]
    t = np.arange(len(x)) / SR
    y = (1 - 0.45 * a) * x + 0.45 * a * x * np.sin(TAU * 70 * t)
    z = y.copy()
    for k, g in ((1, 0.55), (2, 0.3), (3, 0.16), (4, 0.08)):
        d = int(k * 0.0035 * SR)
        z[d:] += a * g * y[:-d]
    z = (1 - a) * z + a * np.repeat(z[::4], 4)[:len(z)]
    z = fft_eq(z, lambda f: highpass_mask(f, 150, 2))
    z = z / max(peak(z), 1e-9) * peak(x)
    return np.vstack([z, z])


def main():
    models = Path(sys.argv[1])
    k = Kokoro(str(models / "kokoro-v1.0.onnx"), str(models / "voices-v1.0.bin"))
    with tempfile.TemporaryDirectory() as tmp:
        for name, (text, mood, speed) in LINES.items():
            samples, rate = k.create(text, voice=VOICE, speed=speed, lang="en-gb")
            raw = Path(tmp) / f"{name}.wav"
            with wave.open(str(raw), "wb") as w:
                w.setnchannels(1), w.setsampwidth(2), w.setframerate(rate)
                w.writeframes((np.clip(samples, -1, 1) * 32767).astype("<i2").tobytes())
            write(ROOT / "voice" / f"{name}.wav", computer(robot(read(raw), AMOUNT), mood))
            print(name)
    print("written to", ROOT / "voice")


main()
