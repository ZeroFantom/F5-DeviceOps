"""React RC4: isolated API fixtures, strict CSP, navigation, NAS, mutations and SignalR."""
import json
import re
import shutil
import tempfile
from pathlib import Path
from http.server import ThreadingHTTPServer, SimpleHTTPRequestHandler
from functools import partial
from threading import Thread
from datetime import datetime, timedelta, timezone
from playwright.sync_api import sync_playwright

root = Path(__file__).resolve().parents[1] / 'src/F5.Web'
dist = root / 'dist'
index = (dist / 'index.html').read_text(encoding='utf-8')
assert re.search(r'/react/assets/[^"]+-[A-Za-z0-9_-]+\.js', index)
assert re.search(r'/react/assets/[^"]+-[A-Za-z0-9_-]+\.css', index)
assert not re.search(r'\sstyle\s*=|<style\b', index)
class Handler(SimpleHTTPRequestHandler):
    def log_message(self, *args): pass
    def end_headers(self):
        self.send_header('Content-Security-Policy', "default-src 'self'; style-src 'self'; script-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'")
        self.send_header('Cache-Control', 'no-store')
        super().end_headers()

with tempfile.TemporaryDirectory() as temp:
    shutil.copytree(dist, Path(temp) / 'react')
    server = ThreadingHTTPServer(('127.0.0.1', 0), partial(Handler, directory=temp))
    Thread(target=server.serve_forever, daemon=True).start()
    try:
        with sync_playwright() as p:
            browser = p.chromium.launch(headless=True)
            page = browser.new_page(viewport={'width': 1440, 'height': 850})
            errors, unexpected, sockets, commands = [], [], [], []
            page.on('pageerror', lambda e: errors.append(str(e)))
            page.expose_function('cspViolation', lambda message: errors.append(message))
            page.add_init_script("document.addEventListener('securitypolicyviolation',e=>window.cspViolation(e.violatedDirective+' '+e.blockedURI))")
            token = 'f5-session:fixture'
            now = datetime.now(timezone.utc).isoformat()
            expires = (datetime.now(timezone.utc) + timedelta(minutes=30)).isoformat()
            session = {'token': token, 'role': 'admin', 'expiresAt': expires, 'name': 'Fixture'}
            pcid = 'a' * 32
            nasroot = r'\\truenas\SMBAdmin'
            station = {'id':pcid,'name':'LAB-01','club':'Fixture','online':True,'serviceOnline':True,'lastSeen':now,'serviceLastSeen':now,'serviceVersion':'1.1.0','jobs':[],'automationReady':False,'adminPinConfigured':False,'adminPinReady':False,'snapshot':None}
            traffic = {'id':pcid,'name':'LAB-01','fresh':False,'latest':None,'history':[],'country':None,'region':None}
            catalog = {'revision':1,'maxSteps':4,'dialogs':[{'id':'sound','name':'Окно звука','tabs':['Запись'],'buttons':['Свойства']}],'source':'built-in','aiEnabled':False}
            state = {'active':False,'saved':False}
            fixtures = {
                'admin/agents':[station],
                'admin/station-groups':{'revision':0,'groups':[]},
                'admin/server-club':{'name':'Fixture','conflict':False,'existingClubs':['Fixture']},
                'admin/agents/'+pcid+'/hardware':{'latest':None,'history':[]},
                'admin/agents/'+pcid+'/ssh-candidate':{'state':'not-observed','ip':None,'machine':None,'fingerprint':None,'at':None,'probeState':None,'lastProbe':None,'autoPending':False,'probeOrigin':None},
                'admin/agents/'+pcid+'/power-control':{'wolConfigured':False,'wolReady':False,'atxConfigured':False,'atxState':'not-configured','windowsOnline':True,'history':[]},
                'admin/agents/'+pcid+'/audio-status':{'enabled':True,'state':'observed','at':now,'output':{'muted':True,'volume':40},'microphone':{'muted':False,'volume':70}},
                'admin/agents/'+pcid+'/peripheral-presence':{'at':now,'state':'observed','devices':[{'instance':'a'*64,'kind':'mouse','name':'PnP fixture mouse','errorCode':0}],'changes':[]},
                'admin/peripheral-assets':[{'tag':'F5-M-001','kind':'mouse','model':'Test mouse','revision':1,'stationId':pcid,'updatedAt':now,'nominalPerSwitch':20000000,'nominalSource':'Fixture','history':[{'at':now,'fromStation':None,'toStation':pcid}],'wear':[{'control':'left','count':12000000,'source':'Fixture counter','at':now,'generation':0}],'maintenance':[{'at':now,'action':'reading','control':'left','previousCount':None,'count':12000000,'source':'Fixture counter','note':None,'generation':0}]}],
                'admin/lan':{'enabled':True,'state':'ready','networks':[],'lastCycle':now,'hosts':[],'approvals':[]},
                'admin/website-rules':{'revision':0,'categories':[]},
                'admin/website-rules/status':[],
                'admin/network-traffic':[traffic],
                'admin/network-traffic/'+pcid:traffic,
                'admin/network-traffic/'+pcid+'/limit':{'available':False,'state':'unavailable','mbps':None,'target':None,'detail':'Fixture'},
                'admin/analytics':{'days':7,'from':now,'to':now,'stations':1,'games':[],'applications':[],'traffic':[],'activity':[],'gameStations':[]},
                'admin/bootstrap':{'ready':False,'automaticReady':False,'origin':None,'defaults':None,'suggestions':{'agentUser':'USER'},'sshSetup':{'client':'missing','identity':'missing','hostTrust':'missing','reason':'openssh-client-missing'},'pending':[]},
                'admin/deployment/remote':{'ready':False,'version':'1.1.0','sshReady':False,'sshTrusted':[]},
                'admin/storage/defaults':{'root':nasroot,'user':'fixture','serverPasswordAvailable':True},
                'admin/storage/discovery':{'address':'192.168.9.252','candidates':[]},
                'admin/storage/files':{'path':'','entries':[],'truncated':False},
                'admin/assets':{'packages':0,'bytes':0,'quota':1073741824,'ttlHours':24,'scenarios':0,'nasWrites':0,'nasRestores':0,'nasFailures':0},
                'admin/scenarios':[],
                'admin/guest-scenarios':catalog,
                'admin/guest-scenario-catalog':catalog,
                'admin/guest-scenario-drafts':[],
                'admin/guest-scenario-graph-drafts':[],
                'admin/guest-scenario-library':{'keyId':None,'scenarios':[]},
                'admin/guest-graph-library':{'keyId':None,'graphs':[]},
                'admin/releases':{'versions':[],'targets':[]},
                'admin/operations':[{'id':'op','kind':'fixture','status':'completed','stage':'Готово','updated':now,'percent':100}],
                'admin/guest-tickets':[],
                'admin/peripheral-incidents':{'rows':[{'stationId':pcid,'stationName':'LAB-01','evidence':{'at':now,'kind':'pnp-repeated-error','device':'Fixture mouse','errorCode':10,'jobId':None}},{'stationId':pcid,'stationName':'LAB-01','evidence':{'at':now,'kind':'operator-issue','device':None,'errorCode':None,'jobId':'c'*32,'findings':[{'key':'audio-right','state':'attention'}]}}],'total':2,'limit':50,'offset':0,'from':now},
                'admin/incidents':{'rows':[{'stationId':pcid,'stationName':'LAB-01','detail':{'evidence':{'recordId':1,'at':now,'provider':'User32','eventId':1074,'process':'shutdown.exe','jobId':'b'*32},'origin':'telegram','actor':'fixture','jobState':'completed','sessionObservation':{'provider':'smartshell','externalStationId':'42','externalSessionId':'12','firstSeen':now,'lastSeen':now,'relation':'prior'}}},{'stationId':pcid,'stationName':'LAB-01','detail':{'evidence':{'recordId':2,'at':now,'provider':'Microsoft-Windows-Kernel-Power','eventId':41,'bugCheckCode':278}}}],'total':2,'limit':50,'offset':0,'from':now},
                'admin/integrations/smartshell':{'state':'read-ok','at':now,'stations':[{'externalId':'42','displayName':'VIP-01'}],'sessionMonitor':{'mappingState':'configured','state':'read-ok','at':now,'stations':[{'stationId':pcid,'externalStationId':'42','externalSessionId':'12','state':'occupied'}]}},
                'admin/events':[{'id':'event','at':now,'source':'server','code':'Fixture event','jobId':None,'received':now}],
                'admin/telegram':[],
                'admin/accounts':[],
                'admin/accounts/me':{'personal':False},
            }
            def mock(route):
                url = route.request.url.split('?')[0]
                if url.endswith('/api/openapi.json'):
                    return route.fulfill(json={'openapi':'3.0.3','info':{'title':'F5 Fixture','version':'1.1.0'},'paths':{}})
                path = url.split('/api/v1/', 1)[1]
                method = route.request.method
                if path == 'admin/session':
                    if method == 'GET':
                        assert route.request.headers.get('x-f5-session') == 'restore'
                        return route.fulfill(json=session) if state['active'] else route.fulfill(status=204)
                    if method == 'DELETE':
                        assert route.request.headers.get('authorization') == 'Bearer ' + token
                        state['active'] = False
                        return route.fulfill(status=204)
                if path == 'auth/session' and method == 'POST':
                    state['active'] = True
                    return route.fulfill(json=session)
                assert route.request.headers.get('authorization') == 'Bearer ' + token
                if not state['active']: return route.fulfill(status=401)
                if path == 'admin/jobs/batch' and method == 'POST':
                    payload = route.request.post_data_json
                    assert payload['agentIds'] == [pcid] and payload['kind'] in ('inventory','rgb-pc')
                    if payload['kind']=='rgb-pc': assert payload['color']=='#38d6ff'
                    commands.append(payload)
                    return route.fulfill(json=[{'id':pcid,'status':'queued','jobId':'b'*32}])
                if path == 'admin/bootstrap/ssh-identity' and method == 'POST':
                    assert route.request.post_data_json == {'confirm':True}
                    return route.fulfill(status=409,json={'error':'Проверьте права каталога SSH.','code':'trust-permissions'})
                if path == 'admin/storage/default' and method == 'POST':
                    state['saved'] = True
                    return route.fulfill(status=204)
                if path == 'admin/storage' and method == 'GET':
                    return route.fulfill(json=[{'club':'Fixture','root':nasroot,'user':'fixture','updated':now}] if state['saved'] else [])
                if method == 'GET' and path in fixtures:
                    return route.fulfill(json=fixtures[path])
                unexpected.append(method+' '+path)
                return route.fulfill(status=404)
            def websocket(ws):
                sockets.append(ws)
                def receive(data):
                    if not isinstance(data,str): return
                    for frame in data.split('\x1e'):
                        if not frame: continue
                        value=json.loads(frame)
                        if value.get('protocol')=='json':
                            ws.send('{}\x1e')
                        elif value.get('target')=='SubscribeAdmin':
                            assert value['arguments']==[token]
                            ws.send(json.dumps({'type':3,'invocationId':'subscribe','result':True})+'\x1e')
                        elif value.get('type')==6:
                            ws.send('{"type":6}\x1e')
                ws.on_message(receive)
            page.route('**/api/**', mock)
            page.route_web_socket('**/hubs/f5',websocket)
            page.on('dialog',lambda dialog:dialog.accept())
            page.goto(f'http://127.0.0.1:{server.server_port}/react/')
            page.get_by_role('heading', name='Вход в F5 DeviceOps').wait_for()
            page.locator('input[name=login]').fill('fixture')
            page.locator('input[name=secret]').fill('test-only')
            page.get_by_role('button', name='Войти').click()
            page.get_by_role('button',name=re.compile('^LAB-01')).wait_for()
            page.get_by_text('SignalR · в сети',exact=True).wait_for()
            page.get_by_role('button',name=re.compile('^LAB-01')).click()
            page.get_by_role('heading',name='Аппаратное управление питанием').wait_for()
            page.get_by_text('WoL: Не настроен · ATX: Не настроен · Windows: На связи',exact=True).wait_for()
            assert page.get_by_role('button',name='ATX · аппаратный Reset',exact=True).is_disabled()
            page.get_by_role('button',name='Закрыть',exact=True).click()
            assert page.locator('nav a').count() == 19
            assert page.locator('nav a').evaluate_all("nodes=>nodes.every(n=>n.querySelectorAll('svg').length===1 && ['none','normal'].includes(getComputedStyle(n,'::before').content))")
            assert page.locator('nav').evaluate("n=>getComputedStyle(n).scrollbarWidth==='none'")
            page.get_by_role('textbox',name='Поиск ПК',exact=True).first.fill('missing')
            page.get_by_text('Нет компьютеров по текущему фильтру.').wait_for()
            page.get_by_role('textbox',name='Поиск ПК',exact=True).first.fill('')
            page.get_by_role('button',name=re.compile('^LAB-01')).wait_for()
            page.get_by_role('checkbox',name=re.compile('LAB-01')).check()
            page.get_by_role('button',name='Выполнить · 1 ПК').click()
            page.get_by_text('LAB-01 · В очереди',exact=True).wait_for()
            assert len(commands)==1
            page.get_by_role('button',name='Подсветка',exact=True).click()
            page.get_by_role('button',name='Подсветка ПК',exact=True).click()
            page.get_by_role('button',name='Цвет #38D6FF',exact=True).click()
            assert page.get_by_role('textbox',name='HEX цвета').input_value()=='#38D6FF'
            page.get_by_role('button',name='Выполнить · 1 ПК').click()
            page.get_by_text('LAB-01 · В очереди',exact=True).wait_for()
            assert len(commands)==2 and commands[-1]['color']=='#38d6ff'
            page.screenshot(path=str(root/'react-preview.png'),full_page=True)
            page.get_by_role('link',name='Центр операций').click()
            page.get_by_text('Завершено',exact=True).last.wait_for()
            page.get_by_role('link',name='Журнал событий').click()
            page.get_by_text('Fixture event',exact=True).wait_for()
            page.get_by_role('link',name='Хранилище').click()
            page.get_by_text('Найден локальный IP: 192.168.9.252. TCP 445 доступен.').wait_for()
            page.get_by_role('button',name='Использовать серверный пароль').click()
            page.get_by_role('heading',name='Файлы NAS').wait_for()
            page.reload()
            page.get_by_role('button',name='Выйти').wait_for()
            page.get_by_role('link',name='Инциденты',exact=True).click()
            page.get_by_text('shutdown.exe',exact=False).wait_for()
            page.get_by_text('BugCheck: 0x00000116',exact=True).wait_for()
            page.get_by_text('Код PnP: 10',exact=True).wait_for()
            page.get_by_text('Правый аудиоканал · Требуется проверка',exact=True).wait_for()
            page.get_by_text('SmartShell · 12',exact=True).wait_for()
            page.get_by_text('fixture',exact=True).wait_for()
            page.get_by_role('link',name='Интеграции',exact=True).click()
            page.get_by_role('button',name='Проверить подключение').click()
            page.get_by_text('VIP-01',exact=True).first.wait_for()
            page.get_by_text('Активная сессия · 12',exact=True).wait_for()
            page.get_by_role('link',name='Мониторинг',exact=True).click()
            page.get_by_text('F5-M-001 · Мышь · Test mouse',exact=True).wait_for()
            page.get_by_role('button',name='Открыть паспорт',exact=True).click()
            page.get_by_text('ЛКМ · поколение 1',exact=True).wait_for()
            page.get_by_text('60.0% от указанного номинала',exact=False).wait_for()
            page.get_by_text('История обслуживания (1)',exact=True).wait_for()
            page.get_by_text('Мышь · PnP fixture mouse',exact=True).wait_for()
            page.get_by_text('Mute включён · 40%',exact=True).wait_for()
            # Visit all authenticated routes without requiring real hardware.
            for link in ['Мониторинг','Локальная сеть','Правила сайтов','Трафик','Аналитика','Развёртывание','Пакеты и сценарии','Студия сценариев','Обновления F5','Обращения гостей','Telegram','Администраторы','Документация API']:
                page.get_by_role('navigation',name='Основные разделы').get_by_role('link',name=link,exact=True).click()
                page.get_by_role('heading',level=1,name=link,exact=True).wait_for()
                page.wait_for_timeout(350)
                assert not errors, errors
            page.get_by_role('navigation',name='Основные разделы').get_by_role('link',name='Развёртывание',exact=True).click()
            page.get_by_role('button',name=re.compile('Первое подключение')).click()
            page.get_by_role('heading',name='Первое подключение через Updater').wait_for()
            page.get_by_role('button',name='Скачать Updater клуба').wait_for()
            assert page.get_by_role('button',name='Скачать Updater клуба').is_disabled()
            assert page.get_by_role('button',name='Подготовить SSH-ключ').count()==0
            assert page.get_by_label('Код с экрана Updater').count()==0
            page.get_by_role('button',name=re.compile('Удалённая установка')).click()
            page.get_by_role('heading',name='Найдите компьютер',exact=True).wait_for()
            page.get_by_role('navigation',name='Основные разделы').get_by_role('link',name='Студия сценариев',exact=True).click()
            page.get_by_role('button',name='+ Действие',exact=True).click()
            node=page.get_by_role('button',name='Действие 1, вход',exact=True)
            node.wait_for()
            before=node.get_attribute('transform')
            node.focus()
            node.press('ArrowRight')
            assert node.get_attribute('transform')!=before
            page.get_by_role('button',name='+ Завершение',exact=True).click()
            page.get_by_role('button',name='Завершение 2',exact=True).wait_for()
            page.get_by_role('button',name='+ Условие',exact=True).click()
            page.get_by_role('button',name='Условие 3',exact=True).wait_for()
            entry=page.get_by_role('combobox',name='Входной узел',exact=True)
            entry.locator('option').nth(2).wait_for(state='attached')
            values=entry.locator('option').evaluate_all("nodes=>nodes.map(n=>n.value).filter(Boolean)")
            assert len(values)==2 and all(v.startswith('node-') for v in values), values
            entry.select_option(values[1])
            page.get_by_role('button',name='Условие 3, вход',exact=True).wait_for()
            page.get_by_role('button',name='Линейный редактор',exact=True).click()
            page.get_by_role('button',name='Граф',exact=True).click()
            page.get_by_role('button',name='Условие 3, вход',exact=True).wait_for()
            assert entry.input_value()==values[1]
            page.screenshot(path=str(root/'react-studio.png'),full_page=True)

            page.set_viewport_size({'width':390,'height':844})
            page.get_by_role('button',name='Разделы').click()
            page.get_by_role('link',name='Рабочие станции',exact=True).click()
            page.get_by_role('button',name=re.compile('^LAB-01')).wait_for()
            assert page.locator('nav').is_hidden()
            assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2')
            page.get_by_role('button',name='Выйти').click()
            page.get_by_role('heading',name='Вход в F5 DeviceOps').wait_for()
            assert not state['active']
            assert sockets and not unexpected, unexpected
            assert not errors, errors
            browser.close()
    finally:
        server.shutdown()
        server.server_close()
print('PASS: React RC5 hashed assets, CSP, session, SignalR, 19 routes, incident and SmartShell fixtures, batch request, NAS discovery, mobile and logout')
