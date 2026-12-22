"""Render two silent 20s masters using the approved clip and the public-build UI captures."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import base64,subprocess,argparse,json

def ready(page,base):
    page.goto(Path(__file__).with_name('film.html').resolve().as_uri())
    shots=base/'shots'
    inputs={'mark':Path('docs/media/parity-mark.png'),'choice':shots/'call-choice.png','set':shots/'call-set.png','batteries':shots/'batteries.png'}
    for prefix,count in [('slide',56),('eq',50)]:
        inputs.update({prefix+str(i):shots/f'{prefix}{i:03d}.png' for i in range(count)})
    inputs.update({'case'+str(i):base/'motion'/f'case{i:03d}.png' for i in range(95,170)})
    for key,path in inputs.items():
        page.evaluate('item=>addShot(item)',[key,'data:image/png;base64,'+base64.b64encode(path.read_bytes()).decode()])
def render(page,vertical,out,draft):
    page.evaluate('v=>prepare(v)',vertical)
    name='Portrait' if vertical else 'Landscape'
    if draft:
        for n in [39,106,192,325,414,465,565]:
            img=page.evaluate('n=>{drawFrame(n);return canvas.toDataURL("image/jpeg",.92).split(",")[1]}',n)
            (out/f'{name}-{n}.jpg').write_bytes(base64.b64decode(img))
        return
    args=['ffmpeg','-loglevel','error','-y','-f','image2pipe','-vcodec','mjpeg','-framerate','30','-i','pipe:0',
          '-an','-c:v','libx264','-threads','5','-preset','medium','-crf','15','-profile:v','high','-level','4.1',
          '-vf','scale=out_color_matrix=bt709:out_range=tv,format=yuv420p','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709',
          '-g','60','-movflags','+faststart','-metadata','title=Parity | AirPods for Windows · interactive preview',
          str(out/('Parity - '+name+' - Silent.mp4'))]
    proc=subprocess.Popen(args,stdin=subprocess.PIPE)
    try:
        for n in range(600):
            img=page.evaluate('n=>drawFrame(n)',n)
            proc.stdin.write(base64.b64decode(img))
            if n%150==0:print(name,n,flush=True)
    finally:
        proc.stdin.close()
        if proc.wait()!=0:raise RuntimeError('Video export failed')
    print(name,'finished',flush=True)
if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('base',type=Path);p.add_argument('out',type=Path);p.add_argument('--draft',action='store_true')
    args=p.parse_args();args.out.mkdir(parents=True,exist_ok=True)
    with sync_playwright() as pw:
        b=pw.chromium.launch(channel='msedge',args=['--mute-audio','--disable-background-networking'])
        page=b.new_page()
        page.route('https://**/*',lambda r:r.abort())
        ready(page,args.base)
        for vertical in [True,False]:render(page,vertical,args.out,args.draft)
        b.close()
