"""Offline Chromium: real navigation, mock API; no club network or credentials."""
from pathlib import Path
from http.server import ThreadingHTTPServer, SimpleHTTPRequestHandler
from functools import partial
from threading import Thread
from playwright.sync_api import sync_playwright
import json, tempfile, os

root=Path(__file__).resolve().parents[1]/'src/F5.Server/wwwroot'
spec=json.loads((root/'openapi.json').read_text(encoding='utf-8'))
class Quiet(SimpleHTTPRequestHandler):
    def log_message(self, *args): pass
server=ThreadingHTTPServer(('127.0.0.1',0),partial(Quiet,directory=str(root)))
thread=Thread(target=server.serve_forever,daemon=True);thread.start()
url=f'http://127.0.0.1:{server.server_port}'
try:
    with sync_playwright() as p:
        browser=p.chromium.launch(headless=True)
        page=browser.new_page(viewport={'width':1440,'height':900})
        errors=[]
        page.on('pageerror',lambda e:errors.append(str(e)))
        page.route('**/realtime.js',lambda r:r.fulfill(body='',content_type='application/javascript'))
        page.route('**/guest-support.js',lambda r:r.fulfill(body='',content_type='application/javascript'))
        data={'agents':[],'assets':{'packages':0,'bytes':0,'quota':0,'ttlHours':6,'scenarios':0},'scenarios':[],'storage':[],
              'releases':{'versions':[],'targets':[]},'desktop/layouts':{'profiles':[],'tasks':[]},'bootstrap':{'ready':False,'pending':[]},
              'deployment/remote':{'ready':False},'lan':{'hosts':[],'approvals':[],'networks':[],'state':'mock'},'events':[],
              'station-groups':{'revision':0,'groups':[]},'telegram':[{'id':'one','club':'Test','username':'test_bot','baseUrl':'https://example.org','employees':[]}]}
        def api(route):
            path=route.request.url.split('?')[0]
            if path.endswith('/api/openapi.json'): return route.fulfill(json=spec)
            k=path.split('/api/v1/admin/',1)[-1]
            if route.request.headers.get('authorization')!='Bearer demo':return route.fulfill(status=401)
            if k in data:return route.fulfill(json=data[k])
            return route.fulfill(status=404)
        page.route('**/api/**',api)
        page.goto(url)
        assert page.locator('#login').is_visible()
        assert page.locator('#logout').is_hidden()
        page.locator('#adminKey').fill('demo');page.locator('#connect').click()
        page.locator('#stationPanel').wait_for()
        assert page.locator('#fleetConnectionChart svg').count()==1
        page.evaluate("""()=>{const r=document.getElementById('rows');for(let i=0;i<32;i++){const tr=document.createElement('tr');for(let j=0;j<9;j++){const td=document.createElement('td');td.textContent='item '+i;tr.append(td)}r.append(tr)}}""")
        page.wait_for_function("document.querySelectorAll('#rows tr:not(.page-off)').length===25")
        tools=page.locator('#rows').locator('xpath=ancestor::table/parent::div/following-sibling::div[contains(@class,\"list-tools\")][1]')
        tools.get_by_role('button',name='Далее').click()
        assert page.locator('#rows tr:not(.page-off)').count()==7
        tools.get_by_role('button',name='Назад').click()
        assert page.locator('#rows tr:not(.page-off)').count()==25
        page.locator('#rows').locator('xpath=ancestor::table/parent::div/preceding-sibling::div[contains(@class,\"list-view-tools\")][1]').get_by_role('button',name='Карточки').click()
        assert page.locator('table.table-card-view #rows').count()==1
        assert page.locator('#storageDialog').is_hidden()
        assert page.locator('#hardwarePanel').is_hidden()
        assert page.locator('#logout').is_visible()
        screens={'navFleet':'stationPanel','navHardware':'hardwarePanel','navNetwork':'lanPanel','navDeployment':'deploymentPanel','navStorage':'storagePanel','navJobs':'assetsPanel','navReleases':'releasePanel','navEvents':'eventsPanel','navTelegram':'telegramPanel','navApi':'apiPage'}
        for nav,screen in screens.items():
            page.locator('#'+nav).click()
            page.locator('#'+screen).wait_for()
            for other in screens.values():
                if other!=screen: assert page.locator('#'+other).is_hidden(),(screen,other)
            assert page.locator('#'+nav).get_attribute('aria-current')=='page'
        page.locator('#navTelegram').click()
        page.locator('#tgList').get_by_text('@test_bot',exact=True).wait_for()
        assert page.locator('#tgList .tg-connection-title').count()==1
        assert page.locator('#tgClub').get_attribute('readonly') is not None
        page.locator('#navReleases').click();page.locator('#releaseChoose').click()
        page.locator('#stationPanel').wait_for()
        assert page.url.endswith('#stations')
        page.go_back();page.locator('#releasePanel').wait_for()
        page.set_viewport_size({'width':390,'height':844})
        page.locator('#navToggle').click()
        assert page.locator('#navToggle').get_attribute('aria-expanded')=='true'
        page.locator('#navNetwork').click();page.locator('#lanPanel').wait_for()
        assert page.locator('#navToggle').get_attribute('aria-expanded')=='false'
        assert page.locator('#mainNav').is_hidden()
        if os.environ.get('F5_NAV_SCREENSHOT'):
            page.screenshot(path=os.environ['F5_NAV_SCREENSHOT'],full_page=True)
        page.locator('#logout').click()
        assert page.locator('#login').is_visible() and page.locator('#fleet').is_hidden()
        assert not errors,errors
        browser.close()
        print('PASS: independent views, hash history, mobile menu, singleton Telegram card, logout')
finally:
    server.shutdown();server.server_close()
