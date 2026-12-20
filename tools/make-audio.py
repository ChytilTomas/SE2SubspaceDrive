# Undertow audio: original sound design synthesized from scratch (numpy only, no samples), plus processed TTS voice lines.
# Writes replaceable assets and standalone previews to planning/previews/audio/. Deterministic (fixed seeds).
#   python tools/make-audio.py            everything
#   python tools/make-audio.py --no-voice SFX and sequences only (voice files from an earlier run are reused)
#   python tools/make-audio.py --countdown plasma countdown options P1/P2/P3 (planning/previews/audio/countdown/)
#   python tools/make-audio.py --countdown-low  low humming countdown options H1/H2/H3
#   python tools/make-audio.py --countdown-spool  connected spool-up countdowns S1/S2/S3
#   python tools/make-audio.py --hums     louder travel hum variants A/B/C (planning/previews/audio/hums/)
import subprocess, sys, tempfile, wave
from pathlib import Path
import numpy as np

SR = 48000
ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "planning" / "previews" / "audio"
ASSETS, VOICES = OUT / "assets", {"susan": ("Microsoft Susan", "en-GB", False)}
TAU = 2 * np.pi


# ---------- building blocks ----------
def T(sec):
    return np.arange(int(round(sec * SR))) / SR


def rng(seed):
    return np.random.default_rng(seed)


def phase_of(freq):
    return TAU * np.cumsum(freq) / SR


def saw(freq, top=16000.0, kmax=90):
    """Band-limited sawtooth for a (possibly swept) frequency array."""
    ph, y = phase_of(freq), 0
    for k in range(1, kmax + 1):
        alive = (k * freq < top)
        if not alive.any():
            break
        y = y + np.sin(k * ph) * alive / k
    return y * (2 / np.pi)


def square(freq, top=6000.0):
    ph, y = phase_of(freq), 0
    for k in range(1, 40, 2):
        y = y + np.sin(k * ph) * (k * freq < top) / k
    return y * (4 / np.pi)


def lowpass_mask(f, fc, order=4):
    return 1 / np.sqrt(1 + (f / fc) ** (2 * order))


def highpass_mask(f, fc, order=4):
    return 1 - lowpass_mask(f, fc, order) if fc > 0 else np.ones_like(f)


def band_mask(f, fc, octaves):
    with np.errstate(divide="ignore"):
        return np.exp(-0.5 * (np.log2(np.maximum(f, 1) / fc) / octaves) ** 2)


def fft_eq(x, fn):
    """Zero-phase static EQ; circular, so it keeps a periodic loop seamless."""
    X = np.fft.rfft(x)
    return np.fft.irfft(X * fn(np.fft.rfftfreq(len(x), 1 / SR)), len(x))


def stft_shape(x, gain, n=2048, hop=512):
    """Time-varying spectral filter: gain(times[:,None], freqs[None,:]) -> (frames, bins)."""
    N, pad = len(x), n
    xp = np.concatenate([np.zeros(pad), x, np.zeros(pad)])
    win = np.hanning(n + 1)[:-1]
    frames = np.lib.stride_tricks.sliding_window_view(xp, n)[::hop]
    starts = np.arange(len(frames)) * hop
    X = np.fft.rfft(frames * win, axis=1)
    X *= gain(((starts + n / 2 - pad) / SR)[:, None], np.fft.rfftfreq(n, 1 / SR)[None, :])
    y = np.fft.irfft(X, n, axis=1) * win
    out, norm = np.zeros(len(xp)), np.zeros(len(xp))
    for s, frame in zip(starts, y):
        out[s:s + n] += frame
        norm[s:s + n] += win ** 2
    return out[pad:pad + N] / np.maximum(norm[pad:pad + N], 1e-3)


def drive(x, d):
    return np.tanh(d * x) / np.tanh(d)


def env(t, points, values):
    return np.interp(t, points, values)


def pan(x, p):
    """Equal-power pan; p scalar or array in [-1, 1]. Returns (2, N)."""
    a = (np.asarray(p) + 1) * np.pi / 4
    return np.vstack([x * np.cos(a), x * np.sin(a)])


def stereo(x):
    return np.vstack([x, x]) if x.ndim == 1 else x


def reverb(st, seconds=1.6, wet=0.22, seed=1, bright=5000):
    st = stereo(st)
    t, g = T(seconds), rng(seed)
    out = np.zeros((2, st.shape[1] + len(t)))
    for c in range(2):
        ir = fft_eq(g.standard_normal(len(t)), lambda f: lowpass_mask(f, bright, 2)) * np.exp(-6.9 * t / seconds)
        ir /= np.sqrt(np.sum(ir ** 2))
        n = st.shape[1] + len(t)
        wetc = np.fft.irfft(np.fft.rfft(st[c], n) * np.fft.rfft(ir, n), n)
        out[c] = wetc * wet
        out[c, :st.shape[1]] += st[c] * (1 - wet * 0.5)
    return out


def circular_reverb(st, seconds=1.2, wet=0.18, seed=2):
    """Reverb for loops: circular convolution keeps the loop seamless."""
    out = st.copy()
    t, g = T(seconds), rng(seed)
    for c in range(2):
        ir = np.zeros(st.shape[1])
        ir[:len(t)] = fft_eq(g.standard_normal(len(t)), lambda f: lowpass_mask(f, 3000, 2)) * np.exp(-6.9 * t / seconds)
        ir /= np.sqrt(np.sum(ir ** 2))
        out[c] = st[c] * (1 - wet * 0.5) + wet * np.fft.irfft(np.fft.rfft(st[c]) * np.fft.rfft(ir), st.shape[1])
    return out


def peak(x):
    return float(np.max(np.abs(x)))


def db(v):
    return 20 * np.log10(max(v, 1e-12))


def rms(x):
    return float(np.sqrt(np.mean(np.asarray(x) ** 2)))


def norm_peak(x, dbfs=-1.0):
    return x * (10 ** (dbfs / 20) / max(peak(x), 1e-12))


def norm_rms(x, dbfs, ceiling=-1.0):
    y = x * (10 ** (dbfs / 20) / max(rms(x), 1e-12))
    return y if peak(y) <= 10 ** (ceiling / 20) else norm_peak(y, ceiling)


def fade(st, fin=0.003, fout=0.02):
    st = stereo(st).copy()
    a, b = int(fin * SR), int(fout * SR)
    if a:
        st[:, :a] *= np.linspace(0, 1, a)
    if b:
        st[:, -b:] *= np.linspace(1, 0, b)
    return st


def write(path, x, rate=SR):
    x = stereo(x)
    assert np.isfinite(x).all() and peak(x) <= 1.0, path
    path.parent.mkdir(parents=True, exist_ok=True)
    with wave.open(str(path), "wb") as w:
        w.setnchannels(2), w.setsampwidth(2), w.setframerate(rate)
        w.writeframes((np.clip(x.T, -1, 1) * 32767).astype("<i2").tobytes())
    return x


def read(path):
    with wave.open(str(path)) as w:
        ch, rate, raw = w.getnchannels(), w.getframerate(), w.readframes(w.getnframes())
    x = np.frombuffer(raw, "<i2").astype(np.float64) / 32768
    x = x.reshape(-1, ch).T
    if rate != SR:
        n = int(round(x.shape[1] * SR / rate))
        x = np.vstack([np.fft.irfft(np.fft.rfft(c), n) * n / len(c) for c in x])   # FFT resample (bandwidth unchanged)
    return stereo(x[0]) if ch == 1 else x


# ---------- sound effects ----------
COUNT_NOTES = {3: 587.33, 2: 783.99, 1: 1174.66}    # D5, G5, D6: each step higher, "1" an octave above "3"


def count_tone(n):
    """Countdown beep for 3, 2, 1: electronic FM tone with a low body; higher, brighter and longer toward 1."""
    fc, k = COUNT_NOTES[n], 3 - n                       # k = 0, 1, 2 as tension rises
    length = 0.55 + 0.25 * k
    t = T(length)
    index = (1.4 + 0.9 * k) * np.exp(-t / (0.06 + 0.03 * k))
    tone = np.sin(TAU * fc * t + index * np.sin(TAU * fc * 2.0 * t)) + (0.18 + 0.1 * k) * np.sin(TAU * 2 * fc * t)
    tone *= (1 - np.exp(-t / 0.003)) * np.exp(-t / (0.16 + 0.07 * k))
    body = np.sin(TAU * fc / 4 * t) * np.exp(-t / 0.05) * 0.35     # weight under the beep
    x = tone + body
    st = np.vstack([x, np.concatenate([np.zeros(int(0.009 * SR)), x[:-int(0.009 * SR)]]) * 0.92])
    return fade(norm_peak(reverb(st, 0.8, 0.16 + 0.03 * k, 11 + n, 9000), -4 + 1.0 * k), 0.001, 0.05)


def startup():
    """Deep mechanical start: relay clack, heavy thunk, a turbine spinning up with gear ratchets, a lock clunk."""
    t = T(2.2)
    g = rng(21)
    x = np.zeros(len(t))
    def burst(at, length, lo, hi, amp, seed):
        n = int(length * SR)
        b = fft_eq(rng(seed).standard_normal(n), lambda f: band_mask(f, np.sqrt(lo * hi), np.log2(hi / lo) / 2))
        b *= np.exp(-np.arange(n) / SR / (length / 4))
        i = int(at * SR)
        x[i:i + n] += amp * b[:len(x) - i] / max(peak(b), 1e-9)
    burst(0.0, 0.03, 1800, 5200, 0.35, 22)                                 # relay clack
    burst(0.0, 0.09, 140, 260, 0.45, 23)
    tt = np.maximum(t - 0.08, 0)
    thunk = np.sin(phase_of(38 + 52 * np.exp(-tt / 0.08))) * np.exp(-tt / 0.32) * (t >= 0.08)
    x += 0.9 * thunk
    burst(0.08, 0.25, 40, 220, 0.5, 24)
    f0 = 22 * (70 / 22) ** np.clip((t - 0.1) / 1.9, 0, 1) ** 0.7          # turbine spin-up
    turb = sum(np.sin(k * phase_of(f0)) / k ** 0.8 for k in range(1, 14))
    turb = fft_eq(turb, lambda f: 0.4 + band_mask(f, 420, 0.8))
    x += 0.35 * turb * env(t, [0, 0.15, 1.2, 2.2], [0, 0.6, 1, 0.9])
    at = 0.2                                                             # ratchets, accelerating
    for i in range(60):
        gap = 0.14 * 0.93 ** i
        if at > 1.7:
            break
        burst(at, 0.012, 1200, 3600, 0.07 + 0.03 * (i % 2), 100 + i)
        at += max(gap, 0.022)
    burst(0.62, 0.14, 90, 400, 0.45, 25)                                 # lock clunk
    x = x + 0.02 * g.standard_normal(len(t)) * env(t, [0, 0.2, 2.2], [0, 1, 0.5])
    return fade(norm_peak(reverb(pan(x, 0.0), 1.1, 0.16, 26, 4000), -1.5), 0.001, 0.08)


