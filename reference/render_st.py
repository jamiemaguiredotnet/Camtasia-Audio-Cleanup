import json,sys,numpy as np
from scipy.io import wavfile
proj,wav,out=sys.argv[1:4]
d=json.load(open(proj))
m=d['timeline']['sceneTrack']['scenes'][0]['csml']['tracks'][0]['medias'][0]
sr,x=wavfile.read(wav); x=x.astype(np.float32)/32768
if x.ndim==1: x=x[:,None]
F=sr/30
S0,S1=m['mediaStart'],m['mediaStart']+m['mediaDuration']
segs=[(s['start'],s['duration'],s['audio']['mediaStart']) for s in m['medias']]
kf=[(k['time'],k['value']) for k in m['parameters']['volume']['keyframes']]
def vol(t):
    v=1.0
    for kt,kv in kf:
        if kt<=t: v=kv
    return v  # step approximation (keyframes are 1-frame ramps)
buf=[]
for S in range(S0,S1):
    for st,du,ms in segs:
        if st<=S<st+du:
            src=ms+(S-st); a=x[int(round(src*F)):int(round((src+1)*F))]
            buf.append(a*vol(S)); break
y=np.concatenate(buf)
wavfile.write(out,sr,(y*32767).astype(np.int16))
print(len(y)/sr,'s')
