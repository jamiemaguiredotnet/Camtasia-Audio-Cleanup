import numpy as np
from scipy.io import wavfile
from scipy.signal import butter,sosfilt
def feats(path,hop=0.01,win=0.03):
    sr,x=wavfile.read(path); x=x.astype(np.float32)/32768
    sos=butter(4,70,'hp',fs=sr,output='sos'); x=sosfilt(sos,x)
    H=int(sr*hop); W=int(sr*win); n=(len(x)-W)//H
    idx=np.arange(W)[None,:]+H*np.arange(n)[:,None]
    fr=x[idx]*np.hanning(W)
    rms=20*np.log10(np.sqrt((fr**2).mean(1))+1e-9)
    S=np.abs(np.fft.rfft(fr,axis=1))+1e-9
    freqs=np.fft.rfftfreq(W,1/sr)
    flat=np.exp(np.log(S).mean(1))/S.mean(1)
    cent=(S*freqs).sum(1)/S.sum(1)
    # voicing: normalized autocorr peak in 70-400Hz lag range
    ac=np.fft.irfft(S**2,axis=1)
    ac=ac/ (ac[:,:1]+1e-9)
    lo,hi=int(sr/400),int(sr/70)
    voic=ac[:,lo:hi].max(1)
    lowE=10*np.log10((S[:,(freqs>80)&(freqs<1000)]**2).sum(1)/ (S**2).sum(1))
    return sr,x,rms,flat,cent,voic,lowE