def buildup(seconds=3.0):
    """Aggressive energy build over the countdown: rising detuned saws, opening filter, accelerating throb, riser."""
    t = T(seconds)
    p = t / seconds
    f = 55 * 2 ** (1.6 * p)
    layers = [saw(f * c) for c in (2 ** (-7 / 1200), 1, 2 ** (7 / 1200))] + [0.6 * saw(f / 2)]
    tone = sum(layers) / 3.6
    rate = 3 + 21 * p ** 1.6
    trem = 1 - 0.55 * (0.5 + 0.5 * np.sin(phase_of(rate)))
    cut = 160 * (7000 / 160) ** (p ** 1.3)
    tone = stft_shape(tone * trem, lambda tt, ff: lowpass_mask(ff, np.interp(tt, t, cut), 3) * (1 + 1.2 * band_mask(ff, np.interp(tt, t, cut) * 0.8, 0.3)))
    riser = stft_shape(rng(31).standard_normal(len(t)), lambda tt, ff: band_mask(ff, np.interp(tt, t, 400 * (9000 / 400) ** p), 0.5))
    pulse = np.sin(phase_of(42 + 0 * t)) * (0.5 + 0.5 * np.sin(phase_of(rate / 2))) ** 4   # sub throb
    x = (0.8 * tone + 0.12 * riser * p ** 2 + 0.45 * pulse * p) * (0.25 + 0.75 * p ** 1.5)
    x = drive(x * 1.4, 1 + 2.5 * p)
    st = np.vstack([x, 0.92 * x + 0.08 * np.roll(x, 240)])
    return fade(norm_rms(st, -15.0, -1.5), 0.05, 0.003)


def charge_hold():
    """Seamless 1 s loop of the build's peak, for a route-clearance wait after the countdown."""
    t = T(1.0)
    tone = sum(saw(np.full(len(t), f)) for f in (166.0, 167.0, 168.0)) / 3 + 0.6 * saw(np.full(len(t), 84.0)) / 3
    tone = fft_eq(tone, lambda f: lowpass_mask(f, 6000, 3))
    trem = 1 - 0.55 * (0.5 + 0.5 * np.sin(TAU * 24 * t))
    noise = fft_eq(rng(41).standard_normal(len(t)), lambda f: band_mask(f, 8000, 0.5))
    x = drive((0.8 * tone * trem + 0.12 * noise + 0.4 * np.sin(TAU * 42 * t)) * 1.4, 3.5)
    return norm_rms(np.vstack([x, np.roll(x, 240)]), -16.0, -3.0)


def cancel():
    """Interrupted build: a quick power-down whirr and a soft relay click."""
    t = T(1.0)
    f = 35 + 120 * np.exp(-t / 0.18)
    tone = fft_eq(sum(saw(f * c) for c in (0.996, 1.0, 1.004)) / 3, lambda ff: lowpass_mask(ff, 1500, 2))
    tone = stft_shape(tone, lambda tt, ff: lowpass_mask(ff, 2500 * np.exp(-tt / 0.25) + 120, 2))
    x = tone * np.exp(-t / 0.28) * (1 - np.exp(-t / 0.004))
    click = fft_eq(rng(51).standard_normal(len(t)), lambda ff: band_mask(ff, 2600, 0.6)) * np.exp(-np.maximum(t - 0.55, 0) / 0.006) * (t >= 0.55)
    return fade(norm_peak(reverb(pan(x + 0.08 * click, 0.0), 0.8, 0.15, 52), -3), 0.002, 0.05)


def swish(t, start, length, f_hi, f_lo, pan_from, pan_to, seed):
    """Filtered-noise sweep with a stereo pass-by."""
    n = rng(seed).standard_normal(len(t))
    centre = lambda tt: f_hi * (f_lo / f_hi) ** np.clip((tt - start) / length, 0, 1)
    x = stft_shape(n, lambda tt, ff: band_mask(ff, centre(tt), 0.9), n=1024, hop=256)
    u = np.clip((t - start) / length, 0, 1)
    e = (t >= start) * (1 - np.exp(-np.maximum(t - start, 0) / 0.012)) * np.exp(-np.maximum(t - start - 0.08, 0) / (length * 0.45))
    return pan(x * e, pan_from + (pan_to - pan_from) * u)


def impact(t, at, f_hi, f_lo, tau, seed):
    tt = np.maximum(t - at, 0)
    body = np.sin(phase_of(f_lo + (f_hi - f_lo) * np.exp(-tt / 0.09))) * np.exp(-tt / tau) * (t >= at)
    click = fft_eq(rng(seed).standard_normal(len(t)), lambda ff: lowpass_mask(ff, 1800, 2)) * np.exp(-tt / 0.006) * (t >= at)
    return drive(body * 1.3, 1.8) + 0.25 * click


def engage():
    """Breach: pre-swell, sweeping swish, deep bass impact and a sub tail that lands on the hum's 41.25 Hz."""
    t = T(3.0)
    hit = 0.12
    pre = fft_eq(rng(61).standard_normal(len(t)), lambda f: highpass_mask(f, 1500, 2)) * np.clip(t / hit, 0, 1) ** 3 * (t < hit + 0.01)
    sw = swish(t, hit - 0.02, 0.7, 9500, 260, -0.8, 0.8, 62)
    boom = impact(t, hit, 72, 30, 0.55, 63)
    tail = np.sin(TAU * 41.25 * t) * env(t, [0, hit, hit + 0.3, 3.0], [0, 0, 0.55, 0.0])
    mix = 0.55 * pan(pre, 0) + 0.9 * sw + pan(boom, 0) + pan(0.6 * tail, 0)
    return fade(norm_peak(reverb(mix, 1.8, 0.24, 64), -1.0), 0.002, 0.2)


def level_shift():
    """In-warp level change: a rising swell into the next current."""
    t = T(1.6)
    f = 82.5 * 2 ** np.clip(t / 1.2, 0, 1)
    tone = fft_eq(sum(saw(f * c) for c in (0.995, 1.005)) / 2, lambda ff: lowpass_mask(ff, 1800, 2))
    x = tone * np.sin(np.pi * np.clip(t / 1.6, 0, 1)) ** 2
    sw = swish(t, 0.5, 0.9, 6000, 400, -0.5, 0.5, 71)
    return fade(norm_peak(reverb(0.6 * pan(x, 0) + 0.5 * sw, 1.2, 0.2, 72), -4), 0.01, 0.1)


def exit_release():
    """Normal exit: descending energy release, swish, pressure exhale and a soft arrival thump."""
    t = T(3.4)
    f = 41 + 126 * np.exp(-t / 0.7)
    tone = sum(saw(f * c) for c in (2 ** (-7 / 1200), 1, 2 ** (7 / 1200))) / 3
    rate = 3 + 17 * np.exp(-t / 0.8)
    tone *= 1 - 0.45 * (0.5 + 0.5 * np.sin(phase_of(rate)))
    tone = stft_shape(tone, lambda tt, ff: lowpass_mask(ff, 120 + 5500 * np.exp(-tt / 0.6), 3))
    tone *= env(t, [0, 0.03, 1.4, 2.6], [0, 1, 0.5, 0])
    sw = swish(t, 0.08, 0.9, 7000, 220, 0.8, -0.8, 81)
    exhale = fft_eq(rng(82).standard_normal(len(t)), lambda ff: highpass_mask(ff, 2500, 2) * lowpass_mask(ff, 9000, 2))
    exhale *= np.exp(-t / 0.45) * (1 - np.exp(-t / 0.05))
    thump = impact(t, 2.35, 58, 34, 0.35, 83)
    mix = 0.85 * pan(tone, 0) + 0.8 * sw + 0.18 * pan(exhale, 0) + 0.55 * pan(thump, 0)
    return fade(norm_peak(reverb(mix, 1.8, 0.24, 84), -1.0), 0.002, 0.25)


def emergency():
    """Emergency brake: two-tone alarm bursts, harsh fast descending grind with stutter, metal stress, hard stop."""
    t = T(3.0)
    alt = np.where((t * 8.3).astype(int) % 2 == 0, 740.0, 554.0)
    alarm = square(alt) * ((t < 0.48) | ((t > 0.62) & (t < 1.1)))
    alarm = fft_eq(alarm, lambda f: band_mask(f, 1400, 1.4))
    f = 28 + 200 * np.exp(-t / 0.55)
    grind = sum(saw(f * c) for c in (0.985, 1.0, 1.017)) / 3
    grind = drive(grind * (1 - 0.6 * (0.5 + 0.5 * np.clip(4 * np.sin(TAU * 14 * t), -1, 1))) * 1.5, 3.0)
    grind = stft_shape(grind, lambda tt, ff: lowpass_mask(ff, 200 + 4000 * np.exp(-tt / 0.7), 2)) * env(t, [0, 0.02, 1.6, 2.2], [0, 1, 0.6, 0])
    stress = stft_shape(rng(91).standard_normal(len(t)), lambda tt, ff: band_mask(ff, 2300 * 2 ** (-tt / 1.6), 0.08)) * env(t, [0, 0.2, 1.5, 2.0], [0, 1, 0.5, 0])
    sw = swish(t, 0.0, 0.35, 9000, 300, 0.6, -0.6, 92)
    stop = impact(t, 2.05, 64, 26, 0.3, 93)
    mix = 0.42 * pan(alarm, 0) + 0.8 * pan(grind, 0) + 0.12 * pan(stress, 0.2) + 0.6 * sw + 0.75 * pan(stop, 0)
    return fade(norm_peak(reverb(mix, 1.2, 0.18, 94), -1.0), 0.002, 0.2)


