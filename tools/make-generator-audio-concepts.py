# Nine sound design proposals for the three redesigned Subspace Generators (three per size): start-up, seamless operating loop and shut-down each.
# Original procedural synthesis (numpy only): no samples, no recordings, no third-party or game audio, no generative service. Deterministic (fixed seeds).
#   python tools/make-generator-audio-concepts.py [1.5A 2.5B ...]      writes planning/previews/generator-audio-concepts/ (needs ffmpeg for the MP3 files)
#   python tools/make-generator-audio-concepts.py --install          writes the approved ones (APPROVED) to audio/generator_<size>_<part>.wav, 16-bit
# Lengths of loop, start-up joint and shut-down (SIZE) are repeated in GeneratorAudioModel.cs.
#
# How it works: a design is one function of a Segment (time, core energy E, mechanical speed R, pitch curves). The same function renders all three parts, and every
# partial, slow modulation and noise bed runs on a phase clock that is aligned at the joints. So the start-up arrives in exactly the waveform of the loop and the
# shut-down leaves from it, and the crossfades cannot be heard as a change of sound.
#   * loop: every partial and modulation completes whole cycles, noise is built periodic, the machine body is a circular convolution: no seam by construction.
#   * tuning: E (41.2 Hz and its fifths and octaves), the root of the approved warp hums, so generators and warp audio, and several generators, stay consonant.
#   * timing: the singularity's own curve (SingularityModel: 5.6 s to form, brightest haze at 2.8 s, 4.8 s to vanish) and the ring speeds of each block.
import sys, wave, subprocess
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path
import numpy as np

SR, TAU, E1 = 48000, 2 * np.pi, 41.2
OUT = Path(__file__).resolve().parent.parent / 'planning' / 'previews' / 'generator-audio-concepts'
OPER, LUFS = 15.0, -21.0            # seconds of operation in an audition; loudness of the operating part, equal for all nine
JOIN_IN, JOIN_OUT = 1.2, .5         # crossfades start-up > loop, loop > shut-down (baked into the files; the plugin fades the loop the other way)
# loop length, start-up to the joint, shut-down, mechanical run-up and run-down (s): the bigger, the slower
SIZE = {'1.5': dict(L=24, T=5.6, D=5.4, up=4.8, down=4.4), '2.5': dict(L=30, T=6.2, D=6.6, up=5.0, down=5.4), '5': dict(L=36, T=7.4, D=9.4, up=6.4, down=8.2)}
FOLDER = {'1.5': '1.5m-axial-cartridge', '2.5': '2.5m-stator', '5': '5m-advanced-containment'}


def smooth(x): x = np.clip(x, 0, 1); return x * x * x * (x * (6 * x - 15) + 10)
def curve(t, *pts):
    """Smooth curve through (time, value) points."""
    y = np.full_like(t, pts[0][1], dtype=float)
    for (a, p), (b, q) in zip(pts, pts[1:]): y += (q - p) * smooth((t - a) / (b - a))
    return y


