"""Exercise the live gallery, gestures and the real motion files in an isolated browser."""
import argparse
import json
import re
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Thread
from urllib.parse import urlparse

from playwright.sync_api import expect, sync_playwright


class LocalFiles(SimpleHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def copyfile(self, *args):
        # Chromium discards the previous decoder when we change a product.
        try:
            super().copyfile(*args)
        except (ConnectionResetError, ConnectionAbortedError, BrokenPipeError):
            pass


def reveal(page, selector='#viewer'):
    page.locator(selector).evaluate("e=>e.scrollIntoView({behavior:'instant',block:'center'})")


def playing(page, art, ext='webm'):
    page.wait_for_function("""([key,ext])=>{
      const c=document.querySelector('#spin');
      return c && c.closest('.product').dataset.art===key &&
        c.closest('.product').dataset.view==='loop' && c.dataset.source.endsWith('local-'+key+'-loop.'+ext) &&
        !c.paused&&c.readyState>=2&&c.videoHeight>100&&getComputedStyle(c).opacity==='1';
    }""",arg=[art,ext],timeout=14000)
    a=page.locator('#spin').evaluate("v=>v.currentTime")
    page.wait_for_function("t=>Math.abs(document.querySelector('#spin').currentTime-t)>.07",arg=a,timeout=4000)


def check_case_spacing(page,url):
    """Measure the widest Pro opening, including its transparent padding."""
    page.goto(url+'?model=pro2#models')
    for w in (320,375,430,625,626,765,980,981,1024,1120,1121,1280,1440,1920):
        page.set_viewport_size({'width':w,'height':740})
        gap=page.locator('#still').evaluate("""async image=>{
          await image.decode();
          const c=document.createElement('canvas');
          c.width=image.naturalWidth;c.height=image.naturalHeight;
          const ctx=c.getContext('2d');ctx.drawImage(image,0,0);
          const pixels=ctx.getImageData(0,0,c.width,c.height).data;
          let left=c.width,right=0;
          for(let i=3;i<pixels.length;i+=4){
            if(pixels[i]<32)continue;
            const x=((i-3)/4)%c.width;
            left=Math.min(left,x);right=Math.max(right,x+1);
          }
          const r=image.getBoundingClientRect(), k=Math.min(r.width/c.width,r.height/c.height);
          const x=r.left+(r.width-k*c.width)/2;
          if(right<=left||k<=0)throw new Error('Missing Pro 2 opening frame');
          return Math.min(x+k*left-document.querySelector('#previous').getBoundingClientRect().right,
                          document.querySelector('#next').getBoundingClientRect().left-x-k*right);
        }""")
        assert gap>=8,(w,gap)
    print('Opening-frame button clearance passed at 14 widths',flush=True)


def shots(page, url, directory):
    check_case_spacing(page,url)
    for w,h in [(1440,910),(1366,768),(1080,840),(915,800),(768,880),(430,880),(390,844),(320,667)]:
        page.set_viewport_size({'width':w,'height':h})
        page.goto(url)
        expect(page.locator('#screen.ready')).to_have_css('opacity','1')
        if w<=480:
            expect(page.frames[1].locator('html')).to_have_attribute('data-presentation','tray')
        page.wait_for_timeout(420)
        if w in (1440,1366,915,390,320):
            page.screenshot(path=directory/f'hero-{w}.png')
        reveal(page)
        playing(page,'pro3')
        page.locator('#motion').click()
        page.locator('#turn-media').press('Home')
        page.wait_for_function("()=>!document.querySelector('#spin').seeking")
        page.wait_for_timeout(125)
        if w in (1440,915,390,320):
            page.locator('#models').screenshot(path=directory/f'finder-{w}.png')
        if w in (1440,390):
            page.locator('#features').screenshot(path=directory/f'features-{w}.png')
            page.locator('#install').screenshot(path=directory/f'beta-{w}.png')
            reveal(page,'#pair')
            page.locator('#pair').click()
            page.wait_for_timeout(410)
            page.screenshot(path=directory/f'menu-{w}.png')
            page.locator('#model-search').fill('A2096')
            page.keyboard.press('Enter')
            expect(page.locator('#product-name')).to_contain_text('AirPods Max 1')
            page.locator('[data-color="space-gray"]').click()
            expect(page.locator('#still')).to_have_js_property('complete',True)
            page.wait_for_timeout(260)
            page.locator('#models').screenshot(path=directory/f'max-{w}.png')
        assert page.evaluate('()=>document.documentElement.scrollWidth<=innerWidth'), w
        print('Rendered',w,h,flush=True)


def gallery(page,url,output,format_test=False):
    if format_test:
        page.add_init_script("""const native=HTMLMediaElement.prototype.canPlayType;
          HTMLMediaElement.prototype.canPlayType=function(type) {
            return type.includes('webm')?'':native.call(this,type);
          };""")
    ext='mp4' if format_test else 'webm'
    loaded=[]
    page.on('request',lambda r:loaded.append(urlparse(r.url).path) if r.resource_type in ('media','fetch') else None)
    page.goto(url)
    expect(page.locator('#screen.ready')).to_have_css('opacity','1')
    assert not [p for p in loaded if '-loop.' in p or '-intro.' in p],loaded
    reveal(page)
    page.locator('#turn-media .product[data-view=intro]').wait_for()
    playing(page,'pro3',ext)
    origins={p.split('/')[-1] for p in loaded if '-loop.' in p or '-intro.' in p}
    assert origins=={f'local-pro3-intro.{ext}',f'local-pro3-loop.{ext}'},origins
    # Each product must start at its own poster and finish on its own looping asset.
    models=page.locator('#model-list [role=option]').evaluate_all('rows=>rows.map(r=>r.dataset.model)')
    assert len(models)==len(set(models))==11
    checked=[]
    for model in models:
        page.locator('#pair').click()
        page.locator(f'[role=option][data-model="{model}"]').click()
        expect(page.locator('#model-menu')).to_be_hidden()
        reveal(page)
        if model!='pro3':
            page.locator('#turn-media .product[data-view=intro]').wait_for(timeout=8000)
        playing(page,model,ext)
        buttons=page.locator('#finishes button').all()
        assert len(buttons)==(10 if model=='max1' else 5 if model=='max2' else 0)
        if not model.startswith('max'):
            checked.append(model)
        for button in buttons:
            color=button.get_attribute('data-color')
            button.click()
            art={'silver':'max1','starlight':'max2'}.get(color,'max-'+color)
            playing(page,art,ext)
            expect(button).to_have_attribute('aria-pressed','true')
            checked.append(art)
        print(ext,model,'decoded, moving, correct source',flush=True)
    assert len(set(checked))==19
    page.locator('#motion').click()
    expect(page.locator('#spin')).to_have_js_property('paused',True)
    # Reduced/paused motion is respected even on a model change.
    page.locator('#next').click()
    expect(page.locator('#turn-media .product')).to_have_attribute('data-art','pro3')
    page.locator('#still').evaluate('i=>i.decode()')
    assert page.locator('#still').get_attribute('src').endswith('local-pro3-open.webp')
    assert not page.locator('#spin').get_attribute('src')
    page.locator('#turn-media').press('ArrowRight')
    # A cold turn starts exactly one step from the reduced-motion poster, not at zero.
    page.wait_for_function("""()=>{const v=document.querySelector('#spin');
        return Math.abs(v.currentTime-4.55)<.025&&!v.seeking&&v.closest('.product').dataset.view==='loop'}""",timeout=6000)
    expect(page.locator('#spin')).to_have_js_property('paused',True)
    before=page.locator('#spin').evaluate('v=>v.currentTime/v.duration')
    p=page.locator('#turn-media').bounding_box()
    page.mouse.move(p['x']+6,p['y']+p['height']/2)
    page.mouse.down()
    page.mouse.move(p['x']+p['width']*.36,p['y']+p['height']/2,steps=12)
    page.mouse.up()
    # This drag crosses the six-second seam. Compare the actual angular travel.
    page.wait_for_function("""before=>{const v=document.querySelector('#spin');
        const delta=(v.currentTime/v.duration-before+1)%1;
        return delta>.37&&delta<.43&&!v.seeking}""",arg=before,timeout=6000)
    expect(page.locator('#spin')).to_have_js_property('paused',True)
    page.locator('#motion').click()
    playing(page,'pro3',ext)
    reveal(page,'#headline')
    expect(page.locator('#spin')).to_have_js_property('paused',True)
    reveal(page)
    playing(page,'pro3',ext)
    page.locator('#pair').click()
    page.locator('#model-search').fill('A3047')
    expect(page.locator('#model-list [role=option]:visible')).to_have_count(1)
    page.keyboard.press('Enter')
    expect(page.locator('#product-name')).to_have_text('AirPods Pro 2')
    page.locator('#pair').click()
    page.locator('#model-search').fill('NOT-A-MODEL')
    expect(page.locator('#not-found')).to_be_visible()
    page.keyboard.press('Escape')
    expect(page.locator('#pair')).to_be_focused()
    # Rapid switching must not restore obsolete video or pause the latest decoder.
    for _ in range(5):
        page.locator('#next').click()
    reveal(page)
    playing(page,'airpods3',ext)
    page.locator('#try-pair').click()
    expect(page.locator('#screen.ready')).to_have_css('opacity','1')
    expect(page.frames[1].locator('.wp-body')).to_contain_text('AirPods 3')
    expect(page.locator('#modes [data-choice]')).to_have_count(0)
    for dest in ('tray','micSetup'):
        reveal(page)
        page.locator(f'#modes [data-panel="{dest}"]').click()
        page.locator('#try-pair').click()
        expect(page.locator('#screen.ready')).to_have_css('opacity','1')
        expect(page.locator(f'[data-tab="{dest}"]')).to_have_attribute('aria-pressed','true')
        if dest=='tray':
            expect(page.frames[1].locator('html')).to_have_attribute('data-presentation','tray')
        else:
            expect(page.frames[1].locator('.wp-body')).to_have_attribute('data-page','micSetup')
    page.emulate_media(reduced_motion='reduce')
    reveal(page)
    page.locator('#previous').click()
    expect(page.locator('#opening')).to_have_js_property('paused',True)
    expect(page.locator('#spin')).to_have_js_property('paused',True)
    expected=page.locator('#turn-media .product').get_attribute('data-art')
    page.locator('#motion').click()
    playing(page,expected,ext)
    page.emulate_media(reduced_motion='no-preference')
    # Capability controls must enter the running UI, not merely change a label.
    for key,query,choice in [('pro1','A2084','off'), ('airpods4-anc','4 anc','adaptive'),
                             ('max1','AirPods Max 1','noiseCancellation'),('pro3','A3065','transparency')]:
        reveal(page,'#pair')
        page.locator('#pair').click()
        page.locator('#model-search').fill(query)
        expect(page.locator('#model-list [role=option]:visible')).to_have_count(1)
        page.locator('#model-search').press('Enter')
        if key=='max1':
            page.locator('#finishes [data-color=green]').click()
        page.locator(f'#modes button[data-choice="{choice}"]').click()
        expect(page.locator('#modes button[aria-pressed=true]')).to_have_attribute('data-choice', choice)
        page.locator('#try-pair').click()
        expect(page.locator('#screen.ready')).to_have_css('opacity','1')
        inner=page.frames[1]
        expect(inner.locator(f'input[name=nc][value="{choice}"]')).to_be_checked()
        if key=='max1':
            expect(inner.locator('.wp-battery__art:visible')).to_have_count(1)
            assert inner.locator('.wp-battery__art:visible').get_attribute('src').endswith('local-max-green-headphone.webp')
        print(ext, key, 'demo opened with', choice, flush=True)
    (output/f'gallery-{ext}.json').write_text(json.dumps(dict(
        format=ext, models=models, variants=checked, onlyFirstModelOnFirstView=sorted(origins),
        decodedVariants=len(set(checked)),scrub=True,keyControls=True,reducedMotion=True,search=True,
        modelToDemo=True,carriedListeningMode=True,rapidSwitching=True),indent=2)+'\n')


def check_startup(page, url, engine, out, fault):
    """Faults stay on the local server. No real device or public site is involved."""
    page.set_viewport_size({'width': 578, 'height': 724})
    page.emulate_media(reduced_motion='reduce')
    requests = []
    scripts = []
    held = []
    def inject(route):
        path = urlparse(route.request.url).path
        requests.append(path)
        if path == '/ui.js':
            scripts.append(route.request.url)
        if fault == 'slow' and path == '/ui.js':
            held.append(route)
        elif path == '/preview.html' and (fault == 'down' or
                (fault == 'document' and requests.count(path) == 1)):
            route.fulfill(status=503, content_type='text/html', body='<title>Unavailable</title>')
        elif path == '/ui.js' and fault == 'script' and requests.count('/preview.html') == 1:
            route.abort()
        else:
            route.continue_()
    page.route(re.compile(r'/(preview\.html|ui\.js)\?'), inject)
    def open_pair(model, mode):
        page.goto(url+'?model='+model+'#models')
        page.locator('[data-choice="'+mode+'"]').click()
        page.locator('#try-pair').click()
    def confirm(name, mode):
        expect(page.locator('#screen.ready')).to_have_css('opacity', '1', timeout=12000)
        expect(page.locator('#loading')).to_be_hidden()
        expect(page.locator('#demo-name')).to_have_text(name)
        expect(page.locator('#demo')).to_have_count(1)
        expect(page.frames[1].locator('input[name=nc][value="'+mode+'"]')).to_be_checked()
        expect(page.locator('.demo-footer')).to_be_in_viewport(ratio=.99)
        expect(page.locator('#demo-pair')).to_be_in_viewport(ratio=.99)
    if fault in ('document', 'script'):
        open_pair('max2&finish=orange', 'noiseCancellation')
        confirm('AirPods Max 2 · Orange', 'noiseCancellation')
        assert requests.count('/preview.html') == 2, requests
        if fault == 'script':
            assert len(scripts) == 2 and scripts[1].startswith(scripts[0]+'&retry='), scripts
        print(engine, 'recovered once after failed', fault, 'with the same finish and mode', flush=True)
        return

    retry = page.locator('#retry-demo')
    if fault == 'down':
        open_pair('pro1', 'off')
        expect(retry).to_be_visible(timeout=8000)
        expect(page.locator('#load-status')).to_have_text('The preview couldn’t load.')
        # The failed child document must stay out of the tab order. Only an
        # explicit visitor action may make a third request.
        assert page.locator('#screen').evaluate('s=>s.inert')
        assert requests == ['/preview.html']*2, requests
        before = page.locator('#experience').bounding_box()
        page.screenshot(path=out/f'retry-{engine}.png')
        fault = 'ok'
        retry.press('Enter')
        confirm('AirPods Pro 1', 'off')
        after = page.locator('#experience').bounding_box()
        assert abs(before['y']-after['y']) <= 1, (before, after)
        assert requests.count('/preview.html') == 3, requests
        print(engine, 'bounded retries, keyboard retry and stable position passed', flush=True)
        return

    assert fault == 'slow'
    open_pair('pro2', 'transparency')
    expect(retry).to_be_visible(timeout=16000)
    expect(page.locator('#load-status')).to_have_text('Still opening Parity…')
    assert requests.count('/preview.html') == 1 and len(held) == 1, requests
    page.screenshot(path=out/f'slow-{engine}.png')
    # Let the original slow request finish. No abandoned frame, duplicate app
    # fetch or manual restart should be necessary, even past the old timeout.
    fault = 'ok'
    held.pop().continue_()
    confirm('AirPods Pro 2', 'transparency')
    assert requests.count('/preview.html') == requests.count('/ui.js') == 1, requests
    print(engine, 'slow first load finished with one document and one script request', flush=True)


def animate_on_link(page,url,engine,out,force_frames=False):
    """Check cold mobile links, real rendered movement and a complete picker-to-app visit."""
    if force_frames:
        page.add_init_script("HTMLMediaElement.prototype.canPlayType=()=>'';")
    downloads=[]
    page.on('request',lambda req:downloads.append(urlparse(req.url).path))
    page.set_viewport_size({'width':390,'height':844})
    page.goto(url+'?model=pro2#models')
    expect(page.locator('#pair-label')).to_have_text('AirPods Pro 2')
    expect(page.locator('#viewer')).to_be_in_viewport(ratio=.95)
    assert abs(page.locator('#models').bounding_box()['y'])<2
    assert page.locator('#pair').evaluate("()=>document.body.scrollWidth<=innerWidth")
    # Compare the actual pixels. A poster can have the same dimensions as the
    # movie, and a visible player with a paused decoder can still pass DOM checks.
    turn=page.locator('#turn-media')
    def moving(art):
        expect(page.locator('.product')).to_have_attribute('data-art',art)
        page.wait_for_function("""()=> {
          const el=document.querySelector('.product');
          const spin=document.querySelector('#spin');
          return (el.dataset.view==='loop'&&spin.readyState>=2&&!spin.paused) ||
            (el.dataset.view==='frames'&&Number(el.parentElement.getAttribute('aria-valuenow'))>0);
        }""",timeout=14000)
        first=turn.screenshot()
        page.wait_for_timeout(320)
        second=turn.screenshot()
        assert first!=second,(engine,art,'turn is static')
        return page.locator('#viewer').get_attribute('data-format')
    formats=[moving('pro2')]
    assert not set(downloads).intersection({'/ui.js','/preview.html'}),downloads
    if force_frames:
        assert formats==['frames']
        assert not [f for f in downloads if f.endswith(('.webm','.mp4'))]
    page.locator('#motion').click()
    expect(page.locator('#motion')).to_have_attribute('data-paused','true')
    turn.press('Home')
    expect(turn).to_have_attribute('aria-valuenow','0')
    turn.press('ArrowRight')
    expect(turn).to_have_attribute('aria-valuenow',re.compile('1[456]'))
    page.locator('#pair').tap()
    expect(page.locator('#model-search')).not_to_be_focused()
    page.locator('#option-max2').tap()
    page.locator('[data-color=blue]').tap()
    assert urlparse(page.url).fragment=='models'
    assert 'model=max2' in page.url and 'finish=blue' in page.url
    page.locator('#motion').tap()
    formats.append(moving('max-blue'))
    page.locator('[data-choice=off]').tap()
    page.locator('#try-pair').tap()
    expect(page.locator('#screen.ready')).to_have_css('opacity','1',timeout=12000)
    expect(page.locator('#demo-name')).to_have_text('AirPods Max 2 · Blue')
    inner=page.frames[1]
    expect(inner.locator('input[name=nc][value=off]')).to_be_checked()
    pic=inner.locator('.wp-battery__art:visible')
    expect(pic).to_have_count(1)
    assert pic.get_attribute('src').endswith('local-max-blue-headphone.webp')
    assert pic.evaluate('i=>i.complete&&i.naturalWidth>0')
    assert inner.evaluate('origin')=='null'
    assert inner.evaluate('innerWidth')==376
    expect(inner.locator('.wp-body')).to_be_visible()
    assert inner.locator('.wp-body').evaluate('b=>b.scrollHeight<=b.clientHeight+1')
    frame=page.locator('#demo').bounding_box()
    shell=page.locator('#screen').bounding_box()
    assert max(abs(frame[k]-shell[k]) for k in ('width','height'))<1.5,(frame,shell)
    page.locator('#experience').screenshot(path=out/f'pair-{engine}.png')
    page.locator('#demo-pair a').tap()
    expect(page.locator('#viewer')).to_be_in_viewport(ratio=.95)
    expect(page.locator('#pair-label')).to_have_text('AirPods Max 2')
    expect(page.locator('[data-color=blue]')).to_have_attribute('aria-pressed','true')
    print(engine,'mobile',formats,'rotating, lazy desktop, pause, keys, tap, Max 2 Blue, Off and back',flush=True)

    # Interrupt a transition, including the narrower Off cell, and check
    # the settled highlight against the *rendered* button on every engine.
    page.locator('#modes').evaluate("""el=>{
      for(const name of ['adaptive','transparency','off','noiseCancellation','off'])
        el.querySelector('[data-choice='+name+']').click();
    }""")
    def aligned():
        page.wait_for_function("""()=>{
          const rect=s=>document.querySelector('#modes '+s).getBoundingClientRect();
          const a=rect('.mode-plate'), b=rect('button[aria-pressed=true]');
          return a.width>0&&['x','y','width','height'].every(k=>Math.abs(a[k]-b[k])<1)
        }""",timeout=4000)
    aligned()
    page.emulate_media(reduced_motion='reduce')
    for w,h in [(320,568),(578,724),(915,412)]:
        page.set_viewport_size({'width':w,'height':h})
        page.locator('#modes').evaluate("""el=>{
          const top=()=>document.querySelector('#try-pair').getBoundingClientRect().top;
          const first=top();
          for(const b of el.querySelectorAll('button')){
            b.click();
            if(Math.abs(top()-first)>1)throw new Error('Mode description moved the button');
            if(el.querySelector('.mode-plate').getAnimations().length)throw new Error('Reduced motion ignored');
          }
        }""")
        aligned()
        page.locator('#try-pair').tap()
        expect(page.locator('#screen.ready')).to_have_css('opacity','1',timeout=12000)
        expect(page.locator('.demo-footer')).to_be_in_viewport(ratio=.99)
        if h>=568:expect(page.locator('#demo-pair')).to_be_in_viewport(ratio=.99)
        page.locator('#demo-pair a').tap()
        expect(page.locator('#pair')).to_be_in_viewport(ratio=.95)
    print(engine,'short-window toolbar, return link and mode alignment passed',flush=True)


def frame_catalog(page,url):
    """Decode and draw every fallback sheet. No video decoder or metadata is available."""
    # This follows the landscape, reduced-motion check on the same page.
    # Start the playback sweep in the normal portrait configuration.
    page.emulate_media(reduced_motion='no-preference')
    page.set_viewport_size({'width':390,'height':844})
    page.add_init_script("HTMLMediaElement.prototype.canPlayType=()=>'';")
    page.goto(url+'?model=pro3#models')
    variants=[]
    for model in page.locator('#model-list [role=option]').evaluate_all('r=>r.map(e=>e.dataset.model)'):
        page.locator('#pair').click()
        page.locator('#option-'+model).click()
        colors=page.locator('#finishes button').all() or [None]
        for button in colors:
            if button:button.click()
            # Starting from a color change preserves the angle, so exercise both
            # the automatically selected turn and the keyboard step.
            expect(page.locator('.product')).to_have_attribute('data-view','frames',timeout=8000)
            view=page.locator('.turn-frames')
            player=page.locator('#turn-media')
            player.press('Home')
            expect(player).to_have_attribute('aria-valuenow','0')
            page.wait_for_function("""()=> {
                const canvas=document.querySelector('.turn-frames');
                return canvas.getContext('2d').getImageData(0,0,canvas.width,canvas.height).data
                    .some((x,i)=>i%4===3&&x>200)
            }""",timeout=8000)
            before=view.evaluate('c=>c.toDataURL()')
            player.press('ArrowRight')
            expect(player).to_have_attribute('aria-valuenow',re.compile('1[456]'))
            page.wait_for_function("b=>document.querySelector('.turn-frames').toDataURL()!==b",arg=before,timeout=6000)
            variants.append(page.locator('.product').get_attribute('data-art'))
            page.locator('#motion').click()
    assert len(set(variants))==19 and len(variants)==24,variants
    print('Fallback rendered',len(variants),'choices with',len(set(variants)),'distinct turns',flush=True)


if __name__=='__main__':
    ap=argparse.ArgumentParser()
    ap.add_argument('preview',type=Path)
    ap.add_argument('evidence',type=Path)
    ap.add_argument('--mode',choices=('all','shots','webm','mp4','links','frames','startup'),default='all')
    ap.add_argument('--engine',choices=('edge','webkit','firefox'),default='edge')
    args=ap.parse_args()
    args.evidence.mkdir(parents=True,exist_ok=True)
    errors=[]
    with ThreadingHTTPServer(('127.0.0.1',0),partial(LocalFiles,directory=str(args.preview.resolve()/'web'))) as http, sync_playwright() as pw:
        Thread(target=http.serve_forever,daemon=True).start()
        base='http://127.0.0.1:'+str(http.server_port)+'/'
        browser=(pw.chromium.launch(channel='msedge',args=['--mute-audio','--disable-background-networking'])
                 if args.engine=='edge' else getattr(pw,args.engine).launch())
        try:
            # A separate cold context for each fault keeps WebKit's memory
            # cache from satisfying later requests before they can be tested.
            kinds=['shots','webm','mp4','links','frames'] if args.mode=='all' else [args.mode]
            if args.mode in ('all','startup'):
                if args.mode=='startup':kinds=[]
                kinds.extend('startup-'+f for f in ('document','script','down','slow'))
            for kind in kinds:
                ctx=browser.new_context(viewport={'width':1370,'height':850},has_touch=kind in ('links','frames'))
                ctx.route('https://**/*',lambda r:r.abort())
                tab=ctx.new_page()
                tab.on('pageerror',lambda err:errors.append(str(err)[:200]))
                if kind=='shots':shots(tab,base,args.evidence)
                elif kind.startswith('startup-'):check_startup(tab,base,args.engine,args.evidence,kind[8:])
                elif kind=='links':animate_on_link(tab,base,args.engine,args.evidence)
                elif kind=='frames':
                    animate_on_link(tab,base,args.engine+'-frames',args.evidence,True)
                    frame_catalog(tab,base)
                else:gallery(tab,base,args.evidence,kind=='mp4')
                assert not errors,errors
                ctx.close()
        except Exception:
            print('Page failures',errors,flush=True)
            tab.screenshot(path=args.evidence/('failed-'+args.engine+'-'+kind+'.png'))
            raise
        finally:
            browser.close()
            http.shutdown()
