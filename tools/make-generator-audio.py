# Subspace Field Generator audio: three original, procedurally synthesized assets (numpy only, no samples, no third-party material).
#   python tools/make-generator-audio.py     writes audio/generator_*.wav (mono 48 kHz 16-bit, plugin assets)
#                                            and planning/previews/audio/generator/*.wav (listening previews)
# Deterministic (fixed seeds). The warp audio set (tools/make-audio.py) is not touched.
#
#   generator_startup.wav      electrical activation (zap, relay clack, energising chirp) then mechanical spin-up (gear ratchets
#                              accelerating with the whirr). Length = the rings' spin-up time at pitch 1.
#   generator_charge_loop.wav  8 s seamless loop: electrical hum on 80 Hz with slow beating, subtle mechanical resonance bands.
#   generator_shutdown.wav     power-off tick and a falling chirp, then the whirr and ratchets slowing to nothing. Length = the
#                              rings' spin-down time at pitch 1. The loop's own fading supplies the dying electrical hum.
# Timing assumes the block's ring animation (mod: AngularSpeed 300 max, speedup 120, slowdown 80 per second): 2.5 s up, 3.75 s down.
import wave
from pathlib import Path
import numpy as np

SR = 48000
TAU = 2 * np.pi
ROOT = Path(__file__).resolve().parent.parent
SPIN_UP, SPIN_DOWN, LOOP = 2.5, 3.75, 8.0


def band_noise(n, lo, hi, seed):
    """Random-phase band-limited noise built in the frequency domain: exactly periodic over n samples."""
    rng = np.random.default_rng(seed)
    f = np.fft.rfftfreq(n, 1 / SR)
    spec = np.where((f >= lo) & (f <= hi), 1.0, 0.0) * np.exp(1j * rng.uniform(0, TAU, f.size))
    spec[0] = 0
    x = np.fft.irfft(spec, n)
    return x / np.max(np.abs(x))


def fade(x, a=0.005, b=0.05):
    x = x.copy()
    na, nb = int(a * SR), int(b * SR)
    if na:
        x[:na] *= np.sin(np.linspace(0, np.pi / 2, na)) ** 2
    if nb:
        x[-nb:] *= np.cos(np.linspace(0, np.pi / 2, nb)) ** 2
    return x


def rms_to(x, db):
    return x * (10 ** (db / 20) / np.sqrt(np.mean(x ** 2)))


def peak_limit(x, db=-1.0):
    ceiling = 10 ** (db / 20)
    return ceiling * np.tanh(x / ceiling) if np.max(np.abs(x)) > ceiling else x


def whirr(speed, seed):
    """Mechanical whirr for a speed curve in 0..1: stacked tone gliding 28 -> 230 Hz with harmonics, plus bearing noise."""
    f0 = 28 + 202 * speed
    ph = TAU * np.cumsum(f0) / SR
    tone = sum(np.sin(k * ph) * a for k, a in ((1, 1.0), (2, 0.6), (3, 0.45), (4, 0.3), (5, 0.2), (7, 0.1)))
    tone = tone * (1 - 0.18 + 0.18 * np.sin(TAU * np.cumsum(3 + 24 * speed) / SR))      # blade-pass flutter follows the speed
    noise = band_noise(speed.size, 120, 2600, seed) * (0.25 + 0.75 * speed)             # bearing wash brightens as it turns
    return tone * 0.5 + noise * 0.55


def ratchets(speed, seed, strength):
    """Gear ratchet clicks: pulse rate follows the speed (3 -> 26 Hz), each a short bright tick with a little jitter."""
    rng = np.random.default_rng(seed)
    n = speed.size
    out = np.zeros(n)
    size = int(0.012 * SR)
    click = band_noise(size, 900, 4200, seed + 1) * np.hanning(size) ** 2
    phase = np.cumsum(3 + 23 * speed) / SR
    for i in np.flatnonzero(np.diff(np.floor(phase)) > 0):
        j = min(n - size, max(0, i + int(rng.integers(-60, 60))))
        out[j:j + size] += click * (0.6 + 0.4 * rng.random()) * (0.3 + 0.7 * speed[i])
    return out * strength


def startup():
    n = int(2.9 * SR)
    t = np.arange(n) / SR
    speed = np.clip(t / SPIN_UP, 0, 1)                      # linear ramp, like the native animation
    gate = np.clip((t - 0.12) / 0.5, 0, 1)
    mech = (whirr(speed, 7) * (0.12 + 0.88 * speed ** 1.3) + ratchets(speed, 11, 1.3)) * gate
    mech *= np.where(t > SPIN_UP, np.cos(np.clip((t - SPIN_UP) / 0.4, 0, 1) * np.pi / 2) ** 2, 1.0)   # settle into the loop
    zap = band_noise(n, 1500, 9500, 21) * np.exp(-t / 0.035) * 0.9
    arcs = np.zeros(n)
    rng = np.random.default_rng(23)
    for _ in range(14):
        at, ln = int(rng.uniform(0.0, 0.22) * SR), int(rng.uniform(0.002, 0.007) * SR)
        arcs[at:at + ln] += band_noise(ln, 2500, 11000, int(rng.integers(0, 10 ** 6))) * rng.uniform(0.3, 0.9)
    clack = np.sin(TAU * 150 * t) * np.exp(-t / 0.018) * 0.9 + band_noise(n, 300, 1800, 25) * np.exp(-t / 0.012) * 0.7
    chirp_f = 180 * (1200 / 180) ** np.clip(t / 0.3, 0, 1)
    chirp = np.sin(TAU * np.cumsum(chirp_f) / SR) * np.exp(-t / 0.22) * np.clip(t / 0.01, 0, 1) * 0.28
    x = mech + zap + arcs * 0.5 + clack + chirp
    return fade(x / np.max(np.abs(x)) * 0.8, 0.001, 0.12)