class Segment:
    """One part of a sound. tau: loop time (runs on through the joints); t: time since switch-on or switch-off; E: core energy; R: mechanical speed; clock[g]: tau bent by pitch curve g."""
    def __init__(s, size, kind, seed, glide):
        z = SIZE[size]; s.kind, s.L, s.seed, s.size = kind, float(z['L']), seed, size; s.enter = s.L - OPER / 2      # the loop is entered here, so an audition runs across its seam
        T, D = z['T'], z['D']
        if kind == 'loop':
            s.t = s.tau = np.arange(int(s.L * SR)) / SR; one = np.ones_like(s.t); s.E = s.R = one; s.g = {k: one for k in ('em', 'core', 'mech')}
        elif kind == 'start':
            s.t = np.arange(int((T + JOIN_IN) * SR)) / SR; s.tau = s.t - T + s.enter
            s.E = curve(s.t, (.10, 0), (1.5, .20), (2.0, .27), (3.0, 1.10), (T - 1.2, .96), (T - .1, 1)); s.R = smooth(.06 + .94 * np.clip((s.t - .25) / z['up'], 0, 1)) - smooth(np.float64(.06)) * (1 - smooth(s.t / 1.0)); s.R = np.clip(s.R, 0, 1)
            s.g = dict(em=curve(s.t, (0, glide['em']), (.62 * T, 1)), core=curve(s.t, (.8, glide['core']), (3.9, 1)), mech=.04 + .96 * s.R); s.g['mech'][s.t > T - .1] = 1
        else:
            s.pre = 3.0; s.t = np.arange(int((D + s.pre) * SR)) / SR - s.pre; s.tau = s.t + s.enter + OPER - s.L      # run-in: the machine body is already ringing
            s.E = curve(s.t, (0, 1), (.9, .74), (2.6, .42), (4.4, 0)); x_ = np.clip(s.t / z['down'], 0, 1); s.R = np.clip(1 - smooth(.5 * x_ + .5 * x_ ** .8), 0, 1)
            s.g = dict(em=curve(s.t, (0, 1), (4.6, glide['em'])), core=curve(s.t, (0, 1), (4.4, glide['core'])), mech=.03 + .97 * s.R)
        s.clock = {}
        for k, g in s.g.items():
            c = np.cumsum(g) / SR; s.clock[k] = s.tau if kind == 'loop' else c - np.interp(T if kind == 'start' else 0, s.t, c) + np.interp(T if kind == 'start' else 0, s.t, s.tau)
        s.n = s.t.size

    # ---- periodic building blocks
    def lfo(s, cycles, ph=0.0): return np.sin(TAU * cycles * s.tau / s.L + ph)
    def wander(s, seed, lo=1, hi=9, tilt=.6):
        """Slow aimless movement in -1..1 without a period of its own inside the loop."""
        r = np.random.default_rng(s.seed * 1000 + seed); k = np.arange(lo, hi + 1); a = k ** -tilt * r.uniform(.5, 1, k.size); p = r.uniform(0, TAU, k.size); return sum(x * s.lfo(int(c), q) for c, x, q in zip(k, a, p)) / (1.7 * np.sqrt((a ** 2).sum()))
    def turn(s, cycles, ph=0.0): return np.sin(TAU * cycles * s.clock['mech'] / s.L + ph)      # follows the rotors: slows down and stops with them
    def tone(s, f, ph=0.0, g='em', bend=0.0): return np.sin(TAU * round(f * s.L) / s.L * s.clock[g] + ph + bend)
    def level(s, f, root, open_=.9): return np.clip(s.E, 0, 1.2) ** (.75 + open_ * np.log2(np.maximum(f / root, 1)) * .55)      # upper partials appear later and die first
    def bed(s, lo, hi, seed, slope=0.0, g=None):
        """Periodic noise band with soft edges, dB per octave slope; rms 1. g='mech': its pitch follows the rotors."""
        n = int(s.L * SR); f = np.maximum(np.fft.rfftfreq(n, 1 / SR), 1e-3); o = np.log2(f); r = np.random.default_rng(s.seed * 7919 + seed)
        a = 1 / (1 + np.exp(-(o - np.log2(lo)) * 9)) / (1 + np.exp((o - np.log2(hi)) * 9)) * 10 ** (slope * (o - np.log2(lo)) / 20) * r.rayleigh(1, f.size); a[0] = 0
        x = np.fft.irfft(a * np.exp(1j * r.uniform(0, TAU, f.size)), n); x /= x.std()
        if g is None: return x[(np.rint(s.tau * SR).astype(np.int64)) % n]
        return np.interp((s.clock[g] * SR) % n, np.arange(n + 1), np.append(x, x[0]))
    def swell(s, at, rise, fall):
        """Smooth rise and fall at a fixed place of the loop."""
        d = (s.tau - at + s.L / 2) % s.L - s.L / 2; return np.where(d < 0, smooth(1 + d / rise), smooth(1 - d / fall))
    # ---- single events of a start-up or shut-down
    def hit(s, at, modes, attack=.006):
        """A struck or clamped part: decaying modes (frequency, level, decay) with a soft contact."""
        d = np.maximum(s.t - at, 0); on = s.t >= at; return sum(a * np.sin(TAU * f * d + i * 1.3) * np.exp(-d / q) for i, (f, a, q) in enumerate(modes)) * (1 - np.exp(-d / attack)) ** 2 * on
    def gust(s, at, rise, fall): return np.where(s.t < at, smooth(1 + (s.t - at) / rise), smooth(1 - (s.t - at) / fall))


def body(s, x, modes, wet, air=0.0, air_len=.5, top=6500, low=30, tilt=4.0):
    """The machine's own structure: resonances the dry sound excites, a short dark diffuse tail inside the housing, the comfort roll-off above `top`,
    and a presence tilt (dB per octave, 90 Hz to 2 kHz): the character sits in the midrange, where small speakers and headphones play it; the root only carries it."""
    m = int(2.4 * SR); d = np.arange(m) / SR; ir = np.zeros(m)
    for i, (f, a, q) in enumerate(modes): ir += a * np.sin(TAU * f * d + .4 * i) * np.exp(-d / q) * 5 / (q * SR)      # gain at the resonance: 2.5 a, whatever its decay
    r = np.random.default_rng(s.seed + 5); tail = np.convolve(r.standard_normal(m), np.hanning(60) / 30, 'same') * np.exp(-d / air_len) * smooth(d / .02); tail /= np.sqrt((tail ** 2).sum()); ir = ir * wet + tail * air; ir[0] += 1
    n = s.n if s.kind == 'loop' else s.n + m
    if s.kind == 'loop': h = np.zeros(n); h[:m] = ir
    else: h = ir
    f = np.fft.rfftfreq(n, 1 / SR); H = np.fft.rfft(h, n) / np.sqrt(1 + (f / top) ** 4) * (f / low) ** 2 / np.sqrt(1 + (f / low) ** 4); H[0] = 0; H *= 10 ** (tilt / 20 * np.log2(np.clip(f, 90, 2000) / 90))
    return np.fft.irfft(np.fft.rfft(x, n) * H, n)[:s.n]
