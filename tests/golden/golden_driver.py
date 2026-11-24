"""Runs the Python reference on a sample project and records its outputs as golden files for the .NET parity tests.

The reference scripts in ./reference are NOT edited. This driver copies them into a work folder and makes three small,
mechanical changes to the copies (all listed in docs/deviations.md):

  edit.py     MANUAL_REMOVE and FLAG_ONLY are emptied (they were written for one specific clip and are replaced by the
              general CHECK mechanism); the hard-coded sys.path entry is pointed at the work folder; and a few lines are
              appended that dump the script's internal variables as JSON, so the tests compare exact numbers instead of
              the 10 ms-rounded CSV.
  declick.py  a few lines are appended that dump the islands and removed clicks as JSON (same reason).

Pipeline (the same order the reference was used in):
  ffmpeg -> source.wav (mono) + vid.gray (10 fps, 480x270, grey)
  render_st.py   : source.wav + project          -> heard.wav          (audio as heard on the timeline)
  edit.py        : heard.wav + vid.gray + project -> out.tscproj + cutlist.csv
  render_st.py   : source.wav + out.tscproj        -> pre_clean.wav     (output timeline, with mutes applied)
  declick.py     : pre_clean.wav                   -> cleaned.wav + clicks.csv

Usage: python golden_driver.py --project P.tscproj --ffmpeg-dir DIR --out tests/golden [--recording R.trec]
"""
import argparse
import datetime
import json
import os
import platform
import re
import shutil
import subprocess
import sys
from pathlib import Path

import numpy as np
import scipy

FPS = 30


def run(cmd, **kw):
    print('>', ' '.join(str(c) for c in cmd), flush=True)
    subprocess.run([str(c) for c in cmd], check=True, **kw)


def f_lo(t):
    return int(np.floor(t * FPS + 1e-6))


def f_hi(t):
    return int(np.ceil(t * FPS - 1e-6))


EDIT_DUMP = r'''

# ---- appended by golden_driver.py: expose internals for the parity tests ----
import json as _json, os as _os
def _c(o):
    if hasattr(o, 'item'): return o.item()
    if isinstance(o, (set, tuple)): return list(o)
    return str(o)
_json.dump({
    'FPS': FPS, 'S0': S0, 'SD': SD, 'TOT': TOT, 'L': L,
    'start_keep': start_keep, 'end_keep': end_keep, 'A': A, 'B': B,
    'keepS': keepS, 'keep': keep, 'log': log, 'muted': muted,
    'speech': speech, 'noise': noise,
    'new_media_start': m['mediaStart'], 'new_media_duration': m['mediaDuration'],
    'new_segments': [[s['start'], s['duration'], s['video']['mediaStart'], s['audio']['mediaStart']] for s in newsegs],
    'keyframes': [[k['time'], k['value']] for k in m['parameters']['volume']['keyframes']],
}, open(_os.environ['GOLDEN_EDIT_DUMP'], 'w'), default=_c)
'''

DECLICK_DUMP = r'''

# ---- appended by golden_driver.py: expose internals for the parity tests ----
import json as _json, os as _os
_json.dump({
    'sr': int(sr), 'H': int(H),
    'islands': [[int(a), int(b)] for a, b in isl],
    'fixed': [[float(v) for v in f] for f in fixed],
}, open(_os.environ['GOLDEN_CLICK_DUMP'], 'w'))
'''


