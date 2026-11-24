"""Remove mouth clicks / lip smacks that are separated from speech by a moment of quiet.
Usage: python declick.py in.wav out.wav report.csv
"""
import sys, csv
import numpy as np
from scipy.io import wavfile
from scipy.signal import butter, sosfiltfilt

inp, outp, rep = sys.argv[1:4]
sr, x = wavfile.read(inp); x = x.astype(np.float32) / 32768
if x.ndim == 1: x = x[:, None]
mono = x.mean(1)
H = int(sr * 0.002)
def env(s):
    n = len(s) // H
    return 20 * np.log10(np.sqrt((s[:n * H].reshape(n, H) ** 2).mean(1)) + 1e-9)
ea = env(mono)
el = env(sosfiltfilt(butter(4, [100, 1000], 'bp', fs=sr, output='sos'), mono))   # voice band
eh = env(sosfiltfilt(butter(4, 2000, 'hp', fs=sr, output='sos'), mono))
n = len(ea)

QUIET = -64          # "nothing happening" level
SEP = 8              # >=16 ms of quiet separates an island from its neighbours
active = ea > QUIET
# islands = active runs, joined across quiet holes shorter than SEP
runs = []; i = 0
while i < n:
    if active[i]:
        j = i
        while j < n and active[j]: j += 1
        runs.append([i, j]); i = j
    else: i += 1
isl = []
for r in runs:
    if isl and r[0] - isl[-1][1] < SEP: isl[-1][1] = r[1]
    else: isl.append(r)

out = x.copy(); fixed = []
fade = int(sr * 0.003)
for k, (a, b) in enumerate(isl):
    dur = (b - a) * 2
    pk = ea[a:b].max()
    voiced = (el[a:b] > -42).sum() * 2           # ms of voice-band energy
    if dur > 150 or voiced > 12 or pk > -30:     # looks like speech: leave it
        continue
    # click-like: either very short, or spiky in the highs
    spiky = (eh[a:b].max() - np.median(eh[a:b])) > 6
    if not ((dur <= 30) or (dur <= 120 and spiky)):
        continue
    s0, s1 = a * H - fade, b * H + fade
    s0 = max(s0, 0); s1 = min(s1, len(out))
    g = np.ones(s1 - s0, np.float32)
    g[fade:-fade] = 0
    g[:fade] = np.linspace(1, 0, fade); g[-fade:] = np.linspace(0, 1, fade)
    out[s0:s1] *= g[:, None]
    prev_gap = (a - isl[k - 1][1]) * 2 if k else 9999
    next_gap = (isl[k + 1][0] - b) * 2 if k + 1 < len(isl) else 9999
    fixed.append((a * H / sr, b * H / sr, dur, pk, prev_gap, next_gap))

wavfile.write(outp, sr, (np.clip(out, -1, 1) * 32767).astype(np.int16))
def mmss(t): return f"{int(t // 60)}:{t % 60:05.2f}"
with open(rep, 'w', newline='') as fh:
    w = csv.writer(fh); w.writerow(['time (new edit)', 'length ms', 'peak dB', 'gap to previous sound ms', 'gap to next sound ms'])
    for t0, t1, d, pk, pg, ng in fixed: w.writerow([mmss(t0), d, round(pk, 1), min(pg, 9999), min(ng, 9999)])
print('islands', len(isl), 'removed', len(fixed))