def warm(x, drive): return np.tanh(x * drive) / drive + .12 * (np.tanh(x * drive) ** 2) / drive      # soft iron saturation: gives the bass harmonics that small speakers can play


def signature(s, root, amp=1.0):
    """What all nine share: a stacked-fifths electromagnetic chord on E (1, 3/2, 9/4, 3, 9/2) whose voices breathe independently and beat against a slightly detuned twin, so the harmony moves without a melody."""
    y = 0
    for i, (q, a) in enumerate(((1, 1.0), (1.5, .42), (2.25, .20), (3, .16), (4.5, .07))):
        f = root * q; lv = (.72 + .28 * s.wander(40 + i, 1, 7)) * s.level(f, root); b = .22 * s.wander(50 + i, 1, 5)
        y = y + a * lv * (s.tone(f, i * 1.1, bend=b) + .55 * s.tone(f + .13 + .06 * i, i * 2.3, bend=-b))
    return y * amp
def ignite(s, root, amp):
    """Shared birth and death of the singularity. Start: charge gathers inward, the seed catches at 2.6 s, the field closes at 5 s. Stop: the field sighs inward and shuts softly at 4.2 s."""
    if s.kind == 'loop': return 0.0
    if s.kind == 'start':
        gather = s.bed(250, 1900, 71, -3) * curve(s.t, (.5, 0), (2.5, 1), (3.3, 0)) ** 2 * .16; k = np.cumsum(root * 1.5 * 2 ** (-1.2 + 1.2 * smooth((s.t - .4) / 2.4))) / SR
        rise = (np.sin(TAU * k) + .4 * np.sin(TAU * 2.003 * k) + .18 * np.sin(TAU * 3.004 * k)) * curve(s.t, (.4, 0), (2.4, .32), (3.4, 0)); d = np.maximum(s.t - 2.55, 0)
        bloom = np.sin(TAU * (root * .5 * d + root * .16 * (1 - np.exp(-d / .22)) * .5)) * (1 - np.exp(-d / .07)) ** 2 * np.exp(-d / .85) * .75; close = (s.tone(root * 3, .3) + .6 * s.tone(root * 4.5, 1)) * s.gust(4.9, .9, .9) * .07
        return (gather + rise + bloom + close) * amp
    k = np.cumsum(root * 1.5 * 2 ** (-1.7 * smooth(s.t / 4.2))) / SR; sigh = (np.sin(TAU * k) + .35 * np.sin(TAU * 2.003 * k)) * curve(s.t, (0, 0), (1.0, .26), (4.3, 0)); draw = s.bed(180, 1200, 72, -4) * s.gust(3.5, 2.6, .75) ** 1.5 * .13; d = np.maximum(s.t - 4.15, 0)
    shut = np.sin(TAU * (root * .42 * d + root * .1 * (1 - np.exp(-d / .1)))) * (1 - np.exp(-d / .03)) ** 2 * np.exp(-d / .28) * .34
    return (sigh + draw + shut) * amp


# ==================================================================== 1.5 m, Axial Cartridge: precise, compact, instrument-like; root E3 over E2
def servo(s, f, amp, rate):
    """Two counter-rotating emitters: two very close, soft gear tones, one per rotor, whose balance drifts from one to the other."""
    k = round(rate * s.L); bal = .5 + .35 * s.wander(60, 1, 6); r = s.R ** .8
    a = s.tone(f, 0, 'mech', .8 * s.turn(k)) + .35 * s.tone(f * 2, 1, 'mech', .5 * s.turn(k)); b = s.tone(f * 1.0135, 2, 'mech', .8 * s.turn(k + 1, 2)) + .3 * s.tone(f * 2.027, 3, 'mech')
    return (a * bal + b * (1 - bal) + s.bed(f * 1.2, f * 3.4, 61, -5, 'mech') * .30 * (.8 + .2 * s.turn(k, 1))) * r * amp
def latch(s, amp, f=820):
    """Precision contacts: collar lock and coil contactors, soft and dry."""
    if s.kind == 'loop': return 0.0
    m = lambda q, a: [(f * q, .5 * a, .020), (f * 1.62 * q, .30 * a, .013), (f * .37 * q, .8 * a, .035)]
    return amp * (s.hit(.10, m(1, 1)) + s.hit(.31, m(1.12, .55)) + s.hit(1.45, m(.8, .5)) if s.kind == 'start' else s.hit(.02, m(.85, .7)) + s.hit(4.45, m(.62, .55), .010))