def hum(level, seconds=24):
    """Seamless travel loop: every partial and modulation completes whole cycles in the loop length."""
    N = seconds * SR
    t = np.arange(N) / SR
    lfo = lambda m, ph=0.0: np.sin(TAU * m * t / seconds + ph)
    g = rng(200 + level)
    def partial(f, amp, m, ph, vib=2.0):
        assert abs(f * seconds - round(f * seconds)) < 1e-9, f
        return amp * np.sin(TAU * f * t + vib * lfo(m, ph)) * (1 + 0.14 * lfo(m + 2, ph * 1.7))
    def periodic_noise(shape, seed):
        X = np.fft.rfft(rng(seed).standard_normal(N))
        return np.fft.irfft(X * shape(np.fft.rfftfreq(N, 1 / SR)), N)
    f0 = 41.25
    chans = []
    for c in range(2):
        ph = c * 0.9
        x = sum(partial(f0 * k, a, m, ph + k) for k, a, m in [(1, 1.0, 1), (2, 0.55, 2), (3, 0.24, 3), (4, 0.12, 5)])
        bed = periodic_noise(lambda f: lowpass_mask(f, 150, 4), 300 + 10 * level + c)
        x = x + 0.9 * bed / rms(bed) * 0.18 * (1 + 0.3 * lfo(3, ph))
        if level >= 1:
            x = x + sum(partial(f0 * k, a, m, ph + k) for k, a, m in [(5, 0.10, 4), (6, 0.08, 7)])
            x = x + partial(82.5, 0.35, 1, ph + 0.3) + partial(82.75, 0.30, 2, ph + 1.1)          # 0.25 Hz beating
            res = sum(periodic_noise(lambda f, fc=fc: band_mask(f, fc, 0.12), 400 + int(fc) + c) for fc in (330.0, 495.0))
            x = x + 0.16 * res / rms(res) * (0.7 + 0.3 * lfo(2, ph)) * (0.8 + 0.2 * lfo(5, 2 * ph))
            x = x + partial(330.0, 0.12, 3, ph) + partial(495.0, 0.08, 5, ph) + partial(247.5, 0.1, 1, ph)
        if level >= 2:
            throb = 1 + 0.28 * lfo(12, ph * 0.1)                                                  # 0.5 Hz pulse
            x = x * throb + partial(20.625, 0.75, 1, ph) + partial(61.875, 0.3, 2, ph)
            shimmer = periodic_noise(lambda f: band_mask(f, 1760, 0.1), 500 + c)
            x = x + 0.012 * shimmer / rms(shimmer) * (0.6 + 0.4 * lfo(1, ph)) + partial(1237.5, 0.006, 1, ph, 6.0)
            x = drive(x * 0.6, 1.6)
        chans.append(x)
    st = np.vstack(chans)
    st = circular_reverb(st, 1.4, 0.15 + 0.05 * level, 210 + level)
    return norm_rms(st, [-22.0, -19.5, -17.0][level], -3.0)


# ---------- voice ----------
LINES = {
    # Pitch accents, not <emphasis>: OneCore voices stretch emphasised words to twice their length.
    # Warnings only (user decision): engagement and exit are carried by sound alone.
    "insufficient": ("<prosody pitch='+12%'>Insufficient</prosody> subspace charge.", "firm"),
    "emergency": ("<prosody pitch='+6%'>Emergency</prosody> braking!", "urgent"),
    "obstacle": ("<prosody pitch='+6%'>Obstacle</prosody> detected!", "urgent"),
}
PROSODY = {"calm": ("1.02", "-6%", "loud"), "firm": ("1.06", "-3%", "x-loud"), "urgent": ("1.28", "+9%", "x-loud")}


def tts(text, mood, voice, lang, desktop, out):
    rate, pitch, volume = PROSODY[mood]
    rate = f"{(float(rate) - 1) * 100:+.0f}%"     # relative percent: accepted by both OneCore and SAPI
    ssml = (f"<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='{lang}'><voice name='{voice}'>"
            f"<prosody rate='{rate}' pitch='{pitch}' volume='{volume}'>{text}</prosody></voice></speak>")
    src = Path(out).with_suffix(".xml")
    src.write_text(ssml, encoding="utf-8")
    cmd = ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(ROOT / "tools" / "tts.ps1"), "-SsmlFile", str(src), "-Out", str(out)]
    subprocess.run(cmd + (["-Desktop"] if desktop else []), check=True)


def computer(x, mood):
    """Authoritative onboard-computer finish: trim, presence, air exciter, slight synthetic sheen, leveller, small room."""
    x = x[0]
    on = np.flatnonzero(np.abs(x) > 0.02)
    x = x[max(on[0] - int(0.02 * SR), 0):on[-1] + int(0.06 * SR)]
    x = fft_eq(x, lambda f: highpass_mask(f, 130, 2) * (1 + 0.7 * band_mask(f, 3200, 0.7)) * (1 - 0.25 * band_mask(f, 450, 0.8)))
    air = fft_eq(drive(fft_eq(x, lambda f: highpass_mask(f, 2500, 2)) * 4, 2), lambda f: highpass_mask(f, 7000, 2))
    x = x + 0.12 * air / max(peak(air), 1e-9) * peak(x)
    t = np.arange(len(x)) / SR
    d = int(0.0011 * SR)
    x = x + 0.22 * np.concatenate([np.zeros(d), x[:-d]])                  # metallic sheen
    x = x * (0.93 + 0.07 * np.sin(TAU * 95 * t))                          # faint synthetic buzz
    d2 = int(0.009 * SR)
    x = x + 0.16 * fft_eq(np.concatenate([np.zeros(d2), x[:-d2]]), lambda f: highpass_mask(f, 900, 2))  # doubler
    level = np.sqrt(np.convolve(x ** 2, np.ones(int(0.02 * SR)) / int(0.02 * SR), "same")) + 1e-6
    thresh = 0.08
    x = x * np.where(level > thresh, (thresh / level) ** (1 - 1 / (4 if mood == "urgent" else 3)), 1.0)
    if mood == "urgent":
        x = drive(x / peak(x) * 1.6, 1.8)
    x = fft_eq(x, lambda f: highpass_mask(f, 60, 2))                       # drive leaves DC
    st = reverb(pan(x, 0), 0.35, 0.08, 300, 7000)
    return fade(norm_rms(st, -15.0 if mood == "urgent" else -16.5, -1.0), 0.005, 0.03)


def voices():
    with tempfile.TemporaryDirectory() as tmp:
        for tag, (voice, lang, desktop) in VOICES.items():
            for name, (text, mood) in LINES.items():
                raw = Path(tmp) / f"{tag}-{name}.wav"
                tts(text, mood, voice, lang, desktop, raw)
                write(OUT / f"voice-{tag}" / f"{name}.wav", computer(read(raw), mood))


# ---------- previews ----------
def place(mix, x, at, gain=1.0):
    x = stereo(x)
    i = int(at * SR)
    n = min(x.shape[1], mix.shape[1] - i)
    mix[:, i:i + n] += gain * x[:, :n]


def loop_span(loop, seconds, rate=None):
    """Loop asset played for a duration; rate (array) varies playback speed like FMOD setPitch."""
    n = int(seconds * SR)
    if rate is None:
        idx = np.arange(n) % loop.shape[1]
        return loop[:, idx]
    pos = np.cumsum(rate) % loop.shape[1]
    i0 = pos.astype(int)
    frac = pos - i0
    return loop[:, i0] * (1 - frac) + loop[:, (i0 + 1) % loop.shape[1]] * frac


def master(mix):
    """Controlled level: soft knee above -6 dBFS, then -1 dBFS peak."""
    k = 10 ** (-6 / 20)
    mix = np.vstack([fft_eq(c, lambda f: highpass_mask(f, 15, 2)) for c in mix])
    a = np.abs(mix)
    soft = np.where(a > k, np.sign(mix) * (k + (1 - k) * np.tanh((a - k) / (1 - k))), mix)
    return fade(norm_peak(soft, -1.0), 0.0, 0.3)


def ramp(seconds, points, values):
    return env(np.arange(int(seconds * SR)) / SR, points, values)


