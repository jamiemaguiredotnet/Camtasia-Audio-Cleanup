"""Clean pauses/mouth noise from a Camtasia StitchedMedia clip.
Usage: python edit.py proj.tscproj heard.wav vid.gray out.tscproj cutlist.csv
"""
import sys, json, copy, csv
sys.path.insert(0, '/home/claude/cam/scripts')
from feat import *

proj, heard, vidraw, outp, cutcsv = sys.argv[1:6]
FPS = 30
GAP_MIN = 0.8        # only shorten pauses longer than this
PAD = 0.2            # silence kept after speech and before next speech
MOT_PRE, MOT_POST = 0.2, 0.5   # kept around on-screen changes in a pause
END_PAD = 0.5
MANUAL_REMOVE = [(198.55, 199.35, 'likely cough / throat clear')]
FLAG_ONLY = [(117.64, 118.18, 'isolated loud voiced sound, kept: check it is a wanted word')]

d = json.load(open(proj))
track = d['timeline']['sceneTrack']['scenes'][0]['csml']['tracks'][0]
m = track['medias'][0]
S0, SD = m['mediaStart'], m['mediaDuration']
TOT = max(s['start'] + s['duration'] for s in m['medias'])
segs = [(s['start'], s['duration'], s['video']['mediaStart'], s) for s in m['medias']]

def t2src(t):
    S = S0 + t * FPS
    for st, du, ms, _ in segs:
        if st <= S < st + du: return (ms + S - st) / FPS
    return None

# ---------- audio events ----------
sr, x, rms, flat, cent, voic, lowE = feats(heard)
on = rms > -60; n = len(on)
ev = []; i = 0
while i < n:
    if on[i]:
        j = i
        while j < n and on[j]: j += 1
        ev.append([i, j]); i = j
    else: i += 1
M = []
for e in ev:
    if M and e[0] - M[-1][1] <= 6: M[-1][1] = e[1]
    else: M.append(e)
speech, noise = [], []
for a, b in M:
    t0, t1 = a / 100, b / 100; pk = rms[a:b].max()
    if any(r0 <= t0 and t1 <= r1 for r0, r1, _ in MANUAL_REMOVE): continue
    if (t1 - t0 <= 0.12 and pk <= -35) or pk < -45: noise.append((t0, t1, pk))
    else: speech.append((t0, t1))
L = len(x) / sr

# ---------- motion ----------
v = np.fromfile(vidraw, np.uint8).reshape(-1, 270, 480).astype(np.int16)
motion = np.r_[0, (np.abs(np.diff(v, axis=0)) > 12).mean((1, 2)) * 100]
def moving(t):
    s = t2src(t)
    return s is not None and motion[min(int(s * 10), len(motion) - 1)] > 0.3

# ---------- keep intervals (timeline seconds) ----------
start_keep = max(0.0, speech[0][0] - PAD)
end_keep = min(L, speech[-1][1] + END_PAD)
keep = []; log = []
cur = start_keep
for k in range(len(speech) - 1):
    e, s = speech[k][1], speech[k + 1][0]
    if s - e <= GAP_MIN: continue
    windows = [(e, e + PAD)]
    t = e
    while t < s:
        if moving(t):
            t2 = t
            while t2 < s and moving(t2): t2 += 0.1
            windows.append((max(e, t - MOT_PRE), min(s, t2 + MOT_POST))); t = t2
        else: t += 0.1
    windows.append((s - PAD, s))
    windows.sort(); W = []
    for w in windows:
        if W and w[0] <= W[-1][1]: W[-1] = (W[-1][0], max(W[-1][1], w[1]))
        else: W.append(w)
    # holes inside the pause = removed
    for (a0, a1), (b0, b1) in zip(W, W[1:]):
        if b0 - a1 >= 0.1:
            keep.append((cur, a1)); cur = b0
            why = 'pause'
            if any(r0 < b0 and r1 > a1 for r0, r1, _ in MANUAL_REMOVE):
                why = 'pause + ' + [w for r0, r1, w in MANUAL_REMOVE if r0 < b0 and r1 > a1][0]
            log.append((a1, b0, why, round(s - e, 2), len(W) > 2))
keep.append((cur, end_keep))

# ---------- convert to stitched frames ----------
def f_lo(t): return int(np.floor(t * FPS + 1e-6))
def f_hi(t): return int(np.ceil(t * FPS - 1e-6))
A = S0 + f_lo(start_keep); B = S0 + f_hi(end_keep)
keepS = [(0, A)]
for a, b in keep:
    fa, fb = S0 + f_lo(a), S0 + f_hi(b)
    fa = max(fa, keepS[-1][1])
    if fb > fa:
        if fa == keepS[-1][1]: keepS[-1] = (keepS[-1][0], fb)
        else: keepS.append((fa, fb))