def a15(s):
    r = E1 * 4; x = signature(s, r, .75) + .42 * s.tone(r / 2, 0) * s.level(r, r) * (.85 + .15 * s.wander(1))
    for v, (sg, ph) in enumerate(((1, 0), (-1, 2.1))):      # harmonics circulate: a bright spot climbs through partials 2-10 while its mirror image descends
        pos = 6 + sg * (3.0 * s.lfo(3, ph) + 1.1 * s.lfo(7, ph * 2))
        for k in range(2, 11): x = x + .30 / k ** .75 * np.exp(-((k - pos) / 1.25) ** 2) * s.level(k * r, r) * s.tone(k * r + .07 * k * sg, k * 1.9 + v, bend=.15 * s.wander(20 + k, 1, 6))
    x = x + servo(s, 494, .085, .55) + s.bed(1800, 5200, 3, -6) * .006 * s.E * (1 + .5 * s.wander(4)) + ignite(s, r, .62) + latch(s, .30)
    return body(s, warm(x * .8, .55), ((r * 2.01, .5, .30), (742, .35, .22), (1187, .22, .16), (1960, .10, .10)), .5, .10, .18, 7000, 60, 4.5)
def b15(s):
    r = E1 * 4; mov = s.wander(1, 1, 8); x = signature(s, r * .75, .50) + .60 * s.tone(r / 2, 0, bend=.3 * mov) * s.level(r, r) + .16 * s.tone(r * 1.2, 1, 'core', .5 * s.wander(2, 1, 6)) * s.level(r * 1.2, r) * (.55 + .45 * s.wander(3, 1, 5))
    plasma = 0      # turbulence behind glass: bands that well up one after the other, never a rhythm
    for i, f in enumerate((210, 330, 505, 760, 1130)): plasma = plasma + s.bed(f * .82, f * 1.2, 10 + i, 0) * (.10 + .90 * np.clip(.35 + .9 * s.wander(20 + i, 3, 26, .35), 0, 1.3) ** 2) * .20 / (1 + .35 * i) * s.level(f, 210)
    voice = sum(a * s.tone(f, i, 'core', 1.6 * s.wander(30 + i, 2, 12)) * np.clip(.4 + .8 * s.wander(35 + i, 1, 9), 0, 1.2) * s.level(f, r) for i, (f, a) in enumerate(((r * 1.5 * 1.003, .15), (r * 2.25, .10), (r * 3.02, .06))))
    x = x + plasma + voice + servo(s, 330, .040, .35) + ignite(s, r * .75, .72) + latch(s, .20, 610)
    return body(s, warm(x * .8, .7), ((172, .55, .42), (318, .9, .38), (521, .7, .30), (846, .45, .22), (1254, .22, .15)), .75, .24, .34, 2600, 50, 5.5)      # the vessel's inharmonic glass modes
def c15(s):
    r = E1 * 4; x = signature(s, r, .28) + .40 * s.tone(r / 2, 0) * s.level(r, r)
    for v, (f, sg, rate, ph) in enumerate(((r, 1, 41, 0), (r * 1.5, -1, 47, 1.7))):      # two fields, one per copper assembly: frequency-modulated layers whose depth breathes in opposition
        ix = (1.75 + .75 * sg * s.wander(5, 1, 8) + .30 * s.lfo(5 + v, ph)) * np.clip(s.E, 0, 1.2); m = s.tone(f * (1 if v else 1.5) + .21 * sg, ph); m2 = s.tone(f * 2 - .17 * sg, ph + 1)
        x = x + (.55, .34)[v] * s.level(f * 1.6, r) * np.sin(TAU * round(f * s.L) / s.L * s.clock['em'] + ph + ix * m + .45 * ix * m2) * (1 + .10 * s.turn(rate, ph) + .05 * s.wander(8 + v, 6, 40, .2))
    under = s.bed(700, 2600, 12, -4) * .075 * s.E * (1 + .35 * s.wander(13, 4, 30, .3)) * (1 + .10 * s.tone(r / 2, 0))
    x = x + under + servo(s, 588, .075, .85) + ignite(s, r, .75) + latch(s, .32, 940)
    return body(s, warm(x * .8, .8), ((248, .5, .25), (664, .45, .18), (1015, .30, .14), (1730, .14, .09)), .5, .10, .16, 5600, 60, 3.2)


# ==================================================================== 2.5 m, Stator + Singularity: the reliable heart of a medium ship; root E2
def rings(s, amp, lo, hi, turns=(.56, .83), depth=.32):
    """The two gimbal rings: broad air and bearing noise that leans in and out with each ring's own turn (200 and 300 degrees per second, as animated); incommensurate, so no beat settles in."""
    a, b = (round(q * s.L) for q in turns); return amp * s.R ** 1.3 * (s.bed(lo, hi, 62, -5, 'mech') * (1 + depth * s.turn(a) + .12 * s.wander(63, 3, 20)) + .6 * s.bed(lo * 1.7, hi * 1.6, 64, -6, 'mech') * (1 + depth * s.turn(b, 1.9)))