def sequences(a, voice):
    # Main 15 s: charge, engage, Warp I, step to Warp II, normal exit.
    mix = np.zeros((2, 15 * SR))
    for n in (3, 2, 1):
        place(mix, a[f"count_{n}"], 0.15 + (3 - n) * 1.0, 1.0)     # the S1 spool carries the build: build 0.45
    place(mix, a["startup"], 0.05, 0.75)
    place(mix, a["charge_buildup"], 0.15, 0.45)
    place(mix, a["engage"], 3.03, 1.0)
    hum1 = loop_span(a["hum_warp1_loop"], 15) * ramp(15, [0, 3.2, 4.4, 7.4, 8.9], [0, 0, 1, 1, 0])
    hum2 = loop_span(a["hum_warp2_loop"], 15) * ramp(15, [0, 7.4, 8.9, 10.9, 12.8], [0, 0, 1, 1, 0])
    place(mix, hum1, 0, 1.0)     # plasma roar hums (user pick C) are mastered loud: gain 1.0, as in game
    place(mix, hum2, 0, 1.0)
    place(mix, a["level_shift"], 7.0, 0.7)
    place(mix, a["exit"], 10.9, 1.0)
    write(OUT / "sequence-15s-charge-engage-travel-exit.wav", master(mix))

    # Emergency: Warp III travel, forced brake with wind-down, warning voice, hard stop.
    mix = np.zeros((2, 9 * SR))
    rate = ramp(9, [0, 3.0, 5.2], [1, 1, 0.7])
    hum3 = loop_span(a["hum_warp3_loop"], 9, rate) * ramp(9, [0, 0.8, 3.0, 5.0], [0, 1, 1, 0])
    place(mix, hum3, 0, 1.0)
    place(mix, a["emergency"], 3.0, 1.0)
    place(mix, voice["emergency"], 3.35, 0.95)
    write(OUT / "sequence-emergency-braking.wav", master(mix))

    # Cancel: release the key at 1.7 s; the build fades out in 0.15 s under the power-down.
    mix = np.zeros((2, int(5.5 * SR)))
    place(mix, a["count_3"], 0.15, 1.0)
    place(mix, a["count_2"][:, :int(0.7 * SR)] * ramp(0.7, [0, 0.62, 0.7], [1, 1, 0]), 1.15, 1.0)   # spool fades in 80 ms
    place(mix, a["startup"], 0.05, 0.75)
    cut = a["charge_buildup"][:, :int(1.7 * SR)] * ramp(1.7, [0, 1.66, 1.7], [1, 1, 0])
    place(mix, cut, 0.15, 0.45)
    place(mix, a["cancel"], 1.85, 0.45 / 10 ** (-3 / 20))      # the dissolve takes over where the build stopped
    write(OUT / "sequence-cancel.wav", master(mix))

    # Long travel: Warp I, II and III, 9 s each, with level shifts, to judge resonance growth and loop fatigue.
    mix = np.zeros((2, 29 * SR))
    for k, (start, end) in enumerate([(0, 9.5), (8.5, 18.5), (17.5, 29)]):
        span = loop_span(a[f"hum_warp{k + 1}_loop"], 29) * ramp(29, [0, start, start + 1.2, end - 1.2, end], [0, 0, 1, 1, 0] if k < 2 else [0, 0, 1, 1, 1])
        place(mix, span, 0, 1.0)
    place(mix, a["level_shift"], 8.2, 0.7)
    place(mix, a["level_shift"], 17.2, 0.7)
    write(OUT / "sequence-travel-warp-I-II-III.wav", master(mix))


# ---------- option sets for review (python tools/make-audio.py --options) ----------
def vdelay(x, seconds):
    """Variable delay line (seconds: array), linear interpolation."""
    n = np.arange(len(x))
    return np.interp(n - seconds * SR, n, x, left=0.0)


def flanger(x, rate, depth_ms, base_ms=1.0, mix=0.7, phase=0.0):
    t = np.arange(len(x)) / SR
    return x + mix * vdelay(x, (base_ms + depth_ms * (0.5 + 0.5 * np.sin(TAU * rate * t + phase))) / 1000)


def crush(x, bits, hold):
    held = np.repeat(x[::hold], hold)[:len(x)]
    q = 2 ** (bits - 1)
    return np.round(held * q) / q


def varispeed(st, rate):
    """Play a stereo signal at a time-varying speed (1 = normal); pitch follows, like a tape."""
    pos = np.cumsum(rate)
    pos = pos[pos < st.shape[1] - 1]
    i0 = pos.astype(int)
    frac = pos - i0
    return st[:, i0] * (1 - frac) + st[:, i0 + 1] * frac


def tone_finish(x, n, stereo_ms=9, room=0.8):
    k = 3 - n
    st = np.vstack([x, np.concatenate([np.zeros(int(stereo_ms / 1000 * SR)), x[:-int(stereo_ms / 1000 * SR)]]) * 0.92])
    return fade(norm_peak(reverb(st, room, 0.16 + 0.03 * k, 11 + n, 9000), -4 + 1.0 * k), 0.001, 0.05)


def tone_t1(n):
    """T1 retro pulse: detuned square/saw pair, resonant filter blip, 10-bit crush, vibrato tail."""
    fc, k = COUNT_NOTES[n], 3 - n
    t = T(0.6 + 0.25 * k)
    vib = 1 + 0.006 * np.sin(TAU * 6 * t) * np.clip((t - 0.12) / 0.2, 0, 1)
    x = square(fc * 1.0046 * vib, 12000) * 0.6 + saw(fc * 0.9954 * vib) * 0.6 + 0.5 * square(fc / 2 * vib, 8000)
    x = stft_shape(x, lambda tt, ff: lowpass_mask(ff, 1400 + 7000 * np.exp(-tt / 0.05), 3) * (1 + 2.5 * band_mask(ff, 1400 + 7000 * np.exp(-tt / 0.05), 0.15)), n=1024, hop=256)
    x *= (1 - np.exp(-t / 0.002)) * np.exp(-t / (0.14 + 0.07 * k))
    return tone_finish(crush(x / peak(x), 10, 3), n)


def tone_t2(n):
    """T2 metallic laser: pitch-drop chirp into the note, ring modulation at an inharmonic ratio, flanged shimmer."""
    fc, k = COUNT_NOTES[n], 3 - n
    t = T(0.6 + 0.25 * k)
    f = fc * (1 + 0.9 * np.exp(-t / 0.018))
    carrier = np.sin(phase_of(f)) + 0.3 * np.sin(2 * phase_of(f))
    ring = carrier * (0.55 + 0.45 * np.sin(phase_of(f * 1.37)))
    x = flanger(ring, 0.8 + 0.6 * k, 2.5, 0.6, 0.6)
    x *= (1 - np.exp(-t / 0.0015)) * np.exp(-t / (0.15 + 0.07 * k))
    return tone_finish(x, n, 13)


def tone_t3(n):
    """T3 sonar ping: gliding sine ping, ping-pong echoes through a flanger, a soft sub knock."""
    fc, k = COUNT_NOTES[n], 3 - n
    t = T(1.0 + 0.25 * k)
    f = fc * (1 + 0.035 * np.exp(-t / 0.05))
    x = (np.sin(phase_of(f)) + 0.12 * np.sin(3 * phase_of(f))) * (1 - np.exp(-t / 0.002)) * np.exp(-t / (0.12 + 0.05 * k))
    x += 0.4 * np.sin(TAU * fc / 4 * t) * np.exp(-t / 0.04)
    left, right = x.copy(), np.zeros_like(x)
    for i, g in enumerate((0.42, 0.26, 0.15), start=1):
        d = int(0.16 * i * SR)
        echo = np.concatenate([np.zeros(d), flanger(x, 0.5, 3.0, 1.0, 0.8)[:-d]]) * g
        (right if i % 2 else left)[:] += echo
    st = np.vstack([left, right])
    return fade(norm_peak(reverb(st, 1.0, 0.2, 31 + n, 7000), -4 + 1.0 * k), 0.001, 0.05)


def tone_t4(n):
    """T4 console squelch: saw plus sub-octave through a resonant sweeping filter, upward portamento, gritty tremolo."""
    fc, k = COUNT_NOTES[n], 3 - n
    t = T(0.6 + 0.25 * k)
    f = fc * (0.94 + 0.06 * (1 - np.exp(-t / 0.04)))
    x = saw(f) + 0.7 * saw(f / 2)
    cut = lambda tt: 500 + 6500 * np.exp(-tt / 0.07) * (1 + 0.3 * k) + 700
    x = stft_shape(x, lambda tt, ff: lowpass_mask(ff, cut(tt), 4) * (1 + 4 * band_mask(ff, cut(tt), 0.12)), n=1024, hop=256)
    x *= (1 - 0.18 * (0.5 + 0.5 * np.sin(TAU * 32 * t))) * (1 - np.exp(-t / 0.003)) * np.exp(-t / (0.13 + 0.07 * k))
    return tone_finish(drive(x / peak(x), 1.8), n)


def cancel_c1(build):
    """C1 tape stop: the live build decelerates to a halt (pitch and speed fall together) as its filter closes."""
    u = T(0.9) / 0.9
    out = varispeed(build, np.maximum((1 - u) ** 1.6, 0.0) + 1e-4)
    t = np.arange(out.shape[1]) / SR
    out = np.vstack([stft_shape(c, lambda tt, ff: lowpass_mask(ff, 6000 * np.exp(-tt / 0.25) + 150, 2)) for c in out])
    return out * np.clip(1 - t / 0.85, 0, 1) ** 0.7


def cancel_c2(build):
    """C2 warp-out warble: speed falls to 35% with growing wow, the stereo image tears apart, a long flanged tail."""
    t = T(1.2)
    u = t / 1.2
    wow = 0.18 * u * np.sin(TAU * 6.5 * t)
    l = varispeed(build[:1], 1 - 0.65 * u ** 0.8 + wow)[0]
    r = varispeed(build[1:], 1 - 0.65 * u ** 0.8 - wow)[0]
    n = min(len(l), len(r))
    l, r = flanger(l[:n], 0.7, 6.0, 1.0, 0.8), flanger(r[:n], 0.9, 6.0, 1.0, 0.8, 1.5)
    tt = np.arange(n) / SR
    st = np.vstack([l, r]) * np.clip(1 - tt / 1.1, 0, 1) ** 1.2
    return reverb(st, 1.6, 0.3, 121, 4000)


def cancel_c3(build):
    """C3 implosion: a reversed reverb swell sucks the build inward, then a sub 'thoomp' closes the portal."""
    seg = build[:, :int(0.5 * SR)]
    wet = reverb(seg, 1.2, 1.0, 131, 6000)[:, ::-1]                   # reverse the tail: swells inward
    wet = wet[:, -int(0.75 * SR):] * np.linspace(0.2, 1, int(0.75 * SR)) ** 2
    t = T(1.4)
    thoomp = impact(t, 0.0, 95, 28, 0.25, 132)
    out = np.zeros((2, wet.shape[1] + len(t)))
    out[:, :wet.shape[1]] += wet / max(peak(wet), 1e-9) * 0.8
    out[:, wet.shape[1]:] += pan(thoomp, 0) * 0.9
    return out


