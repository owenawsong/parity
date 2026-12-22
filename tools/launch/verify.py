"""Exercise both builds in Edge with a local web server and mocked public release responses."""
from pathlib import Path
from http.server import ThreadingHTTPServer,SimpleHTTPRequestHandler
from functools import partial
from threading import Thread
from playwright.sync_api import sync_playwright, expect
import argparse,json,hashlib

def interaction_checks(page, frame, out, mode):
    """Exercise the embedded app after a fresh desktop reset, without live services."""
    body = frame.locator('.wp-body')
    tray = page.locator('[data-tab=tray]')
    home = page.locator('[data-tab=home]')
    toast = page.locator('#toast')

    def section(name):
        expect(body).to_have_attribute('data-page', name)
        # Allow both the host and the app to finish their queued navigation frames.
        # A tray link used to show its destination briefly before jumping to Overview.
        frame.evaluate("""async () => {
            const paint = () => new Promise(resolve => requestAnimationFrame(resolve));
            await paint(); await paint();
            const finite = document.getAnimations().filter(a =>
                Number.isFinite(a.effect?.getComputedTiming().endTime));
            await Promise.allSettled(finite.map(a => a.finished));
        }""")
        expect(body).to_have_attribute('data-page', name)

    def pc_only(action):
        # Each action must issue its own notice, even if the last one is still visible.
        toast.evaluate("e => e.textContent = ''")
        action()
        expect(page.locator('#toast.visible')).to_contain_text('Windows app')

    section('home')
    expect(body).to_have_css('overscroll-behavior-y', 'auto')
    for link, target in [('.wp-battery:visible', 'battery'), ('.wp-tray-link:visible', 'audioMotion')]:
        # Wait for the tray's own ResizeObserver to report its content height.
        # The parent recenters the iframe after receiving that message; the
        # child's button can already have a stable local rect before then.
        page.evaluate("""() => {
            window.verifyTrayHeight = null;
            const receive = event => {
                const frame = document.querySelector('#demo');
                if (event.source !== frame.contentWindow ||
                    !event.data?.pairsidePreview ||
                    !Number.isFinite(event.data.trayHeight) || event.data.trayHeight <= 100) return;
                window.verifyTrayHeight = Math.min(790, Math.ceil(event.data.trayHeight));
                window.removeEventListener('message', receive);
            };
            window.addEventListener('message', receive);
        }""")
        tray.click()
        expect(frame.locator('html')).to_have_attribute('data-presentation', 'tray')
        expect(tray).to_have_attribute('aria-pressed', 'true')
        fitted_height = page.locator('#screen').evaluate("""async el => {
            let previous = '', stable = 0;
            const end = performance.now() + 3000;
            while (stable < 4 && performance.now() < end) {
                await new Promise(resolve => requestAnimationFrame(resolve));
                const rect = el.getBoundingClientRect();
                const key = [rect.x, rect.y, rect.width, rect.height].join('/');
                const fitted = window.verifyTrayHeight;
                const frame = document.querySelector('#demo');
                const fits = fitted !== null && frame.style.height === fitted + 'px';
                stable = fits && key === previous ? stable + 1 : 0;
                previous = key;
            }
            if (stable < 4) throw Error('Tray frame did not settle after fitting');
            return window.verifyTrayHeight;
        }""")
        assert frame.evaluate('innerHeight') == fitted_height
        frame.locator(link).first.click()
        expect(frame.locator('html')).to_have_attribute('data-presentation', 'full')
        section(target)
        if target == 'battery':
            expect(frame.locator('.wp-charge-page')).to_be_visible()
            legend=frame.locator('.wp-charge-compare')
            expect(legend).to_contain_text('Left 78%')
            expect(legend).to_contain_text('Right 64%')
            assert 'No recent report' not in frame.locator('.wp-charge-forecast-items').inner_text()
            expect(frame.locator('#history-alert-hint')).to_contain_text('Only the Windows app')
            frame.locator('#history-both').select_option(value='80')
            chart=frame.locator('.wp-charge-chart__input')
            chart.press('ArrowLeft')
            expect(chart).to_have_attribute('aria-valuenow','24')
            expect(legend).to_contain_text('Left 79%')
            expect(legend).to_contain_text('Right 65%')
            chart.press('End')
            chart.evaluate("e=>e.closest('.wp-body').scrollTop=0")
            expect(frame.locator('#history-both')).to_have_value('80')
            page.locator('#screen').screenshot(path=out/(mode+'-battery.png'))
        else:
            expect(page.locator('[data-tab=audioMotion]')).to_have_attribute('aria-pressed', 'true')

    home.click()
    section('home')
    frame.locator('.wp-title-search').click()
    expect(frame.locator('dialog[open]')).to_be_visible()
    page.locator('[data-tab=audioMotion]').click()
    section('audioMotion')
    expect(frame.locator('dialog[open]')).to_have_count(0)
    body.evaluate('e => e.scrollTop = e.scrollHeight')
    assert body.evaluate('e => e.scrollTop > 0'), 'Sound must be scrolled before testing re-entry'
    home.click()
    section('home')
    page.locator('[data-tour=audioMotion]').press('Enter')
    section('audioMotion')
    expect(body).to_have_js_property('scrollTop', 0)
    pc_only(lambda: frame.locator('.wp-local-spatial > summary').press('Enter'))
    expect(frame.locator('.wp-local-spatial[open]')).to_have_count(0)

    page.locator('[data-tour=micSetup]').press('Enter')
    section('micSetup')
    expect(page.locator('#experience')).to_be_focused()
    page.keyboard.press('Tab')
    expect(frame.locator('.wp-title-search')).to_be_focused()
    record = frame.locator('.wp-mic-check__actions button[aria-describedby~="micSamplePrivacy"]')
    # The feature button scrolls the *outer* document back to the iframe.
    # Finish that movement before mapping a pointer click into the child.
    page.locator('#experience').evaluate("""async el=>{
        let top=el.getBoundingClientRect().top, stable=0;
        const end=performance.now()+3000;
        while (stable<6 && performance.now()<end) {
            await new Promise(r=>requestAnimationFrame(r));
            const y=el.getBoundingClientRect().top;
            stable = y===top ? stable+1 : 0;
            top=y;
        }
        if (stable<6)throw Error('Outer page did not finish scrolling');
    }""")
    for action in (record.click, lambda: record.press('Enter'), lambda: record.press('Space')):
        pc_only(action)
        assert 'Record sample' in record.inner_text().replace('\xad', ''), 'Preview entered recording mode'
        expect(record).to_be_enabled()

    frame.locator('[data-destination=windows]').click()
    section('windows')
    startup = frame.locator('input[aria-labelledby=startupTitle]')
    pc_only(lambda: startup.press('Space'))
    expect(startup).not_to_be_checked()
    frame.locator('.wp-legal-foot button').click()
    section('legal')
    expect(frame.locator('.wp-about__identity p')).to_contain_text('0.33.1')
    expect(frame.locator('.wp-about__service')).to_contain_text('0.33.1')
    pc_only(frame.locator('.wp-about__update-actions .wp-btn--secondary').click)
    channel = frame.locator('.wp-about__updates select')
    pc_only(lambda: channel.select_option('stable'))
    expect(channel).to_have_value('preview')
    home.click()
    section('home')