def gears(s, f, amp, turns=(.56, .83)):
    a, b = (round(q * s.L) for q in turns); return amp * s.R ** .9 * (s.tone(f, 0, 'mech', .7 * s.turn(a)) + .5 * s.tone(f * 1.5, 1, 'mech', .6 * s.turn(b)) + .28 * s.tone(f * 2.01, 2, 'mech') + .16 * s.tone(f * 3.02, 2, 'mech', .5 * s.turn(a, 1)))
def clamp25(s, amp):
    """Bus contactor, brake release, bearing seat."""
    if s.kind == 'loop': return 0.0
    m = lambda q, a: [(74 * q, a, .11), (163 * q, .55 * a, .07), (402 * q, .24 * a, .035), (911 * q, .10 * a, .016)]
    return amp * (s.hit(.08, m(1, 1)) + s.hit(.46, m(1.25, .45)) + s.hit(1.5, m(.9, .55), .012) if s.kind == 'start' else s.hit(.02, m(.9, .8)) + s.hit(4.95, m(.7, .5), .014))
def a25(s):
    r = E1 * 2; x = signature(s, r, .62)
    for k in range(1, 13): x = x + .62 / k ** 1.05 * (1.25 if k % 2 == 0 else .85) * s.level(k * r, r) * (.78 + .22 * s.wander(20 + k, 1, 8)) * (s.tone(k * r, k * .9) + .4 * s.tone(k * r + .11 * k ** .5, k * 2.2))      # copper on iron: full, even-heavy harmonic series
    x = x + rings(s, .30, 95, 620) + gears(s, 196, .085) + ignite(s, r, 1.0) + clamp25(s, .85)
    return body(s, warm(x * .62, 1.0), ((118, .6, .30), (232, .7, .28), (371, .5, .22), (640, .28, .16), (1060, .12, .10)), .6, .14, .26, 4200, 42, 5.0)
def b25(s):
    r = E1 * 2; x = .55 * s.tone(r, 0, 'core', .25 * s.wander(1)) * s.level(r, r) + .30 * s.tone(r / 2, 0, 'core') * s.level(r, r) + signature(s, r, .30)
    for v, (q, turns, a, ph) in enumerate(((1, 7, .50, 0), (1.5, 11, .40, 2.0), (2.25, 13, .27, 4.1))):      # three rings, three voices: each sweeps its own harmonics as it turns
        pos = 3.2 + 2.3 * s.lfo(turns, ph) + .8 * s.wander(3 + v, 1, 6)
        for k in range(1, 9): f = r * q * k; x = x + a / k ** .55 * np.exp(-((k - pos) / 1.35) ** 2) * s.level(f, r) * (s.tone(f, k + ph, bend=.35 * s.wander(30 + v, 2, 9)) + .7 * s.tone(f + .19 + .05 * k, k * 2 + ph)) * .62
    x = x + s.bed(300, 1500, 8, -5) * .045 * s.E * (1 + .6 * s.lfo(11, 1)) + rings(s, .10, 140, 900, depth=.40) + gears(s, 247, .040) + ignite(s, r, .95) + clamp25(s, .42)
    return body(s, warm(x * .75, .6), ((r * 2.0, .5, .55), (r * 3.01, .5, .50), (r * 4.5, .4, .42), (r * 6.02, .25, .30)), .55, .30, .60, 5200, 42, 5.5)
def c25(s):
    r = E1 * 2; x = signature(s, r, .50) + .75 * s.tone(r / 2, 0) * s.level(r, r)
    for k in range(1, 9): x = x + .60 / k ** 1.25 * s.level(k * r, r) * s.tone(k * r, k, bend=.2 * s.wander(20 + k, 1, 7)) * (.85 + .15 * s.wander(30 + k, 2, 12))
    stroke = np.clip(.5 + .5 * s.turn(23) + .35 * s.turn(16, 1) + .3 * s.wander(9, 5, 30, .2), 0, 1.6) ** 1.6      # heavy running gear: two shafts at different speeds, never the same stroke twice
    x = x + s.R ** 1.2 * (s.bed(60, 260, 40, -3, 'mech') * (.26 + .22 * stroke) + s.bed(240, 900, 41, -5, 'mech') * (.09 + .06 * stroke)) + gears(s, 147, .12, (.53, .77))
    for i, (at, a) in enumerate(((2.1, .8), (6.9, .55), (10.2, 1), (16.4, .7), (19.1, .5), (24.8, .95), (28.0, .45))):      # restrained surges, seven in 30 s at uneven distances
        e = s.swell(at, .55, 1.5) * a * np.clip(s.E, 0, 1); x = x + e * (.20 * s.bed(260, 1300, 50 + i, -5) + .24 * s.tone(r * 3, i, bend=2.2 * e) + .16 * s.tone(r * 4.5, i, bend=-2.0 * e))
    x = x + ignite(s, r, 1.05) + clamp25(s, 1.15)
    return body(s, warm(x * .62, 1.25), ((61, .5, .30), (109, .8, .28), (187, .8, .26), (296, .6, .22), (468, .4, .18), (835, .18, .12)), .75, .16, .30, 3600, 36, 5.0)