def cancel_c4(build):
    """C4 phase dissolve: the build breaks into 40 ms grains that fall in pitch, scatter and thin out."""
    g = rng(141)
    out = np.zeros((2, int(1.3 * SR)))
    grain, step = int(0.04 * SR), int(0.018 * SR)
    win = np.hanning(grain)
    for i, at in enumerate(range(0, int(1.0 * SR), step)):
        u = at / SR
        if g.random() > 1 - 0.85 * u ** 0.7 or at + grain > build.shape[1]:
            continue
        rate = (1 - 0.6 * u) * (1 + 0.04 * g.standard_normal())
        src = build[:, at:at + int(grain * rate) + 2]
        piece = varispeed(src, np.full(grain, rate))
        piece = piece[:, :grain] * win[:piece.shape[1]]
        p = np.clip(g.normal(0, 0.6 * u), -1, 1)
        out[:, at:at + piece.shape[1]] += pan(piece.mean(0), p) * (1 - u) ** 0.5
    out = np.vstack([flanger(c, 1.3, 4.0, 1.0, 0.7, i) for i, c in enumerate(out)])
    return reverb(out, 1.2, 0.25, 142, 5000)


def options(a):
    opt = OUT / "options"
    tones = {"T1-retro-pulse": tone_t1, "T2-metallic-laser": tone_t2, "T3-sonar-ping": tone_t3, "T4-console-squelch": tone_t4}
    for name, build in tones.items():
        counts = {n: build(n) for n in (3, 2, 1)}
        for n, x in counts.items():
            write(opt / "assets" / f"count_{n}-{name}.wav", x)
        mix = np.zeros((2, int(5.5 * SR)))
        place(mix, a["startup"], 0.05, 0.75)
        place(mix, a["charge_buildup"], 0.15, 0.65)
        for n, x in counts.items():
            place(mix, x, 0.15 + (3 - n), 0.6)
        place(mix, a["engage"], 3.03, 1.0)
        write(opt / f"tones-{name}.wav", master(mix))
    cut = 1.7
    tail = a["charge_buildup"][:, int(cut * SR):]                        # what the build would have played next
    cancels = {"C1-tape-stop": cancel_c1, "C2-warp-out-warble": cancel_c2, "C3-implosion": cancel_c3, "C4-phase-dissolve": cancel_c4}
    for name, build in cancels.items():
        fx = build(tail)
        write(opt / "assets" / f"cancel-{name}.wav", fade(norm_peak(fx, -3), 0.002, 0.05))
        mix = np.zeros((2, int(4.5 * SR)))
        place(mix, a["startup"], 0.05, 0.75)
        place(mix, a["charge_buildup"][:, :int(cut * SR)], 0.15, 0.65)
        place(mix, a["count_3"], 0.15, 0.6)
        place(mix, a["count_2"], 1.15, 0.6)
        place(mix, fx * 0.65, 0.15 + cut, 1.0)
        write(opt / f"cancel-{name}.wav", master(mix))
        print("option", name, f"{fx.shape[1] / SR:.2f}s")


# ---------- round 3: variants of the chosen T3 and C4 (python tools/make-audio.py --round3) ----------
def ping_echoes(x, n, delays, gains, echo_fx, room, seed, ceiling_k):
    left, right = x.copy(), np.zeros_like(x)
    for i, (d, g) in enumerate(zip(delays, gains), start=1):
        d = int(d * SR)
        echo = np.concatenate([np.zeros(d), echo_fx(x, i)[:-d]]) * g
        (right if i % 2 else left)[:] += echo
    k = 3 - n
    return fade(norm_peak(reverb(np.vstack([left, right]), room, 0.2, seed + n, 7000), -4 + ceiling_k * k), 0.001, 0.05)


def tone_t3b(n):
    """T3b deep sonar: darker ping with a wider downward glide, resonant hull body, slower and longer echoes."""
    fc, k = COUNT_NOTES[n], 3 - n
    t = T(1.5 + 0.25 * k)
    f = fc * (1 + 0.08 * np.exp(-t / 0.08))
    x = (np.sin(phase_of(f)) + 0.08 * np.sin(2 * phase_of(f))) * (1 - np.exp(-t / 0.004)) * np.exp(-t / (0.16 + 0.06 * k))
    x = fft_eq(x, lambda ff: 1 + 1.5 * band_mask(ff, fc * 0.75, 0.25)) + 0.55 * np.sin(TAU * fc / 4 * t) * np.exp(-t / 0.07)
    return ping_echoes(x, n, (0.22, 0.44, 0.66, 0.88), (0.45, 0.3, 0.2, 0.12),
                       lambda y, i: fft_eq(flanger(y, 0.35, 4.0, 1.5, 0.8), lambda ff: lowpass_mask(ff, 3500 / i, 2)), 1.6, 41, 1.0)


def tone_t3c(n):
    """T3c crystal ping: glassy FM ping whose echoes each step a little higher, with a faint ring shimmer."""
    fc, k = COUNT_NOTES[n], 3 - n
    t = T(1.1 + 0.25 * k)
    f = fc * (1 + 0.03 * np.exp(-t / 0.04))
    index = 1.2 * np.exp(-t / 0.15)
    x = np.sin(phase_of(f) + index * np.sin(phase_of(f * 3.01))) * (1 - np.exp(-t / 0.0015)) * np.exp(-t / (0.11 + 0.05 * k))
    x = x * (0.85 + 0.15 * np.sin(TAU * fc * 1.5 * t)) + 0.35 * np.sin(TAU * fc / 4 * t) * np.exp(-t / 0.035)
    def rising(y, i):     # each echo pitched up a quarter-tone more: a sci-fi "answer"
        shifted = varispeed(np.vstack([y, y]), np.full(len(y), 2 ** (i * 0.5 / 12)))[0]
        return flanger(np.concatenate([shifted, np.zeros(len(y) - len(shifted))]), 0.9, 2.0, 0.8, 0.6)
    return ping_echoes(x, n, (0.15, 0.30, 0.45), (0.4, 0.26, 0.16), rising, 1.0, 51, 1.0)


def dissolve(src, seconds, grain_ms, step_ms, drop, seed, smear=0.0, crush_to=0, repeats=0.0, spread=0.6):
    """Phase dissolve family: grains of the build fall in pitch, scatter and thin out over `seconds`, fading slowly."""
    g = rng(seed)
    grain, step = int(grain_ms / 1000 * SR), int(step_ms / 1000 * SR)
    out = np.zeros((2, int((seconds + 0.6) * SR)))
    win = np.hanning(grain)
    at = 0
    while at < seconds * SR:
        u = at / (seconds * SR)
        read = int(at * (1 - smear * u))                                  # smear: the read head lags, freezing the sound
        if g.random() < 1 - 0.75 * u ** 2 and read + 2 * grain < src.shape[1]:
            rate = (1 - drop * u ** 0.8) * (1 + 0.03 * g.standard_normal())
            piece = varispeed(src[:, read:read + int(grain * rate) + 2], np.full(grain, rate))[:, :grain]
            mono = piece.mean(0) * win[:piece.shape[1]]
            if crush_to:
                mono = crush(mono, max(int(16 - (16 - crush_to) * u), crush_to), 1 + int(3 * u))
            gain = (1 - u) ** 0.9                                         # slow, near-linear fade-out
            p = np.clip(g.normal(0, spread * u), -1, 1)
            for r in range(1 + (g.random() < repeats * u) * 2):           # glitch: occasional stutter repeats
                start = at + r * len(mono)
                if start + len(mono) < out.shape[1]:
                    out[:, start:start + len(mono)] += pan(mono, p) * gain * (0.8 ** r)
        at += step
    out = np.vstack([flanger(c, 0.9, 4.0, 1.0, 0.6, i) for i, c in enumerate(out)])
    return reverb(out, 1.8, 0.3, seed + 1, 5000)


def round3(a):
    r3 = OUT / "round3"
    tones = {"T3-sonar-ping": tone_t3, "T3b-deep-sonar": tone_t3b, "T3c-crystal-ping": tone_t3c}
    compare = []
    for name, build in tones.items():
        counts = {n: build(n) for n in (3, 2, 1)}
        for n, x in counts.items():
            write(r3 / "assets" / f"count_{n}-{name}.wav", x)
        mix = np.zeros((2, int(5.0 * SR)))
        place(mix, a["startup"], 0.05, 0.75)
        place(mix, a["charge_buildup"], 0.15, 0.65)
        for n, x in counts.items():
            place(mix, x, 0.15 + (3 - n), 0.6)
        place(mix, a["engage"], 3.03, 1.0)
        mix = master(mix)
        write(r3 / f"tones-{name}.wav", mix)
        compare.append(mix)
    write(r3 / "compare-tones-T3-T3b-T3c.wav", np.hstack([np.hstack([m, np.zeros((2, int(0.8 * SR)))]) for m in compare]))

    cut = 1.7
    src = np.hstack([a["charge_buildup"][:, int(cut * SR):], loop_span(a["charge_hold_loop"], 4.0)])   # enough to dissolve slowly
    cancels = {
        "C4-phase-dissolve-long": dict(seconds=3.2, grain_ms=40, step_ms=18, drop=0.6, seed=141),
        "C4b-smear-dissolve": dict(seconds=3.6, grain_ms=90, step_ms=22, drop=0.7, seed=151, smear=0.85, spread=0.8),
        "C4c-glitch-dissolve": dict(seconds=3.4, grain_ms=30, step_ms=24, drop=0.65, seed=161, crush_to=6, repeats=0.5, spread=0.9),
    }
    compare = []
    for name, kw in cancels.items():
        fx = dissolve(src, **kw)
        write(r3 / "assets" / f"cancel-{name}.wav", fade(norm_peak(fx, -3), 0.002, 0.1))
        mix = np.zeros((2, int(7.5 * SR)))
        place(mix, a["startup"], 0.05, 0.75)
        place(mix, a["charge_buildup"][:, :int(cut * SR)], 0.15, 0.65)
        place(mix, a["count_3"], 0.15, 0.6)
        place(mix, a["count_2"], 1.15, 0.6)
        place(mix, fx * 0.65 / max(peak(fx), 1e-9), 0.15 + cut, 1.0)
        mix = master(mix)
        write(r3 / f"cancel-{name}.wav", mix)
        compare.append(mix)
        print("round3", name, f"{fx.shape[1] / SR:.2f}s")
    write(r3 / "compare-cancel-C4-C4b-C4c.wav", np.hstack([np.hstack([m, np.zeros((2, int(0.8 * SR)))]) for m in compare]))


