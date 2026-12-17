import sys, subprocess, numpy as np, cv2
for p in sys.argv[1:]:
    v=cv2.VideoCapture(p)
    flashes=[]
    bright=False
    while True:
        ok,frame=v.read()
        if not ok: break
        now=frame.mean()>180
        if now and not bright: flashes.append(v.get(cv2.CAP_PROP_POS_MSEC))
        bright=now
    data=subprocess.check_output(['ffmpeg','-v','error','-i',p,'-vn','-ar','48000','-ac','1','-f','f32le','-'])
    a=np.frombuffer(data,dtype='<f4')
    mag=np.abs(a[:len(a)//480*480].reshape(-1,480)@np.exp(-2j*np.pi*997*np.arange(480)/48000))/240
    tones=np.flatnonzero(np.diff(np.r_[0,(np.convolve((mag>.009).astype(int),np.ones(6),"valid")>=6).astype(int)])==1)*10
    print(p,flashes,tones)
    if len(tones)!=8 or len(flashes)!=8:
        sys.exit("Expected eight flashes and eight tones")
    lag=np.round(tones-flashes)
    print("lag ms",lag)
    if max(abs(lag))>85:
        sys.exit("Outside playback baseline plus one 30 fps frame")