if B < TOT:
    if keepS[-1][1] >= B: keepS[-1] = (keepS[-1][0], TOT)
    else: keepS.append((B, TOT))  # tail kept as a trim, so it can be dragged back

# ---------- per-frame volume in old stitched coords ----------
kf = [(k['time'], k['value']) for k in m['parameters']['volume']['keyframes']]
vol = np.ones(TOT)
for (t, val), nxt in zip(kf, kf[1:] + [(TOT, None)]):
    vol[t:nxt[0]] = val
sp_frames = np.zeros(TOT, bool)
for a, b in speech:
    sp_frames[S0 + f_lo(a - 0.02): S0 + f_hi(b + 0.02)] = True
muted = []
for t0, t1, pk in noise:
    fa, fb = S0 + f_lo(t0 - 0.02), S0 + f_hi(t1 + 0.03)   # frames [fa,fb)
    # the 1-frame ramps touch fa-1 and fb, which must not contain speech
    if sp_frames[max(fa - 1, 0):min(fb + 1, TOT)].any(): continue
    vol[fa:fb] = 0; muted.append((t0, t1, pk))

# ---------- rebuild stitched segments ----------
nid = [max(int(s) for s in __import__('re').findall(r'"id"\s*:\s*(\d+)', open(proj).read())) + 1]
def newid():
    nid[0] += 1; return nid[0] - 1
newsegs = []; old2new = {}; pos = 0
for ka, kb in keepS:
    for st, du, ms, s in segs:
        a, b = max(ka, st), min(kb, st + du)
        if b <= a: continue
        ns = copy.deepcopy(s); L_ = b - a; src = ms + (a - st)
        ns['id'] = newid(); ns['start'] = pos; ns['duration'] = L_
        for k in ('video', 'audio'):
            ns[k]['id'] = newid(); ns[k]['start'] = pos; ns[k]['duration'] = L_
            ns[k]['mediaStart'] = src; ns[k]['mediaDuration'] = L_
        newsegs.append(ns)
        for f in range(a, b): old2new[f] = pos + (f - a)
        pos += L_
NT = pos
nvol = np.ones(NT)
for f, g in old2new.items(): nvol[g] = vol[f]
keys = [(0, nvol[0])]
for g in range(1, NT):
    if nvol[g] != nvol[g - 1]:
        if keys[-1][0] != g - 1: keys.append((g - 1, nvol[g - 1]))
        keys.append((g, nvol[g]))
m['parameters']['volume']['keyframes'] = [
    {'endTime': int(t), 'time': int(t), 'value': float(val), 'duration': 0} for t, val in keys]
m['medias'] = newsegs
m['mediaStart'] = old2new[A]
m['mediaDuration'] = m['duration'] = old2new[B - 1] + 1 - old2new[A]
json.dump(d, open(outp, 'w'), indent=2)

# ---------- cut list (times in ORIGINAL timeline) ----------
def mmss(t): return f"{int(t//60)}:{t%60:05.2f}"
rows = []
if start_keep > 0.01: rows.append((0, start_keep, 'trimmed start', 'lead-in noise before first word'))
for a, b, why, gap, mot in log:
    rows.append((a, b, 'cut', f"{why} (was {gap}s{', screen change kept' if mot else ''})"))
for t0, t1, pk in muted:
    rows.append((t0, t1, 'muted', f'mouth click / lip smack ({pk:.0f} dB)'))
if end_keep < L - 0.01: rows.append((end_keep, L, 'trimmed end', 'trailing silence + clicks after last word (drag clip end to restore)'))
for a, b, w in FLAG_ONLY: rows.append((a, b, 'CHECK', w))
rows.sort()
with open(cutcsv, 'w', newline='') as fh:
    w = csv.writer(fh); w.writerow(['start (orig)', 'end (orig)', 'length s', 'action', 'reason'])
    for a, b, act, why in rows: w.writerow([mmss(a), mmss(b), round(b - a, 2), act, why])
old = SD / FPS; new = m['duration'] / FPS
print(f"duration {mmss(old)} -> {mmss(new)}  (saved {old-new:.1f}s)")
print('cuts', sum(r[2] == 'cut' for r in rows), 'muted', len(muted), 'segments', len(newsegs), 'keyframes', len(keys))
