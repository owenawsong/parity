"""Synthesize the original, instrumental 8-bar bed. No recordings or third-party samples."""
from pathlib import Path
import sys,math
import numpy as np
from scipy.signal import butter,sosfilt
import pyloudnorm as pyln
import soundfile as sf
S=48000;B=.625;T=20
rng=np.random.default_rng(33221)
mix=np.zeros((S*T,2),float)
wet=np.zeros_like(mix)
def hz(n):return 440.*2**((n-69)/12.)
def time(d):return np.arange(int(d*S))/S
def env(t,a,d,rel=0.06):
    return (1-np.exp(-t/a))*np.exp(-t/d)*np.minimum(1,(t[-1]-t)/rel)**1.8
def put(start,y,g,pan=0,fx=.16):
    i=round(start*S);l=min(len(y),len(mix)-i)
    if l<1:return
    p=math.pi*(pan+1)/4
    stereo=y[:l,None]*np.array([math.cos(p),math.sin(p)])*g
    mix[i:i+l]+=stereo;wet[i:i+l]+=stereo*fx
def keys(n,t0,g,pan,d=2.7):
    t=time(d);ph=t*hz(n)*np.pi*2
    e=np.exp(-t/.26)
    tone=.69*np.sin(ph+.19*e*np.sin(ph*2.01))+.12*np.sin(ph*2.005+.5)*e+.22*np.sin(ph*.9989+.15)+.055*np.sin(3.02*ph+.3)*e
    put(t0,tone*env(t,.011,1.03,.32),g,pan,.29)
def pluck(note,beat,amp,pan):
    t=time(1.95);ph=t*hz(note)*np.pi*2
    v=np.sin(ph+.36*np.sin(2.005*ph)*np.exp(-t/.14))+.15*np.sin(2.002*ph)*np.exp(-t/.29)+.065*np.sin(4.01*ph)*np.exp(-t/.075)
    put(beat*B,v*env(t,.004,.32),amp,pan,.55)
def low(note,beat,d=1.5,amp=.235):
    t=time(B*d);ph=t*hz(note)*np.pi*2
    v=np.tanh(.91*np.sin(ph)+.29*np.sin(ph*2)+.08*np.sin(ph*3))
    put(B*beat,v*env(t,.017,d*B,.12),amp,0,.01)
def kick(beat,g):
    t=time(.43);ph=(53*t+3.25*(1-np.exp(-t*39)))*2*np.pi
    put(B*beat,np.sin(ph)*env(t,.001,.103),g,0,0)
def air(beat,g,pan,clap=False):
    t=time(.22 if clap else .084);r=rng.standard_normal(len(t))
    y=sosfilt(butter(2,[1100 if clap else 6800,7100 if clap else 13300],btype='bandpass',fs=S,output='sos'),r)
    if clap:y+=np.sin(t*2*np.pi*196)*.3*np.exp(-t/.041)
    put(beat*B,y*env(t,.0006,.049 if clap else .022,.02),g,pan,.18)
# D major / B minor. The arrangement follows the battery, tray, EQ and call-input beats.
harmony=[(31,[54,59,62,69]),(38,[54,57,61,64]),(35,[54,57,61,66]),(33,[52,57,59,64]),
         (31,[54,57,62,66]),(35,[54,59,61,69]),(33,[52,57,62,71]),(38,[54,57,61,64])]
for i,(bass,ch) in enumerate(harmony):
    bar=4*i
    for j,n in enumerate(ch):keys(n,bar*B+j*.012,[.091,.079,.083,.052][j],[-.36,.25,-.12,.48][j])
    if i in (0,7):low(bass,bar,2.8,.175)
    else:
        low(bass,bar,1.52)
        low(bass+12,bar+1.56,.67,.127)
        low(bass,bar+2.74,1.07,.198)
    if i<7:
        kick(bar,.27 if i else .19)
        if i>=1:kick(bar+2.75,.188)
        if i>=2:kick(bar+1.5,.142)
        if i>=1:
            for beat in [1,3]:air(bar+beat+.009,.071,0,True)
            for j in range(8):
                if j%2 or i in (3,4,5):air(bar+j*.5+(.036 if j%2 else 0),.043 if j%2 else .022,(-.23,.25)[j%2])
    else:kick(bar,.13)
for j,(at,n,g) in enumerate([(0,74,.088),(.76,78,.074),(1.50,81,.073),(3.25,71,.064),(4,69,.082),(5.5,66,.063),
 (7.5,69,.054),(8,74,.081),(8.75,78,.064),(10.5,76,.076),(11.75,73,.055),(13,71,.077),(14.5,69,.062),
 (16,66,.065),(17.25,69,.074),(18,71,.06),(19.5,69,.065),(20,74,.069),(21,78,.068),(22.5,81,.059),
 (24,76,.076),(25.5,73,.063),(26.75,69,.056),(28,74,.091),(28.75,78,.061),(29.5,81,.056)]):
    pluck(n,at,g,(-.22,.23,0,.11)[j%4])
for j,(sec,g) in enumerate([(.069,.18),(.116,.144),(.209,.093),(.3125,.175),(.469,.117),(.9375,.065)]):
    d=round(sec*S);mix[d:]+=wet[:-d,::(-1 if j%2 else 1)]*g
mix=sosfilt(butter(2,[31,15300],btype='bandpass',fs=S,output='sos'),mix,axis=0)
fade=round(1.26*S);mix[-fade:]*=np.cos(np.linspace(0,np.pi/2,fade)[:,None])**2
meter=pyln.Meter(S)
mix*=min(.78/np.max(abs(mix)),10**((-16.8-meter.integrated_loudness(mix))/20))
print('LUFS %.2f  peak %.2f dBFS'%(meter.integrated_loudness(mix),20*np.log10(np.max(abs(mix)))))
sf.write(Path(sys.argv[1]),mix,S,subtype='PCM_24')
