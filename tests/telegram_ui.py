"""Native Telegram widget browser mock, without a real bot or network."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import os, re, shutil, zlib
root=Path(__file__).resolve().parents[1]
source=(root/'src/F5.Server/Services/Telegram/TelegramWidgets.cs').read_text(encoding='utf-8')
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
        if(data==='tickets')return Promise.resolve({result:JSON.stringify({fresh:2,accepted:3,attention:1,high:2})});
        if(data==='releases')return Promise.resolve({result:JSON.stringify({current:'1.1.0',versions:['1.2.0','1.1.0'],active:2,completed:3,failed:1,unknown:0})});
        if(data.startsWith('pc:'))return Promise.resolve({result:JSON.stringify({nonce:'test',group:'VIP',total:6,count:2,ssh:'firewall',ai:'cli-missing'})});
        if(data.startsWith('run:'))return Promise.resolve({result:JSON.stringify({status:'queued'})});
        const [,filter,p]=data.split(':');
        const all=Array.from({length:6},(_,i)=>({id:String(i+1),name:'PC-'+(i+1),agent:i!==2,service:i!==4}));
        const matched=all.filter(r=>filter==='all'||filter==='problem'&&(!r.agent||!r.service)||filter==='agent'&&!r.agent||filter==='service'&&!r.service);
        const pages=Math.max(1,Math.ceil(matched.length/4)),page=Math.min(Number(p),pages-1);
        const rows=matched.slice(page*4,page*4+4);
        return Promise.resolve({result:JSON.stringify({total:6,online:5,services:5,matched:matched.length,page,pages,rows,notices:window.noPolicy?null:{health:2,equipment:1,guest:0}})});
    }};
    </script>"""
    page.set_content(mock+html)
    page.wait_for_function("document.querySelector('#total').textContent==='6'")
    assert page.locator('#rows .row').count()==4
    assert page.locator('#online').inner_text()=='5'
    assert page.locator('#services').inner_text()=='5'
    assert page.locator('#health').inner_text()=='Вкл. для вас'
    assert page.locator('#equipment').inner_text()=='Не назначены'
    assert page.locator('#guest').inner_text()=='Выкл.'
    assert 'PC-1' in page.locator('#rows').inner_text()
    page.locator('#next').click()
    page.wait_for_function("document.querySelector('#page').textContent==='2 / 2'")
    assert page.locator('#rows .row').count()==2
    assert 'PC-5' in page.locator('#rows').inner_text()
    page.locator('#filter').select_option('problem')
    page.wait_for_function("document.querySelector('#matched').textContent==='2'")
    assert page.locator('#page').inner_text()=='1 / 1'
    assert page.locator('#rows .row').count()==2
    assert 'PC-3' in page.locator('#rows').inner_text() and 'PC-5' in page.locator('#rows').inner_text()
    assert page.locator('#total').inner_text()=='6'
    page.locator('#filter').select_option('agent')
    page.wait_for_function("document.querySelector('#rows').textContent.includes('PC-3') && document.querySelector('#matched').textContent==='1'")
    assert 'PC-5' not in page.locator('#rows').inner_text()
    page.locator('#filter').select_option('service')
    page.wait_for_function("document.querySelector('#rows').textContent.includes('PC-5')")
    assert 'PC-3' not in page.locator('#rows').inner_text()
    page.locator('#refresh').click()
    page.wait_for_function("!document.querySelector('#refresh').disabled")
    assert page.evaluate("window.calls.at(-1)")== 'fleet:service:0'
    page.locator('#filter').select_option('all')
    page.wait_for_function("document.querySelector('#matched').textContent==='6'")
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
    page.locator('#mode').click()
    page.wait_for_function("document.querySelector('#current').textContent==='1.1.0'")
    assert page.locator('#fleet').is_hidden()
    assert page.locator('#versions').inner_text()=='1.2.0, 1.1.0'
    assert page.locator('#active').inner_text()=='2'
    assert page.locator('#failed').inner_text()=='1'
    page.evaluate('window.deny=true')
    page.locator('#releaseRefresh').click()
    page.wait_for_function("document.querySelector('#state').textContent==='Нет доступа'")
    assert all(page.locator('#'+k).inner_text()=='—' for k in ('current','versions','active','completed','failed','unknown'))
    page.evaluate('window.deny=false')
    page.locator('#mode').click()
    page.wait_for_function("document.querySelector('#total').textContent==='6'")
    assert page.locator('#releases').is_hidden()
    page.locator('#ticketMode').click()
    page.wait_for_function("document.querySelector('#fresh').textContent==='2'")
    assert page.locator('#accepted').inner_text()=='3'
    assert page.locator('#attention').inner_text()=='1'
    assert page.locator('#high').inner_text()=='2'
    assert page.locator('#fleet').is_hidden()
    page.evaluate('window.deny=true')
    page.locator('#ticketRefresh').click()
    page.wait_for_function("document.querySelector('#state').textContent==='Нет доступа'")
    assert all(page.locator('#'+k).inner_text()=='—' for k in ('fresh','accepted','attention','high'))
    page.evaluate('window.deny=false')
    page.locator('#ticketMode').click()
    page.wait_for_function("document.querySelector('#total').textContent==='6'")
    assert page.locator('#tickets').is_hidden()
    page.locator('#rows .row').first.click()
    page.get_by_label('Действие').select_option('rgb-setup-ghub')
    assert page.locator('#pc input').is_hidden()
    page.locator('#pc button').click()
    assert not any(x.startswith('run:') for x in page.evaluate('window.calls'))
    page.locator('#pc button').click()
    page.get_by_text('В очереди',exact=True).wait_for()
    assert page.evaluate('window.calls.at(-1)')=='run:test:p:rgb-setup-ghub:'
    for scope in ('p','g','a'):
        for action in ('rgb-msi-board','rgb-msi-dram','rgb-mouse','rgb-keyboard-persist'):
            page.locator('#rows .row').first.click()
            page.locator('#rows .row').first.click()
            page.get_by_label('Действие').select_option(action)
            page.get_by_label('Получатели').select_option(scope)
            page.locator('#pc button').click()
            page.locator('#pc button').click()
            page.get_by_text('В очереди',exact=True).wait_for()
            assert page.evaluate('window.calls.at(-1)')==f'run:test:{scope}:{action}:#00a0ff'
    page.evaluate('window.deny=true')
    page.locator('#refresh').click()
    page.wait_for_function("document.querySelector('#state').textContent==='Нет доступа'")
    assert page.locator('#rows .row').count()==0
    assert page.locator('#total').inner_text()=='—'
    assert page.locator('#matched').inner_text()=='—'
    assert all(page.locator('#'+k).inner_text()=='—' for k in ('health','equipment','guest'))
    page.evaluate('window.deny=false;window.offline=true')
    page.locator('#refresh').click()
    page.wait_for_function("document.querySelector('#state').textContent.includes('Нет ответа')")
    assert page.locator('#rows .row').count()==0
    assert all(page.locator('#'+k).inner_text()=='—' for k in ('health','equipment','guest'))
    assert not errors,errors
    assert not network,network
    assert all(x in ('releases','tickets') or x.startswith(('fleet:','pc:','run:test:')) for x in page.evaluate('window.calls'))
    browser.close()
print('PASS: native Telegram widget browser mock, pagination, denied access, timeout, no network')