# ---------- louder, more energetic travel hum variants (python tools/make-audio.py --hums) ----------
HUM_RMS = [-14.0, -12.5, -11.0]     # the current hum is -22/-19.5/-17 and is played at 1.8x; these play at 1.0x


def hum_variant(style, level, seconds=24):
    """Seamless 24 s loop. Every frequency and modulation completes whole cycles (1/24 Hz grid), so there is no seam.
    Unlike the original sub-bass hum, the body sits at 80-1000 Hz, so it carries on laptop speakers and headsets."""
    N = seconds * SR
    t = np.arange(N) / SR
    lfo = lambda m, ph=0.0: np.sin(TAU * m * t / seconds + ph)
    def on_grid(f):
        assert abs(f * seconds - round(f * seconds)) < 1e-9, f
        return f
    def sine(f, amp, vib=0.0, m=1, ph=0.0):
        return amp * np.sin(TAU * on_grid(f) * t + vib * lfo(m, ph) + ph)
    def stack(f, cutoff, odd=False, vib=1.5, m=2, ph=0.0, top=5000):
        """Saw (or square) with a time-varying low-pass: per-harmonic gain follows the periodic cutoff array."""
        y = 0
        for k in range(1, int(top / f) + 1, 2 if odd else 1):
            y = y + np.sin(TAU * on_grid(k * f) * t + k * vib * lfo(m, ph) / 8 + k * ph) / k * lowpass_mask(k * f, cutoff, 2)
        return y
    def pnoise(shape, seed):
        X = np.fft.rfft(rng(seed).standard_normal(N))
        y = np.fft.irfft(X * shape(np.fft.rfftfreq(N, 1 / SR)), N)
        return y / rms(y)
    f0, L = 41.25, level
    chans = []
    for c in range(2):
        ph = 0.7 * c
        if style == "A":
            # Reactor surge: detuned saw unison at 82.5 Hz, the filter breathes open and shut; whine rises per level.
            lo, hi = [(260, 700), (380, 1300), (550, 2200)][L]
            cut = lo + (hi - lo) * (0.5 + 0.5 * lfo([3, 4, 6][L], ph))
            x = sum(stack(f, cut, ph=ph + i) for i, f in enumerate((82.25, 82.5, 82.75))) * 0.45
            x = x + sine(f0, 0.3, 0.5, 1, ph)
            x = x + 0.10 * pnoise(lambda f: band_mask(f, 900 + 400 * L, 0.5), 600 + c) * (0.6 + 0.4 * lfo(5, ph))
            if L >= 1:
                x = x + sine(660.0, 0.07, 3, 3, ph) + stack(165.0, cut * 1.3, ph=ph) * 0.25
            if L >= 2:
                x = x + sine(990.0, 0.06, 5, 5, ph) + sine(1320.0, 0.05, 8, 7, ph) + stack(247.5, cut * 1.6, ph=ph) * 0.15
            x = drive(x * 0.7, 1.8 + 0.4 * L)
        elif style == "B":
            # Pulse core: a square-edged chord pumped by a warp-core heartbeat (1.5, 2 and 3 beats per second).
            rate = [1.5, 2.0, 3.0][L]
            beat = (on_grid(rate) * t) % 1
            attack = 1 - np.exp(-beat * 80)                       # 12 ms rise: no click at each beat or the seam
            pump = 0.45 + 0.55 * attack * np.exp(-beat * 2.7)
            cut = 900 + 600 * L + 300 * lfo(2, ph)
            body = stack(123.75, cut, odd=True, ph=ph) * 0.5 + stack(82.5, cut * 0.8, ph=ph + 1) * 0.35
            thump = sine(82.5, 0.5) * attack * np.exp(-beat * 9)
            x = body * pump + thump + sine(f0, 0.2, 0.4, 1, ph)
            x = x + 0.08 * pnoise(lambda f: band_mask(f, 2500, 0.4), 610 + c) * attack * np.exp(-beat * 6)
            if L >= 1:
                x = x + stack(247.5, cut * 1.5, odd=True, ph=ph) * 0.18 * pump + sine(495.0, 0.06, 2, 3, ph)
            if L >= 2:
                x = x + sine(990.0, 0.05, 4, 6, ph) * (0.5 + 0.5 * pump) + sine(20.625, 0.25)
            x = drive(x * 0.7, 2.0 + 0.3 * L)
        else:
            # Plasma roar: pitched turbulent noise (resonant bands on 82.5 Hz harmonics) over an FM growl.
            idx = [1.6, 2.4, 3.2][L] * (0.75 + 0.25 * lfo(4, ph))
            growl = np.sin(TAU * f0 * t + idx * np.sin(TAU * 82.5 * t + ph))
            bands = lambda f: sum(band_mask(f, 82.5 * k, 0.03) / k ** 0.6 for k in range(1, 13 + 6 * L)) + 0.15 * lowpass_mask(f, 600 + 500 * L, 2)
            roar = pnoise(bands, 620 + 10 * L + c)
            gust = 0.65 + 0.35 * lfo([3, 5, 7][L], ph) * lfo(2, 1.3 * ph + 0.4)
            x = 0.45 * growl + 0.85 * roar * gust + sine(f0, 0.2)
            if L >= 1:
                x = x + 0.12 * pnoise(lambda f: band_mask(f, 1650, 0.25), 640 + c) * (0.5 + 0.5 * lfo(6, ph)) + sine(330.0, 0.08, 2, 2, ph)
            if L >= 2:
                hiss = pnoise(lambda f: band_mask(f, 4000, 0.6), 650 + c)
                x = x + 0.07 * hiss * (0.5 + 0.5 * lfo(9, ph)) ** 2 + sine(1237.5, 0.03, 10, 5, ph) + sine(20.625, 0.25)
            x = drive(x * 0.7, 1.7 + 0.4 * L)
        chans.append(x)
    st = circular_reverb(np.vstack(chans), 1.2, 0.12 + 0.04 * L, 700 + L)
    st = np.vstack([fft_eq(ch, lambda f: highpass_mask(f, 18, 2)) for ch in st])
    return norm_rms(st, HUM_RMS[L], -1.0)


def hums(a):
    """Per-variant travel previews (engage, Warp I, II, III, exit) and a side-by-side comparison with the current hum."""
    hd = OUT / "hums"
    styles = {"A-reactor-surge": "A", "B-pulse-core": "B", "C-plasma-roar": "C"}
    loops = {"current": [(hum(k), 1.8) for k in range(3)]}     # the original sub hum, for comparison
    for name, style in styles.items():
        loops[name] = []
        for L in range(3):
            x = write(hd / "assets" / f"hum_warp{L + 1}_loop-{name}.wav", hum_variant(style, L))
            seam, step = np.max(np.abs(x[:, 0] - x[:, -1])), np.max(np.abs(np.diff(x, axis=1))) * 1.001
            assert seam <= step, f"{name} L{L}: seam {seam:.4f} > {step:.4f}"
            print(f"hum {name:16s} warp {L + 1}: rms {db(rms(x)):6.1f} dBFS, peak {db(peak(x)):5.1f}")
            loops[name].append((x, 1.0))
    compare = []
    for name, lv in loops.items():
        total = 24.0
        mix = np.zeros((2, int(total * SR)))
        place(mix, a["engage"], 0.0, 1.0)
        for k, (start, end) in enumerate([(0.2, 8.0), (7.0, 14.5), (13.5, 21.0)]):
            span = loop_span(lv[k][0], total) * ramp(total, [0, start, start + 1.0, end - 1.2, end], [0, 0, 1, 1, 0])
            place(mix, span, 0, lv[k][1])
        place(mix, a["level_shift"], 6.7, 0.7)
        place(mix, a["level_shift"], 13.2, 0.7)
        place(mix, a["exit"], 19.6, 1.0)
        mix = master(mix)
        if name != "current":
            write(hd / f"travel-{name}.wav", mix)
        # Comparison: 4 s of each level, without engage/exit, at the gain the game would use.
        cmp_ = np.zeros((2, int(13.0 * SR)))
        for k, (x, g) in enumerate(lv):
            place(cmp_, loop_span(x, 4.0) * ramp(4.0, [0, 0.15, 3.7, 4.0], [0, 1, 1, 0]), 0.2 + 4.2 * k, g)
        compare.append(cmp_)
    # One shared master over the comparison, so loudness differences stay audible.
    gap = np.zeros((2, int(0.8 * SR)))
    allc = np.hstack([np.hstack([m, gap]) for m in compare])
    write(hd / "compare-hums-current-A-B-C.wav", fade(allc * min(1.0, 10 ** (-1 / 20) / peak(allc)), 0.0, 0.05))
    print("hums written to", hd)


# ---------- countdown buildups to fit the plasma roar (python tools/make-audio.py --countdown) ----------
COUNT_ROOT = {3: 82.5, 2: 110.0, 1: 165.0}     # E2, A2, E3 roots: each number a fourth or fifth higher, "1" an octave above "3"


def resonant_roar(dur, f_of_t, harmonics, width, seed, extra=None):
    """Noise tuned to the harmonics of a moving root (like the plasma hum), via a time-varying spectral filter."""
    noise = rng(seed).standard_normal(int(round(dur * SR)))
    def gain(tt, ff):
        f = f_of_t(np.clip(tt, 0, dur))
        g = sum(band_mask(ff, k * f, width) / k ** 0.6 for k in range(1, harmonics + 1))
        return g if extra is None else g + extra(tt, ff)
    return stft_shape(noise, gain, 2048, 256)


def cue_finish(x, n, room, seed, spread_ms=11):
    k = 3 - n
    d = int(spread_ms / 1000 * SR)
    st = np.vstack([x, np.concatenate([np.zeros(d), x[:-d]]) * 0.95])
    return fade(norm_peak(reverb(st, room, 0.18 + 0.03 * k, seed, 8000), -1.5), 0.002, 0.06)   # the swell itself escalates


