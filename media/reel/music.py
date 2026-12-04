# rantix reel için özgün müzik: 120 BPM, 16 ölçü (32 sn), Am–F–C–G.
import numpy as np, wave, sys

SR = 44100
BPM = 120
BEAT = 60 / BPM
BAR = 4 * BEAT
BARS = 16
N = int(SR * BAR * BARS) + SR  # +1 sn kuyruk
rng = np.random.default_rng(7)
out = np.zeros((N, 2))

def midi(m): return 440.0 * 2 ** ((m - 69) / 12)

def add(sig, t0, pan=0.0, gain=1.0):
    i = int(t0 * SR)
    if i >= N: return
    sig = sig[: N - i] * gain
    l = np.cos((pan + 1) * np.pi / 4); r = np.sin((pan + 1) * np.pi / 4)
    out[i:i + len(sig), 0] += sig * l
    out[i:i + len(sig), 1] += sig * r

def env(n, a=0.005, d=0.2, s=0.0, r=0.05, hold=None):
    t = np.arange(n) / SR
    e = np.where(t < a, t / max(a, 1e-6), s + (1 - s) * np.exp(-(t - a) / max(d, 1e-6)))
    if hold is not None:
        rel = np.clip((t - hold) / r, 0, 1)
        e = e * (1 - rel)
    return e

def fft_filter(x, lo=None, hi=None):
    X = np.fft.rfft(x); f = np.fft.rfftfreq(len(x), 1 / SR)
    m = np.ones_like(f)
    if lo: m *= 1 / (1 + (lo / np.maximum(f, 1)) ** 4)
    if hi: m *= 1 / (1 + (f / hi) ** 4)
    return np.fft.irfft(X * m, len(x))

def saw(freq, n, detune=0.0):
    t = np.arange(n) / SR
    y = np.zeros(n)
    for k in range(1, 14):
        if freq * k > 9000: break
        y += np.sin(2 * np.pi * freq * k * t * (1 + detune)) / k
    return y * 0.6

# Akorlar (Am, F, C, G) – kök + üçlü + beşli + oktav
chords = [[57, 60, 64, 69], [53, 57, 60, 65], [48, 52, 55, 60], [55, 59, 62, 67]]
bass_roots = [45, 41, 36, 43]

def section(bar):
    if bar < 2: return 'intro'
    if bar < 12: return 'main'
    if bar < 14: return 'lift'
    return 'outro'