def shutdown():
    n = int(3.95 * SR)
    t = np.arange(n) / SR
    speed = np.clip(1 - t / SPIN_DOWN, 0, 1)
    gate = np.clip((SPIN_DOWN + 0.1 - t) / 0.35, 0, 1)
    mech = (whirr(speed, 9) * (0.1 + 0.9 * speed ** 1.2) + ratchets(speed, 13, 1.0)) * gate
    tick = band_noise(n, 400, 3000, 27) * np.exp(-t / 0.01) * 0.6 + np.sin(TAU * 110 * t) * np.exp(-t / 0.02) * 0.6
    drop_f = 900 * (110 / 900) ** np.clip(t / 0.35, 0, 1)
    drop = np.sin(TAU * np.cumsum(drop_f) / SR) * np.exp(-t / 0.2) * 0.22
    x = mech * np.clip(t / 0.03, 0, 1) + tick + drop
    return fade(x / np.max(np.abs(x)) * 0.75, 0.001, 0.15)


def charge_loop():
    n = int(LOOP * SR)
    t = np.arange(n) / SR
    cycles = lambda f: np.round(f * LOOP) / LOOP      # every partial completes whole cycles: the loop is seamless
    am = lambda c, depth, ph: 1 - depth + depth * np.sin(TAU * c * t / LOOP + ph)
    hum = 0
    for k, a, depth, c, ph in ((1, 1.0, 0.10, 1, 0.3), (2, 0.55, 0.12, 2, 1.1), (3, 0.40, 0.15, 3, 2.0), (4, 0.22, 0.2, 2, 0.5),
                              (5, 0.16, 0.2, 5, 1.7), (6, 0.12, 0.2, 3, 0.9), (8, 0.06, 0.25, 7, 2.4)):
        hum = hum + a * am(c, depth, ph) * np.sin(TAU * cycles(80.0 * k) * t + k)
    hum = hum + 0.45 * np.sin(TAU * cycles(80.25) * t + 0.6)                   # slow 0.25 Hz beating against the fundamental
    buzz = 0.10 * np.sin(TAU * cycles(240) * t) * am(5, 0.4, 0.2) + 0.06 * np.sin(TAU * cycles(360) * t) * am(7, 0.4, 1.0)
    # subtle mechanical resonance: two noise bands swelling slowly (rings turning about 0.5 revolutions per second)
    res_lo = band_noise(n, 95, 210, 31) * am(4, 0.55, 0.0)
    res_hi = band_noise(n, 260, 430, 33) * am(3, 0.5, 1.3)
    bearing = 0.35 * np.sin(TAU * cycles(312) * t) * am(100, 0.15, 0.0) * am(2, 0.4, 0.8)
    sizzle = band_noise(n, 3000, 8000, 35) * 0.035 * am(100, 0.5, 0.0)
    x = hum * 0.30 + buzz + res_lo * 0.20 + res_hi * 0.12 + bearing * 0.06 + sizzle
    return peak_limit(rms_to(x, -22))


def write(path, x):
    path.parent.mkdir(parents=True, exist_ok=True)
    pcm = (np.clip(x, -1, 1) * 32767).astype("<i2")
    with wave.open(str(path), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(pcm.tobytes())


def resample(x, pitch):
    """Playback at a pitch factor (what FMOD does): used for the previews."""
    return np.interp(np.arange(0, x.size - 1, pitch), np.arange(x.size), x)


def seam_check(x):
    # the step across the loop point must not exceed the largest step inside the loop
    step, inner = abs(x[0] - x[-1]), np.max(np.abs(np.diff(x)))
    assert step <= inner, f"loop seam {step:.5f} > max inner step {inner:.5f}"
    return step, inner


def main():
    assets = {"generator_startup": startup(), "generator_charge_loop": charge_loop(), "generator_shutdown": shutdown()}
    print("loop seam (step, max inner step):", seam_check(assets["generator_charge_loop"]))
    for name, x in assets.items():
        write(ROOT / "audio" / f"{name}.wav", x)
        print(f"audio/{name}.wav  {x.size / SR:.2f} s  peak {np.max(np.abs(x)):.2f}  rms {20 * np.log10(np.sqrt(np.mean(x ** 2))):.1f} dBFS")
    # previews: one generator's life (start, 6 s of charging, shutdown), Standard (pitch 1.08) and Capital (0.90)
    out = ROOT / "planning" / "previews" / "audio" / "generator"
    for size, pitch, shot_gain, loop_gain in (("standard", 1.08, 0.8, 0.45), ("capital", 0.90, 1.0, 0.55)):
        up, down = (resample(assets[k], pitch) * shot_gain for k in ("generator_startup", "generator_shutdown"))
        t_off = up.size / SR + 6
        total = int(t_off * SR + down.size + 2 * SR)
        t = np.arange(total) / SR
        # loop gain follows the ring speed: up over SPIN_UP, held, down over SPIN_DOWN (the plugin does the same per frame)
        spin = np.clip(t / SPIN_UP, 0, 1) * np.where(t < t_off, 1, np.clip(1 - (t - t_off) / SPIN_DOWN, 0, 1))
        loop = resample(assets["generator_charge_loop"], pitch)
        mix = np.tile(loop, total // loop.size + 2)[:total] * loop_gain * spin ** 1.5
        mix[:up.size] += up
        o = int(t_off * SR)
        mix[o:o + down.size] += down
        write(out / f"{size}-start-charge-stop.wav", peak_limit(mix * 0.9))
    print("previews ->", out)


if __name__ == "__main__":
    main()