def cue_p1(n):
    """P1 plasma ignition: a spark, then the plasma roar swells and climbs; each number higher, "1" swells into launch."""
    k, f0 = 3 - n, COUNT_ROOT[n]
    dur = 0.95 + 0.2 * k
    t = T(dur)
    rise = 0.55 * dur
    shape = lambda tt: np.where(tt < rise, (tt / rise) ** 2, np.exp(-(tt - rise) / (0.12 + 0.06 * k)))
    fr = lambda tt: f0 * (1 + 0.45 * np.clip(tt / rise, 0, 1))
    roar = resonant_roar(dur, fr, 10 + 3 * k, 0.035, 900 + n)
    roar = roar / rms(roar) * shape(t)
    f = fr(t)
    growl = np.sin(phase_of(f / 2) + (1.0 + 1.5 * k) * shape(t) * np.sin(phase_of(f))) * shape(t)
    spark = fft_eq(rng(910 + n).standard_normal(len(t)), lambda ff: highpass_mask(ff, 3000, 2)) * np.exp(-t / 0.018)
    x = 0.8 * roar + 0.55 * growl + 0.35 * spark
    return cue_finish(drive(x * 0.6, 2.2), n, 0.9, 920 + n)


def cue_p2(n):
    """P2 arc charge: an electric arc snaps and thumps, then a capacitor whine climbs over a plasma hiss."""
    k, f0 = 3 - n, COUNT_ROOT[n]
    dur = 0.9 + 0.2 * k
    t = T(dur)
    g = rng(930 + n)
    clicks = (g.random(len(t)) < 0.004 * np.exp(-t / 0.08)) * g.standard_normal(len(t))
    arc = fft_eq(clicks, lambda ff: band_mask(ff, 3200, 0.8)) * 6
    thump = np.sin(phase_of(45 + 90 * np.exp(-t / 0.04))) * np.exp(-t / 0.09)
    swell = np.clip(t / (0.75 * dur), 0, 1) ** 1.6 * np.exp(-np.maximum(t - 0.75 * dur, 0) / 0.06)
    fw = f0 * 8 * (1 + 0.35 * np.clip(t / (0.75 * dur), 0, 1))           # 660 / 880 / 1320 Hz, sliding up
    whine = (np.sin(phase_of(fw)) + 0.3 * np.sign(np.sin(phase_of(fw / 2))) * 0.4) * swell
    hiss = fft_eq(g.standard_normal(len(t)), lambda ff: band_mask(ff, 2000 + 800 * k, 0.6))
    x = 0.6 * arc + 0.8 * thump + 0.35 * whine + 0.25 * hiss / rms(hiss) * swell * 0.4
    return cue_finish(drive(x * 0.7, 1.8), n, 0.8, 940 + n, 7)


def cue_p3(n):
    """P3 pressure surge: plasma pulses that come faster each number (2, 3, then 5 rolling into a swell), climbing in pitch."""
    k, f0 = 3 - n, COUNT_ROOT[n]
    starts = {3: [0.0, 0.32], 2: [0.0, 0.24, 0.44], 1: [0.0, 0.17, 0.31, 0.42, 0.5]}[n]
    dur = 0.95 + 0.25 * k
    t = T(dur)
    fr = lambda tt: f0 * (1 + 0.3 * np.clip(tt / dur, 0, 1))
    roar = resonant_roar(dur, fr, 12 + 2 * k, 0.04, 960 + n)
    roar /= rms(roar)
    pulses, thumps = np.zeros(len(t)), np.zeros(len(t))
    for i, s in enumerate(starts):
        u = np.maximum(t - s, 0)
        on = t >= s
        pulses += on * (1 - np.exp(-u / 0.006)) * np.exp(-u / (0.07 + 0.02 * i)) * (0.75 + 0.25 * i / max(len(starts) - 1, 1))
        thumps += on * np.sin(TAU * (f0 / 2) * u) * np.exp(-u / 0.06)
    if n == 1:      # the last pulses run together into a swell that the launch takes over
        u = t - 0.5
        pulses += np.where(u > 0, np.clip(u / 0.4, 0, 1) ** 2 * np.exp(-np.maximum(u - 0.4, 0) / 0.12), 0) * 0.9
    x = 0.85 * roar * pulses + 0.5 * thumps
    return cue_finish(drive(x * 0.7, 2.0), n, 0.9, 970 + n)


HUM_ROOT = {3: 55.0, 2: 73.42, 1: 110.0}     # A1, D2, A2: low and humming, still rising, "1" an octave above "3"


def low_hum(f, cutoff, vib_rate=5.0, vib=0.006, detune=0.004):
    """Warm saw-like hum, low-passed, with two slightly detuned voices for a beating, organic body."""
    y = 0
    for d in (-detune, detune):
        ff = f * (1 + d) * (1 + vib * np.sin(TAU * vib_rate * np.arange(len(f)) / SR))
        ph = phase_of(ff)
        for k in range(1, int(1500 / f.max()) + 1):
            y = y + np.sin(k * ph) / k * lowpass_mask(k * ff, cutoff, 2)
    return y / 2


def hum_finish(x, n, room, seed):
    st = np.vstack([x, np.concatenate([np.zeros(int(0.013 * SR)), x[:-int(0.013 * SR)]]) * 0.95])
    st = np.vstack([fft_eq(c, lambda f: lowpass_mask(f, 1800, 2) * highpass_mask(f, 30, 2)) for c in st])
    return fade(norm_peak(reverb(st, room, 0.2, seed, 3000), -1.5), 0.01, 0.08)


def cue_h1(n):
    """H1 deep swell: a warm low hum swells in and leans upward; each number a step higher and fuller."""
    k, f0 = 3 - n, HUM_ROOT[n]
    dur = 0.95 + 0.2 * k
    t = T(dur)
    peak_at = 0.5 * dur
    shape = np.where(t < peak_at, np.sin(0.5 * np.pi * t / peak_at) ** 2, np.exp(-(t - peak_at) / (0.15 + 0.08 * k)))
    f = f0 * (1 + 0.06 * np.clip(t / peak_at, 0, 1))
    cutoff = 250 + (200 + 150 * k) * shape
    x = low_hum(f, cutoff) * shape + 0.5 * np.sin(phase_of(f / 2)) * shape
    return hum_finish(drive(x * 0.8, 1.6), n, 0.9, 1000 + n)


def cue_h2(n):
    """H2 engine throat: the hum opens like a vowel ("mmm" to "ooh"): a formant sweeps up through it."""
    k, f0 = 3 - n, HUM_ROOT[n]
    dur = 1.0 + 0.2 * k
    t = T(dur)
    peak_at = 0.55 * dur
    shape = np.where(t < peak_at, (t / peak_at) ** 1.5, np.exp(-(t - peak_at) / (0.14 + 0.08 * k)))
    f = f0 * (1 + 0.04 * np.clip(t / peak_at, 0, 1))
    raw = low_hum(f, 1400, vib_rate=4.0, vib=0.01)
    formant = lambda tt, ff: band_mask(ff, 180 + (220 + 120 * k) * np.clip(tt / peak_at, 0, 1), 0.7) + 0.25 * lowpass_mask(ff, 120, 2)
    x = stft_shape(raw, formant) * 2.5 * shape + 0.45 * np.sin(phase_of(f / 2)) * shape
    return hum_finish(drive(x * 0.8, 1.7), n, 1.0, 1010 + n)


def cue_h3(n):
    """H3 plasma throb: a low hum with a soft plasma rumble inside, throbbing faster as it swells (a soft thud starts it)."""
    k, f0 = 3 - n, HUM_ROOT[n]
    dur = 1.0 + 0.2 * k
    t = T(dur)
    peak_at = 0.55 * dur
    shape = np.where(t < peak_at, (t / peak_at) ** 1.2, np.exp(-(t - peak_at) / (0.15 + 0.08 * k)))
    rate = (5 + 3 * k) * (1 + np.clip(t / peak_at, 0, 1))                 # throb speeds up within the cue
    throb = 0.7 + 0.3 * np.sin(phase_of(rate))
    f = f0 * (1 + 0.05 * np.clip(t / peak_at, 0, 1))
    rumble = resonant_roar(dur, lambda tt: f0 * (1 + 0.05 * np.clip(tt / peak_at, 0, 1)), 6, 0.05, 1020 + n)
    thud = np.sin(phase_of(f0 * (0.5 + 0.5 * np.exp(-t / 0.05)))) * np.exp(-t / 0.12)
    x = (low_hum(f, 500 + 150 * k) + 0.35 * rumble / rms(rumble)) * shape * throb + 0.6 * thud
    return hum_finish(drive(x * 0.8, 1.8), n, 0.9, 1030 + n)


# ---------- connected spool-ups (python tools/make-audio.py --countdown-spool) ----------
# One continuous 3 s buildup per option that steps up on 3, 2 and 1. It is cut into count_3/2/1 that crossfade over
# SPOOL_XF, so the game still fires each piece on its countdown tick, yet they join into one sound.
SPOOL_LEN, SPOOL_XF = 3.45, 0.15


def smoothstep(x):
    x = np.clip(x, 0, 1)
    return x * x * (3 - 2 * x)


def stepped(t, levels, glide=0.09):
    """Holds levels[0], then glides to levels[1] at 1 s and levels[2] at 2 s (the countdown ticks)."""
    return levels[0] + sum((levels[i] - levels[i - 1]) * smoothstep((t - i) / glide) for i in (1, 2))


def accents(t, tau=0.18):
    return sum(np.where(t >= i, np.exp(-np.maximum(t - i, 0) / tau), 0) for i in (0, 1, 2))


def spool_finish(x, seed):
    # Width only above 300 Hz: a delayed copy of the low hum would cancel around 115 Hz when summed to mono.
    hi = fft_eq(x, lambda f: highpass_mask(f, 300, 2))
    d = int(0.013 * SR)
    st = np.vstack([x, x - hi + np.concatenate([np.zeros(d), hi[:-d]]) * 0.95])
    st = np.vstack([fft_eq(c, lambda f: lowpass_mask(f, 2200, 2) * highpass_mask(f, 30, 2)) for c in st])
    st = reverb(st, 0.9, 0.18, seed, 3000)[:, :int(SPOOL_LEN * SR)]
    return norm_peak(st, -1.5)