# ==================================================================== 5 m, Advanced Containment: mass, depth, slow movement; root E1, always with energy at 80-400 Hz
def yoke(s, amp):
    """Main breaker, containment yoke taking the load, the second ring seating late; on the way down the yoke is released last."""
    if s.kind == 'loop': return 0.0
    m = lambda q, a: [(47 * q, a, .30), (88 * q, .75 * a, .22), (171 * q, .40 * a, .15), (344 * q, .16 * a, .07), (702 * q, .05 * a, .03)]
    return amp * (s.hit(.08, m(1, .9), .010) + s.hit(.62, m(1.3, .35), .012) + s.hit(1.75, m(.86, .75), .018) + s.hit(6.35, m(1.08, .32), .022) if s.kind == 'start' else s.hit(.03, m(.95, .75), .012) + s.hit(4.6, m(.8, .45), .020) + s.hit(7.35, m(.7, .40), .030))
def claws(s, amp, lo, hi, n=6, depth=.38):
    """Six magnet claws at 48 degrees per second pass the coil: a slow lean in the air and iron noise, 0.8 per second, blurred by the second ring's 90 degrees per second."""
    a, b = round(48 / 360 * n * s.L), round(90 / 360 * s.L); return amp * s.R ** 1.2 * s.bed(lo, hi, 62, -4, 'mech') * (1 + depth * .6 * s.turn(a) + depth * .7 * s.turn(b, 1.3) + .25 * s.wander(63, 2, 14))
def a50(s):
    r = E1; x = signature(s, r * 2, .55) + .95 * s.tone(r, 0, bend=.2 * s.wander(1)) * s.level(r, r) + .5 * s.tone(r + .11, 1) * s.level(r, r)
    for k in range(2, 13): x = x + .72 / k ** .92 * s.level(k * r, r) * (.60 + .40 * s.wander(20 + k, 1, 6, .4)) * (s.tone(k * r, k * 1.7, bend=.25 * s.wander(40 + k, 1, 5)) + .5 * s.tone(k * r + .055 * k, k * .6))
    for i, (at, a) in enumerate(((4.0, 1), (13.5, .7), (21.0, .9), (31.0, .75))):      # gravity leaning in: the tone sinks a little and comes back
        e = s.swell(at, 2.6, 3.4) * a; x = x + .34 * e * s.E * s.tone(r * 1.5, i, 'core', -3.0 * e) + .20 * e * s.E * s.bed(70, 330, 30 + i, -4)
    x = x + claws(s, .22, 60, 420) + s.R * .06 * (s.tone(98, 0, 'mech') + .5 * s.tone(147, 1, 'mech', .6 * s.turn(29))) + ignite(s, r * 2, .72) + yoke(s, 1.15)
    return body(s, warm(x * .55, 1.25), ((58, .5, .5), (97, .8, .5), (164, .8, .42), (263, .55, .34), (412, .35, .24), (690, .12, .14)), .7, .26, .75, 3600, 32, 6.2)
def b50(s):
    r = E1; x = signature(s, r * 2, .42) + .60 * s.tone(r, 0, 'core', .5 * s.wander(1, 1, 5)) * s.level(r, r)
    glide = 0
    for lane, (q, a) in enumerate(((1, .34), (1.5, .24))):      # slow drifting clusters (up to a third of a semitone) round the chord, each pair passing through unison at its own time
        for k, h in enumerate((2, 3, 4, 6, 8)):
            f = r * q * h; w = s.wander(20 + 5 * lane + k, 1, 7, .3); w2 = s.wander(60 + 5 * lane + k, 1, 7, .3); lv = np.clip(.45 + .75 * s.wander(80 + 5 * lane + k, 1, 8, .3), .05, 1.3)
            glide = glide + a / (1 + .33 * k) * lv * s.level(f, r) * (s.tone(f, k, 'core', 3.4 * w) + .8 * s.tone(f * 1.0021, k + 2, 'core', -3.4 * w2))
    x = x + glide
    for i, (at, a) in enumerate(((2.5, .8), (9.0, 1), (17.8, .7), (24.0, .95), (32.4, .75))): e = s.swell(at, 3.2, 1.6) ** 1.5 * a * s.E; x = x + e * (.17 * s.bed(180, 1500, 30 + i, -5) + .14 * s.tone(r * 9, i, 'core', 5 * e))      # reversed breaths: they gather instead of striking
    x = x + claws(s, .07, 80, 500) + ignite(s, r * 2, 1.25) + yoke(s, .55); d = (5.2 + 3.6 * s.wander(3, 1, 5)) / 1000      # one moving reflection inside the cage: a very slow notch travels through the spectrum
    n = np.arange(s.n); q = n - d * SR; back = np.interp(q % s.n, np.arange(s.n + 1), np.append(x, x[0])) if s.kind == 'loop' else np.interp(q, n, x, left=0.0)
    return body(s, warm((x + .62 * back) * .55, .8), ((r * 3.01, .6, .9), (r * 4.52, .6, .8), (r * 6.7, .45, .6), (r * 10.1, .25, .45)), .55, .55, 1.15, 4600, 32, 6.2)
