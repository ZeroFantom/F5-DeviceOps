"""Offline Chromium: real navigation, mock API; no club network or credentials."""
from pathlib import Path
from http.server import ThreadingHTTPServer, SimpleHTTPRequestHandler
from functools import partial
from threading import Thread
from playwright.sync_api import sync_playwright
import json, tempfile, os
from datetime import datetime,timezone,timedelta

root=Path(__file__).resolve().parents[1]/'src/F5.Server/wwwroot'
spec=json.loads((root/'openapi.json').read_text(encoding='utf-8'))
class Quiet(SimpleHTTPRequestHandler):
    def log_message(self, *args): pass
    def end_headers(self):
        self.send_header('Content-Security-Policy', "default-src 'self'; style-src 'self'; script-src 'self'; connect-src 'self' ws: wss:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'")
        super().end_headers()
server=ThreadingHTTPServer(('127.0.0.1',0),partial(Quiet,directory=str(root)))
thread=Thread(target=server.serve_forever,daemon=True);thread.start()
url=f'http://127.0.0.1:{server.server_port}'
try:
    with sync_playwright() as p:
        browser=p.chromium.launch(headless=True)
        page=browser.new_page(viewport={'width':1440,'height':900})
        errors=[]
        csp_errors=[]
        page.expose_function('reportCsp',lambda message:csp_errors.append(message))
        page.add_init_script("document.addEventListener('securitypolicyviolation',e=>window.reportCsp(e.violatedDirective+' '+e.blockedURI))")
        screenshot_dir=os.environ.get('F5_SCREENSHOT_DIR')
        def capture(name):
            if screenshot_dir:
                target=Path(screenshot_dir)
                target.mkdir(parents=True,exist_ok=True)
                old_scroll=page.evaluate('window.scrollY')
                page.evaluate('window.scrollTo(0,0)')
                page.screenshot(path=str(target/(name+'.png')),full_page=True,animations='disabled')
                page.evaluate('(y)=>window.scrollTo(0,y)',old_scroll)
        page.on('pageerror',lambda e:errors.append(str(e)))
        # Playwright's wait_for_function uses eval in the page world, which production CSP forbids.
        # Direct CDP evaluation of fixed test expressions avoids that helper without changing CSP.
        def wait_for_condition(expression, timeout_ms=10000):
            for _ in range(timeout_ms // 100):
                if page.evaluate(expression): return
                page.wait_for_timeout(100)
            raise AssertionError('Condition not met: '+expression)
        page.route('**/realtime.js',lambda r:r.fulfill(body='',content_type='application/javascript'))
        page.route('**/guest-support.js',lambda r:r.fulfill(body='',content_type='application/javascript'))
        data={'agents':[],'assets':{'packages':0,'bytes':0,'quota':0,'ttlHours':6,'scenarios':0},'scenarios':[],'storage':[],
              'releases':{'versions':[],'targets':[]},'desktop/layouts':{'profiles':[],'tasks':[]},'bootstrap':{'ready':False,'pending':[],'sshSetup':{'client':'missing','identity':'missing','hostTrust':'missing'}},
              'network-setup':{'interfaces':[{'name':'Ethernet','address':'192.168.10.2'}],'listeners':['http://127.0.0.1:5275'],'advertisedOrigin':None,'requestHttps':False,'loopback':True},'deployment/remote':{'ready':False},'lan':{'hosts':[],'approvals':[],'networks':[],'state':'mock'},'events':[],'diagnostics/stations':[{'id':'b'*32,'stationId':'a'*32,'component':'service','at':'2026-12-08T12:00:00Z','receivedAt':'2026-12-08T12:00:00Z','severity':'warning','code':'ipc-timeout','jobId':None,'recommendation':'Проверьте связь службы'}],'diagnostics/errors':{'entries':[{'at':'2026-12-08T12:00:00Z','severity':'error','code':'API_UNHANDLED','component':'server','context':'GET /api/test','errorId':'a'*32,'recommendation':'Проверьте журнал'}],'retentionDays':7,'maxEntries':5000,'droppedSinceStart':0},'accounts':[{'id':'d'*32,'login':'operator','name':'Администратор смены','role':'admin','enabled':True}],'accounts/me':{'personal':False},'guest-tickets':[{'agentId':'a'*32,'name':'LAB-01','ticket':{'id':'c'*32,'category':'audio','status':'new','created':'2026-12-08T12:00:00Z','updated':'2026-12-08T12:00:00Z'}}],'operations':[{'id':'a'*32,'kind':'remote-deployment','stage':'Сервер перезапущен','percent':45,'status':'unknown','updated':'2026-12-08T12:00:00Z'},{'id':'b'*32,'kind':'storage-upload','stage':'Завершено','percent':100,'status':'completed','updated':'2026-12-08T12:01:00Z'}],
              'server-club':{'name':None,'conflict':False,'existingClubs':[]},'analytics':{'days':7,'from':'2026-01-01T00:00:00Z','stations':0,'games':[],'applications':[],'traffic':[],'activity':[],'gameStations':[]},'network-traffic':[],'website-rules':{'revision':0,'categories':[{'id':'casino','name':'Казино','domains':['example.com'],'enabled':False,'agentIds':[]}]},'website-rules/status':[],'station-groups':{'revision':0,'groups':[]},'telegram':[{'id':'one','club':'Test','username':'test_bot','baseUrl':'https://example.org','employees':[]}]}
        session={'active':False}
        local_storage={'club':'Test','root':'Клуб / Локальная папка','user':'','local':True}
        data.update({'storage':[local_storage],
                     'storage/defaults':{'root':r'\\fixture\files','user':'fixture','serverPasswordAvailable':True},
                     'storage/files':{'entries':[{'name':'club.txt','directory':False,'bytes':32,'modified':'2026-01-01T00:00:00Z'}],'truncated':False}})
        storage_calls=[]
        def api(route):
            path=route.request.url.split('?')[0]
            if path.endswith('/api/openapi.json'): return route.fulfill(json=spec)
            k=path.split('/api/v1/admin/',1)[-1]
            auth=route.request.headers.get('authorization')
            if k=='session':
                method=route.request.method
                if method=='POST' and auth=='Bearer demo':session['active']=True
                elif method=='DELETE' and auth=='Bearer f5-session:demo':session['active']=False;return route.fulfill(status=204)
                elif method=='GET' and not session['active']:return route.fulfill(status=204)
                elif method!='GET':return route.fulfill(status=401)
                return route.fulfill(json={'token':'f5-session:demo','expiresAt':(datetime.now(timezone.utc)+timedelta(minutes=30)).isoformat()})
            if auth!='Bearer f5-session:demo' or not session['active']:return route.fulfill(status=401)
            if k.startswith('storage'):storage_calls.append((k,route.request.method))
            if k=='storage/default' and route.request.method=='POST':
                data['storage']=[{'club':'Test','root':r'\\fixture\files','user':'fixture','local':False}]
                return route.fulfill(status=204)
            if k=='storage' and route.request.method=='DELETE':
                data['storage']=[local_storage]
                return route.fulfill(status=204)
            if k=='server-club' and route.request.method=='POST':
                body=route.request.post_data_json
                data[k]={'name':body['name'],'conflict':False,'existingClubs':[]}
                return route.fulfill(json=data[k])
            if k=='website-rules' and route.request.method=='POST':
                body=route.request.post_data_json
                if body['revision']!=data[k]['revision']:return route.fulfill(status=409,json={'error':'revision'})
                data[k]={'revision':body['revision']+1,'categories':body['categories']}
                return route.fulfill(json=data[k])
            if k=='station-groups' and route.request.method=='POST':
                body=route.request.post_data_json
                if body['revision']!=data[k]['revision']:return route.fulfill(status=409,json={'error':'revision'})
                data[k]={'revision':body['revision']+1,'groups':body['groups']}
                return route.fulfill(json=data[k])
            if k=='guest-scenario-catalog':
                return route.fulfill(json={'revision':1,'maxSteps':4,'aiEnabled':True,'dialogs':[{'id':'sound','name':'Окно звука','tabs':['Запись','Воспроизведение'],'buttons':['Свойства']}]})
            if k=='guest-scenario-graph-drafts':
                graphs=data.setdefault('graphDrafts',{})
                if route.request.method=='GET':
                    return route.fulfill(json=list(graphs.values()))
                body=route.request.post_data_json
                old=graphs.get(body['key'])
                if old and body['revision']!=old['revision']:
                    return route.fulfill(status=409,json={'error':'Конфликт ревизии'})
                row={**body,'revision':(old['revision'] if old else 0)+1,'name':body.get('name') or 'Звук · граф','description':body.get('description') or 'Автоматическое описание','autoName':not body.get('name'),'autoDescription':not body.get('description'),'createdAt':now,'updatedAt':now}
                graphs[body['key']]=row
                return route.fulfill(json=row)
            if k=='guest-scenario-graph/validate':
                data['lastGraph']=route.request.post_data_json
                return route.fulfill(json={'valid':True,'longestActions':1,'longestTimeoutMs':5000})
            if k=='guest-scenario-graph/simulate':
                body=route.request.post_data_json
                obs=body['observations']
                if not obs:
                    return route.fulfill(json={'state':'awaiting-observation','waitingFor':body['graph']['entry'],'trace':[],'actionCount':0,'timeoutBudgetMs':0})
                return route.fulfill(json={'state':'success','waitingFor':None,'trace':[{'nodeId':obs[0]['nodeId'],'outcome':obs[0]['outcome']}],'actionCount':1,'timeoutBudgetMs':5000})
            if k=='guest-scenario-drafts':
                drafts=data.setdefault('editableDrafts',{})
                if route.request.method=='GET':
                    return route.fulfill(json=list(drafts.values()))
                body=route.request.post_data_json
                old=drafts.get(body['key'])
                if old and body['revision']!=old['revision']:
                    return route.fulfill(status=409,json={'error':'Конфликт ревизии'})
                row={**body,'revision':(old['revision'] if old else 0)+1,'scenarioId':body.get('scenarioId') or 'draft-'+body['key'],'name':body.get('name') or 'Звук · '+(body['steps'][0]['name'] if body['steps'] else 'новый сценарий'),'description':body.get('description') or 'Автоматическое описание','autoName':not body.get('name'),'autoDescription':not body.get('description'),'createdAt':now,'updatedAt':now}
                drafts[body['key']]=row
                return route.fulfill(json=row)
            if k=='guest-scenario-suggest' and route.request.method=='POST':
                assert route.request.post_data_json['dialog']=='sound'
                return route.fulfill(json={'steps':[{'kind':'tab','name':'Запись'}]})
            if k=='guest-scenario-draft' and route.request.method=='POST':
                body=route.request.post_data_json
                data['lastDraft']=body
                return route.fulfill(json={'schema':1,'id':body['id'],'name':body['name'],'dialog':body['dialog'],'issuedAt':'2026-12-08T00:00:00Z','expiresAt':'2026-12-15T00:00:00Z','steps':body['steps']})
            if k=='guest-scenario-library' and route.request.method=='GET':
                return route.fulfill(json=data['guest-scenario-library'])
            if k=='guest-scenario-library' and route.request.method=='POST':
                body=route.request.post_data_json
                data[k]['scenarios'].append({'scenario':body['scenario'],'keyId':body['keyId'],'agentIds':[],'revoked':False,'verified':True})
                return route.fulfill(status=204)
            if k.startswith('guest-scenario-library/') and route.request.method=='POST':
                _,sid,action=k.split('/')
                item=next(x for x in data['guest-scenario-library']['scenarios'] if x['scenario']['id']==sid)
                body=route.request.post_data_json
                if action=='assign':
                    assert body['expected']==item['agentIds']
                    item['agentIds']=body['agentIds']
                elif action=='revoke':
                    item.update(revoked=True,verified=False,agentIds=[])
                return route.fulfill(status=204)
            if k=='jobs/batch' and route.request.method=='POST':
                body=route.request.post_data_json
                data['lastBatch']=body
                return route.fulfill(json=[{'id':i,'status':'queued'} for i in body['agentIds']])
            if k in data:return route.fulfill(json=data[k])
            return route.fulfill(status=404)
        page.route('**/api/**',api)
        page.goto(url)
        assert page.locator('#login').is_visible()
        assert page.locator('#logout').is_hidden()
        page.locator('#adminKey').fill('demo');page.locator('#connect').click()
        page.locator('#serverClubSetup').wait_for()
        choices=page.locator('#serverClubNameChoice')
        assert choices.locator('optgroup[label="Официальный каталог F5"] option').count()==9
        choices.select_option('F5 Медведково')
        assert page.locator('#serverClubName').input_value()=='F5 Медведково'
        choices.select_option(label='Другой клуб…')
        page.locator('#serverClubName').fill('Test')
        page.once('dialog',lambda d:d.accept())
        page.locator('#serverClubSave').click()
        page.locator('#stationPanel').wait_for()
        page.reload();page.locator('#stationPanel').wait_for()
        assert page.locator('#adminKey').is_hidden()
        assert page.locator('#fleetConnectionChart svg').count()==1
        page.evaluate("""()=>{const r=document.getElementById('rows');for(let i=0;i<32;i++){const tr=document.createElement('tr');for(let j=0;j<9;j++){const td=document.createElement('td');td.textContent='item '+i;tr.append(td)}r.append(tr)}}""")
        wait_for_condition("document.querySelectorAll('#rows tr:not(.page-off)').length===25")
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
        page.locator('#add').click()
        page.locator('#deploymentPanel').wait_for()
        assert page.locator('#enroll').count()==0
        assert page.locator('#deployEnroll').count()==0
        page.locator('#navFleet').click()
        page.locator('#stationPanel').wait_for()

        screens={'navFleet':'stationPanel','navHardware':'hardwarePanel','navNetwork':'lanPanel','navWebRules':'webRulesPanel','navTraffic':'trafficPanel','navAnalytics':'analyticsPanel','navDeployment':'deploymentPanel','navStorage':'storagePanel','navJobs':'assetsPanel','navReleases':'releasePanel','navOperations':'operationsPanel','navTickets':'ticketsPanel','navStaff':'staffPanel','navEvents':'eventsPanel','navTelegram':'telegramPanel','navApi':'apiPage'}
        assert page.locator('#mainNav button').count()==len(screens)
        assert page.locator('#mainNav').evaluate("el=>getComputedStyle(el).scrollbarWidth==='none' && getComputedStyle(el).overflowY==='auto'")
        assert page.locator('#guestAiStatus').evaluate("el=>getComputedStyle(el).whiteSpace==='pre-line' && !el.hasAttribute('style')")
        assert page.locator('#mainNav button').evaluate_all("(nodes) => nodes.every(n => n.querySelectorAll('svg').length === 1 && getComputedStyle(n,'::before').content === 'none' && getComputedStyle(n,'::after').content === 'none' && n.getBoundingClientRect().height <= 40)")
        for nav,screen in screens.items():
            page.locator('#'+nav).click()
            page.locator('#'+screen).wait_for()
            for other in screens.values():
                if other!=screen: assert page.locator('#'+other).is_hidden(),(screen,other)
            assert page.locator('#'+nav).get_attribute('aria-current')=='page'
        page.locator('#navStorage').click()
        page.locator('#storageRows').get_by_text('club.txt',exact=False).wait_for()
        assert page.locator('#storageUser').is_hidden() and page.locator('#storageForget').is_hidden()
        assert page.locator('#storageRoot').inner_text()==local_storage['root']
        assert ('storage/defaults','GET') not in storage_calls
        page.locator('#storageConfigure').click()
        page.locator('#storageUseDefault').wait_for()
        assert page.locator('#storageEditRoot').input_value()==data['storage/defaults']['root']
        assert ('storage/discovery','GET') not in storage_calls
        page.locator('#storageUseDefault').click()
        page.locator('#storageForget').wait_for()
        assert page.locator('#storageUser').inner_text()=='fixture'
        page.once('dialog',lambda dialog:dialog.dismiss())
        page.locator('#storageForget').click()
        assert ('storage','DELETE') not in storage_calls
        page.once('dialog',lambda dialog:dialog.accept())
        page.locator('#storageForget').click()
        page.locator('#storageRoot').get_by_text(local_storage['root'],exact=True).wait_for()
        assert storage_calls.count(('storage','DELETE'))==1
        assert page.locator('#storageForget').is_hidden()
        page.locator('#navEvents').click()
        page.locator('#stationDiagnosticRows').get_by_text('ipc-timeout',exact=True).wait_for()
        assert page.locator('#stationRecommendationsPanel').is_visible()
        assert page.locator('#recommendationNotice').inner_text()=='Выберите ПК'
        page.locator('#stationDiagnosticComponent').select_option('service')
        page.locator('#stationDiagnosticRows').get_by_text('Проверьте связь службы',exact=True).wait_for()
        page.locator('#navOperations').click()
        page.locator('#operationRows').get_by_text('Исход неизвестен',exact=True).wait_for()
        assert page.locator('#operationRows tr').count()==2
        capture('operations-desktop')
        page.locator('#navAnalytics').click();page.locator('#analyticsPanel').wait_for()
        page.locator('#analyticsGames').get_by_text('Нет измерений',exact=True).wait_for()
        data['analytics']['games']=[{'name':f'Game {i:02}','activeSeconds':i*60,'runningSeconds':i*120,'observedStarts':i,'stations':1} for i in range(1,33)]
        page.locator('#analyticsDays').select_option('30')
        wait_for_condition("document.querySelectorAll('#analyticsGames .analytics-rank').length===32")
        assert page.locator('#analyticsGames .analytics-rank:not(.page-off)').count()==10
        rank_tools=page.locator('#analyticsGames').locator('xpath=following-sibling::div[contains(@class,"list-tools")][1]')
        rank_tools.get_by_role('button',name='Далее').click()
        assert 'Game 22' in page.locator('#analyticsGames .analytics-rank:not(.page-off)').first.inner_text()
        page.locator('#analyticsGames-sort').select_option('metric:1')
        assert 'Game 01' in page.locator('#analyticsGames .analytics-rank:not(.page-off)').first.inner_text()
        page.locator('#analyticsGames-filter').fill('Game 32')
        assert page.locator('#analyticsGames .analytics-rank:not(.page-off)').count()==1
        assert 'Game 32' in page.locator('#analyticsGames .analytics-rank:not(.page-off)').first.inner_text()
        page.locator('#analyticsGames-filter').fill('no match')
        assert page.locator('#analyticsGames .analytics-rank:not(.page-off)').count()==0
        assert 'Нет совпадений' in rank_tools.inner_text()
        page.locator('[data-list="analyticsGames"]').get_by_role('button',name='Сбросить').click()
        assert page.locator('#analyticsGames .analytics-rank:not(.page-off)').count()==10
        assert page.locator('#analyticsGames .rank-index').first.count()==1
        assert page.locator('#analyticsGame').is_disabled()
        assert page.locator('#analyticsGame').inner_text()=='Нет игр'
        capture('analytics-desktop')
        page.locator('#navTraffic').click();page.locator('#trafficPanel').wait_for()
        wait_for_condition("document.getElementById('trafficCount').textContent==='0 / 0'")
        page.locator('#navWebRules').click()
        page.locator('#webRulesList').get_by_text('Казино',exact=True).wait_for()
        page.locator('#webRulesNew').click();page.locator('#webRulesDialog').wait_for();page.locator('#webRulesCancel').click()
        page.locator('#navDeployment').click()
        page.locator('#setupCheck').click()
        page.locator('#setupInterface option').filter(has_text='192.168.10.2').wait_for(state='attached')
        assert page.locator('#setupManual').count()==0
        assert page.locator('#deployMachines').count()==0
        page.locator('#setupAuto').click()
        assert page.locator('#bootstrapDownload').is_visible()
        assert page.locator('#bootstrapAgentUser').evaluate('(e)=>document.activeElement===e')
        page.locator('#navTelegram').click()
        page.locator('#tgList').get_by_text('@test_bot',exact=True).wait_for()
        assert page.locator('#tgList .tg-connection-title').count()==1
        assert page.locator('#tgClub').get_attribute('readonly') is not None
        # Three stations in one club; group only the first two.
        from datetime import datetime,timezone
        now=datetime.now(timezone.utc).isoformat()
        # Real filtered fleet (not injected table rows): all pages must remain selectable.
        data['agents']=[{'id':f'{i:032x}','name':f'PC-{i:02d}','club':'Test','lastSeen':now,'snapshot':None,'jobs':[],'online':i%2==0,'serviceOnline':i%2==0} for i in range(1,33)]
        page.locator('#navFleet').click()
        page.locator('#refresh').click()
        wait_for_condition("document.getElementById('total').textContent==='32'")
        page.locator('#stationStatus').select_option('offline')
        page.locator('#healthSort').select_option('name-desc')
        wait_for_condition("document.querySelectorAll('#rows tr:not(.page-off)').length===16")
        assert 'PC-31' in page.locator('#rows tr:not(.page-off)').first.inner_text()
        page.locator('#selectVisible').click()
        assert page.locator('#picked').inner_text()=='16 ПК'
        page.locator('#clearSelection').click()
        page.locator('#stationStatus').select_option('')
        page.locator('#healthSort').select_option('name')
        wait_for_condition("document.querySelectorAll('#rows tr:not(.page-off)').length===25")
        page.locator('#selectVisible').click()
        assert page.locator('#picked').inner_text()=='32 ПК'
        page.locator('#clearSelection').click()
        # Cards previously created 20 implicit rows per cell (CSS row span), making the page 12k+ pixels tall.
        page.locator('#rows tr:not(.page-off)').first.wait_for(state='visible')
        assert page.locator('#rows tr:not(.page-off)').first.bounding_box()['height'] < 500
        capture('stations-desktop')
        data['agents']=[{'id':f'{i:032x}','name':f'PC-{i:02d}','club':'Test','lastSeen':now,'snapshot':None,'jobs':[],'online':False,'serviceOnline':False} for i in range(1,4)]
        page.locator('#navFleet').click()
        page.locator('#refresh').click()
        wait_for_condition("document.getElementById('total').textContent==='3'")
        data['guest-scenario-library']={'keyId':'a'*64,'scenarios':[],'limit':100}
        page.locator('#rows tr').first.locator('button').first.click()
        page.locator('#guestScenarioPanel > summary').click()
        page.locator('[data-open-studio]').first.click()
        page.locator('#scenarioStudio').wait_for()
        page.locator('#studioPalette [data-name="Запись"]').wait_for()
        page.locator('#studioAiGoal').fill('Открыть вкладку записи')
        page.locator('#studioAiSuggest').click()
        page.locator('#studioNodes button').first.wait_for()
        assert 'Запись' in page.locator('#studioNodes button').first.inner_text()
        assert page.locator('#studioExport').is_disabled()
        page.locator('#studioProperties').get_by_role('button',name='Удалить').click()
        page.locator('#studioId').fill('visual-sound')
        page.locator('#studioName').fill('Визуальная проверка')
        page.locator('#studioPalette [data-name="Запись"]').click()
        page.locator('#studioPalette [data-name="Воспроизведение"]').click()
        assert page.locator('#studioNodes button').count()==2
        assert page.locator('#studioPaths path').count()==4
        assert all(' C ' in x for x in page.locator('#studioPaths path').evaluate_all("(nodes)=>nodes.map(n=>n.getAttribute('d'))"))
        page.locator('#studioFit').click()
        first=page.locator('#studioNodes button').first
        second=page.locator('#studioNodes button').nth(1)
        a,b=first.bounding_box(),second.bounding_box()
        page.mouse.move(a['x']+a['width']/2,a['y']+a['height']/2)
        page.mouse.down()
        page.mouse.move(b['x']+b['width']/2,b['y']+b['height']/2,steps=12)
        page.mouse.up()
        assert page.locator('#studioNodes button').first.inner_text().find('Воспроизведение')>=0
        page.locator('#studioPalette [data-name="Свойства"]').click()
        assert page.locator('#studioProperties').get_by_role('button',name='↑ Выше').is_disabled()
        page.locator('#studioValidate').click()
        page.locator('#studioPreview').evaluate("(el)=>el.parentElement.open=true")
        page.locator('#studioPreview').get_by_text('visual-sound',exact=False).wait_for()
        assert [x['name'] for x in data['lastDraft']['steps']]==['Воспроизведение','Запись','Свойства']
        with page.expect_download() as downloaded:
            page.locator('#studioExport').click()
        assert downloaded.value.suggested_filename=='visual-sound.draft.json'
        page.locator('#studioName').fill('Изменено')
        assert page.locator('#studioExport').is_disabled()
        page.locator('#studioDescription').fill('Описание для переиспользования')
        page.locator('#studioPersist').click()
        wait_for_condition("document.getElementById('studioSaveState').dataset.state==='ok'")
        assert any(x['name']=='Изменено' and x['description']=='Описание для переиспользования' for x in data['editableDrafts'].values())
        stored=next(x for x in data['editableDrafts'].values() if x['name']=='Изменено')
        page.locator('#studioNew').click()
        page.locator('#studioNodes button').first.wait_for(state='detached')
        page.locator('#studioDraftLibrary > summary').click()
        page.locator('#studioSaved').select_option(stored['key'])
        page.locator('#studioOpenSaved').click()
        wait_for_condition("document.getElementById('studioName').value==='Изменено'")
        assert page.locator('#studioDescription').input_value()=='Описание для переиспользования'
        assert page.locator('#studioNodes button').count()==3
        page.locator('#studioDraftLibrary > summary').click()
        capture('scenario-studio-desktop')
        page.locator('#openGraphStudio').click()
        page.locator('#graphStudio').wait_for()
        page.locator('#graphPalette [data-kind=action]').click()
        page.locator('#graphPalette [data-kind=end]').click()
        action=page.locator('#graphNodes [data-kind=action]')
        end=page.locator('#graphNodes [data-kind=end]')
        for port in ['next','onFailure','onTimeout']:
            action.locator('[data-port="'+port+'"]').click()
            end.locator('.graph-in').click()
        assert page.locator('#graphPaths path').count()==3
        page.locator('#graphName').fill('Граф проверки')
        page.locator('#graphPersist').click()
        wait_for_condition("document.getElementById('graphSaveState').dataset.state==='ok'")
        row=next(x for x in data['graphDrafts'].values() if x['name']=='Граф проверки')
        assert len(row['positions'])==2
        page.locator('#graphNew').click()
        page.locator('#graphNodes .graph-card').first.wait_for(state='detached')
        page.locator('#graphSaved').select_option(row['key'])
        page.locator('#graphOpenSaved').click()
        wait_for_condition("document.getElementById('graphName').value==='Граф проверки'")
        assert page.locator('#graphPaths path').count()==3
        page.locator('#graphValidate').click()
        page.locator('#graphSimStart').wait_for()
        page.locator('#graphSimStart').click()
        page.locator('#graphSimulation').get_by_role('button',name='Успех').click()
        page.locator('#graphSimulation').get_by_text('Симуляция: успех').wait_for()
        capture('scenario-graph-desktop')
        page.locator('#graphClose').click()
        page.locator('#graphStudio').wait_for(state='hidden')
        page.locator('#studioClose').click()
        page.locator('#scenarioStudio').wait_for(state='hidden')
        page.locator('#guestScenarioRefresh').click()
        page.locator('#guestScenarioRows').get_by_text('Библиотека пока пуста.').wait_for()
        page.locator('#guestDraftPanel > summary').click()
        page.locator('#guestDraftLoad').click()
        page.locator('#guestDraftDialog').locator('option').first.wait_for(state='attached')
        page.locator('#guestDraftId').fill('sound-draft')
        page.locator('#guestDraftName').fill('Проверка записи')
        page.locator('#guestDraftStep').select_option(label='Вкладка: Запись')
        page.locator('#guestDraftAdd').click()
        page.locator('#guestDraftStep').select_option(label='Кнопка: Свойства')
        page.locator('#guestDraftAdd').click()
        assert page.locator('#guestDraftAdd').is_disabled()
        assert page.locator('#guestDraftSteps li').last.get_by_role('button',name='Вверх').is_disabled()
        page.locator('#guestDraftValidate').click()
        page.locator('#guestDraftPreview').get_by_text('sound-draft',exact=False).wait_for()
        assert data['lastDraft']['steps']==[{'kind':'tab','name':'Запись'},{'kind':'button','name':'Свойства'}]
        assert page.locator('#guestDraftDownload').is_enabled()
        page.locator('#guestDraftName').fill('Другое название')
        assert page.locator('#guestDraftDownload').is_disabled()
        page.locator('#guestDraftPanel > summary').click()
        envelope={'scenario':{'id':'test-sound','name':'Звук тест','dialog':'sound','expiresAt':now,'steps':[{'kind':'tab','name':'Запись'}]},'keyId':'a'*64,'signature':'fixture'}
        page.locator('#guestScenarioFile').set_input_files({'name':'test.json','mimeType':'application/json','buffer':json.dumps(envelope).encode()})
        page.once('dialog',lambda d:d.accept());page.locator('#guestScenarioPublish').click()
        page.locator('#guestScenarioRows').get_by_text('Звук тест',exact=True).wait_for()
        page.once('dialog',lambda d:d.accept());page.locator('#guestScenarioRows').get_by_role('button',name='Назначить выбранным ПК').click()
        wait_for_condition("document.getElementById('guestScenarioRows').textContent.includes('Назначено: PC-')")
        assert len(data['guest-scenario-library']['scenarios'][0]['agentIds'])==1
        page.once('dialog',lambda d:d.accept());page.locator('#guestScenarioRows').get_by_role('button',name='Отозвать навсегда').click()
        page.locator('#guestScenarioRows').get_by_text('Отозван',exact=False).wait_for()
        page.locator('#guestScenarioPanel > summary').click()
        page.locator('#groupCreate').click()
        page.locator('#groupNameChoice').select_option('VIP')
        assert page.locator('#groupName').input_value()=='VIP'
        assert page.locator('#groupClub').is_hidden()
        page.locator('#groupMemberSearch').fill('PC-0')
        page.locator('#groupMemberAll').click()
        page.locator('#groupMembers label').filter(has_text='PC-03').locator('input').uncheck()
        assert page.locator('#groupMemberCount').inner_text()=='Выбрано: 2 / 100'
        page.locator('#groupTariffZone').select_option('elite')
        page.locator('#groupSave').click()
        page.locator('#groupDialog').wait_for(state='hidden')
        page.locator('#groupList').get_by_text('VIP',exact=True).wait_for()
        assert len(data['station-groups']['groups'][0]['agentIds'])==2
        assert data['station-groups']['groups'][0]['tariffZone']=='elite'
        page.locator('#navWebRules').click();page.locator('#webRulesList').get_by_text('Казино',exact=True).wait_for()
        page.locator('#webRulesNew').click();page.locator('#webRulesName').fill('Учебный список');page.locator('#webRulesDomains').fill('example.org\nexample.net');page.locator('#webRulesEnabled').check()
        page.locator('#webRulesGroup').select_option(label='VIP');page.locator('#webRulesAddGroup').click()
        assert page.locator('#webRulesCount').inner_text()=='Выбрано: 2 ПК'
        page.locator('#webRulesRange').fill('3');page.locator('#webRulesAddRange').click();assert page.locator('#webRulesCount').inner_text()=='Выбрано: 3 ПК'
        page.locator('#webRulesRemoveGroup').click();assert page.locator('#webRulesCount').inner_text()=='Выбрано: 1 ПК'
        page.locator('#webRulesRange').fill('3');page.locator('#webRulesRemoveRange').click();assert page.locator('#webRulesCount').inner_text()=='Выбрано: 0 ПК'
        page.locator('#webRulesGroup').select_option(label='VIP');page.locator('#webRulesAddGroup').click()
        page.once('dialog',lambda d:d.accept());page.locator('#webRulesSave').click();page.locator('#webRulesDialog').wait_for(state='hidden')
        rule=next(x for x in data['website-rules']['categories'] if x['name']=='Учебный список');assert rule['agentIds']==[f'{i:032x}' for i in (1,2)] and rule['enabled']
        page.locator('#webRulesList-filter').fill('example.net')
        assert page.locator('#webRulesList .item:not(.page-off)').count()==1
        capture('website-rules-desktop')
        page.locator('#webRulesList-filter').fill('')
        entry=page.locator('#webRulesList .item').filter(has_text='Учебный список')
        page.once('dialog',lambda d:d.accept());entry.get_by_role('button',name='Выключить',exact=True).click();entry.get_by_role('button',name='Включить',exact=True).wait_for()
        assert not next(x for x in data['website-rules']['categories'] if x['name']=='Учебный список')['enabled']
        page.once('dialog',lambda d:d.accept());entry.get_by_role('button',name='Удалить',exact=True).click();entry.wait_for(state='detached')
        page.locator('#navFleet').click()
        for title,operation in [('Плата','rgb-msi-board'),('Память','rgb-msi-dram'),
                                ('Клавиатура','rgb-keyboard-persist'),('Мышь','rgb-mouse')]:
            page.locator('#groupList').get_by_role('button',name=title,exact=True).click()
            assert page.locator('#picked').inner_text()=='2 ПК'
            assert page.locator('#operation').input_value()==operation
        page.locator('#rgb').fill('#112233')
        page.once('dialog',lambda d:d.accept())
        page.locator('#runBatch').click()
        wait_for_condition("document.getElementById('batchResult').textContent.includes('В очереди')")
        assert data['lastBatch']['agentIds']==[f'{i:032x}' for i in (1,2)]
        assert data['lastBatch']['color']=='#112233'
        page.locator('#navNetwork').click()
        assert page.locator('#fleetTopology .pc-group').filter(has_text='VIP').locator('[data-pc]').count()==2
        page.locator('#fleetTopology').get_by_role('button',name='Выбрать группу',exact=True).click()
        assert page.locator('#picked').inner_text()=='2 ПК'
        page.locator('#groupList').get_by_role('button',name='Изменить',exact=True).click()
        assert page.locator('#groupTariffZone').input_value()=='elite'
        page.locator('#groupName').fill('VIP 2')
        page.locator('#groupSave').click()
        page.locator('#groupDialog').wait_for(state='hidden')
        page.locator('#groupList').get_by_text('VIP 2',exact=True).wait_for()
        page.once('dialog',lambda d:d.accept())
        page.locator('#groupList').get_by_role('button',name='Удалить',exact=True).click()
        page.locator('#groupList').get_by_text('Групп пока нет.',exact=False).wait_for()
        assert data['station-groups']['groups']==[] and len(data['agents'])==3

        page.locator('#navDeployment').click();page.locator('#deploymentPanel').wait_for()
        assert page.locator('#bootstrapAgentUser').input_value()=='USER'
        assert page.locator('#bootstrapReleaseKey').evaluate("(e)=>parseFloat(getComputedStyle(e).paddingLeft)")>=10
        assert page.locator('#bootstrapAdminUser').input_value()==''
        assert page.locator('#bootstrapPrepareSsh').is_visible()
        assert page.locator('#bootstrapPrepareSsh').is_disabled()
        assert page.locator('#bootstrapSshClient').inner_text()=='Не установлен'
        assert page.locator('#bootstrapSshIdentity').inner_text()=='Не создан'
        capture('deployment-desktop')
        page.locator('#navJobs').click();page.locator('#assetsPanel').wait_for()
        assert page.locator('#scenarioFileName').inner_text()=='Выбрать JSON сценария'
        page.locator('#scenarioFile').set_input_files({'name':'test.json','mimeType':'application/json','buffer':b'{}'})
        assert page.locator('#scenarioFileName').inner_text()=='test.json'
        assert page.locator('#publishScenario').is_disabled()
        capture('assets-desktop')
        page.locator('#navReleases').click();page.locator('#releasePanel').wait_for()
        assert page.locator('#assignRelease').is_disabled()
        capture('releases-desktop')
        page.locator('#releaseChoose').click()
        page.locator('#stationPanel').wait_for()
        assert page.url.endswith('#stations')
        page.go_back();page.locator('#releasePanel').wait_for()
        page.set_viewport_size({'width':390,'height':844})
        page.locator('#navToggle').click()
        assert page.locator('#navToggle').get_attribute('aria-expanded')=='true'
        data['lan']['hosts']=[
            {'ip':'192.168.50.21','hostname':None,'lastSeen':now,'checkedAt':now,'reachable':True,'ports':['HTTP'],'deviceType':'cabinet-relay-candidate','deviceModel':'GKIoT GT1001 Ethernet to TTL','typeSource':'http-fingerprint'},
            {'ip':'192.168.50.22','hostname':None,'lastSeen':now,'checkedAt':now,'reachable':True,'ports':['HTTP','IPP'],'deviceType':'printer','deviceModel':'Test printer','typeSource':'http-fingerprint'},
            {'ip':'192.168.50.23','hostname':None,'lastSeen':now,'checkedAt':now,'reachable':True,'ports':['IPP','RAW 9100'],'deviceType':'printer-candidate','deviceModel':'Printer candidate','typeSource':'print-ports'}]
        page.locator('#navNetwork').click();page.locator('#lanPanel').wait_for()
        page.locator('#lanPeripheralRows').get_by_text('GKIoT GT1001 Ethernet to TTL').wait_for()
        assert page.locator('#lanPeripheralRows tr').count()==3
        assert page.locator('#lanTotal').inner_text()=='0'
        assert page.locator('#lanRows').get_by_text('192.168.50.21').count()==0
        assert page.locator('#navToggle').get_attribute('aria-expanded')=='false'
        assert page.locator('#mainNav').is_hidden()
        capture('network-mobile')
        page.locator('#navToggle').click()
        page.locator('#navAnalytics').click()
        page.locator('#analyticsPanel').wait_for()
        page.locator('#analyticsGames .analytics-rank').first.wait_for()
        assert page.evaluate('document.documentElement.scrollWidth <= innerWidth + 2')
        capture('analytics-mobile')
        if os.environ.get('F5_NAV_SCREENSHOT'):
            page.screenshot(path=os.environ['F5_NAV_SCREENSHOT'],full_page=True)
        page.locator('#logout').click()
        page.locator('#login').wait_for()
        assert page.locator('#fleet').is_hidden()
        page.reload();page.locator('#connect').wait_for();assert not session['active']
        assert not csp_errors,csp_errors
        assert not errors,errors
        staff=browser.new_page(viewport={'width':390,'height':844})
        staff_errors=[];staff.on('pageerror',lambda e:staff_errors.append(str(e)))
        staff_session={'role':None,'status':'new'}
        def staff_api(route):
            k=route.request.url.split('/api/v1/admin/',1)[-1].split('?')[0];method=route.request.method
            if route.request.url.endswith('/api/v1/auth/session') and method=='POST':
                staff_session['role']='admin'
                return route.fulfill(json={'token':'f5-session:staff','role':staff_session['role'],'name':'Сотрудник','expiresAt':(datetime.now(timezone.utc)+timedelta(minutes=30)).isoformat()})
            if k=='session' and method=='GET':return route.fulfill(status=204)
            if k=='session' and method=='DELETE':staff_session['role']=None;return route.fulfill(status=204)
            if route.request.headers.get('authorization')!='Bearer f5-session:staff' or not staff_session['role']:return route.fulfill(status=401)
            if k=='guest-tickets' and method=='GET':
                return route.fulfill(json=[{'agentId':'a'*32,'name':'LAB-01','assignee':'Сотрудник' if staff_session['status']=='accepted' else None,'ticket':{'id':'c'*32,'category':'audio','status':staff_session['status']}}])
            if k=='guest-tickets/'+'c'*32+'/status' and method=='POST' and staff_session['role']=='admin':
                staff_session['status']=route.request.post_data_json['status'];return route.fulfill(status=204)
            return route.fulfill(status=403)
        staff.route('**/api/**',staff_api);staff.goto(url+'/staff/')
        staff.locator('#loginName').fill('operator');staff.locator('#password').fill('test-password-only');staff.locator('#connect').click()
        staff.locator('#rows article').first.wait_for()
        staff.once('dialog',lambda d:d.accept());staff.get_by_role('button',name='Принять',exact=True).click()
        staff.get_by_text('Ответственный: Сотрудник').wait_for()
        staff.locator('#logout').click();staff.locator('#login').wait_for()
        staff.locator('#loginName').fill('viewer');staff.locator('#password').fill('test-password-only');staff.locator('#connect').click()
        staff.locator('#rows article').first.wait_for();assert staff.get_by_role('button',name='Закрыть',exact=True).is_visible()
        assert staff.evaluate('document.documentElement.scrollWidth <= innerWidth + 2')
        assert not staff_errors,staff_errors
        staff.close();browser.close()
        print('PASS: independent views, hash history, mobile menu, singleton Telegram card, logout')
finally:
    server.shutdown();server.server_close()