kick_times = []
for bar in range(BARS):
    sec = section(bar)
    ch = chords[bar % 4]; t0 = bar * BAR
    # Pad
    n = int(BAR * SR) + int(0.6 * SR)
    pad = sum(saw(midi(m), n, d) for m in ch for d in (-0.004, 0.004))
    pad = fft_filter(pad, hi=1400 if sec == 'intro' else 2600) * env(n, a=0.4, d=10, s=1, r=0.6, hold=BAR)
    add(pad, t0, 0, 0.05 if sec != 'outro' else 0.045)
    # Arpej (pluck)
    pattern = [0, 2, 1, 3, 2, 1, 3, 2]
    for s in range(16 if sec in ('main', 'lift') else 8):
        step = BEAT / 4 if sec in ('main', 'lift') else BEAT / 2
        m = ch[pattern[s % 8]] + 12 + (12 if sec == 'lift' and s % 4 == 3 else 0)
        nn = int(0.45 * SR); t = np.arange(nn) / SR
        f = midi(m)
        y = (np.sin(2 * np.pi * f * t) + 0.35 * np.sin(2 * np.pi * 2 * f * t) + 0.12 * np.sin(2 * np.pi * 3 * f * t))
        y *= env(nn, a=0.002, d=0.16)
        add(y, t0 + s * step, 0.35 if s % 2 else -0.35, 0.10)
    if sec == 'intro' and bar == 1:
        # yükselen beyaz gürültü
        nn = int(BAR * SR); t = np.arange(nn) / SR
        nz = fft_filter(rng.standard_normal(nn), lo=1500, hi=9000) * (t / BAR) ** 2
        add(nz, t0, 0, 0.05)
    if sec in ('main', 'lift', 'outro'):
        # Bas
        root = bass_roots[bar % 4]
        for b8 in range(8):
            if sec == 'outro' and b8 > 3: break
            nn = int(BEAT / 2 * SR * 0.9); t = np.arange(nn) / SR
            f = midi(root + (12 if b8 in (3, 7) else 0))
            y = np.sin(2 * np.pi * f * t) + 0.25 * np.sin(2 * np.pi * 2 * f * t)
            y *= env(nn, a=0.004, d=0.18, s=0.5, r=0.03, hold=BEAT / 2 * 0.8)
            add(y, t0 + b8 * BEAT / 2, 0, 0.22)
        # Davul
        for b in range(4):
            tb = t0 + b * BEAT
            if sec == 'outro' and bar == 15 and b > 0: break
            # kick
            nn = int(0.35 * SR); t = np.arange(nn) / SR
            ph = 2 * np.pi * np.cumsum(45 + 110 * np.exp(-t * 30)) / SR
            k = np.sin(ph) * np.exp(-t * 9)
            add(k, tb, 0, 0.55); kick_times.append(tb)
            # clap 2 ve 4
            if b in (1, 3):
                nn = int(0.25 * SR); t = np.arange(nn) / SR
                c = fft_filter(rng.standard_normal(nn), lo=900, hi=4500) * np.exp(-t * 18)
                add(c, tb, 0.05, 0.22)
            # hihat (sekizlik, offbeat vurgulu)
            for h in range(2 if sec != 'lift' else 4):
                nn = int(0.06 * SR); t = np.arange(nn) / SR
                hh = fft_filter(rng.standard_normal(nn), lo=7000) * np.exp(-t * 70)
                step = BEAT / (2 if sec != 'lift' else 4)
                add(hh, tb + h * step, -0.25, 0.06 if h % 2 else 0.03)
    if sec == 'lift' and bar == 13:
        nn = int(BAR * SR); t = np.arange(nn) / SR
        nz = fft_filter(rng.standard_normal(nn), lo=2000, hi=10000) * (t / BAR) ** 2
        add(nz, t0, 0, 0.06)

# Kick'e göre hafif "sidechain" (pad + arpej boşluk bırakır) – kick'ler zaten toplamda, tüm karışıma hafif uygula
duck = np.ones(N)
for kt in kick_times:
    i = int(kt * SR); n = int(0.25 * SR)
    seg = 1 - 0.25 * np.exp(-np.arange(n) / SR * 14)
    duck[i:i + n] = np.minimum(duck[i:i + n], seg[: max(0, min(n, N - i))])

# Basit yankı: üstel sönümlü gürültü ile konvolüsyon
ir_n = int(1.6 * SR); t = np.arange(ir_n) / SR
for ch in range(2):
    ir = rng.standard_normal(ir_n) * np.exp(-t * 3.2); ir[0] = 0
    ir = fft_filter(ir, hi=5000); ir /= np.sqrt(np.sum(ir ** 2))
    L = 1 << int(np.ceil(np.log2(N + ir_n)))
    wet = np.fft.irfft(np.fft.rfft(out[:, ch], L) * np.fft.rfft(ir, L), L)[:N]
    out[:, ch] = out[:, ch] + 0.22 * wet
out *= duck[:, None]

# Bitiş: son ölçüde sönümlenme
total = BAR * BARS
tt = np.arange(N) / SR
fade = np.clip((total + 0.8 - tt) / 2.0, 0, 1)
out *= fade[:, None]
out /= np.max(np.abs(out)) + 1e-9
out = np.tanh(out * 1.6) / np.tanh(1.6) * 0.89
pcm = (out * 32767).astype('<i2')
with wave.open(sys.argv[1], 'wb') as w:
    w.setnchannels(2); w.setsampwidth(2); w.setframerate(SR); w.writeframes(pcm.tobytes())
print('ok', N / SR, 'sn')
