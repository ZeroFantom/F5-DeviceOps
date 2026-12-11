"""Native Telegram widget browser mock, without a real bot or network."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import os, re, shutil, zlib
root=Path(__file__).resolve().parents[1]
source=(root/'src/F5.Server/TelegramWidgets.cs').read_text(encoding='utf-8')
html=re.search(r'internal const string Html="""\n(.*?)\n""";',source,re.S).group(1)
assert len(html.encode('utf-8'))<=32768 and len(zlib.compress(html.encode('utf-8'),9))<=4096
with sync_playwright() as p:
    browser=p.chromium.launch(headless=True,executable_path=shutil.which('chromium'),args=['--no-sandbox'])
    page=browser.new_page(viewport={'width':320,'height':600})
    errors=[];network=[]
    page.on('pageerror',lambda e:errors.append(str(e)))
    page.on('request',lambda r:network.append(r.url))
    mock="""<script>
    window.calls=[];window.deny=false;window.offline=false;
    window.TelegramWidget={ready(){},request(data){
        window.calls.push(data);
        if(window.offline)return Promise.reject(Error('TIMEOUT'));
        if(window.deny)return Promise.resolve({result:JSON.stringify({error:'Нет доступа'})});
        const page=Number(data.split(':')[1]);
        const rows=Array.from({length:page===1?2:4},(_,i)=>({name:'PC-'+(page*4+i+1),agent:i!==2,service:true}));
        return Promise.resolve({result:JSON.stringify({total:6,online:5,services:6,page,pages:2,rows,notices:window.noPolicy?null:{health:2,equipment:1,guest:0}})});
    }};
    </script>"""
    page.set_content(mock+html)
    page.wait_for_function("document.querySelector('#total').textContent==='6'")
    assert page.locator('#rows .row').count()==4
    assert page.locator('#online').inner_text()=='5'
    assert page.locator('#services').inner_text()=='6'
    assert page.locator('#health').inner_text()=='Вкл. для вас'
    assert page.locator('#equipment').inner_text()=='Не назначены'
    assert page.locator('#guest').inner_text()=='Выкл.'
    assert 'PC-1' in page.locator('#rows').inner_text()
    page.locator('#next').click()
    page.wait_for_function("document.querySelector('#page').textContent==='2 / 2'")
    assert page.locator('#rows .row').count()==2
    assert 'PC-5' in page.locator('#rows').inner_text()
    page.locator('#prev').click()
    page.wait_for_function("document.querySelector('#page').textContent==='1 / 2'")
    assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2')
    if os.getenv('F5_TELEGRAM_SCREENSHOT'):
        page.screenshot(path=os.environ['F5_TELEGRAM_SCREENSHOT'])
    page.evaluate('window.noPolicy=true')
    page.locator('#refresh').click()
    page.wait_for_function("document.querySelector('#health').textContent==='—'")
    assert page.locator('#equipment').inner_text()=='—'
    page.evaluate('window.noPolicy=false')
    page.locator('#refresh').click()
    page.wait_for_function("document.querySelector('#health').textContent==='Вкл. для вас'")
    page.evaluate('window.deny=true')
    page.locator('#refresh').click()
    page.wait_for_function("document.querySelector('#state').textContent==='Нет доступа'")
    assert page.locator('#rows .row').count()==0
    assert page.locator('#total').inner_text()=='—'
    assert all(page.locator('#'+k).inner_text()=='—' for k in ('health','equipment','guest'))
    page.evaluate('window.deny=false;window.offline=true')
    page.locator('#refresh').click()
    page.wait_for_function("document.querySelector('#state').textContent.includes('Нет ответа')")
    assert page.locator('#rows .row').count()==0
    assert all(page.locator('#'+k).inner_text()=='—' for k in ('health','equipment','guest'))
    assert not errors,errors
    assert not network,network
    assert all(x.startswith('fleet:') for x in page.evaluate('window.calls'))
    browser.close()
print('PASS: native Telegram widget browser mock, pagination, denied access, timeout, no network')