def c50(s):
    r = E1; x = signature(s, r * 2, .40) + .85 * s.tone(r, 0) * s.level(r, r)
    for k in range(2, 11): x = x + .70 / k ** 1.0 * s.level(k * r, r) * s.tone(k * r, k * 1.3, bend=.15 * s.wander(20 + k, 1, 6)) * (.8 + .2 * s.wander(30 + k, 1, 9))
    lean = .5 + .5 * s.turn(round(48 / 360 * 6 * s.L)); lean2 = .5 + .5 * s.turn(round(90 / 360 * 2 * s.L), 1.1); mass = (.55 * lean ** 1.5 + .45 * lean2) * (1 + .30 * s.wander(7, 2, 16))      # big iron under load, driven slowly
    x = x + s.R ** 1.1 * (s.bed(48, 210, 40, -2, 'mech') * (.34 + .34 * mass) + s.bed(200, 760, 41, -5, 'mech') * (.11 + .12 * mass)); a, b = round(48 / 360 * 6 * s.L), round(.5 * s.L)
    x = x + s.R ** .9 * .14 * (s.tone(110, 0, 'mech', 1.0 * s.turn(a)) + .6 * s.tone(165, 1, 'mech', .8 * s.turn(b)) + .35 * s.tone(221, 2, 'mech', .8 * s.turn(a, 1)) + .15 * s.tone(442, 3, 'mech', .6 * s.turn(b)))
    for i, (at, a_) in enumerate(((5.5, 1), (14.6, .6), (20.2, .9), (29.7, .8))):      # surges under control: a long push, held, let go
        e = s.swell(at, 1.7, 2.7) * a_ * np.clip(s.E, 0, 1); x = x + e * (.34 * s.tone(r * 3, i, bend=1.8 * e) + .22 * s.tone(r * 4.5, i, bend=2.6 * e) + .12 * s.tone(r * 9, i, bend=3 * e) + .24 * s.bed(150, 1100, 30 + i, -5))
    x = x + ignite(s, r * 2, 1.2) + yoke(s, 1.75)
    return body(s, warm(x * .52, 1.6), ((52, .5, .50), (83, .8, .50), (137, .9, .44), (214, .8, .38), (331, .6, .30), (522, .32, .20), (905, .10, .10)), .85, .28, .62, 3400, 32, 4.5)


# name, title, design, seed, pitch the electromagnetic and core voices start from
CONCEPTS = {'1.5A': ('Precision Resonance', a15, 11, dict(em=.75, core=.5)), '1.5B': ('Contained Singularity', b15, 12, dict(em=.67, core=.5)), '1.5C': ('Microfield Accelerator', c15, 13, dict(em=.5, core=.5)),
            '2.5A': ('Electromagnetic Stator', a25, 21, dict(em=.67, core=.5)), '2.5B': ('Harmonic Gyroscope', b25, 22, dict(em=.75, core=.5)), '2.5C': ('Industrial Subspace Core', c25, 23, dict(em=.6, core=.5)),
            '5A': ('Gravitational Reactor', a50, 31, dict(em=.67, core=.5)), '5B': ('Spacetime Resonance', b50, 32, dict(em=.75, core=.6)), '5C': ('Capital-Class Containment', c50, 33, dict(em=.6, core=.5))}


# ==================================================================== loudness, assembly, files
def kweight(x):
    """ITU-R BS.1770 K-weighting at 48 kHz, applied in the frequency domain."""
    n = x.size + SR; z = np.exp(-1j * TAU * np.fft.rfftfreq(n)); P = lambda c: c[0] + c[1] * z + c[2] * z * z
    H = P((1.53512485958697, -2.69169618940638, 1.19839281085285)) / P((1, -1.69065929318241, .73248077421585)) * P((1, -2, 1)) / P((1, -1.99004745483398, .99007225036621)); return np.fft.irfft(np.fft.rfft(x, n) * H, n)[:x.size]
