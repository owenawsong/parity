"""Render original campaign layouts around unmodified UI and existing packaged device artwork."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import argparse,shutil,re

def render(page,inputs,preview,out):
    shots=out/'Screens';carousel=out/'Carousel'
    for path in [shots,carousel]:path.mkdir(parents=True,exist_ok=True)
    logo=Path('docs/media/parity-mark.png').resolve()
    draw=Path(__file__).with_name('press.html').resolve()
    page.goto(draw.as_uri())
    page.route('https://**/*',lambda route:route.abort())
    def save(dest,w,h,layout,shot,head,desc,foot='',no=''):
        page.set_viewport_size(dict(width=w,height=h))
        item=inputs/(shot+'.png') if isinstance(shot,str) else shot
        data=dict(layout=layout,head=head,desc=desc,foot=foot,logo=logo.as_uri(),shot=item.resolve().as_uri(),no=no)
        result=page.evaluate("d=>paint(d)",data)
        page.screenshot(path=dest)
        print(dest.name,*(int(n) for n in result),flush=True)
    for w,h,name in [(1280,640,'GitHub social preview.png'),(1200,630,'Link preview.png')]:
        save(out/name,w,h,'share','tray','Your AirPods.<br>On Windows.','Check each battery from the system tray.','Windows 11 · Free and open source')
        assert (out/name).stat().st_size < 1000000
    shutil.copyfile(out/'Link preview.png',preview/'web/social.png')
    still=inputs.parent/'motion/case128.png'
    slides=[
      ('01 - AirPods on Windows','hero','overview','Your AirPods.<br>On Windows.','Check both earbuds and the case at a glance.'),
      ('02 - Quick controls','tray','tray-open','Switch to<br>Transparency.','Let the room back in from the Windows tray.'),
      ('03 - AirPods EQ','eq','eq049','A little more bass?','Tune three bands on supported AirPods. Compare your settings with the original.'),
      ('04 - Call mic','mic','call-set','AirPods for sound.<br>Laptop mic for calls.','For apps that use the Windows default call mic.'),
      ('05 - Try the preview','end',still,'Try Parity in<br>your browser.','No install or AirPods needed.','owenawsong.github.io/parity/'),
    ]
    for i,args in enumerate(slides,1):
        name,layout,*content=args
        number=f'{i:02d} / {len(slides):02d}'
        save(carousel/(name+'.png'),1080,1350,'slide '+layout,*content,no=number if layout=='end' else 'Preview · '+number)
    for name,desc in [('overview','Overview'),('tray','Quick controls'),('sound','Sound'),('calls','Call microphone'),('controls','Controls')]:
        shutil.copyfile(inputs/(name+'.png'),shots/(desc+'.png'))
    shutil.copyfile(logo,out/'Parity mark.png')
    product=out/'Product Hunt'
    product.mkdir(exist_ok=True)
    gallery=[
      ('01 - Overview','overview','AirPods controls<br>for Windows.','Check all three batteries. Skip a track.','Windows 11 x64 · Preview with sample data'),
      ('02 - Tray','tray-open','Let the room<br>back in.','Switch to Transparency from the tray.','Customize Quick controls in the app.'),
      ('03 - Sound','eq049','A little more<br>bass?','Compare your EQ with the original.','On-device EQ depends on model and firmware.'),
      ('04 - Input','call-set','Laptop mic.<br>AirPods audio.','Keep music on AirPods during calls.','For apps that use the Windows default call mic.'),
    ]
    for name,shot,head,desc,foot in gallery:
        save(product/(name+'.png'),1270,760,'share'+(' box' if shot in ('eq049','call-set') else ''),shot,head,desc,foot)
    glyph=re.search("const PARITY_CRESCENT = '([^']+)'",Path('ui/src/icons.tsx').read_text(encoding='utf-8')).group(1)
    page.set_viewport_size(dict(width=240,height=240))
    page.set_content(f'<body style="margin:0;display:grid;place-items:center;background:#0b0c10"><svg viewBox="0 0 24 24" width="177" height="177" fill="white"><path d="{glyph}"/><path transform="rotate(180 12 12)" d="{glyph}"/></svg></body>')
    page.screenshot(path=product/'Parity - logo.png')
if __name__=='__main__':
    ap=argparse.ArgumentParser()
    for arg in ('images','preview','out'):ap.add_argument(arg,type=Path)
    args=ap.parse_args()
    with sync_playwright() as p:
        b=p.chromium.launch(channel='msedge',args=['--mute-audio','--disable-background-networking','--disable-lcd-text'])
        render(b.new_page(),args.images,args.preview,args.out)
        b.close()
