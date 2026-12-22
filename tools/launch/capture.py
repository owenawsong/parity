"""Collect sample-data screens and UI events from the real public frontend. No personal profiles."""
from pathlib import Path
from playwright.sync_api import sync_playwright,expect
import argparse,json,math

def smooth(x):return x*x*(3-2*x)

def collect(page,root,out,scenes):
    page.goto((root/'index.html').resolve().as_uri())
    page.add_style_tag(content='#screen{border-radius:0!important;box-shadow:none!important;} html{scroll-behavior:auto!important}')
    page.locator('#screen.ready').wait_for()
    fr=page.frames[1]
    page.wait_for_timeout(480)
    print('Demo viewport',fr.evaluate('[innerWidth,innerHeight,document.documentElement.clientWidth,devicePixelRatio]'),page.locator('#demo').bounding_box(),flush=True)
    assert fr.evaluate('innerWidth')>=519
    def section(name):
        page.evaluate('name=>view(name)',name)
        page.wait_for_timeout(480)
    def elem(selector):
        return fr.locator(selector).first
    def save(name,sel=None):
        where=elem(sel) if sel else page.locator('#demo')
        box=where.bounding_box()
        if box['y']<0 or box['y']+box['height']>1100:
            where.scroll_into_view_if_needed()
            page.wait_for_timeout(260);box=where.bounding_box()
        assert box['height']>35
        page.screenshot(path=out/(name+'.png'),clip={k:round(v) for k,v in box.items()})
    def edit(el,value,settle=False):
        el.evaluate("""(s,p)=>{s.valueAsNumber=p.v;s.dispatchEvent(new Event('input',{bubbles:true}));
           if(p.c)s.dispatchEvent(new Event('change',{bubbles:true}));}""",dict(v=round(value),c=settle))
    def shot_mode(name):
        m=elem('label:has(input[name="nc"][value="'+name+'"])')
        m.click();page.mouse.move(10,10);page.wait_for_timeout(470)
        assert m.locator('input').is_checked()
    def sequence(field,keys,label,sel=None):
        for j in range(1,len(keys)):
            at0,v0=keys[j-1];at1,v1=keys[j]
            for n in range(at0,at1):
                v=v0+(v1-v0)*smooth((n-at0)/(at1-at0))
                edit(field,v)
                page.wait_for_timeout(18)
                save(label+str(n).zfill(3),sel)
        edit(field,keys[-1][1],True);page.wait_for_timeout(320);save(label+str(keys[-1][0]).zfill(3),sel)
    def hidden_pointer():
        page.mouse.move(0,0)
    save('overview');save('batteries','.wp-hero__visual:visible')
    assert 'Cry for Me' in fr.locator('.wp-now-playing:visible').first.inner_text().replace('\xad','')
    assert elem('img.wp-battery__art:visible').evaluate('i=>i.naturalWidth>0')
    section('tray')
    save('tray')
    shot_mode('transparency');save('tray-open')
    shot_mode('noiseCancellation');save('tray-anc')
    shot_mode('adaptive')
    if scenes:
        sequence(elem('.wp-mode-balance__input:visible'),[(0,50),(15,8),(39,94),(55,50)],'slide')
    section('audioMotion')
    card=elem('.wp-eq-card')
    fields=[card.get_by_role('slider',name=key) for key in ['Bass','Midrange','Treble']]
    for el,v in zip(fields,[54,43,60]):
        edit(el,v,True);page.wait_for_timeout(240)
    hidden_pointer();page.wait_for_timeout(480)
    save('sound');save('equalizer','.wp-eq-card')
    if scenes:sequence(fields[0],[(0,54),(23,84),(49,68)],'eq','.wp-eq-card')
    elem('.wp-room__mode-select label:has([value=tracked])').click()
    page.wait_for_timeout(390)
    elem('.wp-room__mode-select').evaluate("e=>e.scrollIntoView({block:'start',behavior:'instant'})")
    page.wait_for_timeout(450)
    page.mouse.move(1024,490,steps=5);page.mouse.move(1210,490,steps=6)
    page.wait_for_timeout(240);save('room')
    hidden_pointer()
    section('micSetup')
    save('microphone')
    btn=elem('details:has(> #callMicHelp) > summary')
    btn.click();page.wait_for_timeout(320);hidden_pointer()
    btn.evaluate("e=>e.scrollIntoView({block:'center',behavior:'instant'})");page.wait_for_timeout(340)
    save('calls');save('call-choice','.wp-mic-call-routes .wp-mic-tools')
    print('Call input preview',elem('#callMicHelp').evaluate("e=>e.parentElement.innerText.replaceAll('\\u00ad','')")[:260])
    elem('.wp-call-choice button').click();hidden_pointer();page.wait_for_timeout(520)
    expect(elem('#micCallName')).to_have_text('Microphone array')
    save('call-set','.wp-mic-call-routes .wp-mic-tools')
    section('controls');save('controls')
    section('pulse');save('pulse')
    section('home');shot_mode('transparency');save('overview-open')
    print('UI captures:',len(list(out.glob('*.png'))))
if __name__=='__main__':
    ap=argparse.ArgumentParser()
    ap.add_argument('preview',type=Path);ap.add_argument('images',type=Path)
    ap.add_argument('--sequences',action='store_true')
    args=ap.parse_args()
    args.images.mkdir(parents=True,exist_ok=True)
    with sync_playwright() as p:
        browser=p.chromium.launch(channel='msedge',args=['--mute-audio','--disable-background-networking','--force-device-scale-factor=2'])
        page=browser.new_page(viewport={'width':1536,'height':1100},device_scale_factor=2)
        page.set_default_timeout(5200)
        page.route('https://**/*',lambda route:route.abort())
        collect(page,args.preview,args.images,args.sequences)
        browser.close()