def spool_s1():
    """S1 turbine spool: one low hum spins up like a turbine, rising all the way, with a step up and a soft push on each number."""
    t = T(SPOOL_LEN)
    semis = stepped(t, [0, 4, 9]) + 1.5 * t + 6 * smoothstep((t - 2.25) / 0.75) ** 1.5
    f = 55 * 2 ** (semis / 12)
    cutoff = 220 + 1000 * (t / 3) ** 1.6 + 250 * accents(t, 0.25)
    amp = (0.3 + 0.7 * (np.minimum(t, 3) / 3)) * (1 + 0.3 * accents(t)) * smoothstep(t / 0.12)
    rumble = resonant_roar(SPOOL_LEN, lambda tt: 55 * 2 ** ((stepped(tt, [0, 4, 9]) + 1.5 * tt) / 12), 5, 0.06, 1100)
    thud = sum(np.where(t >= i, np.sin(TAU * 41.25 * np.maximum(t - i, 0)) * np.exp(-np.maximum(t - i, 0) / 0.1), 0) for i in (0, 1, 2))
    x = (low_hum(f, cutoff, vib_rate=5.5, vib=0.004) + 0.3 * rumble / rms(rumble) * (t / 3)) * amp + 0.35 * thud
    return spool_finish(drive(x * 0.8, 1.8), 1110)


def spool_s2():
    """S2 rising chord: a root drone holds while a second voice glides up a step on each number and layers stack on,
    so the harmony builds (fourth, then octave and fifth) before everything lifts into launch."""
    t = T(SPOOL_LEN)
    lift = 2 ** (2 * smoothstep((t - 2.4) / 0.6) / 12)                           # last 0.6 s: all rises a whole tone
    drone = low_hum(np.full(len(t), 55.0) * lift, 300 + 300 * t / 3, vib_rate=4.0, vib=0.003)
    voice = low_hum(55 * 2 ** (stepped(t, [7, 17, 24], 0.12) / 12) * lift, 500 + 300 * t / 3, vib_rate=5.0, vib=0.007)
    fifth = low_hum(np.full(len(t), 82.5) * lift, 700) * smoothstep((t - 2.0) / 0.25)
    trem = 1 + 0.15 * np.sin(phase_of(4 + 4 * t / 3))
    amp = (0.35 + 0.65 * (np.minimum(t, 3) / 3)) * smoothstep(t / 0.15) * (1 + 0.2 * accents(t))
    x = (0.8 * drone + 0.7 * voice * smoothstep(t / 0.3) + 0.45 * fifth) * amp * trem
    return spool_finish(drive(x * 0.8, 1.6), 1120)


def spool_s3():
    """S3 plasma pressure: low hum and plasma rumble throb ever faster (3 to 18 pulses a second) as pressure builds;
    each number lands with a thud and a step up; the throb blurs into a continuous roar at launch."""
    t = T(SPOOL_LEN)
    semis = stepped(t, [0, 5, 12]) + t
    f = 55 * 2 ** (semis / 12)
    rate = 3 * 6 ** (np.minimum(t, 3) / 3)
    throb = 1 - (0.45 * (1 - smoothstep((t - 2.4) / 0.6))) * (0.5 + 0.5 * np.sin(phase_of(rate)))
    rumble = resonant_roar(SPOOL_LEN, lambda tt: 55 * 2 ** ((stepped(tt, [0, 5, 12]) + tt) / 12), 8, 0.045, 1130)
    thud = sum(np.where(t >= i, np.sin(phase_of(np.full(len(t), 45.0))) * np.exp(-np.maximum(t - i, 0) / 0.12), 0) for i in (0, 1, 2))
    amp = (0.3 + 0.7 * (np.minimum(t, 3) / 3)) * smoothstep(t / 0.1)
    x = (low_hum(f, 350 + 500 * t / 3) + 0.55 * rumble / rms(rumble)) * amp * throb + 0.5 * thud
    return spool_finish(drive(x * 0.8, 1.9), 1140)


def spool_cues(build):
    """Cuts a spool into count_3/2/1: linear crossfades over SPOOL_XF at each tick sum back to the spool exactly."""
    whole = build()
    def cue(n):
        i = 3 - n
        a, b = int(i * SR), int(min(i + 1 + SPOOL_XF, SPOOL_LEN) * SR) if n > 1 else whole.shape[1]
        x = whole[:, a:b].copy()
        xf = int(SPOOL_XF * SR)
        if n < 3:
            x[:, :xf] *= np.linspace(0, 1, xf)
        x[:, -(xf if n > 1 else int(0.3 * SR)):] *= np.linspace(1, 0, xf if n > 1 else int(0.3 * SR))
        return x
    return cue


def countdown(a, cues=None, tag="P1-P2-P3"):
    cd = OUT / "countdown"
    cues = cues or {"P1-plasma-ignition": cue_p1, "P2-arc-charge": cue_p2, "P3-pressure-surge": cue_p3}
    compare = []
    for name, build in cues.items():
        counts = {n: write(cd / "assets" / f"count_{n}-{name}.wav", build(n)) for n in (3, 2, 1)}
        mix = np.zeros((2, int(7.0 * SR)))
        place(mix, a["startup"], 0.05, 0.75)
        place(mix, a["charge_buildup"], 0.15, 0.45)      # the cues now carry the build: in game, build 0.45, cues 1.0
        for n, x in counts.items():
            place(mix, x, 0.15 + (3 - n), 1.0)
        place(mix, a["engage"], 3.03, 1.0)
        place(mix, loop_span(a["hum_warp1_loop"], 7.0) * ramp(7.0, [0, 3.2, 4.4, 6.4, 7.0], [0, 0, 1, 1, 0]), 0, 1.0)
        mix = master(mix)
        write(cd / f"countdown-{name}.wav", mix)
        compare.append(mix)
        print("countdown", name, " ".join(f"{n}:{counts[n].shape[1] / SR:.2f}s" for n in (3, 2, 1)))
    write(cd / f"compare-countdown-{tag}.wav", np.hstack([np.hstack([m, np.zeros((2, int(0.8 * SR)))]) for m in compare]))


def cancel_final():
    """Chosen cancel (user pick C4, mid length): the build from the 1.7 s point dissolves over ~2 s."""
    src = np.hstack([buildup()[:, int(1.7 * SR):], loop_span(charge_hold(), 3.0)])
    return fade(norm_peak(dissolve(src, seconds=2.1, grain_ms=40, step_ms=18, drop=0.6, seed=141), -3), 0.002, 0.1)


def export():
    """Copies the approved sound effects into the plugin's replaceable folder audio/."""
    dst = ROOT / "audio"
    dst.mkdir(exist_ok=True)
    for f in ASSETS.glob("*.wav"):
        x = read(f)
        if f.stem.startswith("hum_"):
            # The hums hold nothing above ~4 kHz: 24 kHz halves their size. Whole-loop FFT resampling keeps them seamless.
            n = x.shape[1] // 2
            x = np.vstack([np.fft.irfft(np.fft.rfft(c)[:n // 2 + 1], n) / 2 for c in x])
            write(dst / f.name, x, SR // 2)
        else:
            write(dst / f.name, x)
    # voice/ comes from tools/make-voice.py (Kokoro, redistributable); the Susan lines here are local previews only.
    print("exported to", dst)


def main():
    s1 = {}      # S1 turbine spool (user pick): rendered once, cut into the three tick pieces
    s1_cue = lambda n: (s1.setdefault("cue", spool_cues(spool_s1)))(n)
    builders = {"count_3": lambda: s1_cue(3), "count_2": lambda: s1_cue(2), "count_1": lambda: s1_cue(1), "startup": startup, "charge_buildup": buildup, "charge_hold_loop": charge_hold, "cancel": cancel_final,
                "engage": engage, "hum_warp1_loop": lambda: hum_variant("C", 0), "hum_warp2_loop": lambda: hum_variant("C", 1),
                "hum_warp3_loop": lambda: hum_variant("C", 2), "level_shift": level_shift, "exit": exit_release, "emergency": emergency}
    a = {}
    if "--export" in sys.argv:
        export()
        return
    if "--countdown-spool" in sys.argv:
        countdown({name: read(ASSETS / f"{name}.wav") for name in builders},
                  {"S1-turbine-spool": spool_cues(spool_s1), "S2-rising-chord": spool_cues(spool_s2),
                   "S3-plasma-pressure": spool_cues(spool_s3)}, "S1-S2-S3")
        return
    if "--countdown-low" in sys.argv:
        countdown({name: read(ASSETS / f"{name}.wav") for name in builders},
                  {"H1-deep-swell": cue_h1, "H2-engine-throat": cue_h2, "H3-plasma-throb": cue_h3}, "H1-H2-H3")
        return
    if "--countdown" in sys.argv:
        countdown({name: read(ASSETS / f"{name}.wav") for name in builders})
        return
    if "--hums" in sys.argv:
        hums({name: read(ASSETS / f"{name}.wav") for name in builders})
        return
    if "--round3" in sys.argv:
        round3({name: read(ASSETS / f"{name}.wav") for name in builders})
        return
    if "--options" in sys.argv:
        options({name: read(ASSETS / f"{name}.wav") for name in builders})
        return
    for name, build in builders.items():
        a[name] = write(ASSETS / f"{name}.wav", build())
        print(f"{name:18s} {a[name].shape[1] / SR:5.2f}s peak {db(peak(a[name])):6.1f} dBFS rms {db(rms(a[name])):6.1f} dBFS")
    for name in ("hum_warp1_loop", "hum_warp2_loop", "hum_warp3_loop", "charge_hold_loop"):
        x = a[name]
        seam = np.max(np.abs(x[:, 0] - x[:, -1]))
        typical = np.max(np.abs(np.diff(x, axis=1))) * 1.001   # no step larger than any inside the loop
        assert seam <= typical, f"{name}: loop seam jump {seam:.4f} > {typical:.4f}"
    if "--no-voice" not in sys.argv:
        voices()
    voice = {p.stem: read(p) for p in (OUT / "voice-susan").glob("*.wav")}
    sequences(a, voice)
    print("written to", OUT)


main()