def patch_edit(src: str, work_ref: Path) -> str:
    out = re.sub(r'^MANUAL_REMOVE\s*=.*$', 'MANUAL_REMOVE = []', src, flags=re.M)
    out = re.sub(r'^FLAG_ONLY\s*=.*$', 'FLAG_ONLY = []', out, flags=re.M)
    out = out.replace("sys.path.insert(0, '/home/claude/cam/scripts')", f"sys.path.insert(0, {str(work_ref)!r})")
    if 'MANUAL_REMOVE = []' not in out or 'FLAG_ONLY = []' not in out:
        raise SystemExit('edit.py no longer has the expected MANUAL_REMOVE / FLAG_ONLY lines; update golden_driver.py')
    return out + EDIT_DUMP


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--project', required=True)
    ap.add_argument('--recording')
    ap.add_argument('--ffmpeg-dir', required=True)
    ap.add_argument('--reference', default=str(Path(__file__).resolve().parents[2] / 'reference'))
    ap.add_argument('--out', required=True)
    ap.add_argument('--work')
    args = ap.parse_args()

    out = Path(args.out)
    work = Path(args.work) if args.work else out / 'work'
    ref_work = work / 'ref'
    for d in (out, work, ref_work):
        d.mkdir(parents=True, exist_ok=True)

    exe = '.exe' if os.name == 'nt' else ''
    ffmpeg = str(Path(args.ffmpeg_dir) / f'ffmpeg{exe}')
    ffprobe = str(Path(args.ffmpeg_dir) / f'ffprobe{exe}')

    project_path = Path(args.project).resolve()
    proj = json.load(open(project_path, encoding='utf-8'))
    rec = args.recording or proj['sourceBin'][0]['src']
    if not Path(rec).exists():
        raise SystemExit(f'Recording not found: {rec}\nPass --recording to point at it.')
    print('recording:', rec)

    # ---- decode with ffmpeg -------------------------------------------------------------------------------------
    source_wav = work / 'source.wav'
    run([ffmpeg, '-v', 'error', '-nostdin', '-y', '-i', rec, '-vn', '-map', '0:a:0', '-ac', '1', '-acodec', 'pcm_s16le', source_wav])

    probe = json.loads(subprocess.run(
        [ffprobe, '-v', 'error', '-print_format', 'json', '-show_streams', rec], check=True, capture_output=True, text=True).stdout)
    vs = next(s for s in probe['streams'] if s['codec_type'] == 'video')
    w, h = int(vs['width']), int(vs['height'])
    mh = int(round(480 * h / w / 2.0)) * 2
    if (480, mh) != (480, 270):
        raise SystemExit(f'edit.py hard-codes 480x270 frames but this recording gives 480x{mh}; the reference cannot run on it.')
    vid_gray = work / 'vid.gray'
    run([ffmpeg, '-v', 'error', '-nostdin', '-y', '-i', rec, '-an', '-vf', 'fps=10,scale=480:270,format=gray',
         '-f', 'rawvideo', '-pix_fmt', 'gray', vid_gray])

    # ---- copy the reference and patch the copies ----------------------------------------------------------------
    ref = Path(args.reference)
    for name in ('feat.py', 'render_st.py'):
        shutil.copy(ref / name, ref_work / name)
    (ref_work / 'edit.py').write_text(patch_edit((ref / 'edit.py').read_text(encoding='utf-8'), ref_work), encoding='utf-8')
    (ref_work / 'declick.py').write_text((ref / 'declick.py').read_text(encoding='utf-8') + DECLICK_DUMP, encoding='utf-8')

    py = sys.executable
    env = dict(os.environ)
    edit_dump = work / 'edit_dump.json'
    click_dump = work / 'click_dump.json'
    env['GOLDEN_EDIT_DUMP'] = str(edit_dump)
    env['GOLDEN_CLICK_DUMP'] = str(click_dump)

    heard = work / 'heard.wav'
    out_proj = out / 'cleaned.tscproj'
    cutcsv = out / 'cutlist.csv'
    pre_clean = work / 'pre_clean.wav'
    cleaned = out / 'cleaned.wav'
    clicks_csv = out / 'clicks.csv'

    run([py, ref_work / 'render_st.py', project_path, source_wav, heard], env=env)
    run([py, ref_work / 'edit.py', project_path, heard, vid_gray, out_proj, cutcsv], env=env)
    run([py, ref_work / 'render_st.py', out_proj, source_wav, pre_clean], env=env)
    run([py, ref_work / 'declick.py', pre_clean, cleaned, clicks_csv], env=env)

    # ---- assemble golden.json -----------------------------------------------------------------------------------
    e = json.load(open(edit_dump))
    c = json.load(open(click_dump))
    S0, A, B = e['S0'], e['A'], e['B']

    kept_window = set()
    for a, b in e['keepS']:
        kept_window.update(range(max(a, A), min(b, B)))
    muted_effective = []
    for t0, t1, pk in e['muted']:
        fa, fb = S0 + f_lo(t0 - 0.02), S0 + f_hi(t1 + 0.03)
        if any(f in kept_window for f in range(fa, fb)):
            muted_effective.append([t0, t1, pk])

    golden = {
        'generated': datetime.datetime.now(datetime.timezone.utc).isoformat(timespec='seconds'),
        'tools': {'python': platform.python_version(), 'numpy': np.__version__, 'scipy': scipy.__version__,
                  'ffmpeg': subprocess.run([ffmpeg, '-version'], capture_output=True, text=True).stdout.splitlines()[0]},
        'project': project_path.name,
        'recording': Path(rec).name,
        'recording_bytes': Path(rec).stat().st_size,
        'edit': {k: e[k] for k in ('FPS', 'S0', 'SD', 'TOT', 'L', 'start_keep', 'end_keep', 'A', 'B', 'keepS',
                                    'new_media_start', 'new_media_duration', 'new_segments', 'keyframes')},
        # (hole start, hole end, why, pause length, screen change kept) in seconds on the original timeline
        'cuts': e['log'],
        'muted_all': e['muted'],
        'muted_effective': muted_effective,
        'speech': e['speech'],
        'noise': e['noise'],
        # (start, end, length ms, peak dB, gap before ms, gap after ms) in seconds on the CLEANED timeline
        'clicks': c['fixed'],
        'islands': len(c['islands']),
    }
    with open(out / 'golden.json', 'w', encoding='utf-8') as fh:
        json.dump(golden, fh, indent=1)

    print()
    print(f"kept intervals : {len(e['keepS'])}")
    print(f"pauses cut     : {len(e['log'])}")
    print(f"noise muted    : {len(e['muted'])} ({len(muted_effective)} in kept audio)")
    print(f"clicks removed : {len(c['fixed'])} of {len(c['islands'])} islands")
    print(f"wrote golden files to {out}")


if __name__ == '__main__':
    main()
