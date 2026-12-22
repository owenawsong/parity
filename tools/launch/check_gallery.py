"""Exercise the live gallery, gestures and the real motion files in an isolated browser."""
import argparse
import json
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


def shots(page, url, directory):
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
    assert not page.locator('#spin').get_attribute('src')
    page.locator('#turn-media').press('ArrowRight')
    page.wait_for_function("()=>document.querySelector('#spin').currentTime>.1&&!document.querySelector('#spin').seeking",timeout=6000)
    expect(page.locator('#spin')).to_have_js_property('paused',True)
    p=page.locator('#turn-media').bounding_box()
    page.mouse.move(p['x']+6,p['y']+p['height']/2)
    page.mouse.down()
    page.mouse.move(p['x']+p['width']*.36,p['y']+p['height']/2,steps=12)
    page.mouse.up()
    page.wait_for_function("()=>document.querySelector('#spin').currentTime>1.5&&!document.querySelector('#spin').seeking",timeout=6000)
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


if __name__=='__main__':
    ap=argparse.ArgumentParser()
    ap.add_argument('preview',type=Path)
    ap.add_argument('evidence',type=Path)
    ap.add_argument('--mode',choices=('all','shots','webm','mp4'),default='all')
    args=ap.parse_args()
    args.evidence.mkdir(parents=True,exist_ok=True)
    errors=[]
    with ThreadingHTTPServer(('127.0.0.1',0),partial(LocalFiles,directory=str(args.preview.resolve()/'web'))) as http, sync_playwright() as pw:
        Thread(target=http.serve_forever,daemon=True).start()
        base='http://127.0.0.1:'+str(http.server_port)+'/'
        browser=pw.chromium.launch(channel='msedge',args=['--mute-audio','--disable-background-networking'])
        try:
            for kind in (['shots','webm','mp4'] if args.mode=='all' else [args.mode]):
                ctx=browser.new_context(viewport={'width':1370,'height':850})
                ctx.route('https://**/*',lambda r:r.abort())
                tab=ctx.new_page()
                tab.on('pageerror',lambda err:errors.append(str(err)[:200]))
                if kind=='shots':shots(tab,base,args.evidence)
                else:gallery(tab,base,args.evidence,kind=='mp4')
                assert not errors,errors
                ctx.close()
        except Exception:
            print('Page failures',errors,flush=True)
            tab.screenshot(path=args.evidence/('failed-'+kind+'.png'))
            raise
        finally:
            browser.close()
            http.shutdown()