class Static(SimpleHTTPRequestHandler):
    def log_message(self,*_):pass
PROJECT='https://api.github.com/repos/owenawsong/parity/releases/tags/v0.33.1'
EXE='Parity-0.33.1-Setup-x64.exe'
def dom(page, selector): return page.locator(selector)
def click_after_motion(control):
    """Wait for the disclosure and its scroll adjustment to finish before clicking."""
    control.scroll_into_view_if_needed()
    control.evaluate("""async el=>{
        const start=performance.now();
        const tick=()=>new Promise(resolve=>requestAnimationFrame(resolve));
        let last='',stable=start;
        do {
            await tick();
            const rect=el.getBoundingClientRect();
            const now=performance.now(), next=[rect.x,rect.y,rect.width,rect.height].join('/');
            if(next!==last){last=next;stable=now;}
            if(now-stable>150&&now-start>290) return;
        } while(performance.now()-start<3200);
        throw Error('Control never settled');
    }""")
    control.click()

def run(browser,root,out,offline,digest,sidecar,origin):
    mode='offline' if offline else 'hosted'
    issues=[]; requests=[]; status=[404]; sent=[]; sizes=[]
    ctx=browser.new_context(viewport={'width':1440,'height':920},permissions=[])
    ctx.set_default_timeout(6500)
    def serve(route):
        request=route.request; url=request.url
        if url==PROJECT:
            sent.append((url,request.method,request.post_data,request.headers.get('referer')))
            if status[0]==-1: return route.abort()
            files=[dict(name=EXE,state='uploaded',size=173947392,digest='sha256:'+digest),dict(name=EXE+'.sha256',state='uploaded',size=95,digest='sha256:'+sidecar)]
            files.append(dict(name='Parity-0.33.1-source.zip',state='uploaded',size=8872855,
                              digest='sha256:ebdd470435d5fb79d3e36d5985a3475a0974bb0d27df429b90c6b173379c42a2'))
            data=dict(tag_name='v0.33.1',draft=False,prerelease=True,assets=files,published_at='2026-12-21T17:32:19Z')
            if status[0]==1: del files[1]
            if status[0]==2: files[0]['digest']='sha256:'+'f'*64
            if status[0]==3: data['draft']=True
            if status[0]==4: files[1]['digest']='sha256:'+'e'*64
            if status[0]==5: files.append(files[0])
            if status[0]==6: data['tag_name']='v0.19.7'
            if status[0]==7: files[0]['state']='open'
            if status[0]==8: files[0]['size']=10
            if status[0]==9: del files[0]['digest']
            if status[0]==10: data['prerelease']=False
            if status[0]==11: del data['published_at']
            if status[0]==12: files.pop()
            if status[0]==13: files[2]['digest']='sha256:'+'a'*64
            if status[0]==14: files[2]['size']=123
            if status[0]==15: files[1]['size']=123
            if status[0]==16: data['published_at']='bad date'
            if status[0]==17: del data['prerelease']
            if status[0]==18: files.append(files[-1].copy())
            return route.fulfill(status=404 if status[0]==404 else 200,headers={'Access-Control-Allow-Origin':'*'},json=data)
        issues.append(url[:150]);return route.abort()
    ctx.route("https://**/*",serve)
    page=ctx.new_page()
    page.on('pageerror',lambda err:issues.append('Page error: '+str(err)[:250]))
    page.on('console',lambda msg:issues.append(msg.text[:180]) if msg.type=='error' and not sent else None)
    opening_notice=False
    page.on('popup',lambda popup:issues.append('Unexpected new window '+popup.url[:80]) if not opening_notice else None)
    page.on('response',lambda r: requests.append((r.url[len(origin):],int(r.headers.get('content-length',0)))) if r.url.startswith(origin) else None)
    page.on('request',lambda r: issues.append('Unexpected HTTP '+r.url[:90]) if r.url.startswith('http:') and not r.url.startswith(origin) else None)
    page.goto((root/'index.html').resolve().as_uri() if offline else origin)
    try:
        dom(page,'#screen.ready').wait_for()
        ready_ms=page.evaluate("Math.round(performance.getEntriesByName('parity-demo-ready','mark')[0].startTime)")
        frame=page.frames[1]
        expect(frame.locator('.wp-battery__art:visible')).to_have_count(3)
        # A hero with invisible images can still pass a naturalWidth check.
        assert frame.evaluate("""() => {
          let items=Array.from(document.querySelectorAll('img.wp-battery__art, .wp-now-playing__art img')).filter(i=>i.clientWidth);
          return items.length===4 && items.every(i=>{
            if(!i.naturalWidth || !i.complete)return false;
            for(let node=i;node;node=node.parentElement)if(Number(getComputedStyle(node).opacity)<.98)return false;
            return true;
          });
        }""")
        assert not sent
        initial=sum(n for _,n in requests)
        expect(page.locator('#screen')).to_have_css('opacity','1')
        page.screenshot(path=out/(mode+'-desktop.png'))
        # Verify actual keyboard input, transport, full-size Quick controls and EQ interaction.
        slider=frame.locator('.wp-mode-balance__input:visible').first
        before=int(slider.input_value())
        slider.press('ArrowRight');expect(slider).to_have_value(str(before+1))
        player=frame.locator('.wp-now-playing:visible').first
        player.locator('[aria-label="Pause"]').click()
        player.locator('[aria-label="Play"]').click()
        page.locator('#start-demo').click()
        expect(frame.locator('html')).to_have_attribute('data-presentation','tray')
        frame.locator('.wp-battery__art:visible').first.wait_for()
        page.wait_for_timeout(360)
        page.locator('#screen').screenshot(path=out/(mode+'-tray.png'))
        assert 400 < frame.evaluate('innerHeight') < 640
        page.locator('[data-tab="audioMotion"]').click()
        expect(frame.locator('.wp-eq-card')).to_be_visible()
        bass=frame.locator('.wp-eq-card').get_by_role('slider',name='Bass')
        v=int(bass.input_value());bass.press('ArrowUp')
        expect(bass).to_have_value(str(v+1))
        page.wait_for_timeout(220)
        page.locator('#screen').screenshot(path=out/(mode+'-sound.png'))
        spatial=frame.locator('.wp-room__mode-select')
        spatial.locator('label').last.click()
        expect(page.locator('#toast')).to_contain_text('simulate turning')
        page.locator('[data-tour="micSetup"]').click()
        expect(frame.locator('[data-destination=micSetup]')).to_have_attribute('aria-current','page')
        page.wait_for_timeout(290)
        page.locator('#screen').screenshot(path=out/(mode+'-mic.png'))
        frame.locator('.wp-call-choice > summary').click()
        click_after_motion(frame.locator('.wp-call-choice button'))
        expect(frame.locator('#micCallName')).to_have_text('Microphone array')
        click_after_motion(frame.locator('.wp-mic-call-actions .wp-mic-link:not(.wp-mic-switch)'))
        expect(frame.locator('#micCallName')).to_have_text('AirPods Pro')
        page.locator('[data-tab="home"]').click()
        expect(frame.locator('[data-destination=home]')).to_have_attribute('aria-current','page')
        # The feature link must open the slower bud's actual alert UI.
        page.locator('[data-battery=right]').press('Enter')
        expect(frame.locator('.wp-charge-number')).to_have_text('64%')
        expect(frame.locator('#history-both')).to_be_visible()
        page.locator('[data-tab="home"]').press('Enter')
        expect(frame.locator('.wp-body')).to_have_attribute('data-page','home')
        # Verify the two manual battery buttons as well.
        page.locator('#experience').evaluate("e=>e.scrollIntoView({behavior:'instant',block:'center'})")
        percent=frame.locator('button.wp-battery[data-part=right]:visible .wp-battery__pct')
        expect(percent).to_have_text('64%')
        click_after_motion(frame.locator('button.wp-battery[data-part=right]:visible'))
        expect(frame.locator('.wp-charge-number')).to_have_text('64%')
        expect(frame.locator('.wp-charge-compare')).to_contain_text('Left 78%')
        expect(frame.locator('.wp-charge-compare')).to_contain_text('Right 64%')
        frame.locator('#history-both').select_option(value='80')
        page.locator('[data-tab="home"]').click()
        expect(frame.locator('.wp-body')).to_have_attribute('data-page','home')
        click_after_motion(frame.locator('button.wp-battery[data-part=left]:visible'))
        expect(frame.locator('#history-both')).to_have_value('80')
        page.locator('#reset').click()
        page.locator('#screen.ready').wait_for()
        frame=page.frames[1]
        expect(frame.locator('.wp-mode-balance__input:visible').first).to_have_value('50')
        expect(page.locator('#toast.visible')).to_have_count(0)
        interaction_checks(page,frame,out,mode)
        page.locator('#experience').evaluate("e=>e.scrollIntoView({behavior:'instant',block:'center'})")
        frame.locator('[data-destination=pulse]').click()
        expect(frame.locator('#pulseReadingTitle')).to_have_text('Sample heart rate')
        expect(frame.locator('.wp-pulse-history-row')).to_have_count(4)
        frame.get_by_role('button',name='Start session',exact=True).press('Enter')
        expect(frame.locator('#pulseReadingTitle')).to_have_text('Simulated heart rate')
        frame.wait_for_timeout(1120)
        frame.get_by_role('button',name='End session',exact=True).press('Enter')
        expect(frame.locator('.wp-pulse-history-row')).to_have_count(5)
        page.locator('[data-tab="home"]').click()
        page.locator('#models').scroll_into_view_if_needed()
        expect(page.locator('#spin')).to_have_js_property('paused',False,timeout=12000)
        page.locator('#spin').evaluate("""v=>new Promise((done,fail)=>{
            const timer=setTimeout(()=>fail(Error('No motion after starting')),4000);
            v.requestVideoFrameCallback(()=>{clearTimeout(timer);done()});
        })""")
        page.locator('#motion').click()
        assert page.locator('#spin').evaluate('v=>v.paused')
        options=page.locator('#model-list [role=option]').evaluate_all('opts=>opts.map(o=>o.dataset.model)')
        assert len(options)==11
        for name in options[1:]:
            page.locator('#pair').click()
            page.locator(f'[role="option"][data-model="{name}"]').click()
            page.locator('#still').evaluate('img=>img.decode()')
            assert page.locator('#still').evaluate('img=>img.naturalWidth>0'), name
            expect(page.locator('#proof')).to_contain_text('simulated')
            expect(page.locator('#spin')).to_have_js_property('paused', True)
        page.locator('#pair').click()
        page.locator('#model-search').fill('A3063')
        page.locator('#model-search').press('Enter')
        expect(page.locator('#product-name')).to_have_text('AirPods Pro 3')
        page.locator('#adapter > summary').click()
        for code,expected in [(r'USB\VID_0bda&PID_0852&MI_02','Choose Desktop'),('13D3:3563','Choose Desktop'),
                 ('2357:0604 rev 0200','Choose Desktop'),(r'USB\VID_0489&PID_E0CD&REV_0100&MI_01','Choose Desktop'),
                 ('2357:0604','Check the revision'),('2357:0604 rev 0300','No specific warning'),
                 ('0489:E0CD rev 0101','No specific warning'),('8087:0033','No specific warning'),
                 (r'USB\VID_1234&PID_0001\PRIVATE','Enter one'),('','Enter one')]:
            page.fill('#usb',code);page.press('#usb','Enter')
            expect(page.locator('#verdict')).to_contain_text(expected)
        assert not sent
        page.locator('#adapter > summary').click()
        page.locator('#adapter-link').press('Enter')
        expect(page.locator('#adapter > summary')).to_be_focused()
        expect(page.locator('#usb')).to_be_visible()
        for width in (320,360,375,390,430,600,768,900,915,1024,1120,1280,1536,1920):
            page.set_viewport_size({'width':width,'height':844})
            page.wait_for_timeout(100)
            result=page.evaluate("""()=>{const w=document.documentElement.clientWidth;
              const q=s=>document.querySelector(s).getBoundingClientRect();
              const a=q('#stage'), b=q('#screen');
              return [w,document.body.scrollWidth,b.left-a.left,b.top-a.top,a.right-b.right,a.bottom-b.bottom,
              Math.round(q('h1').height/parseFloat(getComputedStyle(document.querySelector('h1')).lineHeight))]}""")
            assert result[1]<=result[0] and min(result[2:6])>=3 and result[-1]==2,(width,result)
            sizes.append(width)
            if width in (390,915):
                page.evaluate("window.scrollTo({top:0,behavior:'instant'})")
                page.screenshot(path=out/(mode+'-'+str(width)+'.png'))
        page.emulate_media(reduced_motion='reduce')
        page.locator('#models').scroll_into_view_if_needed()
        page.wait_for_timeout(180)
        assert page.locator('#spin').evaluate('v=>v.paused')
        assert not sent
        page.set_viewport_size({'width':390,'height':844})
        base=(root/'index.html').resolve().as_uri() if offline else origin
        page.goto(base+'?mobile=1')
        expect(page.locator('[data-tab=tray]')).to_have_attribute('aria-pressed','true')
        expect(page.frames[1].locator('html')).to_have_attribute('data-presentation','tray')
        page.wait_for_timeout(330)
        page.screenshot(path=out/(mode+'-phone.png'))
        page.set_viewport_size({'width':1280,'height':880})
        for target in ['audioMotion','home','micSetup','controls','windows','pulse','tray']:
            page.goto(base+'?demo='+target+'&campaign=PRIVATE#experience')
            page.locator('#screen.ready').wait_for()
            f=page.frames[1]
            if target=='tray':expect(f.locator('html')).to_have_attribute('data-presentation','tray')
            else:expect(f.locator('[data-destination='+target+']')).to_have_attribute('aria-current','page')
            share=page.locator('#share')
            if offline:
                expect(share).to_be_hidden()
            else:
                # Use a local clipboard substitute so no system clipboard access is needed.
                expect(share).to_be_visible()
                page.evaluate("""() => {
                    document.querySelector('#usb').value='PRIVATE';
                    Object.defineProperty(navigator, 'clipboard', {configurable:true,
                      value:{writeText:async url=>{window.testLink=url}}});
                }""")
                share.click()
                expected='https://owenawsong.github.io/parity/?demo='+target+'#experience'
                assert page.evaluate('window.testLink')==expected
                if target=='tray':
                    page.evaluate("() => {navigator.clipboard.writeText=async()=>{throw new Error('declined')}}")
                    share.click()
                    expect(page.locator('#demo-url')).to_have_value(expected)
                    page.locator('#demo-url').press('Escape')
                    expect(page.locator('#manual-share')).to_be_hidden()
                    expect(share).to_be_focused()
        for selector,form in [('#volunteer','adapter_report'),('#feedback','demo_feedback')]:
            expect(page.locator(selector)).to_have_attribute('href','https://github.com/owenawsong/parity/issues/new?template='+form+'.yml')
            assert (Path(__file__).resolve().parents[2]/'.github'/'ISSUE_TEMPLATE'/(form+'.yml')).is_file()
        # Preserve cold navigation to and from a local credits page, including after
        # the first demo has already been reset. This uncovered an empty frame in Edge.
        prefix='./web/' if offline else './'
        expect(page.locator('#adapter a')).to_have_attribute('href','https://github.com/owenawsong/parity#install')
        expect(page.get_by_role('link',name='GPL v3')).to_have_attribute('href',prefix+'LICENSE')
        expect(page.get_by_role('link',name='Credits')).to_have_attribute('href',prefix+'THIRD-PARTY-NOTICES.txt')
        test_back=(root/'web'/'THIRD-PARTY-NOTICES.txt').is_file()
        if test_back:
            page.goto(base)
            page.locator('#reset').click()
            page.locator('#screen.ready').wait_for()
            page.locator('#adapter > summary').click()
            page.fill('#usb','2357:0604')
            page.press('#usb','Enter')
            opening_notice=True
            with page.expect_popup() as new_tab:
                page.get_by_role('link',name='Credits').click()
            credit=new_tab.value
            opening_notice=False
            expect(credit.locator('body')).to_contain_text('third-party notices')
            credit_url=credit.url
            credit.close()
            expect(page.locator('#screen.ready')).to_have_count(1)
            # Also exercise cold tab history with the demo below the fold on return.
            page.goto(credit_url)
            page.go_back(wait_until='load')
            page.locator('#experience').scroll_into_view_if_needed()
            page.locator('#screen.ready').wait_for()
            page.locator('[data-tab=audioMotion]').click()
            expect(page.frames[1].locator('.wp-eq-card')).to_be_visible()
        # Mock responses here only. No GitHub requests leave the browser.
        for code,answer in [(404,'isn’t public'),*((k,'couldn’t verify') for k in range(1,19)),
                            (-1,'couldn’t be reached'),(200,'matches this preview'),(404,'isn’t public')]:
            status[0]=code;page.click('#check');expect(dom(page,'#status')).to_contain_text(answer)
            expected='https://github.com/owenawsong/parity/releases'+('/tag/v0.33.1' if code==200 else '')
            assert dom(page,'#releases').get_attribute('href')==expected
        assert all(method=='GET' and not data and not ref for _,method,data,ref in sent)
        assert len(sent)==22 and not issues,issues
        return dict(build=mode,simulatedModels=len(options),viewportWidths=sizes,adapterCases=10,simulatedReleaseResponses=len(sent),pulseDemo=True,
                    creditsOpenAndBackNavigation=test_back,versionAndService='0.33.1',localFirstReadyMs=ready_ms,pairedHistoryAndAlert=True,
                    bytesBeforeInteraction=initial if not offline else (root/'index.html').stat().st_size,unexpectedRequestsOrErrors=issues)
    except Exception:
        print('Issues:',issues[:8],'last files',requests[-5:])
        print(page.frames[-1].evaluate("({base:document.baseURI,scripts:Array.from(document.scripts,s=>s.src.slice(0,100)), text:document.body.innerText.slice(0,80)})"))
        page.screenshot(path=out/(mode+'-failed.png'))
        raise
    finally:
        ctx.close()

if __name__=='__main__':
    ap=argparse.ArgumentParser()
    ap.add_argument('preview',type=Path)
    ap.add_argument('evidence',type=Path)
    ap.add_argument('checksum',type=Path)
    args=ap.parse_args()
    args.evidence.mkdir(parents=True,exist_ok=True)
    with ThreadingHTTPServer(('127.0.0.1',0),partial(Static,directory=str(args.preview.resolve()/'web'))) as server, sync_playwright() as p:
        Thread(target=server.serve_forever,daemon=True).start()
        origin='http://127.0.0.1:'+str(server.server_port)+'/'
        browser=p.chromium.launch(channel='msedge',args=['--mute-audio','--disable-background-networking'])
        results=[]
        try:
            for offline in (False, True):
                record=run(browser,args.preview,args.evidence,offline,args.checksum.read_text().split()[0],hashlib.sha256(args.checksum.read_bytes()).hexdigest(),origin)
                results.append(record);print(json.dumps(record),flush=True)
        finally:
            browser.close();server.shutdown()
        (args.evidence/'preview-tests.json').write_text(json.dumps(results,indent=2)+'\n')