def lufs(x): return -.691 + 10 * np.log10(np.mean(kweight(x) ** 2))
def ceiling(x, db=-1.5):
    c = 10 ** (db / 20); k = .7 * c; a = np.abs(x); return np.where(a > k, np.sign(x) * (k + (c - k) * np.tanh((a - k) / (c - k))), x)
def write(path, x):
    """24-bit mono: in the game each generator is one point in space."""
    path.parent.mkdir(parents=True, exist_ok=True); v = np.rint(np.clip(x, -1, 1) * 8388607).astype('<i4'); b = v.view(np.uint8).reshape(-1, 4)[:, :3].tobytes()
    with wave.open(str(path), 'wb') as w: w.setnchannels(1); w.setsampwidth(3); w.setframerate(SR); w.writeframes(b)
def mp3(path, title): subprocess.run(['ffmpeg', '-v', 'error', '-y', '-i', str(path), '-codec:a', 'libmp3lame', '-b:a', '256k', '-metadata', 'title=' + title, str(path.with_suffix('.mp3'))], check=True)


APPROVED = {'1.5B': 'compact', '2.5A': 'standard', '5B': 'capital'}
def install(key):
    title, design, seed, glide = CONCEPTS[key]; d = OUT / FOLDER[key[:-1]] / f'{key[-1]}-{title.lower().replace(" ", "-")}'
    for i, part in enumerate(('startup', 'loop', 'shutdown')):
        with wave.open(str(d / f'{key[:-1]}m-{key[-1]}-{part}.wav')) as w: b = np.frombuffer(w.readframes(w.getnframes()), np.uint8).reshape(-1, 3)
        v = np.zeros((len(b), 4), np.uint8); v[:, 1:] = b; x = v.view('<i4')[:, 0] / 65536; r = np.random.default_rng(seed + i); y = np.rint(x + r.random(x.size) - r.random(x.size)).clip(-32768, 32767).astype('<i2')      # triangular dither
        with wave.open(str(OUT.parents[2] / 'audio' / f'generator_{APPROVED[key]}_{part}.wav'), 'wb') as w: w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR); w.writeframes(y.tobytes())


def render(key):
    title, design, seed, glide = CONCEPTS[key]; size, letter = key[:-1], key[-1]; z = SIZE[size]; seg = {k: Segment(size, k, seed, glide) for k in ('start', 'loop', 'stop')}; y = {k: design(s) for k, s in seg.items()}
    L = y['loop'].size; i, o = int(JOIN_IN * SR), int(JOIN_OUT * SR); start = y['start']; start[-i:] *= np.linspace(1, 0, i); start[:240] *= np.linspace(0, 1, 240)
    stop = y['stop'][int(seg['stop'].pre * SR):]; stop[:o] *= np.linspace(0, 1, o); e = int(.9 * SR); stop[-e:] *= 1 - smooth(np.arange(e) / e)
    g = 10 ** ((LUFS - lufs(y['loop'])) / 20); start, loop, stop = (ceiling(v * g) for v in (start, y['loop'], stop))
    # audition: silence, start-up, 15 s of operation across the loop's seam, shut-down, silence
    T, p0, m = int(z['T'] * SR), int(seg['loop'].enter * SR), int(OPER * SR); run = loop[(p0 + np.arange(m + o)) % L].copy(); run[:i] *= np.linspace(0, 1, i); run[-o:] *= np.linspace(1, 0, o)
    lead = SR; mix = np.zeros(lead + T + m + stop.size + int(1.5 * SR)); mix[lead:lead + start.size] += start; mix[lead + T:lead + T + run.size] += run; mix[lead + T + m:lead + T + m + stop.size] += stop; mix = ceiling(mix)
    d = OUT / FOLDER[size] / f'{letter}-{title.lower().replace(" ", "-")}'; stem = f'{size}m-{letter}'
    for n, v in (('startup', start), ('loop', loop), ('shutdown', stop)): write(d / f'{stem}-{n}.wav', v)
    p = d / f'{stem}-audition.wav'; write(p, mix); mp3(p, f'{size} m {letter}: {title}'); return key, mix


def main():
    keys = list(APPROVED) if '--install' in sys.argv else [a for a in sys.argv[1:] if a in CONCEPTS] or list(CONCEPTS)
    with ProcessPoolExecutor(min(len(keys), 9)) as ex: mixes = dict(ex.map(render, keys))
    for size in SIZE:
        k = [size + c for c in 'ABC']
        if all(q in mixes for q in k): p = OUT / 'comparisons' / f'{size}m-A-B-C.wav'; write(p, np.concatenate([v for q in k for v in (mixes[q], np.zeros(int(.5 * SR)))])); mp3(p, f'{size} m generator: A, B, C')
    if '--install' in sys.argv: [install(k) for k in keys]
    print('written', ', '.join(keys))


if __name__ == '__main__': main()
