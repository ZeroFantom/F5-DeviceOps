"""React RC4: isolated API fixtures, strict CSP, navigation, NAS, mutations and SignalR."""
import json
from hashlib import sha256
from io import BytesIO
from zipfile import ZipFile
import re
from urllib.parse import urlparse, parse_qs
import shutil
import tempfile
from pathlib import Path
from http.server import ThreadingHTTPServer, SimpleHTTPRequestHandler
from functools import partial
from threading import Thread
from datetime import datetime, timedelta, timezone
from playwright.sync_api import expect, sync_playwright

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
            session = {'accountId':'1'*32,'token': token, 'role': 'admin', 'expiresAt': None, 'name': 'Fixture'}
            pcid = 'a' * 32
            nasroot = r'\\truenas\SMBAdmin'
            station = {'id':pcid,'name':'LAB-01','club':'Fixture','online':True,'serviceOnline':True,'lastSeen':now,'serviceLastSeen':now,'serviceVersion':'1.4.10','jobs':[],'automationReady':False,'adminPinConfigured':False,'adminPinReady':False,'snapshot':None,'browserModes':[{'key':k,'state':'normal'} for k in ('edge','yandex','firefox','chrome')]}
            station['policyRgbReady']=True
            station['firmwareRestartReady']=True
            station['automationStatus']='missing'
            station['snapshot']={'machine':'LAB-01','os':'Windows fixture','agentVersion':'1.4.10','maintenanceAllowed':True,'devices':[],
                                 'rgb':{'at':now,'setupAvailable':True,'ghubSettings':{'at':now,'state':'applied'},'processes':[{'key':k,'state':'observed' if k in ('msi','fury-ctrl') else 'not-observed'} for k in ('msi','ghub','fury-ctrl','openrgb','signalrgb')],'sdks':[{'key':'ghub','version':'9.00','state':'cached','runtimeMissing':True},{'key':'msi','version':'1.0.0.08','state':'missing'}]}}
            station['snapshot']['rgb'].update(mouse={'source':'ghub','color':'#f9914b','acceptedAt':now,'zones':2},
                                              keyboard={'source':'ucal','color':'#0acfb0'})
            samples=[{'at':(datetime.now(timezone.utc)-timedelta(seconds=i*10)).isoformat(),'downloadMbps':500 if i==10 else i,'uploadMbps':i/3} for i in reversed(range(45))]
            traffic = {'id':pcid,'name':'LAB-01','fresh':True,'latest':{'at':now,'sample':{'tools':{'zapret':True,'warp':False,'fixnet':None},'localIps':['192.168.10.11'],'downloadMbps':5,'uploadMbps':2,'applicationState':'estimated','applications':[{'name':'steam','downloadMbps':4,'uploadMbps':1,'routing':False}], 'stationNetwork':{'uploadLimitMbps':0,'adapters':[{'id':'ba9cff09-30a8-4a66-aa94-82431e369f20','name':'fixnet-tun','description':'Tunnel','enabled':True,'connected':True},{'id':'da9cff09-30a8-4a66-aa94-82431e369f20','name':'Ethernet','description':'LAN','enabled':True,'connected':True,'linkMbps':0,'linkOptions':[0,100]}]}}},'history':samples,'country':None,'region':None}
            from copy import deepcopy
            traffic['latest']['sample']['flows']=[dict(adapter='LAN',localIp='192.168.10.11',prefix=24,gateway='192.168.10.1',downloadMbps=900,uploadMbps=120,linkMbps=1000)]
            traffic2=deepcopy(traffic)
            traffic2.update(id='d'*32,name='LAB-04')
            traffic2['latest']['sample']['localIps']=['192.168.10.14']
            traffic2['latest']['sample']['flows'][0].update(localIp='192.168.10.14',downloadMbps=200)
            for adapter in traffic2['latest']['sample']['stationNetwork']['adapters']:
                adapter['id']='f'+adapter['id'][1:]
            traffic.update(country='Germany',countryCode='DE',region='Berlin',vpn=True)
            traffic['latest']['sample']['publicIp']='203.0.113.72'
            traffic2.update(country='Russia',countryCode='RU',region='Moscow',vpn=None)
            notices=[]
            notice_text='Турнир начнётся через 10 минут.\nПодойдите к стойке администратора.'
            notice_old,notice_live='e'*32,'f'*32
            network_calls=[]
            policy_requests, policy_wallpapers, room_actions = [], [], []
            guest_policy_requests=[]
            internet_requests=[]
            internet_path='admin/guest-support/internet'
            bulk_guest_states={}
            process_pc2='9'*32
            process_leases, process_stops, process_closes = {}, [], []
            catalog = {'revision':1,'maxSteps':4,'dialogs':[{'id':'sound','name':'Окно звука','tabs':['Запись'],'buttons':['Свойства']}],'source':'built-in','aiEnabled':False}
            wheel_options=['Wheel','Колесико','Колёсико','Колесо']
            mouse_tabs=['Параметры указателя',*wheel_options]
            catalog['dialogs'][0]['tabs'].append('Воспроизведение')
            catalog['dialogs'].append(dict(id='mouse',name='Окно мыши',tabs=mouse_tabs,buttons=[]))
            graph_nodes=[dict(id='node-'+str(i),kind='action',element=dict(kind='tab',name=caption),timeoutMs=5000,
                              next='node-'+str(i+1),onFailure='node-5' if i<5 else 'node-7',onTimeout='node-8')
                         for i,caption in enumerate(mouse_tabs,1)]
            for i in range(6,9):
                graph_nodes.append(dict(id='node-'+str(i),kind='condition',element=dict(kind='tab',name='Wheel'),
                                        whenTrue='node-'+str(i+3),whenFalse='node-12'))
            graph_nodes.extend(dict(id='node-'+str(i),kind='end',result='success' if i==9 else 'failure') for i in range(9,13))
            draft_fixture=dict(key='synthetic-graph',revision=1,name='Граф из 12 узлов',description='',dialog='mouse',
                               entry='node-1',nodes=graph_nodes,positions=[])
            state = {'active':False,'saved':False}
            trust_path='admin/game-trust/'+pcid
            game_trust_requests=[]
            gta_changes=[]
            vice_station_languages={}
            vice_station_writes=[]
            # Synthetic v3 slot. The browser sends the ZIP itself, with no station paths or account data.
            slot=BytesIO()
            with ZipFile(slot,'w') as archive:
                folder='SARC0011~f3ad39e1a05a846c/v3/'
                archive.writestr(folder+'0',b'fixture')
                archive.writestr(folder+'1',b'header')
                fields=(b'SARC0011',b'SARC0011',b'Save Game Data',b'Save Game Header')
                archive.writestr(folder+'manifest',b''.join(len(v).to_bytes(4,'little')+v for v in fields))
            starter=slot.getvalue()
            slot_sha=sha256(starter).hexdigest().upper()
            nas_requests = []
            fixtures = {
                'admin/download-rules':{'revision':0,'useGitHub':True,'manual':[],'feeds':[
                    {'game':'cs2','names':['TestSource'],'updated':now,'failed':False},
                    {'game':'dota2','names':['DotaFixture'],'updated':now,'failed':True}]},
                'admin/download-alerts':[{'id':pcid,'name':'LAB-01','game':'Dota 2','reason':'Umbrella','extension':'.exe','at':now,'browserRename':True,'evidence':43,'count':1}],
                'admin/device-care':[{'id':pcid,'name':'LAB-01','enabled':False,'samples':0,'controls':[],'alerts':[{'priority':'urgent','control':'test-F2','reason':'Проверьте F2','evidence':1741700000000}]}],
                'admin/agents':[station],
                'admin/gta6':dict(baseSha256=None,viceLink=False,viceLinkLanguage='keep',viceLinkRussian=False),
                trust_path:dict(owner=True,observed='A'*64,approved=None,sourceId=None,configured=False,matched=False),
                'admin/station-policies':[],
                'admin/desktop/layouts':{'profiles':[{'sourceId':pcid,'sourceName':'LAB-01','capturedAt':now,'contentCount':0,'grid':{'width':1280,'height':720,'stepX':80,'stepY':80,'icons':[{'key':'Steam.lnk','x':0,'y':0},{'key':'Apex.lnk','x':80,'y':80}]}}],'tasks':[]},
                'admin/diagnostics/ai-models':{'state':'ok','models':['local-default','fixture-model']},
                'admin/diagnostics/ai-settings':{'enabled':False,'configured':True,'revision':0,'provider':'local','canChange':True},
                'admin/station-compatibility':[{'id':pcid,'name':station['name'],'serviceOnline':True,'protection':'unknown','guestSession':'unknown','stationState':'same-marker','observation':{'observedAt':now,'serviceScanComplete':True,'products':[{'product':'langame','running':True}],'uwfCurrent':None,'uwfNext':None}}],
                'admin/station-compatibility/'+pcid+'/policy':{'policy':{'revision':0,'mode':'unknown'},'maintenance':None,'sessionState':'unknown'},
                'admin/guest-accounts/stations/'+pcid+'/session':{'profile':None,'clubSession':'unknown'},
                'admin/club-map':{'revision':1,'seats':[{'stationId':pcid,'x':1,'y':1}],'zones':[{'name':'Основной зал','x':0,'y':0,'width':6,'height':4}]},
                'admin/club-map/live':{'evaluatedAt':now,'stations':[{'id':pcid,'name':'LAB-01','agentOnline':True,'serviceOnline':True,'healthScore':85,'healthCoverage':67,'equipment':'match','measuredAt':now,'cpuTemperature':70,'gpuTemperature':65,'cpuLoad':40,'gpuLoad':60,'fps':None,'game':None,'fpsAt':None}]},
                'admin/station-groups':{'revision':0,'groups':[]},
                'admin/server-club':{'name':'Fixture','conflict':False,'existingClubs':['Fixture']},
                'admin/diagnostics/maintenance':{'evaluatedAt':now,'stations':1,'urgent':1,'attention':0,'insufficient':0,'noSignals':0,'total':1,'pageIndex':0,'pageSize':25,'rows':[{'id':pcid,'name':'LAB-01','status':'urgent','agentOnline':True,'serviceOnline':True,'measuredAt':now,'score':39,'coverage':67,'errors':1,'warnings':0,'infos':0,'issues':[{'code':'health-disk','category':'hardware','severity':'error','evidence':'Fixture disk failure','action':'Check disk','observedAt':now}]}]},
                'admin/hardware/load':{'at':now,'stations':[dict(id=str(n)*32,name='LOAD-'+str(n),history=[
                    dict(at=(datetime.fromisoformat(now.replace('Z','+00:00'))-timedelta(seconds=i*60+(300 if n==3 else 0))).isoformat(),
                         cpuLoad=93 if n!=2 or i==0 else 20,ramLoad=45,gpuLoad=37) for i in [2,1,0]]) for n in [1,2,3]]},
                'admin/hardware/configuration':{'evaluatedAt':now,'stations':1,'different':0,'matches':0,'insufficient':1,'total':1,'pageIndex':0,'pageSize':25,'rows':[{'id':pcid,'name':'LAB-01','status':'insufficient','measuredAt':now,'cohortPeers':0,'fields':[{'key':'power','label':'План электропитания','state':'no-consensus','current':'Balanced','reference':None,'knownPeers':0,'support':0,'eligiblePeers':0}]}]},
                'admin/hardware/catalog':{'at':now,'stationCount':1,'freshHardwareStations':1,'freshPeripheralStations':0,'totalModels':1,'pageIndex':0,'pageSize':25,'rows':[{'category':'ram','model':'FIXTURE-RAM','manufacturer':'Fixture','capacityBytes':16000000000,'unit':'component','freshCount':2,'lastKnownCount':0,'stations':1,'distribution':[{'id':pcid,'name':'LAB-01','quantity':2,'fresh':True,'at':now}]}]},
                'admin/software/games':{'total':2,'page':0,'size':25,'matchingStations':1,'freshStations':1,'staleStations':0,'missingStations':0,'rows':[
                    {'id':pcid,'station':'LAB-01','club':'Fixture','at':now,'fresh':True,'serviceOnline':True,'game':{'name':'Counter-Strike 2','launcher':'Steam','productId':'730','drive':'D:','buildVersion':'123456','evidence':'manifest'}},
                    {'id':pcid,'station':'LAB-01','club':'Fixture','at':now,'fresh':True,'serviceOnline':True,'game':{'name':'Counter-Strike 2','launcher':'Steam','productId':'730','drive':'D:','evidence':'partial'}}]},
                'admin/agents/'+pcid+'/hardware':{'latest':None,'history':[]},
                'admin/agents/'+pcid+'/legacy-transition':{'state':'not-required','target':'1.4.10','failures':0,'updatedAt':None,'detail':'','automatic':True,'canReset':False},
                'admin/agents/'+pcid+'/launcher-maintenance/epic':{'entry':None},
                'admin/agents/'+pcid+'/game-maintenance':{'mode':'ordinary','windowUntil':None,'activity':'game-observed','ready':False,'reason':'review','sessionState':'unknown','reviewPending':True},
                'admin/agents/'+pcid+'/game-recovery-jobs':[{'id':'a'*32,'kind':'game-recovery-pubg','created':now,'state':'completed','result':'FlaUI: наблюдение индикатора проверки Steam — 42%. Это снимок, не подтверждение завершения.','gameDeliveredAt':now}],
                'admin/agents/'+pcid+'/software':{'sample':{'at':now,'components':[{'key':'ghub','state':'installed','version':'2026.1.1','evidence':'Реестр Windows'}],'launchers':[{'key':'steam','state':'installed','version':'1234567890','installDrive':'D:','installPath':r'D:\Steam\steam.exe'}],'additionalLaunchers':[{'key':'ea-app','state':'installed','version':'1.2.3'},{'key':'ubisoft','state':'unknown'},{'key':'gog','state':'not-detected'}],'antiCheats':[{'key':'vanguard-service','state':'registered'},{'key':'vanguard-driver','state':'unknown'},{'key':'eac-legacy','state':'not-detected'},{'key':'eac-eos','state':'not-detected'},{'key':'battleye-service','state':'not-detected'},{'key':'battleye-driver','state':'not-detected'},{'key':'ea-javelin-service','state':'not-detected'}],'games':[{'name':'Counter-Strike 2','launcher':'Steam','drive':'D:','productId':'730','buildVersion':'123456'},{'name':'Fortnite','launcher':'Epic Games','drive':'C:'}],'notes':['Тестовое наблюдение']},'assessments':[{'key':'ghub','state':'update','label':'Требуется обновление','available':'2026.2.1','source':'catalog','stale':False}],'repairGuides':[{'key':'steam','name':'Steam','steps':'Проверка файлов в Steam','sourceUrl':'https://help.steampowered.com/ru/faqs/view/0C48-FCBD-DA71-93EB'}],'repairPreconditions':'Свободная станция','repairCompletion':'Проверить итог в лаунчере','gameDiagnostics':[{'key':'fortnite','name':'Fortnite','state':'manifest','label':'Обнаружен локальный манифест','evidence':['Epic Games'],'next':'Проверить файлы штатно.'}]},
                'admin/guest-support/'+pcid:{'enabled':False,'desktopWidget':True,'networkTools':False,'uiAutomation':False,'displayChanges':False,'peripheralChanges':False,'windowExploration':False},
                'admin/guest-support/'+pcid+'/browser-request':{'sessionId':None,'request':None},
                'admin/guest-support/'+pcid+'/ai-profile':{'state':{'profile':{'key':'standard','model':'fixture','context':4096,'input':2048,'output':512},'automatic':True,'autoDownload':False},'recommendation':{'profile':None,'reason':'Нет свежих данных','samples':0},'runtime':None,'history':[]},
                'admin/agents/'+pcid+'/ssh-candidate':{'state':'not-observed','ip':None,'machine':None,'fingerprint':None,'at':None,'probeState':None,'lastProbe':None,'autoPending':False,'probeOrigin':None},
                'admin/agents/'+pcid+'/power-control':{'wolConfigured':False,'wolReady':False,'atxConfigured':False,'atxState':'not-configured','windowsOnline':True,'firmwareReady':True,'history':[]},
                'admin/agents/'+pcid+'/audio-status':{'enabled':True,'state':'observed','at':now,'output':{'muted':True,'volume':40},'microphone':{'muted':False,'volume':70}},
                'admin/agents/'+pcid+'/peripheral-presence':{'at':now,'state':'observed','devices':[{'instance':'a'*64,'kind':'mouse','name':'PnP fixture mouse','errorCode':0}],'changes':[]},
                'admin/peripheral-assets':[{'tag':'F5-M-001','kind':'mouse','model':'Test mouse','revision':1,'stationId':pcid,'updatedAt':now,'nominalPerSwitch':20000000,'nominalSource':'Fixture','history':[{'at':now,'fromStation':None,'toStation':pcid}],'wear':[{'control':'left','count':12000000,'source':'Fixture counter','at':now,'generation':0}],'maintenance':[{'at':now,'action':'reading','control':'left','previousCount':None,'count':12000000,'source':'Fixture counter','note':None,'generation':0}]}],
                'admin/lan':{'enabled':True,'state':'ready','networks':[],'lastCycle':now,'hosts':[],'approvals':[]},
                'admin/website-rules':{'revision':0,'categories':[{'id':'casino','name':'Казино','domains':['manual.test'],'enabled':True,'agentIds':[pcid]}],
                    'feeds':[{'id':'casino','domains':['one.test','two.test'],'updated':now,'failed':True}]},
                'admin/website-rules/status':[{'id':pcid,'name':'LAB-01','state':'conflict','revision':0,'reportedRevision':0,'serviceOnline':True,'reason':'external-policy','browser':'chrome','checkedAt':now,'receivedAt':now,'categoryCount':1,'domainCount':1,'domains':['example.org']}],
                'admin/network-traffic':[traffic,traffic2],
                'admin/network-traffic/'+pcid:traffic,
                'admin/network-traffic/'+pcid+'/limit':{'available':False,'state':'unavailable','mbps':None,'target':None,'detail':'Fixture'},
                'admin/analytics':{'days':7,'from':now,'to':now,'stations':1,'games':[],'applications':[],'traffic':[],'activity':[],'gameStations':[]},
                'admin/analytics/heatmap':{'from':now,'to':now,'stations':1,'utcOffsetMinutes':0,'cells':[{'weekday':3,'hour':15,'runningSeconds':3600,'activeSeconds':1800,'observedStarts':2,'observedHours':1}]},
                'admin/diagnostics/stations':[{'id':'diag-station','stationId':pcid,'component':'service','at':now,'receivedAt':now,'severity':'error','code':'heartbeat-registration-rejected','jobId':None,'recommendation':'Проверьте регистрацию.'}],
                'admin/diagnostics/errors':{'entries':[{'id':'diag-server','at':now,'severity':'warning','code':'NAS_NETWORK_FAILED','component':'server','context':'storage-network','errorId':None,'status':None,'recommendation':'Проверьте NAS.'}],'droppedSinceStart':0,'retentionDays':7,'maxEntries':5000},
                'admin/diagnostics/workers':[{'name':'fleet-health','state':'running','changedAt':now,'failureCount':0,'lastFailureAt':None,'lastCode':None,'recommendation':None}],
                'admin/bootstrap':{'ready':False,'automaticReady':False,'origin':None,'defaults':None,'suggestions':{'agentUser':'USER'},'sshSetup':{'client':'missing','identity':'missing','hostTrust':'missing','reason':'openssh-client-missing'},'pending':[]},
                'admin/deployment/remote':{'ready':False,'version':'1.1.0','sshReady':False,'sshTrusted':[]},
                'admin/storage/defaults':{'root':nasroot,'user':'fixture','serverPasswordAvailable':True},
                'admin/storage/discovery':{'address':'192.168.9.252','candidates':[]},
                'admin/storage/trash':{'entries':[{'id':'c'*32,'path':'deleted.txt','directory':False,'bytes':12,'deletedAt':now}],'truncated':False,'skipped':0},
                'admin/storage/files':{'path':'','entries':[{'name':'example.txt','directory':False,'bytes':12,'modified':now}],'truncated':False},
                'admin/assets':{'packages':0,'bytes':0,'quota':1073741824,'ttlHours':24,'scenarios':0,'nasWrites':0,'nasRestores':0,'nasFailures':0},
                'admin/scenarios':[],
                'admin/guest-scenarios':catalog,
                'admin/guest-scenario-catalog':catalog,
                'admin/recordings':[],
                'admin/guest-scenario-drafts':[],
                'admin/guest-scenario-graph-drafts':[draft_fixture],
                'admin/guest-scenario-library':{'keyId':None,'scenarios':[]},
                'admin/guest-graph-library':{'keyId':None,'graphs':[]},
                'admin/releases':{'versions':[],'targets':[]},
                'admin/operations':[{'id':'op','kind':'fixture','status':'completed','stage':'Готово','updated':now,'percent':100}],
                'admin/operations/history':{'total':53,'limit':50,'offset':0,'counts':{'running':1,'completed':50,'failed':1,'unknown':1},'rows':[
                    {'id':'b'*32,'kind':'storage-upload','stage':'Передача файла','updated':now,'status':'running','percent':42},
                    {'id':'c'*32,'kind':'remote-deployment','stage':'Сервер перезапущен. Проверьте результат вручную.','updated':now,'status':'unknown','percent':None},
                    {'id':'d'*32,'kind':'storage-init','stage':'Завершено','updated':now,'status':'completed','percent':100}]},
                'admin/guest-tickets':[],
                'admin/guest-accounts':[{'id':'1'*32,'nick':'TestGuest','created':now,'lastLogin':now,'session':{'id':'2'*32,'stationId':pcid,'station':'LAB-01','started':now,'expires':now,'stationOnline':True}},{'id':'3'*32,'nick':'OfflineGuest','session':None}],
                'admin/game-rooms/presets':[],
                'admin/game-rooms/control':{
                    'quick':[dict(game='minecraft',key='creative',title='Строительство',description='Плоский мир',preset=dict(minecraft=dict(world='Мой мир',mode='creative',worldType='flat',difficulty='peaceful',cheats=False)))],
                    'stations':[{**station,'minecraftVersions':['1.21.4','1.20.1'],'guest':{'id':'1'*32,'nick':'LAB-01'}},{**station,'id':'b'*32,'name':'LAB-02','guest':{'id':'2'*32,'nick':'LAB-02'}},{**station,'id':'9'*32,'name':'NO-GUEST','guest':None}],'rooms':[],'preparations':[]},
                'admin/peripheral-incidents':{'rows':[{'stationId':pcid,'stationName':'LAB-01','evidence':{'at':now,'kind':'pnp-repeated-error','device':'Fixture mouse','errorCode':10,'jobId':None}},{'stationId':pcid,'stationName':'LAB-01','evidence':{'at':now,'kind':'operator-issue','device':None,'errorCode':None,'jobId':'c'*32,'findings':[{'key':'audio-right','state':'attention'}]}}],'total':2,'limit':50,'offset':0,'from':now},
                'admin/incidents':{'rows':[
                    {'stationId':pcid,'stationName':'LAB-01','detail':{'evidence':{'recordId':3,'at':now,'provider':'User32','eventId':1074,'process':'wmiprvse.exe','eventProcessId':3504,'wmiClientPid':4212,'wmiClientProcess':'fixture.exe','reasonCode':0x50001,'bootAt':(datetime.now(timezone.utc)-timedelta(hours=2)).isoformat()}}},
                    {'stationId':pcid,'stationName':'LAB-01','detail':{'evidence':{'recordId':1,'at':now,'provider':'User32','eventId':1074,'process':'shutdown.exe','jobId':'b'*32},'origin':'telegram','actor':'fixture','jobState':'completed'}},
                    {'stationId':pcid,'stationName':'LAB-01','detail':{'evidence':{'recordId':2,'at':now,'provider':'Microsoft-Windows-Kernel-Power','eventId':41,'bugCheckCode':278}}}],
                    'coverage':{'stations':1,'missing':0,'stale':0,'limited':1},'affectedStations':1,'linkedJobs':1,'wmiRequests':1,
                    'total':3,'limit':50,'offset':0,'from':(datetime.now(timezone.utc)-timedelta(days=7)).isoformat()},
                'admin/events':[{'id':'event','at':now,'source':'server','code':'Fixture event','jobId':None,'received':now}],
                'admin/accounts':[],
                'admin/guest-support/enabled-stations':[],
                internet_path:{'revision':0,'enabled':False,'overrides':{},'canEdit':True},
                'admin/accounts/me':{'personal':False},
            }
            activity_hint_reads=[]
            release_retry_requests=[]
            held_fleet=[]
            def mock(route):
                url = route.request.url.split('?')[0]
                if url.endswith('/api/openapi.json'):
                    return route.fulfill(json={'openapi':'3.0.3','info':{'title':'F5 Fixture','version':'1.1.0'},'paths':{}})
                path = url.split('/api/v1/', 1)[1]
                method = route.request.method
                if path == 'admin/software/games' and state.get('fleet_lookup_test'):
                    args=parse_qs(urlparse(route.request.url).query)
                    query=args.get('query',[''])[0]
                    assert query, 'Opening search must not request all installed games'
                    if query=='many':
                        base=fixtures[path]['rows'][0]
                        n=int(args.get('page',['0'])[0])
                        size=int(args.get('size',['25'])[0])
                        return route.fulfill(json=dict(total=6775, page=n, size=size, matchingStations=45,freshStations=45,staleStations=0,missingStations=0,rows=[{**base,'station':f'LAB-{i:02}'} for i in range(1,26)]))
                    if query=='none':
                        return route.fulfill(json=dict(total=0,page=0,size=25,matchingStations=0,freshStations=45,staleStations=0,missingStations=0,rows=[]))
                if path == 'admin/software/games' and state.get('seat_picker_test') and 'size=100' in route.request.url:
                    assert method=='GET'
                    assert 'size=100' in route.request.url
                    base=fixtures[path]['rows'][0]
                    if 'page=1' in route.request.url:
                        return route.fulfill(json=dict(total=101,page=1,size=100,rows=[{**base,'id':pcid}]))
                    return route.fulfill(json=dict(total=101,page=0,size=100,rows=[{**base,'id':'f'*32} for _ in range(100)]))
                if path == 'admin/analytics/station-activity':
                    assert method == 'GET'
                    activity_hint_reads.append(route.request.url)
                    at = datetime.now(timezone.utc)
                    def hint(n, state, reason, valid=True):
                        return dict(id=f'{n:032x}', name=f'HINT-{n}', state=state, reason=reason,
                            usageAt=at.isoformat(), hardwareAt=at.isoformat(), validUntil=(at+timedelta(seconds=24 if valid else -1)).isoformat(),
                            samples=5, spanSeconds=240, cpuPeak=7, gpuPeak=5)
                    if state.get('seat_picker_test'):
                        return route.fulfill(json=dict(at=at.isoformat(),page=0,total=2,pageSize=25,rows=[{**hint(1,'likely-idle','low-stable-load'),'id':pcid},{**hint(2,'likely-occupied','foreground-game',False),'id':'e'*32}]))
                    return route.fulfill(json=dict(at=at.isoformat(),page=0,total=4,pageSize=25,rows=[
                        hint(1,'likely-occupied','foreground-game'),hint(2,'likely-idle','low-stable-load'),
                        hint(3,'unknown','game-without-active-foreground'),hint(4,'likely-occupied','foreground-game',False)]))
                if path=='admin/operations/history' and 'offset=50' in route.request.url:
                    report=fixtures[path]
                    return route.fulfill(json={**report,'offset':50,'rows':report['rows'][-1:]})
                if path==trust_path and method=='POST':
                    info=fixtures[path]
                    assert info['owner']
                    body=route.request.post_data_json
                    assert body=={'digest':body.get('digest'),'expected':info['approved']},body
                    assert body['digest'] is None or body['digest']==info['observed'],body
                    game_trust_requests.append(body)
                    digest=body['digest']
                    info.update(approved=digest,sourceId=pcid if digest else None,
                                configured=bool(digest),matched=bool(digest and digest==info['observed']))
                    return route.fulfill(json=info)
                if path=='admin/deployment/remote/execute' and method=='POST':
                    assert route.request.post_data_json=={'ip':'10.0.0.24','club':'Fixture','channel':'SSH','request':{
                        'hostname':'LAB-01','confirmed':True,'useClubPolicy':True,'updaterFingerprint':'D'*64,'updateStationId':pcid}}
                    return route.fulfill(json={'id':'e'*32,'state':'completed','detail':'Подписанный выпуск назначен.'})
                if path.startswith('admin/network-traffic'):
                    for pc in (traffic,traffic2):
                        pc['latest']['at']=datetime.now(timezone.utc).isoformat()
                        if method=='POST' and path=='admin/network-traffic/'+pc['id']+'/control':
                            assert route.request.post_data_json=={'action':'limit','adapterId':None,'mbps':120,'confirm':True}
                            network_calls.append(pc['id'])
                            result={'id':'job-'+pc['id'],'success':True,'message':'Лимит установлен'}
                            pc['latest']['sample']['stationNetwork'].update(result=result,uploadLimitMbps=120)
                            return route.fulfill(json={'id':result['id'],'expires':expires})
                if path in ['admin/agents/'+pcid+'/recording','admin/recordings'] and method=='POST':
                    req=route.request.post_data_json
                    frame={'id':'e'*32,'phase':'stopped','application':'Несколько окон','steps':[
                        dict(kind='tab',name='Выбор',atMs=250,application='Example',windowIndex=1),
                        dict(kind='button',name='Открыть',atMs=500,application='Example',windowIndex=2)]}
                    if path=='admin/recordings':
                        assert req['order']==[1,0] and req['recordingId']==frame['id']
                        saved={'key':req['key'],'revision':1,'name':req['name'],'application':frame['application'],'target':'free','steps':frame['steps'][::-1],'updatedAt':now}
                        fixtures['admin/recordings']=[saved]
                        return route.fulfill(json=saved)
                    if req['command']=='play':
                        assert req['key']==fixtures['admin/recordings'][0]['key'] and req['revision']==1
                    if req['command']=='start': assert req['target']=='free'
                    return route.fulfill(json={'target':'free','command':req['command'],'frame':frame})
                process_match=re.fullmatch(r'admin/agents/([a-f0-9]{32})/process-view(/close|/stop)?',path)
                if method=='POST' and process_match and state.get('process_test'):
                    target,action=process_match.groups()
                    assert target in (pcid,process_pc2)
                    assert route.request.headers.get('authorization')=='Bearer '+token
                    body=route.request.post_data_json
                    lease=body['leaseId']
                    assert re.fullmatch('[a-f0-9]{32}',lease)
                    ticks='638921345678901234' if target==pcid else '638921345678901235'
                    if action=='/close':
                        assert target==process_pc2 and process_leases[target]==lease and state['fresh_process']
                        assert body=={'leaseId':lease,'pid':815,'startedUtcTicks':ticks}
                        process_closes.append(body)
                        return route.fulfill(status=204)
                    assert body=={'leaseId':lease}
                    if action=='/stop':
                        assert process_leases[target]==lease
                        process_stops.append(target)
                        return route.fulfill(status=204)
                    assert process_leases.setdefault(target,lease)==lease
                    at=datetime.now(timezone.utc)-timedelta(seconds=0 if state['fresh_process'] else 60)
                    rows=[dict(pid=815,name='First app' if target==pcid else 'Second app',memoryBytes=1048576,
                               startedUtcTicks=ticks,canClose=True),
                          dict(pid=4,name='System',memoryBytes=1248576,startedUtcTicks='1234',canClose=False)]
                    return route.fulfill(json={'at':at.isoformat(),'processes':rows,'result':None,'pending':bool(process_closes)})
                if path == 'admin/agents/'+pcid+'/process-view/startup' and method=='POST':
                    payload=route.request.post_data_json
                    assert payload=={'id':'a'*64,'enabled':False,'leaseId':state['startup_lease']}
                    state['startup_off']=True
                    return route.fulfill(status=204)
                if path == 'admin/agents/'+pcid+'/process-view' and method=='POST' and route.request.post_data_json.get('startup'):
                    state['startup_lease']=route.request.post_data_json['leaseId']
                    return route.fulfill(json={'at':datetime.now(timezone.utc).isoformat(),'processes':[],'pending':False,
                        'startup':[{'id':'a'*64,'name':'Steam','source':'run','enabled':not state.get('startup_off'),'canChange':True},
                        {'id':'b'*64,'name':'Logitech G HUB','source':'machine-run','enabled':True,'canChange':False,'restriction':'shared'},
                        {'id':'c'*64,'name':'MSI Center','source':'msix','enabled':None,'canChange':False,'restriction':'package'},
                        {'id':'d'*64,'name':'Legacy agent','source':'run','enabled':False}]})
                if path == 'admin/agents/'+pcid+'/process-view' and method=='POST':
                    assert route.request.post_data_json['studioDialog']=='application'
                    if fixtures.get('studio-error'):
                        return route.fulfill(json={'window':None,'result':fixtures['studio-error']})
                    return route.fulfill(json={'window':{'dialog':'application','application':'Example','pid':415,'controls':[{'name':'Выбор','kind':'tab'}]}})
                if path == 'admin/agents/'+pcid+'/process-view/stop' and method=='POST':
                    return route.fulfill(status=204)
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
                if path=='admin/accounts/me/workspace' and method=='POST':
                    prefs=route.request.post_data_json
                    assert set(prefs)=={'simple','layout','simpleLayout','cards','order'}
                    session['workspace']=prefs
                    return route.fulfill(status=204)
                if path.startswith('admin/agents/') and path.endswith('/ssh-candidate/diagnose') and method == 'POST':
                    assert route.request.post_data_json=={'confirm':True,'fingerprint':'SHA256:fixture'}
                    return route.fulfill(json={'checkedAt':datetime.now(timezone.utc).isoformat(),'service':'running','agentFiles':'present','serviceFiles':'present','interactiveLogons':'not-observed','updaterObservedVersion':'1.1.2'})
                if path.startswith('admin/agents/') and path.endswith('/updater-transition') and method == 'POST':
                    assert route.request.post_data_json=={'confirm':True,'fingerprint':'SHA256:fixture','previous':'1.1.2','releaseFingerprint':'A'*64}
                    commands.append('updater-transition:'+path.split('/')[2])
                    if path.split('/')[2]=='b'*32:
                        return route.fulfill(status=409,json={'error':'Fixture: результат не подтверждён'})
                    return route.fulfill(json={'state':'replaced','version':'1.1.3'})
                if path == 'admin/download-rules/refresh' and method == 'POST':
                    fixtures['admin/download-rules']['feeds'][1]['failed']=False
                    return route.fulfill(json=fixtures['admin/download-rules'])
                if path == 'admin/download-rules' and method == 'POST':
                    value=route.request.post_data_json
                    target=fixtures[path]
                    assert value['revision']==target['revision']
                    target.update(value)
                    target['revision']+=1
                    return route.fulfill(json=target)
                if path == 'admin/agents/'+pcid+'/download-alerts/dismiss' and method == 'POST':
                    assert route.request.post_data_json=={'evidence':43}
                    fixtures['admin/download-alerts']=[]
                    return route.fulfill(status=204)
                if path == 'admin/agents/'+pcid+'/device-care/dismiss' and method == 'POST':
                    body=route.request.post_data_json
                    assert body in ({'control':'test-F2','evidence':1741700000000},{'control':'transition-mouse-left','evidence':1741700060000,'checkedOk':True})
                    row=fixtures['admin/device-care'][0]
                    row['alerts']=[a for a in row['alerts'] if a['control']!=body['control']]
                    if body.get('checkedOk'):row['reviews']=[{'control':body['control'],'evidence':body['evidence'],'reviewedAt':1741700120000,'outcome':'checked-ok'}]
                    return route.fulfill(status=204)
                if path == 'admin/agents/'+pcid+'/device-use' and method == 'POST':
                    body=route.request.post_data_json
                    assert body in ({'enabled':True},{'enabled':True,'transitions':True})
                    row=fixtures['admin/device-care'][0]
                    row['enabled']=True
                    if body.get('transitions'):
                        row['transitionEnabled']=True
                        row['transitionCoverage']={'samples':3000,'coveredMilliseconds':75000,'minutes':3,'latest':int(datetime.now(timezone.utc).timestamp()*1000)}
                        row['transitions']=[{'control':'mouse-left','presses':60,'releases':59,'rapid':9,'holdDrops':3,'rapidMinutes':3,'holdDropMinutes':3},{'control':'keyboard-group','presses':45,'releases':44,'rapid':1,'holdDrops':0,'rapidMinutes':1,'holdDropMinutes':0}]
                        row['alerts']=[{'priority':'planned','control':'transition-mouse-left','reason':'Проверьте повторяющиеся переходы','evidence':1741700060000}]
                    return route.fulfill(status=204)
                if path == 'admin/guest-support/notice/'+'4'*32 and method=='GET':
                    return route.fulfill(json=[dict(id=pcid,status='denied')])
                if path == 'admin/guest-support/notice' and method=='POST':
                    body=route.request.post_data_json
                    assert not fixtures['admin/guest-support/'+pcid]['enabled']
                    mode,seconds=('toast',9) if not notices else ('center',5)
                    expected={pcid:'queued',notice_live:'busy'}
                    if mode=='center': expected.update({notice_old:'cooldown',notice_live:'offline'})
                    assert body=={'confirmed':True,'kind':mode,'durationSeconds':seconds,'text':notice_text,'agentIds':body['agentIds'],**({'track':True} if mode=='center' else {})}
                    assert sorted(body['agentIds'])==sorted(expected)
                    notices.append(body)
                    return route.fulfill(json=[dict(id=k,status=v,**({'batch':'4'*32} if mode=='center' and v=='queued' else {})) for k,v in reversed(list(expected.items()))])
                if path == internet_path and method == 'POST':
                    saved=fixtures[path]
                    body=route.request.post_data_json
                    assert saved['canEdit'] and set(body)=={'revision','enabled','overrides','confirm'}
                    assert body['confirm'] is True and type(body['enabled']) is bool
                    assert all(key in (pcid,'c'*32) and type(value) is bool for key,value in body['overrides'].items())
                    internet_requests.append(body)
                    if state.pop('internet_conflict',False):
                        saved['overrides']['c'*32]=False
                        saved['revision']+=1
                    if body['revision']!=saved['revision']:
                        return route.fulfill(status=409,json={'error':'Конфликт настроек'})
                    saved.update(revision=saved['revision']+1,enabled=body['enabled'],overrides=body['overrides'])
                    return route.fulfill(json=saved)
                if path == 'admin/guest-support/ai-stations' and method == 'GET':
                    active=fixtures['admin/guest-support/'+pcid]['enabled']
                    ai_row={'id':pcid,'name':'LAB-01','club':'Fixture','online':True,'enabled':active,'accountsEnabled':fixtures['admin/guest-support/'+pcid].get('accountsEnabled',False),'guestModeSupported':True,**fixtures['admin/guest-support/'+pcid+'/ai-profile']['state']}
                    current=fixtures['admin/guest-support/'+pcid+'/ai-profile']['runtime'] or {}
                    return route.fulfill(json=[{**ai_row,'runtime':current.get('state','loaded'),'runtimeProfile':'standard','runtimeAt':current.get('at'),'progress':current.get('progress'),'prepared':current.get('prepared'),'paused':current.get('paused')},
                       {**ai_row,'id':'c'*32,'name':'LAB-03','online':False,'enabled':False,'accountsEnabled':False,**bulk_guest_states.get('c'*32,{})},
                       {**ai_row,'id':'f'*32,'name':'FOREIGN','club':'Foreign','enabled':False,'accountsEnabled':False},
                       {**ai_row,'id':'invalid','name':'INVALID','enabled':False},
                       *([{**ai_row,'id':'d'*32,'name':'LAB-UNKNOWN','guestModeSupported':None,'accountsEnabled':False}] if state.get('bulk_guest_fixture') else [])])
                if path == 'admin/guest-support/'+pcid+'/ai-profile' and method == 'POST':
                    assert route.request.post_data_json=={'profile':'economy','automatic':False,'confirm':True}
                    fixtures[path]['state'].update(automatic=False,profile={'key':'economy','model':'qwen2.5-1.5b-instruct','context':2048,'input':1792,'output':128})
                    return route.fulfill(json=fixtures[path])
                if path == 'admin/diagnostics/ai-settings' and method == 'POST':
                    payload=route.request.post_data_json
                    if 'settings' in payload:
                        assert payload['settings']=={'model':'fixture-model','outputTokens':256,'timeoutSeconds':45,'style':'standard'}
                        assert payload['revision']==fixtures[path]['revision'] and payload['enabled'] and payload['confirm']
                        fixtures[path]['settings']=payload['settings']
                    else: assert payload=={'revision':fixtures[path]['revision'],'enabled':not fixtures[path]['enabled'],'confirm':True}
                    fixtures[path]={**fixtures[path],'enabled':payload['enabled'],'revision':payload['revision']+1}
                    return route.fulfill(json=fixtures[path])
                if path == 'admin/diagnostics/ai-ask' and method == 'POST':
                    assert fixtures['admin/diagnostics/ai-settings']['enabled']
                    assert route.request.post_data_json=={'question':'Проверить FPS','confirmLocal':True,'stationId':pcid,'gameKey':'cs2'}
                    return route.fulfill(json={'answer':'Fixture: недостаточно данных. <script>bad()</script>','evidence':[{'source':'performance','data':{'fps':None,'samples':0}}],'modelGenerated':True,'verified':False,'readOnly':True})
                if path == 'admin/guest-accounts/end-session' and method == 'POST':
                    assert route.request.post_data_json=={'profileId':'1'*32,'sessionId':'2'*32,'confirmed':True}
                    fixtures['admin/guest-accounts'][0]['session']=None
                    return route.fulfill(status=204)
                if path == 'admin/game-rooms/presets' and method == 'POST':
                    payload=route.request.post_data_json
                    assert payload['name']=='LAN preset' and payload['game']=='cs2' and 'hostId' not in payload,payload
                    preset={**payload,'id':'f'*32,'updated':now}
                    fixtures['admin/game-rooms/presets']=[preset]
                    return route.fulfill(json=preset)
                if path == 'admin/game-rooms/invite' and method == 'POST':
                    payload=route.request.post_data_json
                    assert payload=={'hostId':pcid,'targetIds':['b'*32],'confirmed':True},payload
                    room_actions.append(('invite',payload))
                    return route.fulfill(status=204)
                if path == 'admin/game-rooms/control-action' and method == 'POST':
                    payload=route.request.post_data_json
                    assert payload=={'hostId':pcid,'action':'close','confirmed':True},payload
                    room_actions.append(('close',payload))
                    fixtures['admin/game-rooms/control']['rooms']=[r for r in fixtures['admin/game-rooms/control']['rooms'] if r['hostId']!=pcid]
                    return route.fulfill(status=204)
                if path == 'admin/game-rooms/match-action' and method == 'POST':
                    payload=route.request.post_data_json
                    assert payload=={'hostId':pcid,'instance':'e'*32,'action':'restart','map':None,'value':None,'password':'fixture','confirmed':True},payload
                    return route.fulfill(json={'state':'sent','action':'restart','detail':'Тестовый ответ'})
                if path == 'admin/game-rooms/prepare' and method == 'POST':
                    payload=route.request.post_data_json
                    assert payload['hostId']==pcid and payload['targetIds']==['b'*32] and payload['game']=='cs2' and payload['autoStart'] is True,payload
                    assert payload['autoPort'] is True
                    assert payload['preset']['cs2']['mode']=='competitive'
                    assert payload['teams']==[{'stationId':pcid,'team':'a'},{'stationId':'b'*32,'team':'b'}],payload
                    plan={**payload,'id':'d'*32,'expires':now}
                    fixtures['admin/game-rooms/control']['preparations']=[{'plan':plan,'state':'pending','invited':0,'launchState':'waiting'}]
                    return route.fulfill(json=plan)
                if path == 'admin/agents/'+pcid+'/hardware/preparation-recheck' and method == 'POST':
                    assert route.request.post_data_json=={'confirm':True}
                    station['jobs']=[dict(id='c'*32,kind='preparation-recheck',state='completed',created=now)]
                    return route.fulfill(json=[{'id':pcid,'status':'queued','jobId':'c'*32}])
                if path == 'admin/agents/'+pcid+'/jobs/'+'b'*32+'/cancel' and method == 'POST':
                    query=urlparse(route.request.url).query
                    if query:
                        assert query=='active=true'
                        job=next(j for j in station['jobs'] if j['id']=='b'*32)
                        assert job['state']=='delivered' and not job.get('cancelRequested')
                        job.update(cancelRequested=True,cancelledBy='fixture',progress='Проверка · 62%')
                        return route.fulfill(json=job)
                    job=next(j for j in station['jobs'] if j['id']=='b'*32)
                    assert job['state']=='queued'
                    job.update(state='cancelled',result='Отменено администратором до доставки.',cancelledBy='fixture')
                    return route.fulfill(json=job)
                if path == 'admin/station-policies' and method=='POST':
                    body=route.request.post_data_json
                    if body.get('installUcal'):
                        assert body=={'agentIds':[pcid,'d'*32],'confirm':True,'installUcal':True,'confirmInstallation':True},body
                        policy_requests.append(body)
                        fixtures[path]=[{'id':id,'planId':f'{index:032x}','created':now,'steps':[
                            {'kind':'update-keyboard-install','state':'waiting'}]} for index,id in enumerate(body['agentIds'],1)]
                        return route.fulfill(json=[{'id':p['id'],'planId':p['planId'],'status':'accepted'} for p in fixtures[path]])
                    assert body['confirm'] is True and body['agentIds']==[pcid],body
                    assert sorted((b['key'],b['state']) for b in body['browsers'])==[
                        ('chrome','forced'),('edge','forced'),('firefox','forced'),('yandex','forced')],body
                    assert body['pcColor'].lower()=='#38d6ff' and body['mouseColor'].lower()=='#ff405f',body
                    assert body['dramColor']=='#AAFF00' and body['keyboardColor']=='#654321',body
                    policy_requests.append(body)
                    plan_id='f'*32
                    fixtures[path]=[{'id':pcid,'planId':plan_id,'created':now,'steps':[
                        {'kind':'browser-all-force','state':'waiting'},
                        {'kind':'rgb-pc','color':body['pcColor'],'state':'waiting'},
                        {'kind':'rgb-msi-dram','color':body['dramColor'],'state':'waiting'},
                        {'kind':'rgb-keyboard-persist','color':body['keyboardColor'],'state':'waiting'},
                        {'kind':'rgb-mouse','color':body['mouseColor'],'state':'waiting'}]}]
                    return route.fulfill(json=[{'id':pcid,'status':'accepted','planId':plan_id}])
                if path == 'admin/desktop/rollout' and method=='POST' and route.request.post_data_json.get('agentIds')==[pcid]:
                    body=route.request.post_data_json
                    assert body['agentIds']==[pcid] and body['confirm'] is True and 'waitForAgent' not in body
                    assert not body.get('sourceId') and not body.get('capturedAt') and not body.get('includeContent')
                    assert body['background']['target']=='desktop' and body['background']['jpeg'].startswith('/9j/')
                    policy_wallpapers.append(body)
                    return route.fulfill(status=204)
                if path == 'admin/desktop/rollout' and method=='POST':
                    body=route.request.post_data_json
                    assert body['agentIds']==['d'*32] and body['sourceId']==pcid
                    if body.get('exact'):
                        expected={'sourceId':pcid,'capturedAt':fixtures['admin/desktop/layouts']['profiles'][0]['capturedAt'],'agentIds':['d'*32],
                                  'includeContent':True,'exact':True,'confirm':True,
                                  'alignToGrid':False if state.get('desktop_exact') and not body.get('background') else True}
                        if body.get('background'):
                            assert body['background']['target']=='both' and body['background']['jpeg'].startswith('/9j/')
                            expected['background']=body['background']
                            state['desktop_sent']=True
                        elif state.get('desktop_exact'):
                            expected['profileBackgrounds']='both'
                            state['desktop_exact_repeat']=True
                        assert body==expected,body
                        state['desktop_exact']=True
                        fixtures['admin/desktop/layouts']['tasks']=[
                            dict(id='f'*32,agentId='d'*32,kind='apply-content-exact',
                                 state='completed',createdAt=now,summary='test-sync-result'),
                            dict(id='b'*32,agentId='d'*32,kind='apply-content',
                                 state='partial',createdAt=now,summary='test-copy-partial')]
                        return route.fulfill(status=204)
                    assert body['confirm'] and not body['applySource'] and not body['quarantineMissing']
                    if body.get('profileBackgrounds'):
                        assert not body.get('background') and 'waitForAgent' not in body
                        assert body['profileBackgrounds']=='lock' and body['skipGrid'] and 'excludeIcons' not in body and 'alignToGrid' not in body
                        state['saved_images_sent']=True
                        return route.fulfill(status=204)
                    assert body['background']['target']=='both' and body['background']['jpeg'].startswith('/9j/')
                    state['desktop_sent']=True
                    return route.fulfill(status=204)
                if path == 'admin/desktop/layouts/delete' and method=='POST':
                    payload=route.request.post_data_json
                    assert payload=={'sourceId':pcid,'capturedAt':profile['capturedAt'],'confirm':True}
                    state['desktop_delete_calls']=state.get('desktop_delete_calls',0)+1
                    if state.get('desktop_delete_conflict'):
                        return route.fulfill(status=409,json={'error':'Эталон изменился или снимается. Обновите список перед удалением.'})
                    fixtures['admin/desktop/layouts']['profiles']=[p for p in fixtures['admin/desktop/layouts']['profiles'] if p['sourceId']!=payload['sourceId']]
                    return route.fulfill(status=204)
                if path == 'admin/desktop/capture' and method=='POST':
                    if route.request.post_data_json.get('includeFolders'):
                        assert route.request.post_data_json=={'sourceId':pcid,'includeContent':True,'includeFolders':True,
                                                              'confirm':True,'captureBackgrounds':'both'}
                        state['folder_capture']=True
                        return route.fulfill(status=204)
                    if 'captureBackgrounds' in route.request.post_data_json:
                        assert route.request.post_data_json=={'sourceId':pcid,'includeContent':True,'confirm':True,'captureBackgrounds':'both'}
                        state['photo_capture']=True
                        return route.fulfill(status=204)
                    assert route.request.post_data_json=={'sourceId':pcid,'includeContent':True,'confirm':True,'refreshMetadata':True,'capturedAt':now}
                    state['desktop_refreshed']=True
                    return route.fulfill(status=204)
                if path == 'admin/desktop/edit' and method=='POST':
                    payload=route.request.post_data_json
                    assert payload['sourceId']==pcid and payload['icons'][0]=={'key':'Steam.lnk','x':152,'y':100,'newKey':'Игры.lnk','target':r'D:\Launchers\EA\EA.exe'}
                    assert len(payload['icons'])==3 and payload['icons'][1]=={'key':'Apex.lnk','x':169,'y':267}
                    assert payload['folders']==[{'key':'Наборы','x':479,'y':146},{'key':'Папка','x':831,'y':399}]
                    assert payload['icons'][2]['target']=='steam://rungameid/730'
                    return route.fulfill(json={})
                if path == 'admin/gta6' and method=='GET' and state.get('deny_gta_settings'):
                    return route.fulfill(status=403)
                if path=='admin/gta6' and method=='GET' and urlparse(route.request.url).query:
                    key=parse_qs(urlparse(route.request.url).query)['stationId'][0]
                    assert key in (pcid,'b'*32)
                    options=fixtures['admin/gta6']
                    if state.get('old_menu_api'):
                        return route.fulfill(json=options)
                    language=vice_station_languages.get(key,'inherit')
                    return route.fulfill(json={**options,'stationId':key,'stationLanguage':language,
                        'effectiveLanguage':options['viceLinkLanguage'] if language=='inherit' else language})
                if path=='admin/gta6/lan/station' and method=='POST':
                    assert fixtures[trust_path]['owner']
                    payload=route.request.post_data_json
                    options=fixtures['admin/gta6']
                    key=payload['stationId']
                    language=payload['language']
                    assert key in (pcid,'b'*32)
                    assert language in ('inherit','keep','en','ar') or (language=='ru' and options['viceLinkRussian'])
                    assert payload=={'stationId':key,'language':language,'expectedLanguage':vice_station_languages.get(key,'inherit'),
                        'expectedClubLanguage':options['viceLinkLanguage'],'confirmed':True}
                    if state.get('menu_conflict'):
                        return route.fulfill(status=409)
                    vice_station_writes.append((key,language))
                    vice_station_languages[key]=language
                    return route.fulfill(status=204)
                if path in ('admin/gta6','admin/gta6/lan') and method=='POST':
                    assert fixtures[trust_path]['owner']
                    options=fixtures['admin/gta6']
                    if path=='admin/gta6':
                        assert route.request.headers['content-type']=='application/zip'
                        assert route.request.post_data_buffer==starter
                        options['baseSha256']=slot_sha
                    elif 'language' in route.request.post_data_json:
                        code=route.request.post_data_json['language']
                        assert code in ('keep','en','ar') or (code=='ru' and options['viceLinkRussian'])
                        assert route.request.post_data_json=={'language':code,'expectedLanguage':options['viceLinkLanguage'],'confirmed':True}
                        options['viceLinkLanguage']=code
                    else:
                        enabled=not options['viceLink']
                        assert route.request.post_data_json=={'enabled':enabled,'confirmed':True}
                        options['viceLink']=enabled
                    gta_changes.append(path)
                    return route.fulfill(status=204)
                if path == 'admin/jobs/batch' and method == 'POST':
                    payload = route.request.post_data_json
                    if state.get('mass_gta_fixture') and payload['kind']=='app-open-gta6':
                        assert payload=={'agentIds':[pcid,'b'*32],'kind':'app-open-gta6','confirmInstallation':False},payload
                        commands.append(payload)
                        fixtures['admin/agents'][0]['jobs']=[dict(id='e'*32,kind='app-open-gta6',state='queued',created=now)]
                        return route.fulfill(json=[{'id':'b'*32,'status':'busy','jobId':None},{'id':pcid,'status':'queued','jobId':'e'*32}])
                    if 'waitForDesktop' in payload:
                        kind=payload['kind']
                        extra={'update-ghub':{},'update-nvidia-driver':{'confirmNvidiaBundle':True},
                               'update-nvidia-app':{'confirmNvidiaAppTerms':True}}[kind]
                        assert payload=={'agentIds':[pcid],'kind':kind,'waitForDesktop':True,'confirmInstallation':True,**extra},payload
                        commands.append(payload)
                        station['jobs']=[dict(id='b'*32,kind=kind,state='queued',created=now,waitForDesktop=True,
                            progress='Ожидаем завершения игры и готовности рабочего стола. Срок ожидания — 30 минут.')]
                        return route.fulfill(json=[{'id':pcid,'status':'queued','jobId':'b'*32}])
                    if payload['kind'] in ('rgb-keyboard','rgb-keyboard-persist','rgb-keyboard-restore'):
                        color={} if payload['kind']=='rgb-keyboard-restore' else {'color':'#123ABC'}
                        if payload['kind']=='rgb-keyboard-persist' and payload.get('color')=='#38d6ff':
                            color={'color':'#38d6ff'}
                        assert payload=={'agentIds':[pcid],'kind':payload['kind'],**color},payload
                        commands.append(payload)
                        if state.pop('reject_keyboard_color',False):
                            return route.fulfill(json=[{'id':pcid,'status':'busy'}])
                        job=f'{len(commands):032x}'
                        fixtures['admin/agents'][0]['jobs']=[dict(id=job,kind=payload['kind'],state='completed',
                            created=now,result='Тестовый результат '+payload['kind'],**color)]
                        return route.fulfill(json=[{'id':pcid,'status':'queued','jobId':job}])
                    if payload['kind']=='update-keyboard-install':
                        assert payload=={'agentIds':[pcid],'kind':'update-keyboard-install','confirmInstallation':True,'confirmServicing':True}
                        commands.append(payload)
                        job=f'{len(commands):032x}'
                        fixtures['admin/agents'][0]['jobs']=[dict(id=job,kind=payload['kind'],state='completed',
                            created=now,result='Тестовый результат проверки Redragon 2.0')]
                        return route.fulfill(json=[{'id':pcid,'status':'queued','jobId':job}])
                    assert payload['agentIds'] == [pcid] and payload['kind'] in ('app-open-steam','app-open-vodka','app-open-gta6','app-open-gta6-plus','app-discord','fix-faceit-ac','rgb-setup-ghub','rgb-setup-msi','agent-fullscreen','restart-firmware','rgb-msi-board','rgb-msi-dram','rgb-mouse','update-rgb-sdk','update-software-scan','update-nvidia-driver','update-nvidia-app','browser-all-force','browser-all-normal','browser-edge-force','browser-edge-normal','browser-overrides')
                    if payload['kind']=='update-nvidia-driver':
                        assert payload['confirmInstallation'] is True and payload['confirmNvidiaBundle'] is True
                    else:
                        assert 'confirmNvidiaBundle' not in payload
                    if payload['kind']=='update-nvidia-app':
                        assert set(payload)=={'agentIds','kind','confirmInstallation','confirmNvidiaAppTerms'}
                        assert payload['confirmInstallation'] is True and type(payload['confirmNvidiaAppTerms']) is bool
                    else:
                        assert 'confirmNvidiaAppTerms' not in payload
                    if payload['kind'] in ('app-open-vodka','app-open-gta6','app-open-gta6-plus'):
                        assert set(payload)=={'agentIds','kind','confirmInstallation'} and payload['confirmInstallation'] is False
                    if payload['kind'] in ('rgb-msi-board','rgb-msi-dram','rgb-mouse'):
                        assert payload['color']=='#38d6ff'
                    if payload['kind']=='rgb-mouse':
                        assert payload['confirmGHubBeforeMouse'] and payload['confirmInstallation']
                    if payload['kind'] in ('update-rgb-sdk','fix-faceit-ac'): assert payload['confirmInstallation'] is True and payload['color'] is None
                    if payload['kind']=='update-software-scan': assert payload['confirmInstallation'] is True
                    if payload['kind']=='browser-overrides':
                        assert payload['browserChanges']==[{'key':'edge','state':'disabled'},{'key':'chrome','state':'forced'}]
                    elif payload['kind'].startswith('browser-'):
                        _,target,mode=payload['kind'].split('-')
                        station['browserModes']=[{**b,'state':('forced' if mode=='force' else 'normal') if target in ('all',b['key']) else b['state']} for b in station['browserModes']]
                    commands.append(payload)
                    # Only the queue/terminal scenario opts into an explicit, stable job lifetime.
                    # Other fixtures (including immediate refusal and later cancellation) stay unchanged.
                    if payload['kind']=='app-open-gta6' and (queued:=state.pop('launcher_queue_fixture',None)) is not None:
                        assert queued['kind']==payload['kind'] and queued['state']=='queued'
                        assert re.fullmatch(r'[a-f0-9]{32}',queued['id'])
                        station['jobs']=[queued]
                        return route.fulfill(json=[{'id':pcid,'status':'queued','jobId':queued['id']}])
                    job='b'*32 if len(commands)==1 else f'{len(commands):032x}'
                    if payload['kind']=='update-software-scan':
                        fixtures['admin/agents/'+pcid+'/software']['sample']['scanJobId']=job
                    if len(commands)>1:
                        station['jobs']=[dict(id=job,kind=payload['kind'],state='completed',created=now)]
                        if payload['kind']=='app-discord': fixtures['admin/agents'][0]['jobs']=station['jobs']
                    if payload['kind']=='app-open-gta6-plus':
                        job='5'*32
                        station['jobs']=[dict(id=job,kind=payload['kind'],state='queued',created=now)]
                    if payload['kind']=='app-open-gta6' and state.pop('refuse_gta',False):
                        job='6'*32
                        station['jobs']=[dict(id=job,kind='app-open-gta6',state='declined',created=now,result='Отказ запуска · нет доверия к сборке.'),
                                         dict(id='7'*32,kind='app-open-gta6',state='completed',created=now,result='Чужой результат.')]
                    return route.fulfill(json=[{'id':pcid,'status':'queued','jobId':job}])
                permissions={'config':'enabled','accounts':'accountsEnabled','desktop-widget':'desktopWidget','network':'networkTools','ui-automation':'uiAutomation','display-changes':'displayChanges','peripheral-changes':'peripheralChanges','window-exploration':'windowExploration'}
                if method=='POST' and path.startswith('admin/guest-support/') and path.split('/')[-1] in permissions:
                    enabled=route.request.post_data_json['enabled']
                    ids=route.request.post_data_json['agentIds']
                    assert type(enabled) is bool and route.request.post_data_json == {'agentIds':ids,'enabled':enabled,'confirmed':True}
                    assert ids==[pcid] or (state.get('bulk_guest_fixture') and set(ids)<=set([pcid,'c'*32]) and len(set(ids))==len(ids) and path in ('admin/guest-support/config','admin/guest-support/accounts','admin/guest-support/network'))
                    assert enabled or path in ('admin/guest-support/config','admin/guest-support/accounts','admin/guest-support/network','admin/guest-support/desktop-widget')
                    guest_policy_requests.append((path,route.request.post_data_json))
                    for target in ids:
                        if target==pcid: fixtures['admin/guest-support/'+pcid][permissions[path.split('/')[-1]]]=enabled
                        else: bulk_guest_states.setdefault(target,{})[permissions[path.split('/')[-1]]]=enabled
                    fixtures['admin/guest-support/enabled-stations']=[{**station,**fixtures['admin/guest-support/'+pcid]}] if fixtures['admin/guest-support/'+pcid]['enabled'] else []
                    return route.fulfill(status=204)
                if path == 'admin/releases/retry' and method == 'POST':
                    body=route.request.post_data_json
                    assert state.get('rollout_fixture') and body['confirm'] is True and len(body['targets'])==1
                    target=next(t for t in fixtures['admin/releases']['targets'] if t['id']==body['targets'][0]['id'])
                    assert body['targets'][0]=={k:target[k] for k in ('id','version','state','updated','attemptId')}
                    assert target['state']=='failed' and target['attemptConfirmed'] is True
                    release_retry_requests.append(body);target.update(state='queued',attemptConfirmed=False,detail='Повтор в очереди')
                    return route.fulfill(status=204)
                if path == 'admin/bootstrap/defaults' and method == 'POST':
                    payload = route.request.post_data_json
                    assert payload == {'club':'Fixture','agentUser':'USER','releasePublicKey':None,'ssh':{'adminUser':'operator','publicKey':'ssh-ed25519 fixture-public','allowPreviewMsi':False,'useGitHubPackage':False},'autoRefreshSshLogin':state.get('ssh_refresh_opt_in',True),'autoLegacyMigration':True}, payload
                    fixtures['admin/bootstrap'].update(defaults=payload,automaticSshReady=True,suggestions=None)
                    return route.fulfill(status=204)
                if path == 'admin/bootstrap/ssh-identity' and method == 'POST':
                    assert route.request.post_data_json == {'confirm':True}
                    return route.fulfill(status=409,json={'error':'Проверьте права каталога SSH.','code':'trust-permissions'})
                if path == 'admin/storage/preview' and method == 'GET':
                    return route.fulfill(json={'kind':'text','content':'<script>plain text</script>','bytes':27})
                if path == 'admin/storage/trash-action' and method == 'POST':
                    assert route.request.post_data_json=={'id':'c'*32,'action':'restore','confirmed':True}
                    fixtures['admin/storage/trash']['entries']=[]
                    return route.fulfill(status=204)
                if path=='admin/lan/label' and method=='POST':
                    req=route.request.post_data_json
                    assert req['ip']=='192.168.9.2' and req['label'] in ('Стойка 1','')
                    fixtures['admin/lan']['hosts'][0]['label']=req['label']
                    return route.fulfill(json={'ok':True})
                if path=='admin/storage/files' and method=='GET':
                    folder=parse_qs(urlparse(route.request.url).query).get('path',[''])[0]
                    dirs={'':['Пакеты','F5-DeviceOps'],'Пакеты':['Steam']}.get(folder,[])
                    rows=[dict(name=d,directory=True,bytes=None,modified=now) for d in dirs]
                    if not folder:
                        rows+=fixtures[path]['entries']
                    return route.fulfill(json=dict(path=folder,entries=rows,truncated=False))
                if path == 'admin/storage/file-action' and method == 'POST':
                    payload=route.request.post_data_json
                    if payload['action']=='copy':
                        assert payload['path']=='example.txt' and payload['destination']=='Пакеты/Steam/example.txt',payload
                        return route.fulfill(status=204)
                    if payload['action']=='rename':
                        assert payload=={'path':'example.txt','action':'rename','destination':'renamed.txt','expectedModified':now,'directory':False,'confirmed':True},payload
                        fixtures['admin/storage/files']['entries'][0]['name']='renamed.txt'
                    else:
                        assert payload=={'path':'renamed.txt','action':'delete','destination':None,'expectedModified':now,'directory':False,'confirmed':True},payload
                        fixtures['admin/storage/files']['entries']=[]
                    return route.fulfill(status=204)
                if path in ('admin/storage/discovery','admin/storage/defaults'):
                    nas_requests.append(path)
                if path == 'admin/storage' and method == 'DELETE':
                    assert parse_qs(urlparse(route.request.url).query) == {'club':['Fixture']}
                    state['saved'] = False
                    return route.fulfill(status=204)
                if path == 'admin/storage/default' and method == 'POST':
                    state['saved'] = True
                    return route.fulfill(status=204)
                if path == 'admin/storage' and method == 'GET':
                    config = {'club':'Fixture','root':'Диск сервера · club-files/fixture','user':'','local':True,'updated':now}
                    if state['saved']:
                        config.update(root=nasroot,user='fixture',local=False)
                    return route.fulfill(json=[config])
                if method == 'GET' and path=='admin/agents' and state.get('hold_fleet_reads'):
                    held_fleet.append(route)
                    return
                if method == 'GET' and path in fixtures:
                    return route.fulfill(json=fixtures[path])
                if method == 'GET' and re.fullmatch(r'admin/agents/[a-f0-9]{32}/legacy-transition',path):
                    station_id=path.split('/')[2]
                    assert any(a['id']==station_id for a in fixtures['admin/agents']),path
                    return route.fulfill(json={'state':'not-required','target':'1.4.10','failures':0,'updatedAt':None,'detail':'','automatic':True,'canReset':False})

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
            def reject_browser_dialog(dialog):
                errors.append('Unexpected native browser dialog: '+dialog.type)
                dialog.dismiss()
            page.on('dialog',reject_browser_dialog)
            # Keep the isolated fixture's auto-accept behavior for routine
            # confirmations. Specific sensitive operations opt out below.
            page.add_init_script("""new MutationObserver(()=>{
                const dialog=document.querySelector('dialog.action-dialog[open]')
                if(!dialog||window.reviewAction||dialog.querySelector('textarea'))return
                dialog.querySelector('.dialog-accept').click()
            }).observe(document,{subtree:true,attributes:true,attributeFilter:['open']})""")
            approval=page.locator('dialog.action-dialog[open]')
            def review_action(activate,*phrases):
                page.evaluate('window.reviewAction=true')
                activate()
                for phrase in phrases:expect(approval).to_contain_text(phrase)
                expect(approval.get_by_role('button',name='Отмена')).to_be_focused()
                approval.screenshot(path=str(root/'react-ux-confirm.png'))
                approval.get_by_role('button',name='Подтвердить').click()
                expect(approval).to_have_count(0)
                page.evaluate('window.reviewAction=false')
            page.goto(f'http://127.0.0.1:{server.server_port}/react/')
            page.get_by_role('heading', name='Вход в F5 DeviceOps').wait_for()
            for width in [1440,390,320]:
                page.set_viewport_size({'width':width,'height':845})
                assert page.evaluate('() => document.documentElement.scrollWidth <= innerWidth'), width
                page.screenshot(path=str(root/f'react-ux-login-{width}.png'))
            page.set_viewport_size({'width':1440,'height':850})
            page.locator('input[name=login]').fill('fixture')
            page.locator('input[name=secret]').fill('test-only')
            page.get_by_role('button', name='Войти').click()
            page.get_by_role('button',name='LAB-01 · открыть компьютер',exact=True).wait_for()
            page.get_by_text('SignalR · в сети',exact=True).wait_for()
            # One submission, mixed evidence. Counters stay global while filtering the receipt locally.
            def verify_batch_results():
                original = fixtures['admin/agents']
                sample = [{**station, 'jobs': [], 'name': f'LAB-{i:02}', 'id': f'{i:032x}'} for i in range(1, 13)]
                fixtures['admin/agents'] = sample
                posts = []

                def mixed_batch(route):
                    body = route.request.post_data_json
                    posts.append(body)
                    results = []
                    for i, st in enumerate(sample, 1):
                        if i == 5:
                            results.append(dict(id=st['id'], status='busy', jobId=None))
                            continue
                        job_id = f'{100+i:032x}'
                        status = {2:'delivered', 4:'failed', 9:'queued', 11:'delivered'}.get(i, 'completed')
                        detail = {'completed':'Окно агента открыто', 'failed':'Не удалось открыть окно. Проверьте сеанс Windows.'}
                        st['jobs'] = [dict(id=job_id, kind=body['kind'], state=status, created=now, result=detail.get(status))]
                        results.append(dict(id=st['id'], status='queued', jobId=job_id))
                    route.fulfill(json=results)

                page.route('**/admin/jobs/batch', mixed_batch)
                page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                expect(page.locator('.fleet-tile')).to_have_count(12, timeout=8000)
                for st in sample:
                    page.get_by_role('button', name=st['name']+' · открыть компьютер', exact=True).press('Space')
                page.get_by_role('button', name='К командам · 12', exact=True).click()
                picker = page.locator('.command-picker')
                picker.get_by_role('button', name='Рабочий стол', exact=True).click()
                picker.get_by_role('button', name='Открыть агент', exact=True).click()
                issue = page.get_by_role('button', name='Выполнить · 12 ПК', exact=True)
                review_action(issue.click, 'Открыть агент', 'LAB-01', 'LAB-12')
                report = page.get_by_role('region', name='Результат отправки')
                entries = report.locator('.batch-result')
                filters = report.get_by_role('group', name='Фильтр результатов')
                progress = report.get_by_role('progressbar', name='Общий прогресс')
                expect(progress).to_have_attribute('aria-valuenow', '9', timeout=8000)
                expect(progress).to_have_attribute('aria-valuemax', '12')
                expect(report.locator('[data-state=completed] progress')).to_have_count(0)
                page.get_by_role('button', name='К результатам', exact=True).press('Enter')
                expect(report.get_by_role('heading')).to_be_focused()
                for width in (1440, 1104, 768, 360):
                    page.set_viewport_size({'width':width, 'height':850})
                    assert report.evaluate("""n=>[n,...n.querySelectorAll('.batch-counters,.batch-result,.batch-tools')]
                        .every(el=>el.scrollWidth<=el.clientWidth+1)"""), width
                    if width == 1440:
                        report.screenshot(path=str(root/'react-ux-batch-results.png'), animations='disabled')
                page.set_viewport_size({'width':1440, 'height':850})
                scroller = report.get_by_role('region', name='Результаты по станциям')
                scroller.focus()
                expect(scroller).to_be_focused()
                filters.get_by_role('button', name='Сбои и отказы 2').press('Space')
                expect(entries).to_have_count(2)
                expect(entries.first).to_contain_text('LAB-04 · Ошибка')
                expect(entries.last).to_contain_text('LAB-05 · Занят')
                expect(progress).to_have_attribute('aria-valuenow', '9')
                expect(report.get_by_role('button', name='Открыть ПК · LAB-05')).to_be_enabled()
                page.context.grant_permissions(['clipboard-read','clipboard-write'])
                report.get_by_role('button', name='Скопировать имена видимых ПК · 2').click()
                expect(report.get_by_text('Скопировано', exact=True)).to_be_visible()
                assert page.evaluate('navigator.clipboard.readText()') == 'LAB-04, LAB-05'
                page.context.clear_permissions()
                filters.get_by_role('button', name='В работе 3').click()
                expect(entries).to_have_count(3)
                for i in (2,9,11):
                    sample[i-1]['jobs'][0]['state'] = 'completed'
                page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                expect(entries).to_have_count(0, timeout=8000)
                expect(report.get_by_text('В очереди и в работе заданий нет.')).to_be_visible()
                expect(filters.get_by_role('button', name='В работе 0')).to_have_attribute('aria-pressed', 'true')
                expect(report.locator('.batch-copy')).to_have_count(0)
                filters.get_by_role('button', name='Все 12').click()
                def offline(route):
                    route.fulfill(status=503, json={'error':'offline'})
                page.route('**/admin/agents', offline)
                page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                expect(progress).to_have_attribute('aria-valuenow', '1', timeout=8000)
                expect(report.locator('[data-state=stale]')).to_have_count(11)
                expect(report.locator('.batch-actions')).to_have_count(0)
                expect(report).not_to_contain_text('Окно агента открыто')
                page.unroute('**/admin/agents', offline)
                page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                expect(progress).to_have_attribute('aria-valuenow', '12', timeout=8000)
                assert len(posts) == 1 and posts[0]['kind'] == 'agent-fullscreen'
                assert posts[0]['agentIds'] == [st['id'] for st in sample]
                page.unroute('**/admin/jobs/batch', mixed_batch)
                fixtures['admin/agents'] = original
                page.goto(f'http://127.0.0.1:{server.server_port}/react/')
                page.get_by_role('button', name='LAB-01 · открыть компьютер', exact=True).wait_for()
                page.get_by_text('SignalR · в сети', exact=True).wait_for()

            verify_batch_results()

            # The sidebar brand, active fill, accent and geometry must be route invariant.
            sidebar=page.locator('.sidebar')
            nav_link=sidebar.get_by_role('link',name='Рабочие станции',exact=True)
            active_style=lambda link:link.evaluate('''el=>{const s=getComputedStyle(el),b=getComputedStyle(el,'::before'),r=el.getBoundingClientRect(),icon=el.querySelector('svg').getBoundingClientRect();return [s.backgroundColor,s.color,s.boxShadow,s.borderInlineStartColor,s.backgroundImage,s.backgroundSize,s.backgroundPosition,r.width,r.height,Math.abs(r.top+r.height/2-icon.top-icon.height/2)]}''')
            brand_color=lambda:sidebar.locator('.brand>b').evaluate('el=>getComputedStyle(el).backgroundColor')
            baseline_nav=active_style(nav_link)
            assert baseline_nav[2]=='none' and baseline_nav[5]=='2px 18px' and baseline_nav[6]=='3px 50%' and baseline_nav[-1]<=1
            base_brand=brand_color()
            sidebar.screenshot(path=str(root/'react-ux-sidebar-fleet.png'),animations='disabled')
            action_link=sidebar.get_by_role('link',name='Действия на ПК',exact=True)
            action_link.click()
            expect(action_link).to_have_attribute('aria-current','page')
            expect(action_link).to_have_css('background-color',baseline_nav[0])
            expect(action_link).to_have_css('color',baseline_nav[1])
            actual_nav=active_style(action_link)
            assert actual_nav==baseline_nav and brand_color()==base_brand, (baseline_nav,actual_nav,base_brand,brand_color())
            sidebar.screenshot(path=str(root/'react-ux-sidebar-actions.png'),animations='disabled')
            # Both navigation hubs align to the full shared page container, not a short left column.
            for hub,label in [('club','Настройки клуба'),('admin','Администрирование')]:
                page.set_viewport_size({'width':1616,'height':610})
                sidebar.get_by_role('link',name=label,exact=True).click()
                directory=page.locator('.task-directory')
                expect(directory).to_be_visible()
                for width in (1616,992,390):
                    page.set_viewport_size({'width':width,'height':610 if width==1616 else 825})
                    page.screenshot(path=str(root/f'react-ux-settings-{hub}-{width}.png'),animations='disabled')
                    actual=directory.bounding_box(); content=page.locator('.page-content').bounding_box()
                    assert abs(actual['x']-content['x'])<2 and abs(actual['width']-content['width'])<3,(hub,width,actual,content)
                    assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),(hub,width)
                    assert directory.evaluate('''d=>Array.from(d.querySelectorAll('a')).every(a=>{const r=a.getBoundingClientRect(),icon=a.querySelector(':scope>span').getBoundingClientRect(),text=a.querySelector(':scope>div').getBoundingClientRect(),arrow=a.querySelector(':scope>svg').getBoundingClientRect();return icon.right<=text.left+1&&text.right<=arrow.left+1&&arrow.right<=r.right+1&&r.height<=110&&a.scrollWidth<=a.clientWidth+1;})'''),(hub,width)
                page.set_viewport_size({'width':1616,'height':610})
            page.set_viewport_size({'width':1440,'height':850})
            nav_link.click()
            expect(nav_link).to_have_attribute('aria-current','page')
            # Three station surfaces use the same set of recipients. Choosing a
            # design, inspecting a seat or pressing Escape must never dispatch a job.
            def design(advanced,quick):
                page.locator('.header-actions .design-button').click()
                dialog=page.locator('.design-dialog[open]')
                for mode,choice in [('Расширенный',advanced),('Простой',quick)]:
                    dialog.get_by_role('button',name=mode,exact=True).click()
                    dialog.get_by_role('button',name=choice,exact=True).click()
                with page.expect_response(lambda r:r.url.endswith('/accounts/me/workspace')):
                    dialog.get_by_role('button',name='Сохранить',exact=True).click()
            def sweep(first,last):
                a,b=first.bounding_box(),last.bounding_box()
                page.mouse.move(a['x']+a['width']/2,a['y']+a['height']/2)
                page.mouse.down()
                # A single large move must include every station it crosses.
                page.mouse.move(b['x']+b['width']/2,b['y']+b['height']/2)
                page.mouse.up()
            def picked(count):
                expect(page.locator('.fleet-body [data-pick-open][aria-pressed=true]')).to_have_count(count)
            previous=fixtures['admin/agents']
            previous_map=fixtures.get('admin/club-map')
            fixtures['admin/agents']=[{**station,'name':f'LAB-{i:02}','id':f'{i:032x}'} for i in range(1,13)]
            fixtures['admin/club-map']={'seats':[],'zones':[]}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            station_buttons=page.locator('.fleet-tile-main')
            expect(station_buttons).to_have_count(12,timeout=9000)
            pulse=page.locator('.fleet-pulse')
            expect(pulse).to_have_attribute('data-fresh','true')
            expect(pulse.get_by_role('img')).to_have_attribute('aria-label',re.compile('Полная связь: 12'))
            assert pulse.locator('svg rect[data-segment=full]').get_attribute('width')=='1000'

            # Sorting by live status is an explicit snapshot; later telemetry updates the row, not its position.
            stable_previous=fixtures['admin/agents']
            id1,id2,id3=(f'{i:032x}' for i in (1,2,3))
            def set_offline(offline):
                fixtures['admin/agents']=[{**r,'online':r['id']!=offline,'serviceOnline':r['id']!=offline} for r in stable_previous]
                page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                expect(page.locator(f'.fleet-tile[data-pick-id="{offline}"]')).to_have_attribute('data-connection','offline')
            set_offline(id1)
            toggle=page.locator('.fleet-list .toggle-filters')
            toggle.click()
            sort_control=page.locator('.fleet-filter-fields').get_by_role('combobox',name='Сортировка',exact=True)
            sort_control.click()
            page.get_by_role('option',name='Проблемы связи',exact=True).click()
            page.locator('.fleet-filter-fields').get_by_role('button',name='Готово').click()
            expect(page.locator('.fleet-tile').first).to_have_attribute('data-pick-id',id1)
            row_order=lambda:page.locator('.fleet-tile').evaluate_all('rows=>rows.map(r=>r.dataset.pickId)')
            original_order=row_order()
            resort=page.get_by_role('button',name='Обновить порядок',exact=True)
            expect(resort).to_be_disabled()
            chosen=page.locator(f'.fleet-tile[data-pick-id="{id3}"] .fleet-tile-main')
            chosen.focus()
            chosen.press('Space')
            expect(chosen).to_have_attribute('aria-pressed','true')
            set_offline(id2)
            expect(page.locator(f'.fleet-tile[data-pick-id="{id1}"]')).to_have_attribute('data-connection','full')
            assert row_order()==original_order,('poll reordered rows',original_order,row_order())
            expect(chosen).to_have_attribute('aria-pressed','true')
            expect(chosen).to_be_focused()
            expect(resort).to_be_enabled()
            resort.click()
            expect(page.locator('.fleet-tile').first).to_have_attribute('data-pick-id',id2)
            expect(resort).to_be_disabled()
            expect(chosen).to_have_attribute('aria-pressed','true')
            # Discovery appends, rather than inserting a newly offline station ahead of the operator.
            new_id='f'*32
            fixtures['admin/agents']=[*fixtures['admin/agents'],{**stable_previous[0],'id':new_id,'name':'LAB-00','online':False,'serviceOnline':False}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            pager=page.get_by_role('button',name='Следующая страница',exact=True)
            expect(pager).to_be_enabled()
            expect(page.locator('.fleet-tile').first).to_have_attribute('data-pick-id',id2)
            grid=page.locator('.fleet-list>.fleet-body')
            before_scroll=grid.evaluate('e=>{e.scrollTop=100;return e.scrollTop}')
            assert before_scroll>0,before_scroll
            fixtures['admin/agents']=[{**r,'online':True,'serviceOnline':True} if r['id']==id2 else r for r in fixtures['admin/agents']]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator(f'.fleet-tile[data-pick-id="{id2}"]')).to_have_attribute('data-connection','full')
            assert grid.evaluate('e=>e.scrollTop')==before_scroll
            pager.click()
            expect(page.locator('.fleet-tile')).to_have_count(1)
            expect(page.locator('.fleet-tile').first).to_have_attribute('data-pick-id',new_id)
            fixtures['admin/agents']=[{**r,'online':True,'serviceOnline':True} if r['id']==new_id else r for r in fixtures['admin/agents']]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.fleet-tile').first).to_have_attribute('data-connection','full')
            expect(page.locator('.fleet-tile').first).to_have_attribute('data-pick-id',new_id)
            # A genuinely missing last page clamps once and does not jump back when the station returns.
            returning=fixtures['admin/agents'][-1]
            fixtures['admin/agents']=fixtures['admin/agents'][:-1]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.fleet-tile')).to_have_count(12)
            fixtures['admin/agents']=[*fixtures['admin/agents'],returning]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(pager).to_be_enabled()
            expect(page.locator('.fleet-tile')).to_have_count(12)
            expect(chosen).to_have_attribute('aria-pressed','true')
            chosen.press('Escape')
            fixtures['admin/agents']=[{**r,'health':{'score':10 if r['id']==id1 else 90}} for r in stable_previous]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator(f'.fleet-tile[data-pick-id="{id1}"] progress')).to_have_attribute('value','10')
            toggle.click()
            sort_control.click()
            page.get_by_role('option',name='Здоровье · низкое первым',exact=True).click()
            page.locator('.fleet-filter-fields').get_by_role('button',name='Готово').click()
            health_order=row_order()
            fixtures['admin/agents']=[{**r,'health':{'score':10 if r['id']==id2 else 90}} for r in stable_previous]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator(f'.fleet-tile[data-pick-id="{id2}"] progress')).to_have_attribute('value','10')
            assert row_order()==health_order
            expect(resort).to_be_enabled()
            resort.click()
            expect(page.locator('.fleet-tile').first).to_have_attribute('data-pick-id',id2)
            toggle.click()
            sort_control.click()
            page.get_by_role('option',name='По имени',exact=True).click()
            page.locator('.fleet-filter-fields').get_by_role('button',name='Готово').click()
            fixtures['admin/agents']=stable_previous
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator(f'.fleet-tile[data-pick-id="{id2}"]')).to_have_attribute('data-connection','full')

            expect(page.locator('.fleet-list').get_by_text('Снять выбор',exact=True)).to_have_count(0)
            expect(page.locator('.fleet-list').get_by_text('Выбрать',exact=True)).to_have_count(0)
            sweep(station_buttons.first,station_buttons.nth(4))
            picked(5)
            station_buttons.nth(6).click()
            station_buttons.nth(11).click()
            picked(7)
            expect(page.get_by_role('checkbox',name='Снять отметку LAB-07')).to_be_checked()
            page.get_by_role('checkbox',name='Снять отметку LAB-07').click()
            picked(6)
            station_buttons.first.press('Escape')
            picked(0)
            expect(page.locator('.fleet-tools .target-scope')).to_have_count(0)
            page.locator('.fleet-selected').get_by_role('button',name='Группа или диапазон',exact=True).click()
            recipients=page.get_by_role('dialog',name='Получатели')
            numbers=recipients.get_by_label('Номера ПК')
            numbers.fill('99')
            expect(recipients.get_by_role('alert')).to_contain_text('99')
            expect(recipients.get_by_role('button',name='Выбрать · 0')).to_be_disabled()
            numbers.fill('1-5, 7, 12, 01')
            recipients.get_by_role('button',name='Выбрать · 7',exact=True).click()
            picked(7)
            assert page.locator('.selection-mark').evaluate_all("els=>els.map(e=>e.ariaLabel.split('-').pop())")==['01','02','03','04','05','07','12']
            station_buttons.first.press('Escape')
            switch_views=page.get_by_role('group',name='Вид парка')
            switch_views.get_by_role('button',name='Карточки',exact=True).click()
            sweep(station_buttons.first,station_buttons.nth(1))
            picked(2)
            station_buttons.first.press('Escape')
            station_buttons.first.click(delay=510)
            picked(1)
            page.get_by_role('checkbox',name='Снять отметку LAB-01').click()
            picked(0)
            switch_views.get_by_role('button',name='Список',exact=True).click()
            design('План зала','Дежурный')
            seat=page.locator('.hall-place').first
            expect(page.locator('.hall-place')).to_have_count(12)
            sweep(seat,page.locator('.hall-place').nth(4))
            picked(5)
            seat.locator('[data-pick-mark]').click()
            picked(4)
            seat.press('Escape')
            picked(0)
            seat.focus()
            seat.press('Enter')
            expect(seat).to_have_attribute('aria-pressed','false')
            seat.press('Space')
            expect(seat).to_have_attribute('aria-pressed','true')
            page.locator('.header-actions .design-button').click()
            page.keyboard.press('Escape')
            expect(seat).to_have_attribute('aria-pressed','true')
            # Configured groups partition the hall; filtered counts use visible stations only.
            previous_groups=fixtures['admin/station-groups']
            fixtures['admin/station-groups']={'revision':1,'groups':[
                {'id':'a'*32,'name':'ELITE','club':'Fixture','tariffZone':None,'agentIds':[f'{i:032x}' for i in range(1,5)]},
                {'id':'b'*32,'name':'STANDARD','club':'Fixture','tariffZone':None,'agentIds':[f'{i:032x}' for i in range(5,9)]}]}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            elite=page.get_by_role('group',name='ELITE · 4 ПК',exact=True)
            standard=page.get_by_role('group',name='STANDARD · 4 ПК',exact=True)
            free=page.get_by_role('group',name='Без группы · 4 ПК',exact=True)
            expect(elite.locator('.hall-place')).to_have_count(4)
            expect(standard.locator('.hall-place')).to_have_count(4)
            expect(free.locator('.hall-place')).to_have_count(4)
            expect(page.locator('.hall-place')).to_have_count(12)
            assert page.locator('.hall-place[data-pick-id]').evaluate_all('els=>new Set(els.map(e=>e.dataset.pickId)).size')==12
            expect(elite.locator('.hall-place').first).to_have_attribute('aria-pressed','true')
            for width in (1440,992,390):
                page.set_viewport_size({'width':width,'height':825})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                assert page.locator('.hall-scroll').evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
                page.screenshot(path=str(root/f'react-ux-hall-groups-{width}.png'))
            page.set_viewport_size({'width':1440,'height':850})
            standard.locator('.hall-place').first.focus()
            standard.locator('.hall-place').first.press('Enter')
            expect(page.get_by_role('region',name='Сведения о станции')).to_contain_text('LAB-05')
            standard.locator('.hall-place').first.press('Space')
            expect(standard.locator('.hall-place').first).to_have_attribute('aria-pressed','true')
            standard.locator('.hall-place').first.press('Space')
            expect(standard.locator('.hall-place').first).to_have_attribute('aria-pressed','false')
            group_toggle=page.locator('.fleet-list .toggle-filters')
            group_toggle.click()
            group_combo=page.locator('.fleet-filter-fields').get_by_role('combobox',name='Группа')
            group_combo.click()
            page.get_by_role('option',name='ELITE',exact=True).click()
            expect(page.locator('.hall-place')).to_have_count(4)
            expect(standard).to_have_count(0)
            expect(free).to_have_count(0)
            group_combo.click()
            page.get_by_role('option',name='Все группы',exact=True).click()
            page.locator('.fleet-filter-fields').get_by_role('button',name='Готово').click()
            expect(page.locator('.hall-place')).to_have_count(12)
            fixtures['admin/club-map']={'seats':[{'stationId':f'{1:032x}','x':1,'y':1}],'zones':[]}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            physical=page.get_by_role('button',name='Физический план',exact=True)
            expect(physical).to_be_visible()
            physical.click()
            expect(page.get_by_role('group',name='Места в клубе')).to_be_visible()
            expect(page.locator('.hall-place')).to_have_count(12)
            page.get_by_role('button',name='По группам',exact=True).click()
            expect(elite).to_be_visible()
            fixtures['admin/club-map']={'seats':[],'zones':[]}
            fixtures['admin/station-groups']=previous_groups
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(elite).to_have_count(0)
            previous_duty=fixtures['admin/agents']
            missing_links={'at':now,'devices':[{'kind':'mouse','since':now,'connected':False},{'kind':'monitor','since':now,'connected':False}]}
            fixtures['admin/agents']=[{**s,'peripheralLinks':missing_links} if i<2 else s for i,s in enumerate(previous_duty)]
            design('Дежурный','План зала')
            incident_rows=page.locator('.watch-group[data-priority="1"] .watch-line')
            expect(incident_rows).to_have_count(2)
            # The existing explicit group filter clears recipients by design; reselect for duty QA.
            incident_rows.first.locator('.watch-read').press('Space')
            expect(incident_rows.first).to_have_attribute('data-selected','true')
            for width in (1440,992,390):
                page.set_viewport_size({'width':width,'height':825})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                assert incident_rows.evaluate_all('''rows=>rows.every(r=>{const box=r.getBoundingClientRect(), dot=getComputedStyle(r,'::before'), rail=getComputedStyle(r,'::after'), read=r.querySelector('.watch-read').getBoundingClientRect(), mark=r.querySelector('.watch-mark').getBoundingClientRect(), action=r.querySelector(':scope>button:last-of-type').getBoundingClientRect();return box.height<110&&read.width>100&&parseFloat(dot.left)+parseFloat(dot.width)<0&&parseFloat(rail.left)<0&&read.right<=mark.left+1&&mark.right<=action.left+1&&action.right<=box.right+1;})'''),width
                incident_rows.first.scroll_into_view_if_needed()
                page.screenshot(path=str(root/f'react-ux-duty-rows-{width}.png'))
            page.set_viewport_size({'width':1440,'height':850})
            fixtures['admin/agents']=previous_duty
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.watch-mark .selection-mark').first).to_be_checked()
            page.locator('.watch-mark .selection-mark').first.click()
            page.get_by_role('button',name='Простой режим',exact=True).click()
            expect(page.locator('.hall-place').first).to_be_visible()
            design('Обзор','Дежурный')
            expect(page.locator('.watch-stream')).to_be_visible()
            design('Обзор','Обзор')
            page.get_by_role('button',name='Справка и обучение',exact=True).click()
            simple_help=page.get_by_role('dialog',name='Справка и обучение')
            simple_help.get_by_role('searchbox').fill('импортировать VPN токен')
            expect(simple_help.get_by_role('button',name=re.compile('Импортировать VPN-токен LANGAME'))).to_have_count(0)
            simple_help.get_by_role('searchbox').fill('Проверить обновления F5')
            simple_help.get_by_role('button',name=re.compile('Проверить обновления F5')).click()
            expect(simple_help.get_by_text('Режим не меняется автоматически.',exact=False)).to_be_visible()
            expect(simple_help.get_by_role('link')).to_have_count(0)
            simple_help.get_by_role('button',name='Закрыть справку',exact=True).click()
            expect(page.locator('.simple-shell')).to_be_visible()
            page.get_by_role('button',name='Полная панель',exact=True).click()
            assert not commands
            fixtures['admin/agents']=previous
            fixtures['admin/club-map']=previous_map
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.fleet-tile-main')).to_have_count(1,timeout=9000)
            page.locator('.download-badge').wait_for()
            page.locator('.download-notice button').click()
            page.locator('.download-review').get_by_text('Dota 2 · Umbrella · .exe',exact=True).wait_for()
            page.locator('.download-review').get_by_role('button',name='Снять отметку').click()
            page.locator('.download-notice').wait_for(state='detached')
            page.get_by_role('button',name='Закрыть',exact=True).first.click()
            page.get_by_role('button',name=re.compile('^LAB-01')).wait_for()
            assert not page.locator('.download-badge').count()
            nav=page.get_by_role('navigation',name='Основные разделы',exact=True)
            assert nav.locator('a').evaluate_all("nodes=>nodes.map(n=>n.getAttribute('href'))") == [
                '#stations','#stations?view=commands','#club','#hardware','#traffic','#parts',
                '#analytics','#guests','#ai','#admin'
            ], 'Sidebar routes differ from the expected navigation contract'
            assert nav.locator('.nav-group-toggle').count()==3
            active=nav.get_by_role('button',name='Работа с ПК',exact=True)
            assert active.get_attribute('aria-expanded')=='true' and active.get_attribute('aria-disabled')=='true'
            infrastructure=nav.get_by_role('button',name='Контроль',exact=True)
            infrastructure.focus()
            page.keyboard.press('Enter')
            assert infrastructure.get_attribute('aria-expanded')=='false'
            assert nav.locator('a[href="#traffic"]').is_hidden()
            assert infrastructure.evaluate('el=>document.activeElement===el')
            page.keyboard.press('Space')
            assert infrastructure.get_attribute('aria-expanded')=='true'
            assert nav.locator('a[href="#traffic"]').is_visible()
            management=nav.get_by_role('button',name='Сервисы',exact=True)
            management.click()
            assert nav.locator('a[href="#ai"]').is_hidden()
            page.evaluate("location.hash='adminai'")
            nav.locator('a[href="#ai"][aria-current="page"]').wait_for()
            assert management.get_attribute('aria-expanded')=='true'
            assert management.get_attribute('aria-disabled')=='true'
            assert page.evaluate("getComputedStyle(document.documentElement).getPropertyValue('--f5-canvas').trim().toLowerCase()==='#101218'")
            page.get_by_role('heading',name='Админский AI',exact=True).wait_for()
            expect(page.get_by_role('button',name='Отправить')).to_have_count(0)
            expect(page.get_by_role('button',name='Сохранить параметры')).to_have_count(0)
            expect(page.get_by_role('button',name='Проверить локальную модель')).to_have_count(0)
            expect(page.get_by_label('Ожидание, с')).to_have_count(0)
            expect(page.get_by_text('Пул станций',exact=True)).to_have_count(0)
            page.get_by_role('combobox',name='Модель LM Studio').click()
            page.get_by_role('option',name='fixture-model',exact=True).click()
            page.get_by_role('combobox',name='Токенов на ответ').click()
            page.get_by_role('option',name='256',exact=True).click()
            page.get_by_role('button',name='Запустить',exact=True).click()
            expect(page.get_by_role('combobox',name='Модель LM Studio')).to_be_disabled()
            page.get_by_role('heading',name='Локальный помощник').wait_for()
            page.get_by_role('combobox',name='Рабочая станция',exact=True).click()
            page.get_by_role('listbox').get_by_role('option',name=re.compile('^LAB-01')).click()
            page.get_by_role('combobox',name='Игра',exact=True).click()
            page.get_by_role('option',name=re.compile('Counter-Strike|CS2',re.I)).click()
            page.get_by_label('Вопрос',exact=True).fill('Проверить FPS')
            assert page.get_by_role('button',name='Отправить',exact=True).is_disabled()
            page.get_by_role('checkbox',name='Разрешаю передать этот запрос локальной модели на сервере.').check()
            page.get_by_role('button',name='Отправить',exact=True).click()
            page.get_by_text('Fixture: недостаточно данных. <script>bad()</script>',exact=True).wait_for()
            assert page.locator('.ai-turn script').count()==0
            page.get_by_text('Игровая производительность',exact=True).click()
            assert '"samples": 0' in page.locator('.ai-evidence').inner_text()
            page.get_by_text('Нет замеров FPS. Это не означает нулевой FPS или нормальную производительность.',exact=True).wait_for()
            assert page.locator('.ai-source-metrics div').filter(has_text='Средний FPS').locator('dd').inner_text()=='—'
            assert page.locator('.ai-source-metrics div').filter(has_text='Замеров FPS').locator('dd').inner_text()=='0'
            page.get_by_role('button',name='Остановить',exact=True).click()
            expect(page.get_by_role('button',name='Запустить',exact=True)).to_be_enabled()
            expect(page.get_by_role('combobox',name='Модель LM Studio')).to_have_text('fixture-model')
            assert page.locator('.ai-turn').count()==0
            page.get_by_role('navigation',name='Основные разделы').get_by_role('link',name='Рабочие станции',exact=True).click()
            # SSH console is a copy-only hint based on verified, current host evidence.
            ssh_path='admin/agents/'+pcid+'/ssh-candidate'
            old_ssh=fixtures[ssh_path]
            checked=datetime.now(timezone.utc)
            target_ssh={'adminUser':'operator','ip':'192.168.10.11','machine':'LAB-01',
                        'expiresAt':(checked+timedelta(minutes=8)).isoformat()}
            observation=dict(state='candidate',ip=target_ssh['ip'],machine='LAB-01',at=checked.isoformat(),probeState='verified',
                             lastProbe=checked.isoformat(),fingerprint='SHA256:'+'A'*43,console=target_ssh)
            observation['maintenance']={'decision':'observed','service':'running','at':checked.isoformat(),'attempts':[checked.isoformat()]}
            fixtures[ssh_path]=observation
            page.get_by_role('button',name='LAB-01 · открыть компьютер',exact=True).click()
            overview_lights=page.locator('.pc-overview .peripheral-lights')
            expect(overview_lights).to_contain_text('Принял G HUB · 2/3 зон')
            expect(overview_lights).to_contain_text('#0ACFB0')
            # The checkup reads existing evidence for this station without launching tasks.
            before_check=len(commands)
            report_path='admin/diagnostics/recommendations/'+pcid
            log_path='admin/agents/'+pcid+'/events'
            fixtures[report_path]=dict(stationId=pcid,evaluatedAt=now,hardwareAt=now,networkAt=now,softwareAt=None,
                recommendations=[dict(severity='warning',category='hardware',code='health-space',evidence='Мало свободного места',
                    action='Сверьте свободное место перед обновлением.',observedAt=now)])
            fixtures[log_path]=[dict(id='diag-address',at=now,received=now,source='service',code='server-address-recovered',jobId=None)]
            page.get_by_role('button',name='Проверить станцию',exact=True).click()
            checkup=page.get_by_role('region',name='Самодиагностика станции')
            expect(checkup).to_contain_text('Мало свободного места')
            expect(checkup).to_contain_text('Agent и Service актуальны')
            expect(checkup.get_by_role('link',name='Открыть обновления')).to_have_attribute('href','#releases?pc='+pcid)
            checkup.get_by_text('Журнал восстановления',exact=True).click()
            expect(checkup.get_by_text('Служба сохранила новый адрес доверенного сервера')).to_be_visible()
            expect(checkup.get_by_role('link',name='Все события ПК')).to_have_attribute('href','#events?pc='+pcid)
            for width in (1366,1024,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert checkup.evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
            checkup.screenshot(path=str(root/'react-ux-station-checkup.png'))
            fixtures[report_path]['stationId']='b'*32
            checkup.get_by_role('button',name='Проверить снова').click()
            expect(checkup.get_by_role('alert')).to_contain_text('не вернул отчёт по этому ПК')
            expect(checkup).not_to_contain_text('Мало свободного места')
            page.get_by_role('button',name='Свернуть отчёт',exact=True).click()
            expect(checkup).to_have_count(0)
            assert len(commands)==before_check
            del fixtures[report_path], fixtures[log_path]
            console=page.get_by_role('region',name='Консоль SSH')
            command_line=console.get_by_role('textbox',name='Команда SSH')
            ssh_line='ssh -o StrictHostKeyChecking=yes -o PasswordAuthentication=no operator@192.168.10.11'
            expect(command_line).to_have_value(ssh_line)
            expect(page.locator('.ssh-maintenance')).to_contain_text('Вход проверяется отдельно.')
            expect(page.locator('.ssh-maintenance')).to_contain_text('1 из 3')
            # An old scheduled check is history, not a live warning after newer valid evidence.
            historical=(checked-timedelta(hours=4)).isoformat()
            old_maintenance={**observation['maintenance'],'at':historical}
            fixtures[ssh_path]={**observation,'maintenance':old_maintenance}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            history=page.locator('.ssh-maintenance')
            expect(history).to_have_count(0)
            expect(page.get_by_text('Отчёт устарел. Следующая проверка пройдёт при доступном рабочем столе.',exact=True)).to_have_count(0)
            expect(command_line).to_have_value(ssh_line)
            fixtures[ssh_path]={**observation,'maintenance':old_maintenance,'lastProbe':historical,'console':None}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(history).to_contain_text('Отчёт устарел.')
            expect(console).to_contain_text('Проверка входа устарела')
            fixtures[ssh_path]={**observation,'maintenance':old_maintenance,'state':'conflict','console':None}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(history).to_contain_text('Нужно сверить привязку станции.')
            fixtures[ssh_path]={**observation,'maintenance':old_maintenance,'probeState':'denied','console':None}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(history).to_contain_text('Отчёт устарел.')
            fixtures[ssh_path]=observation
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(command_line).to_have_value(ssh_line)
            assert not command_line.is_editable()
            page.evaluate("Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async text=>{window.savedSSH=text}}})")
            copy_ssh=console.get_by_role('button',name='Копировать команду SSH')
            copy_ssh.click()
            expect(console).to_contain_text('Команда скопирована')
            assert page.evaluate('window.savedSSH')==ssh_line
            # Revoked trust after rendering must prevent another copy.
            page.evaluate('window.savedSSH=null')
            fixtures[ssh_path]={**observation,'console':None,'state':'conflict'}
            copy_ssh.click()
            expect(command_line).to_have_count(0)
            assert page.evaluate('window.savedSSH') is None
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.ssh-maintenance')).to_contain_text('Нужно сверить привязку станции.')
            fixtures[ssh_path].update(conflict={'reason':'ip','blocked':False},conflictObservation={**observation,'ip':'192.168.10.45'})
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(console).to_contain_text('192.168.10.11 → 192.168.10.45')
            expect(console).to_contain_text('Ключ ПК совпадает')
            fixtures[ssh_path]['conflict']={'reason':'duplicate-key','blocked':True,'otherMachine':'LAB-04'}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(console).to_contain_text('Вторая станция · LAB-04')
            expect(command_line).to_have_count(0)
            stale=(checked-timedelta(minutes=11)).isoformat()
            fixtures[ssh_path]={**observation,'at':stale,'console':None}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(console).to_contain_text('Дождитесь свежего отчёта либо выполните ручную проверку')
            expect(command_line).to_have_count(0)
            fixtures[ssh_path]={**observation,'lastProbe':stale,'console':None}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(console).to_contain_text('Проверка входа устарела')
            expect(command_line).to_have_count(0)
            expect(console).to_contain_text('Автообновление входа выключено или недоступно')
            fixtures[ssh_path].update(autoRefreshEnabled=True,nextAutoProbeAt=stale,probeOrigin='refresh')
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(console).to_contain_text('Ожидается автоматическая проверка')
            expect(console).to_contain_text('Отчёт станции')
            expect(console).to_contain_text('Проверка входа ·')
            expect(command_line).to_have_count(0)
            fixtures[ssh_path].update(probeState='denied',nextAutoProbeAt=None)
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(console).to_contain_text('нужен явный успешный вход')
            expect(command_line).to_have_count(0)
            page.evaluate('delete navigator.clipboard; delete window.savedSSH')
            fixtures[ssh_path]=old_ssh
            page.get_by_role('tab',name='Устройства',exact=True).click()
            page.get_by_role('tab',name='Подсветка',exact=True).click()
            lighting=page.locator('.station-light')
            lighting.get_by_role('button',name='Изменить цвет мыши',exact=True).wait_for()
            expect(lighting.locator('.sdk-status')).to_be_hidden()
            colors=lighting.get_by_role('group',name='Подсветка мыши и клавиатуры')
            expect(colors).to_contain_text('#F9914B')
            expect(colors).to_contain_text('F5 передаёт по USB')
            for width in (360,768,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert lighting.evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
            lighting.locator('summary').click()
            page.get_by_text('Logitech G HUB 2026.1.1 · установлен').wait_for()
            page.get_by_text('Профиль 9.00',exact=True).wait_for()
            hub=page.locator('.hub-lighting-check')
            expect(hub).to_contain_text('Игровая подсветка Да')
            expect(hub).to_contain_text('Постоянный профиль Нет')
            expect(hub).to_contain_text('Применено')
            page.get_by_text('Нужен Visual C++ 2013 x64.',exact=False).wait_for()
            expect(lighting.get_by_role('combobox')).to_have_count(0)
            expect(lighting.locator('.light-zone strong')).to_have_text(['Плата','Память','Мышь','Клавиатура'])
            def zone(name):
                return lighting.get_by_role('button',name='Изменить цвет '+name,exact=True)
            expect(zone('памяти')).to_be_enabled()  # FURY CTRL is handled on the station.
            page.get_by_text('Ожидает загрузки',exact=True).wait_for()
            review_action(page.get_by_role('button',name='G HUB · настройки по умолчанию',exact=True).click,
                          'динамическое освещение Windows', 'Если кнопки нет', 'снимет постоянный профиль')
            page.get_by_text('Задание отправлено. Результат появится в истории команд.',exact=True).wait_for()
            defaults=commands.pop()
            assert defaults['kind']=='rgb-setup-ghub' and defaults['color'] is None
            # The station's lighting shortcut also submits batches. It cannot approve a driver bundle.
            sdk_button=page.get_by_role('button',name='Загрузить SDK',exact=True)
            page.evaluate('window.reviewAction=true')
            sdk_button.click()
            expect(approval).not_to_contain_text('Game Ready 621.47')
            approval.get_by_role('button',name='Отмена',exact=True).click()
            expect(approval).to_have_count(0)
            expect(sdk_button).to_be_focused()
            assert not commands
            with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                review_action(sdk_button.click,'LAB-01')
            page.get_by_text('Задание отправлено. Результат появится в истории команд.',exact=True).wait_for()
            assert commands.pop()['kind']=='update-rgb-sdk'
            page.get_by_text('Нет сигнала Worker',exact=True).wait_for()
            assert page.get_by_role('button',name='Обновить G HUB',exact=True).is_disabled()
            assert page.get_by_role('button',name='Изменить цвет мыши',exact=True).is_enabled()
            # MSI Store installations may be absent from inventory with no process visible.
            msi_process=next(x for x in station['snapshot']['rgb']['processes'] if x['key']=='msi')
            msi_process['state']='not-observed'
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.get_by_text('MSI Center не обнаружен.',exact=False)).to_be_visible(timeout=10000)
            page.get_by_role('button',name='Цвет #38D6FF',exact=True).click()
            # Every zone uses its own job even when OpenRGB was used on a prior boot.
            saved_light_jobs=station['jobs']
            saved_light_version=station['snapshot']['agentVersion']
            station['snapshot']['rgb']['pcLighting']={'mode':'openrgb','package':'ready'}
            station['desiredRgb']={'pc':'#ff0033','dram':'#ffff33','mouse':'#ccccff','keyboard':'#0033ff'}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(lighting.get_by_text('OpenRGB и PawnIO готовы')).to_be_visible(timeout=10000)
            expect(lighting.get_by_text('Автозапуск · OpenRGB')).to_be_visible()
            expect(lighting.get_by_text('Клавиатура · #0033FF')).to_be_visible()
            expect(colors).to_contain_text('#0ACFB0')
            expect(colors).not_to_contain_text('#0033FF')
            expect(lighting.get_by_role('button',name='Сбросить цвета на сервере')).to_be_visible()
            expect(lighting).to_contain_text('нажмите «Вернуть эффект»')
            for device,kind in [('платы','rgb-msi-board'),('памяти','rgb-msi-dram'),
                                ('мыши','rgb-mouse'),('клавиатуры','rgb-keyboard-persist')]:
                with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                    review_action(zone(device).click,'Изменить цвет '+device,'#38D6FF','LAB-01','FURY CTRL')
                assert commands.pop()['kind']==kind
            station['jobs']=saved_light_jobs
            station.pop('desiredRgb')
            station['snapshot']['agentVersion']='1.1.37'
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(zone('клавиатуры')).to_be_disabled()
            expect(zone('платы')).to_be_enabled()
            station['snapshot']['agentVersion']=saved_light_version
            station['snapshot']['rgb']['pcLighting']['package']='driver'
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(lighting).to_contain_text('PawnIO недоступен')
            expect(zone('памяти')).to_be_enabled() # MSI can run regardless of the fallback driver.
            station['snapshot']['rgb']['pcLighting']={'mode':'msi','package':'ready'}
            msi_process['state']='observed'
            station['snapshot']['rgb']['at']=(datetime.now(timezone.utc)-timedelta(minutes=20)).isoformat()
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(hub).to_contain_text('Нет свежей проверки',timeout=10000)
            expect(hub).not_to_contain_text('Игровая подсветка Да')
            expect(colors).to_contain_text('Отчёт устарел')
            expect(colors.locator('b')).to_have_count(0)
            expect(lighting.get_by_role('button',name='Изменить цвет мыши')).to_be_enabled()
            expect(lighting.get_by_role('button',name='Цвет #38D6FF')).to_be_enabled()
            station['snapshot']['rgb']['at']=now
            page.get_by_role('tab',name='Сеть',exact=True).click()
            timeline=page.get_by_role('slider',name=re.compile('История трафика'))
            timeline.wait_for()
            assert timeline.bounding_box()['height']>240
            page.get_by_role('button',name='Приблизить',exact=True).click()
            page.get_by_role('button',name='Весь период',exact=True).click()
            timeline.scroll_into_view_if_needed()
            box=timeline.bounding_box()
            page.mouse.move(box['x']+box['width']*.3,box['y']+100)
            page.mouse.down()
            page.mouse.move(box['x']+box['width']*.9,box['y']+100,steps=6)
            page.mouse.up()
            assert int(timeline.get_attribute('aria-valuemax'))<44
            page.get_by_role('button',name='Весь период',exact=True).click()
            page.get_by_role('button',name=re.compile('Входящий · пик 500')).click()
            assert '500' in timeline.get_attribute('aria-valuetext')
            page.get_by_role('cell',name='steam',exact=True).wait_for()
            expect(page.locator('.trend-panel')).to_be_visible()
            page.get_by_role('button',name='Адаптеры',exact=True).click()
            page.get_by_text('fixnet-tun',exact=True).wait_for()
            assert page.get_by_role('button',name='Автосогласование',exact=True).is_disabled()
            assert page.get_by_role('button',name=re.compile('^100.*Мбит')).is_enabled()
            page.get_by_role('button',name='Лимит на ПК',exact=True).click()
            page.get_by_role('button',name='Применить на ПК',exact=True).wait_for()
            page.get_by_role('tab',name='Система',exact=True).click()
            page.get_by_role('tab',name='Питание',exact=True).click()
            page.get_by_role('heading',name='Перезагрузка',exact=True).wait_for()
            page.get_by_text('LANGAME · работает',exact=True).wait_for()
            expect(page.get_by_text('Защита диска',exact=True)).to_have_count(0)
            expect(page.get_by_role('link',name='Инциденты ПК')).to_have_attribute('href','#incidents?pc='+pcid)
            expect(page.get_by_role('button',name='Объявить окно')).to_have_count(0)
            expect(page.get_by_role('button',name=re.compile('ATX|PiKVM'))).to_have_count(0)
            expect(page.get_by_role('button',name='Перезагрузить Windows',exact=True)).to_be_enabled()
            page.get_by_role('button',name='Перезагрузить в BIOS',exact=True).click()
            page.get_by_text('Перезагрузка в очереди',exact=True).wait_for()
            bios=commands.pop()
            assert bios['kind']=='restart-firmware' and bios['confirmRestart'] and not bios['urgentRestart'] and not bios['silentRestart']
            page.get_by_role('button',name='Закрыть',exact=True).click()
            assert nav.locator('a').evaluate_all("nodes=>nodes.every(n=>n.querySelectorAll('svg').length===1 && ['none','normal'].includes(getComputedStyle(n,'::before').content))")
            assert nav.evaluate("n=>getComputedStyle(n).scrollbarWidth==='none'")
            # Network flags distinguish observed processes, VPN adapters and a verified country.
            abroad=dict(publicIp='203.0.113.72',countryCode='DE',country='Germany',region='Berlin',vpn=True,
                        zapret=False,warp=True,fixnet=False)
            domestic=dict(publicIp='203.0.113.74',countryCode='RU',country='Russia',region='Moscow',vpn=None,
                          zapret=True,warp=False,fixnet=True)
            links={'at':now,'devices':[{'kind':kind,'since':now,'connected':state} for kind,state in
                    [('mouse',False),('keyboard',True),('monitor',False),('headset',None)]]}
            # The Agent's inventory can predate a service disconnect, including a keyboard's secondary mouse collection.
            previous_devices=[{'class':kind,'name':name,'status':'OK'} for kind,name in
                              [('Mouse','Logitech G403'),('MOUSE','Secondary HID Mouse'),
                               ('Keyboard','Gaming Keyboard'),('HIDClass','Fixture HID controller')]]
            fixtures['admin/agents']=[{**station,'networkBadges':abroad,'serverHost':True,'peripheralLinks':links,
                                       'snapshot':{**station['snapshot'],'devices':previous_devices}},
                {**station,'id':'d'*32,'name':'LAB-04','networkBadges':domestic},
                {**station,'id':'c'*32,'name':'LAB-Unknown','networkBadges':None}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            network_filters=page.get_by_role('group',name='Сетевые фильтры')
            marked_pc=page.get_by_role('button',name='LAB-01 · открыть компьютер',exact=True)
            expect(marked_pc).to_have_attribute('title',re.compile('203.0.113.72.*Berlin',re.S),timeout=8000)
            for view in ('Карточки','Список'):
                page.get_by_role('group',name='Вид парка').get_by_role('button',name=view,exact=True).click()
                expect(marked_pc.locator('.network-tag')).to_have_text(['DE','VPN','WARP'])
                expect(marked_pc.locator('.missing-links')).to_have_text('Мышь · Монитор')
                expect(marked_pc.locator('.station-server-badge')).to_have_text('Сервер')
                expect(page.locator('.fleet-tile .station-server-badge')).to_have_count(1)
                expect(marked_pc.locator('[data-network=warp]')).to_have_attribute('title',re.compile('Подключён адаптер Cloudflare WARP'))
                expect(page.locator('.network-tag[data-network=foreign]')).to_have_count(1)
            # Drag by the handle, then restore order. A sort change does not send an action.
            fleet_views=page.get_by_role('group',name='Вид парка')
            fleet_views.get_by_role('button',name='Карточки',exact=True).click()
            handle=page.get_by_role('button',name='Переместить LAB-01',exact=True)
            with page.expect_response(lambda r:r.url.endswith('/accounts/me/workspace') and bool(r.request.post_data_json['order'])):
                handle.drag_to(page.locator('article[data-seat-id="'+'d'*32+'"]'))
            expect(page.locator('.fleet-tile').first).to_have_attribute('data-seat-id','d'*32)
            page.locator('.seat-arrange').get_by_role('button',name='По имени').click()
            expect(page.locator('.fleet-tile').first).to_have_attribute('data-seat-id',pcid)
            fleet_views.get_by_role('button',name='Список',exact=True).click()
            missing_filter=page.get_by_role('button',name='Отключены устройства · 1 ПК',exact=True)
            missing_filter.click()
            expect(page.locator('.fleet-tile')).to_have_count(1)
            missing_filter.click()
            expect(page.locator('.fleet-tile')).to_have_count(3)
            marked_pc.click()
            page.get_by_role('tab',name='Устройства',exact=True).click()
            expect(page.locator('.link-status[data-state=missing]')).to_have_count(2)
            expect(page.locator('.link-status[data-state=unknown]')).to_contain_text('Наушники')
            device_card=page.locator('.inventory-card')
            expect(device_card.get_by_role('heading',name='Устройства · 2',exact=True)).to_be_visible()
            expect(device_card.locator('tbody tr')).to_have_count(2)
            expect(device_card).not_to_contain_text('Logitech G403')
            expect(device_card).not_to_contain_text('Secondary HID Mouse')
            expect(device_card).to_contain_text('Gaming Keyboard')
            expect(device_card).to_contain_text('Fixture HID controller')
            changed_links=deepcopy(links)
            fixtures['admin/agents'][0]['peripheralLinks']=changed_links
            changed_links['devices'][0]['connected']=None
            changed_links['devices'][1]['connected']=False
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(device_card.get_by_role('heading',name='Устройства · 3',exact=True)).to_be_visible()
            expect(device_card.locator('tbody tr')).to_have_count(3)
            expect(device_card).to_contain_text('Logitech G403')
            expect(device_card).to_contain_text('Secondary HID Mouse')
            expect(device_card).not_to_contain_text('Gaming Keyboard')
            changed_links['devices'][0]['connected']=True
            changed_links['devices'][1]['connected']=None
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(device_card.get_by_role('heading',name='Устройства · 4',exact=True)).to_be_visible()
            expect(device_card).to_contain_text('Gaming Keyboard')
            fixtures['admin/agents'][0]['peripheralLinks']=links
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(device_card.get_by_role('heading',name='Устройства · 2',exact=True)).to_be_visible()
            page.get_by_role('button',name='Закрыть',exact=True).click()
            def reveal_fleet_filters():
                control=page.locator('.fleet-list .toggle-filters')
                if control.get_attribute('aria-expanded')!='true': control.click()
            reveal_fleet_filters()
            for tag in ('Вне России','VPN','WARP'):
                network_filters.get_by_role('button',name=tag,exact=True).click()
                expect(page.locator('.fleet-tile')).to_have_count(1)
                expect(marked_pc).to_be_visible()
            network_filters.get_by_role('button',name='Сбросить сетевые фильтры').click()
            network_filters.get_by_role('button',name='Zapret',exact=True).click()
            expect(page.locator('.fleet-tile .network-tag')).to_have_text(['Zapret','Fixnet'])
            network_filters.get_by_role('button',name='Zapret',exact=True).click()
            expect(page.locator('.fleet-tile')).to_have_count(3)
            page.locator('.fleet-filter-fields').get_by_role('button',name='Готово').click()
            # A Linux station needs no Windows service. GUI and terminal modes have different capabilities.
            release=page.locator('html').get_attribute('data-release')
            linux_pc={**station,'online':True,'serviceOnline':False,'serviceVersion':'old','jobs':[],
                      'snapshot':{'agentVersion':release,'devices':[],'os':'Ubuntu · Linux 6.8'}}
            gui={**linux_pc,'name':'LAB-GUI','id':'e'*32}
            cli={**linux_pc,'name':'LAB-CLI','id':'f'*32,'snapshot':{**linux_pc['snapshot'],'os':'Ubuntu · Linux 6.8 · без окна'}}
            fixtures['admin/agents']=[station,gui,cli]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.fleet-tile[data-connection="full"]').filter(has_text='Агент Linux в сети')).to_have_count(2,timeout=8000)
            expect(page.locator('.fleet-tile').filter(has_text='Агент Linux в сети').get_by_text('Разные версии')).to_have_count(0)
            for name in ('LAB-GUI','LAB-CLI'):
                page.get_by_role('button',name=name+' · открыть компьютер',exact=True).press('Space')
            page.get_by_role('button',name='К командам · 2',exact=True).click()
            picker=page.locator('.command-picker')
            expect(picker.locator('.command-card')).to_have_count(1)
            picker.get_by_role('button',name='Обновить инвентаризацию',exact=True).click()
            expect(page.get_by_role('button',name='Выполнить · 2 ПК')).to_be_enabled()
            page.locator('.compact-station-picker summary').click()
            expect(page.get_by_role('checkbox',name=re.compile('LAB-CLI.*Linux · терминал'))).to_be_checked()
            expect(page.get_by_role('checkbox',name=re.compile('LAB-GUI.*Linux · с окном'))).to_be_checked()
            notice_ui=page.locator('.station-notices')
            notice_ui.get_by_role('button',name='Обычное уведомление').click()
            expect(notice_ui).to_contain_text('Получатели · 1 из 2')
            expect(notice_ui).to_contain_text('LAB-CLI · Агент Linux запущен без окна')
            notice_ui.get_by_role('button',name='Важное уведомление').click()
            expect(notice_ui).to_contain_text('Получатели · 0 из 2')
            notice_ui.get_by_role('button',name='К каталогу').click()
            page.get_by_role('checkbox',name=re.compile('LAB-CLI')).uncheck()
            expect(picker.locator('.command-card')).to_have_count(2)
            picker.get_by_role('button',name='Открыть агент',exact=True).click()
            page.get_by_role('checkbox',name=re.compile('LAB-GUI')).uncheck()
            page.locator('.compact-station-picker summary').click()
            nav.get_by_role('link',name='Рабочие станции',exact=True).click()
            assert not notices and not commands
            # A dedicated lighting capability must not grant maintenance, PIN or Windows-only tools.
            lighting={**gui,'remoteCommands':False,'policyRgbReady':True,
                      'snapshot':{**gui['snapshot'],'maintenanceAllowed':False,'linuxLightingCommands':True}}
            linux_guest='admin/guest-support/'+lighting['id']
            fixtures[linux_guest]={**fixtures['admin/guest-support/'+pcid],'enabled':True,'uiAutomation':True}
            fixtures[linux_guest+'/ai-profile']=fixtures['admin/guest-support/'+pcid+'/ai-profile']
            fixtures['admin/agents']=[station,lighting]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.get_by_role('button',name='LAB-CLI · открыть компьютер',exact=True)).to_have_count(0,timeout=8000)
            page.get_by_role('button',name='LAB-GUI · открыть компьютер',exact=True).click()
            page.get_by_role('tab',name='Гостевой AI',exact=True).click()
            expect(page.get_by_role('switch',name='Окна и браузер')).to_be_enabled()
            expect(page.get_by_role('switch',name='Виджет на рабочем столе')).to_have_count(0)
            expect(page.get_by_role('tab',name='Запрос гостю',exact=True)).to_have_count(0)
            page.get_by_role('tab',name='Модель и ресурсы',exact=True).click()
            expect(page.get_by_role('combobox',name='Профиль модели')).to_be_enabled()
            expect(page.get_by_role('switch',name='Автозагрузка расширенной модели')).to_have_count(0)
            page.get_by_role('tab',name='Устройства',exact=True).click()
            page.get_by_role('tab',name='Подсветка',exact=True).click()
            expect(page.get_by_text('Подсветка · OpenRGB',exact=True)).to_be_visible()
            for device in ('ПК · MSI','Мышь · Logitech'):
                expect(page.get_by_role('button',name=device,exact=True)).to_be_enabled()
            expect(page.get_by_role('button',name='Проверить ПО',exact=True)).to_have_count(0)
            page.get_by_role('button',name='Выполнить команду на этом ПК',exact=True).click()
            expect(picker.locator('.command-card')).to_have_count(4)
            for device in ('Подсветка ПК','Подсветка мыши'):
                picker.get_by_role('button',name=device,exact=True).click()
                expect(page.locator('.command-help').filter(has_text='127.0.0.1:6742')).to_be_visible()
                expect(page.get_by_role('button',name='Выполнить · 1 ПК')).to_be_enabled()
            picker.get_by_role('button',name='Открыть агент',exact=True).click()
            nav.get_by_role('link',name='Рабочие станции',exact=True).click()
            page.locator('.fleet-body .selection-mark').click()
            assert not notices and not commands
            offline={**station,'id':'c'*32,'name':'LAB-03','online':False,'serviceOnline':False}
            fixtures['admin/agents']=[station,offline]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.fleet-tile').filter(has_text='LAB-03')).to_have_attribute('data-pickable','false')
            reveal_fleet_filters()
            fleet_pc=page.get_by_role('combobox',name='Компьютер',exact=True)
            fleet_pc.click()
            expect(page.get_by_role('option',name=re.compile('^LAB-03'))).to_have_attribute('aria-disabled','true')
            # End skips disabled LAB-03, even when activated from the keyboard.
            fleet_pc.press('End')
            fleet_pc.press('Enter')
            expect(fleet_pc).to_contain_text('LAB-01')
            assert page.locator('.fleet-tile').count()==1
            fleet_pc.click()
            page.get_by_role('option',name='Все ПК',exact=True).click()
            page.locator('.fleet-filter-fields').get_by_role('button',name='Готово').click()
            page.get_by_role('button',name='Группа или диапазон',exact=True).click()
            scope=page.get_by_role('dialog',name='Получатели')
            scope.get_by_role('combobox',name='До',exact=True).select_option(label='LAB-01')
            scope.get_by_role('combobox',name='От',exact=True).select_option(label='LAB-01')
            scope.get_by_role('button',name='Выбрать · 1',exact=True).click()
            fleet_recipients=page.locator('.fleet-selected')
            assert fleet_recipients.locator('button.target-scope').evaluate("el=>getComputedStyle(el).whiteSpace==='nowrap'&&el.scrollWidth<=el.clientWidth+1&&[...el.parentElement.querySelectorAll(':scope>button')].every(b=>Math.abs(el.getBoundingClientRect().height-b.getBoundingClientRect().height)<2)")
            page.get_by_role('button',name='Назначить политику',exact=True).click()
            expect(page.get_by_role('tab',name='Политики',exact=True)).to_have_attribute('aria-selected','true')
            nav.get_by_role('link',name='Рабочие станции',exact=True).click()
            page.locator('.fleet-body .selection-mark').click()
            page.get_by_role('button',name='Группа или диапазон',exact=True).click()
            scope.get_by_role('button',name='Эта страница',exact=True).click()
            expect(scope).to_contain_text('Недоступны или заняты · 1')
            scope.get_by_role('button',name='Выбрать · 1',exact=True).click()
            expect(page.get_by_role('button',name='К командам · 1',exact=True)).to_be_enabled()
            page.locator('.fleet-body .selection-mark').click()
            page.get_by_role('button',name=re.compile('^LAB-01')).wait_for()
            page.get_by_role('button',name='LAB-01 · открыть компьютер',exact=True).press('Space')
            expect(page.get_by_role('checkbox',name='Снять отметку LAB-01',exact=True)).to_be_checked()
            page.get_by_role('button',name='К командам · 1',exact=True).click()
            fleet_tabs=page.get_by_role('tablist',name='Рабочее пространство парка')
            assert fleet_tabs.get_by_role('tab',name='Команды',exact=True).get_attribute('aria-selected')=='true'
            # Pointer hover and active feedback must preserve the selected control's colors and geometry.
            def stable_selection(control):
                page.mouse.move(0,0)
                style="el=>{const s=getComputedStyle(el);return [s.color,s.backgroundColor,s.backgroundImage,s.translate]}"
                before=control.evaluate(style)
                control.hover()
                assert control.evaluate(style)==before
                page.mouse.down()
                try:
                    assert control.evaluate(style)==before
                finally:
                    page.mouse.up()
            stable_selection(fleet_tabs.get_by_role('tab',name='Команды',exact=True))
            stable_selection(page.locator('.command-card[aria-pressed=true]'))
            assert page.locator('.fleet-list').count()==0
            expect(page.locator('.fleet-workspace-toolbar .target-scope')).to_have_count(0)
            command_scope=page.locator('.operations-inspector .recipient-picker').get_by_role('button',name='Группа или диапазон',exact=True)
            def recipient_geometry(control, forced_widths=()):
                # Measure the actual shared control, not a mock DOM or viewport breakpoint.
                expect(control).to_be_visible()
                verify="""el=>{const d=el.querySelector(':scope>details'),s=d.querySelector('summary'), b=el.querySelector('button.target-scope');const a=d.getBoundingClientRect(), r=b.getBoundingClientRect(), outer=el.getBoundingClientRect();const range=document.createRange();range.selectNodeContents(b);const text=[...range.getClientRects()].filter(x=>x.width>0);return Math.abs(a.height-r.height)<2&&Math.abs(r.height-46)<2&&b.scrollWidth<=b.clientWidth+1&&s.scrollWidth<=s.clientWidth+1&&text.every(x=>x.left>=r.left-1&&x.right<=r.right+1&&x.top>=r.top-1&&x.bottom<=r.bottom+1)&&getComputedStyle(b).whiteSpace==='nowrap'&&((Math.abs(a.top-r.top)<2&&a.right<=r.left+1)||(a.bottom<=r.top+1&&Math.abs(a.width-r.width)<2&&Math.abs(a.width-outer.width)<2))}"""
                assert control.evaluate(verify), control.evaluate('el=>el.outerHTML.slice(0,200)')
                old=control.evaluate('el=>el.getAttribute("style")')
                try:
                    for w in forced_widths:
                        control.evaluate('(el,w)=>el.style.width=w+"px"',w)
                        assert control.evaluate(verify), f'recipient geometry at {w}px'
                        if w==379:
                            control.screenshot(path=str(root/'react-ux-recipient-card-379.png'),animations='disabled')
                finally:
                    control.evaluate('(el,old)=>old===null?el.removeAttribute("style"):el.setAttribute("style",old)',old)
            recipients=page.locator('.operations-inspector .recipient-picker')
            recipient_geometry(recipients,(320,379,450))
            command_scope.focus()
            command_scope.press('Enter')
            expect(scope).to_be_visible()
            scope.get_by_label('Номера ПК').fill('99')
            expect(scope.get_by_role('button',name='Выбрать · 0')).to_be_disabled()
            page.keyboard.press('Escape')
            expect(scope).to_be_hidden()
            expect(command_scope).to_be_focused()
            expect(page.locator('.recipient-picker summary')).to_contain_text('1 выбрано')
            command_scope.click()
            scope.get_by_label('Номера ПК').fill('1')
            scope.get_by_role('button',name='Выбрать · 1',exact=True).click()
            expect(page.locator('.recipient-picker summary')).to_contain_text('1 выбрано')
            assert not commands
            page.locator('.compact-station-picker summary').click()
            assert page.get_by_role('checkbox',name=re.compile('LAB-01')).is_checked()
            expect(page.get_by_role('checkbox',name=re.compile('LAB-03'))).to_be_disabled()
            fixtures['admin/agents']=[station]
            page.locator('.compact-station-picker summary').click()
            assert page.get_by_role('button',name='Инвентаризация',exact=True).count()==0
            assert page.get_by_role('button',name='Проверка устройств',exact=True).count()==0
            nav.get_by_role('link',name='Рабочие станции',exact=True).click()
            expect(page.get_by_role('checkbox',name='Снять отметку LAB-01',exact=True)).to_be_checked()
            assert page.get_by_role('button',name='Рассчитать план обновлений',exact=True).count()==0
            assert page.get_by_role('button',name='Проверить SHA-256',exact=True).count()==0
            page.keyboard.press('Control+k')
            switcher=page.get_by_role('dialog',name='Переход к разделу')
            switcher.get_by_role('searchbox').fill('stations')
            assert switcher.get_by_role('link').count()==1
            page.keyboard.press('Escape')
            switcher.wait_for(state='hidden')
            assert len(commands)==0
            # Contextual help uses local documentation only, never dispatches commands.
            help_writes=[]
            def record_help_write(request):
                if '/api/' in request.url and request.method in ('POST','PUT','PATCH','DELETE'):
                    help_writes.append(request.url)
            page.on('request',record_help_write)
            help_button=page.get_by_role('button',name='Справка и обучение',exact=True)
            help_button.click()
            help_dialog=page.get_by_role('dialog',name='Справка и обучение')
            expect(help_dialog.get_by_role('heading',name='Рабочие станции',exact=True)).to_be_visible()
            assert help_dialog.get_by_role('searchbox').evaluate('el=>document.activeElement===el')
            expect(help_dialog.get_by_text('Как пользоваться',exact=True)).to_be_visible()
            help_dialog.get_by_role('searchbox').fill('Как отправить сообщение гостю?')
            help_dialog.get_by_role('button',name=re.compile('Отправить сообщение гостю')).first.click()
            expect(help_dialog.get_by_text('Шаг 1 из 3',exact=True)).to_be_visible()
            help_dialog.get_by_role('button',name='Далее',exact=True).click()
            expect(help_dialog.get_by_text('Шаг 2 из 3',exact=True)).to_be_visible()
            expect(help_dialog.get_by_text('Тип и предпросмотр',exact=True)).to_be_visible()
            for width in (320,390,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'), width
                assert help_dialog.evaluate('el=>el.scrollWidth <= el.clientWidth+2'), width
                page.screenshot(path=str(root/f'react-ux-help-{width}.png'))
                if width==320:
                    help_dialog.get_by_role('button',name='Темы и поиск',exact=True).click()
                    expect(help_dialog.get_by_role('searchbox')).to_be_visible()
                    help_dialog.get_by_role('button',name='К инструкции',exact=True).click()
                    expect(help_dialog.get_by_text('Шаг 2 из 3',exact=True)).to_be_visible()
            page.keyboard.press('Escape')
            help_dialog.wait_for(state='hidden')
            assert help_button.evaluate('el=>document.activeElement===el')
            help_button.click()
            help_dialog.get_by_role('searchbox').fill('Как отправить сообщение гостю?')
            help_dialog.get_by_role('button',name=re.compile('Отправить сообщение гостю')).first.click()
            help_dialog.get_by_role('link',name='Перейти: Действия на ПК',exact=True).click()
            help_dialog.wait_for(state='hidden')
            expect(page.get_by_role('heading',name='Действия на ПК',exact=True)).to_be_visible()
            assert page.evaluate('location.hash')=='#stations?view=commands'
            nav.get_by_role('link',name='Рабочие станции',exact=True).click()
            expect(page.get_by_role('heading',name='Рабочие станции',exact=True)).to_be_visible()
            assert page.evaluate('location.hash')=='#stations'
            assert len(commands)==0 and not help_writes, help_writes
            page.remove_listener('request',record_help_write)
            reveal_fleet_filters()
            sort_field=page.locator('.fleet-filters').get_by_role('combobox',name='Сортировка',exact=True)
            sort_field.click()
            assert sort_field.get_attribute('aria-expanded')=='true'
            sort_field.press('End')
            sort_field.press('Enter')
            assert 'Здоровье' in sort_field.inner_text()
            sort_field.press('ArrowDown')
            sort_field.press('Home')
            sort_field.press('Enter')
            assert 'По имени' in sort_field.inner_text()
            sort_field.click()
            sort_field.press('Escape')
            assert sort_field.get_attribute('aria-expanded')=='false'
            assert sort_field.evaluate('el=>document.activeElement===el')
            page.locator('.fleet-filter-fields').get_by_role('button',name='Готово').click()
            expect(page.get_by_role('button',name='План зала',exact=True)).to_have_count(0)
            nav.get_by_role('link',name='Действия на ПК',exact=True).click()
            picker=page.locator('.command-picker')
            picker.get_by_role('button',name='Все команды',exact=True).click()
            assert picker.locator('.command-card').count()>=41
            for action in ('Проверить Chrome и Selenium','Проверить загрузку Steam','Проверить загрузку Discord','Проверить загрузку YouTube'):
                expect(picker.get_by_role('button',name=action,exact=True)).to_have_count(1)
            def command_bounds():
                assert picker.locator('.command-card').evaluate_all("""nodes=>nodes.every(n=>{const box=n.getBoundingClientRect();return [...n.querySelectorAll('.command-text strong,.command-text small')].every(e=>{const r=e.getBoundingClientRect();return r.left>=box.left-1&&r.right<=box.right+1&&r.top>=box.top-1&&r.bottom<=box.bottom+1&&e.scrollWidth<=e.clientWidth+1&&e.scrollHeight<=e.clientHeight+1})})""")
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2')
            for width,height in ((1393,547),(1440,850),(992,850),(390,850),(320,850)):
                page.set_viewport_size({'width':width,'height':height})
                group_nav=picker.locator('.command-categories')
                category_select=picker.get_by_role('combobox',name='Группа действий')
                assert group_nav.is_visible() != category_select.is_visible()
                if group_nav.is_visible():
                    assert group_nav.bounding_box()['x']+group_nav.bounding_box()['width']<=picker.locator('.command-results').bounding_box()['x']+1
                else:
                    category_select.focus()
                    category_select.select_option('health')
                    expect(picker.locator('.command-list-title')).to_contain_text('Диагностика')
                    category_select.select_option('all')
                command_bounds()
                recipient_geometry(page.locator('.operations-inspector .recipient-picker'))
                assert picker.locator('.command-card').evaluate_all("nodes=>nodes.every((n,i)=>!nodes[i+1]||n.getBoundingClientRect().bottom<=nodes[i+1].getBoundingClientRect().top+1)")
                page.evaluate("document.querySelectorAll('main,.page-content').forEach(e=>e.scrollTop=0);window.scrollTo(0,0)")
                page.screenshot(path=str(root/f'react-ux-recipient-workflow-{width}.png'),animations='disabled')
            page.set_viewport_size({'width':1440,'height':850})
            # Notices run over the desktop Agent independently of guest AI, Service and pending jobs.
            live_pc={**station,'online':True,'serviceOnline':False,'jobs':[dict(id='c'*32,kind='inventory',state='delivered',created=now)],
                     'snapshot':{**station['snapshot'],'agentVersion':'1.4.10'}}
            fixtures['admin/agents']=[live_pc,{**station,'id':'8'*32,'name':'LAB-Service','online':False,'serviceOnline':True},
                {**live_pc,'id':notice_old,'name':'LAB-Legacy','snapshot':{**station['snapshot'],'agentVersion':'1.1.17'}},
                {**live_pc,'id':notice_live,'name':'LAB-Live'}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            notice_ui=page.locator('.station-notices')
            toast=notice_ui.get_by_role('button',name='Обычное уведомление',exact=True)
            center=notice_ui.get_by_role('button',name='Важное уведомление',exact=True)
            toast.click()
            notice_scope=notice_ui.locator('.notice-recipients .recipient-picker .target-scope')
            expect(notice_scope).to_be_visible()
            recipient_geometry(notice_ui.locator('.notice-recipients .recipient-picker'))
            expect(page.locator('.fleet-workspace-toolbar .target-scope')).to_have_count(0)
            notice_scope.click()
            scope.get_by_label('Номера ПК').fill('1')
            scope.get_by_role('button',name='Выбрать · 1',exact=True).click()
            expect(notice_ui.locator('.recipient-picker summary')).to_contain_text('1 выбрано')
            assert not notices and not commands
            page.locator('.compact-station-picker summary').click()
            expect(page.get_by_role('checkbox',name=re.compile('LAB-Service'))).to_be_disabled(timeout=8000)
            # A single mouse move can cross several cards. The final disabled card stays untouched.
            cards=page.locator('.compact-station-picker .station-option')
            expect(cards).to_have_count(4)
            for i in [0,2]:
                cards.nth(i).scroll_into_view_if_needed()
            start=cards.first.bounding_box()
            end=cards.last.bounding_box()
            assert abs(start['y']-end['y'])<3
            def sweep(reverse=False):
                a,b=(end,start) if reverse else (start,end)
                page.mouse.move(a['x']+a['width']/2,a['y']+16)
                page.mouse.down()
                page.mouse.move(b['x']+b['width']/2,b['y']+16,steps=1)
                page.mouse.up()
            sweep()
            expect(cards.locator('[aria-checked=true]')).to_have_count(0)
            sweep()
            expect(cards.locator('[aria-checked=true]')).to_have_count(3)
            expect(cards.last.get_by_role('checkbox')).not_to_be_checked()
            cards.first.get_by_role('checkbox').press('Space')
            expect(cards.first.get_by_role('checkbox')).not_to_be_checked()
            cards.first.get_by_role('checkbox').press('Space')
            for name in ('LAB-Legacy','LAB-Live'):
                page.get_by_role('checkbox',name=re.compile(name)).check()
            page.locator('.compact-station-picker summary').click()
            duration=notice_ui.get_by_role('spinbutton',name='Длительность в секундах')
            composer=notice_ui.get_by_role('textbox',name='Сообщение гостю')
            send_notice=notice_ui.get_by_role('button',name=re.compile('^Отправить ·'))
            preview=notice_ui.get_by_role('region',name='Предпросмотр уведомления')
            countdown=preview.get_by_role('progressbar',name='Оставшееся время показа')
            notice_confirm=page.get_by_role('dialog',name='Подтверждение уведомления')
            expect(duration).to_have_value('5')
            expect(composer).to_have_attribute('maxlength','1000')
            composer.fill('   ')
            expect(send_notice).to_be_disabled()
            composer.fill(notice_text)
            duration.fill('301')
            expect(send_notice).to_be_disabled()
            duration.fill('1')
            expect(countdown).to_be_visible()
            expect(preview).to_contain_text('Показ завершён')
            preview.get_by_role('button',name='Повторить просмотр').click()
            expect(countdown).to_be_visible()
            assert not notices and not commands
            duration.fill('9')
            expect(send_notice).to_have_text('Отправить · 2 ПК')
            expect(notice_ui).to_contain_text('Пропущены · для смены времени нужен агент 1.1.18 · LAB-Legacy')
            send_notice.click()
            notice_confirm.get_by_role('button',name='Подтвердить отправку').click()
            report=notice_ui.get_by_role('region',name='Результат уведомления')
            expect(report).to_contain_text('В очереди · 1 из 3')
            expect(report.get_by_role('row').filter(has_text='LAB-Live')).to_contain_text('Очередь уведомлений заполнена')
            center.click()
            expect(report).to_have_count(0)
            expect(duration).to_have_value('5')
            expect(composer).to_have_value(notice_text)
            for value in ('0','1.5','31'):
                duration.fill(value)
                expect(send_notice).to_be_disabled()
            notice_ui.get_by_role('button',name='15 с',exact=True).click()
            expect(countdown).to_have_attribute('max','15000')
            notice_ui.get_by_role('button',name='5 с',exact=True).click()
            expect(notice_ui).to_contain_text('снимается блокировка')
            send_notice.click()
            expect(notice_confirm).to_contain_text('запрашивает показ на мониторе активного приложения на 5 с')
            expect(notice_confirm).to_contain_text('Только если Windows разрешит, окно действительно на переднем плане и текст целиком виден')
            expect(notice_confirm).to_contain_text('ввод может быть заблокирован не более чем на 30 с')
            expect(notice_confirm).to_contain_text('Ctrl+Alt+Del')
            expect(notice_confirm).to_contain_text('Windows может ограничить показ поверх эксклюзивного полноэкранного режима')
            notice_confirm.get_by_role('button',name='Назад').click()
            assert len(notices)==1
            for width in (320,390,768,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                assert notice_ui.evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
            send_notice.click()
            notice_confirm.get_by_role('button',name='Показать важное уведомление с блокировкой').click()
            expect(report.get_by_role('row').filter(has_text='LAB-Legacy')).to_contain_text('за последнюю минуту')
            expect(report.get_by_role('row').filter(has_text='LAB-Live')).to_contain_text('Агент не в сети')
            expect(report).to_contain_text('Windows отклонила ограничение ввода')
            assert len(notices)==2 and not commands
            page.locator('.compact-station-picker summary').click()
            for name in ('LAB-Legacy','LAB-Live'):
                page.get_by_role('checkbox',name=re.compile(name)).uncheck()
            page.locator('.compact-station-picker summary').click()
            notice_ui.get_by_role('button',name='К каталогу').click()
            # Window close is a scoped live request, never a queue command or a bulk action.
            state.update(process_test=True,fresh_process=True)
            fixtures['admin/agents']=[station,{**station,'id':process_pc2,'name':'LAB-02'}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            page.locator('.compact-station-picker summary').click()
            first_pc=page.get_by_role('checkbox',name=re.compile('LAB-01'))
            second_pc=page.get_by_role('checkbox',name=re.compile('LAB-02'))
            second_pc.check()
            picker.get_by_role('button',name='Закрыть процесс',exact=True).click()
            expect(page.get_by_text('В разделе «Выбор ПК» отметьте один компьютер.',exact=True)).to_be_visible()
            expect(page.get_by_role('button',name=re.compile('^Выполнить ·'))).to_have_count(0)
            assert not process_leases
            second_pc.uncheck()
            first_panel=page.get_by_role('region',name='Активные процессы · LAB-01')
            first_panel.get_by_role('button',name='Начать просмотр').click()
            first_panel.get_by_text('First app',exact=True).wait_for()
            expect(first_panel.get_by_role('button',name=re.compile('^Закрыть окно'))).to_have_count(1)
            first_panel.get_by_role('searchbox',name='Поиск процесса').fill('815')
            expect(first_panel.get_by_text('System',exact=True)).to_have_count(0)
            with page.expect_response(lambda r:r.url.endswith('/'+pcid+'/process-view/stop')):
                first_pc.uncheck()
            state['fresh_process']=False
            second_pc.check()
            second_panel=page.get_by_role('region',name='Активные процессы · LAB-02')
            with page.expect_response(lambda r:r.url.endswith('/'+process_pc2+'/process-view')):
                second_panel.get_by_role('button',name='Начать просмотр').click()
            assert process_leases[pcid]!=process_leases[process_pc2]
            expect(second_panel.get_by_role('searchbox',name='Поиск процесса')).to_have_value('')
            expect(second_panel.get_by_role('button',name=re.compile('^Закрыть окно'))).to_have_count(0)
            state['fresh_process']=True
            second_panel.get_by_text('Second app',exact=True).wait_for()
            expect(page.get_by_text('First app',exact=True)).to_have_count(0)
            second_panel.get_by_role('button',name='Можно закрыть',exact=True).click()
            expect(second_panel.get_by_text('System',exact=True)).to_have_count(0)
            close_window=second_panel.get_by_role('button',name='Закрыть окно Second app · PID 815',exact=True)
            page.evaluate('window.reviewAction=true')
            close_window.click()
            expect(approval).to_contain_text('Second app')
            page.keyboard.press('Escape')
            expect(approval).to_have_count(0)
            expect(close_window).to_be_focused()
            assert not process_closes
            review_action(close_window.click,'LAB-02','Second app')
            second_panel.get_by_text('Закрытие выполняется',exact=True).wait_for()
            expect(close_window).to_be_disabled()
            with page.expect_response(lambda r:r.url.endswith('/'+process_pc2+'/process-view/stop')):
                picker.get_by_role('button',name='Открыть агент',exact=True).click()
            assert process_stops==[pcid,process_pc2] and len(process_closes)==1 and not commands
            state['process_test']=False
            second_pc.uncheck()
            first_pc.check()
            page.locator('.compact-station-picker summary').click()
            fixtures['admin/agents']=[station]
            # A filter may not leave a callable action outside the current result set.
            search=picker.get_by_role('searchbox',name='Поиск команды')
            search.fill('инвентаризацию')
            search.press('Enter')
            expect(page.locator('.command-selection strong')).to_have_text('Обновить инвентаризацию')
            search.fill('SMART')
            expect(picker.locator('[aria-pressed=true]')).to_have_count(0)
            expect(page.locator('.dispatch-action')).to_have_count(0)
            expect(page.locator('.command-selection')).not_to_contain_text('инвентаризацию')
            search.press('Enter')
            expect(page.locator('.command-selection strong')).to_have_text('SMART')
            picker.get_by_role('button',name='Игровые лаунчеры',exact=True).click()
            expect(page.locator('.dispatch-action')).to_have_count(0)
            # Selecting a non-default launcher must update the card, inspector and exact confirmation.
            fixtures['admin/agents']=[{**station,'desktopAppsReady':True,'appsStatus':'ready'}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            launch_card=picker.get_by_role('button',name='Открыть лаунчер',exact=True)
            launch_card.click()
            launcher_field=page.get_by_role('combobox',name='Лаунчер',exact=True)
            expect(launcher_field).to_have_text('Steam')
            launcher_field.click()
            page.get_by_role('option',name='TLauncher',exact=True).click()
            expect(launcher_field).to_have_text('TLauncher')
            expect(launch_card).to_contain_text('TLauncher')
            expect(launch_card).not_to_contain_text('Steam')
            expect(page.locator('.command-selection strong')).to_have_text('Открыть · TLauncher')
            search.fill('Steam')
            expect(page.locator('.dispatch-action')).to_have_count(0)
            search.fill('TLauncher')
            launch_card.click()
            expect(launcher_field).to_have_text('TLauncher')
            page.evaluate('window.reviewAction=true')
            launch_once=page.get_by_role('button',name='Выполнить · 1 ПК',exact=True)
            launch_once.click()
            expect(approval).to_contain_text('Открыть · TLauncher')
            expect(approval).not_to_contain_text('Steam')
            expect(approval).to_contain_text('LAB-01')
            # Losing eligibility even briefly invalidates an already open review.
            fixtures['admin/agents']=[{**station,'online':False}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(launch_once).to_be_disabled()
            fixtures['admin/agents']=[{**station,'desktopAppsReady':True,'appsStatus':'ready'}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(launch_once).to_be_enabled()
            approval.get_by_role('button',name='Подтвердить',exact=True).click()
            expect(page.get_by_text('Состояние ПК изменилось. Проверьте выбор и подтвердите заново.',exact=True)).to_be_visible()
            assert not commands
            # Hold the real form POST. The old response must not populate a different form.
            held_launch=[]
            hold_path='**/admin/jobs/batch'
            page.route(hold_path,lambda route: held_launch.append(route))
            launch_once.click()
            with page.expect_request(lambda r:r.url.endswith('/jobs/batch')):
                approval.get_by_role('button',name='Подтвердить',exact=True).click()
            expect(launch_once).to_be_disabled()
            assert len(held_launch)==1
            posted=held_launch[0].request.post_data_json
            assert posted['kind']=='app-open-tlauncher' and posted['agentIds']==[pcid]
            page.evaluate("pc=>location.hash='stations?pc='+pc",pcid)
            quick=page.get_by_role('group',name='Быстрая диагностика')
            expect(quick).to_be_visible()
            held_launch[0].fulfill(json=[dict(id=pcid,status='busy',jobId=None)])
            page.unroute(hold_path)
            expect(quick.get_by_role('button',name='После замены USB')).to_be_enabled()
            expect(page.get_by_text(re.compile('Ни одна команда не поставлена в очередь'))).to_have_count(0)
            expect(quick.get_by_role('button')).to_have_count(3)
            quick.get_by_role('button',name='Проверить диски').click()
            expect(page.locator('.command-selection strong')).to_have_text('SMART')
            expect(page.locator('.command-targets')).to_contain_text('LAB-01')
            expect(page.locator('.batch-results')).to_have_count(0)
            expect(approval).to_have_count(0)
            # Prepare only completed allowlisted jobs, with one station and a fresh approval.
            diagnostic_jobs=['preparation-recheck','inventory','fix-windows-diagnose','fix-storage-health',
                             'fix-boot-diagnose','fix-apex-diagnose','fix-game-network-diagnose','update-software-scan']
            history=[dict(id=f'{i+50:032x}',kind=k,created=now,state='completed')
                     for i,k in enumerate(diagnostic_jobs+['restart-pc'])]
            history.append(dict(id='f'*32,kind='inventory',created=now,state='cancelled'))
            fixtures['admin/agents']=[{**station,'jobs':history}]
            page.evaluate("pc=>location.hash='stations?pc='+pc+'&tab=jobs'",pcid)
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            repeat=page.get_by_role('button',name='Подготовить повтор',exact=True)
            expect(repeat).to_have_count(8)
            page.locator('.diagnostic-row').filter(has_text='инвентаризацию').get_by_role('button',name='Подготовить повтор').click()
            expect(page.locator('.command-selection strong')).to_have_text('Обновить инвентаризацию')
            expect(page.locator('.command-targets')).to_contain_text('LAB-01')
            expect(approval).to_have_count(0)
            launch_once.click()
            expect(approval).to_contain_text('Обновить инвентаризацию')
            expect(approval).to_contain_text('LAB-01')
            approval.get_by_role('button',name='Отмена',exact=True).click()
            page.evaluate('window.reviewAction=false')
            assert not commands
            page.get_by_role('button',name='К общему выбору',exact=True).click()
            # Read-only diagnostics use the selected PC and never inherit installation or restart approval.
            read_checks={
                'app-check-tlauncher':'Проверить TLauncher',
                'app-check-installation':'Проверить состояние установки',
                'app-check-profile':'Проверить состояние профиля F5',
                'app-check-gta6':'Проверить готовность GTA 6 и Vice Link',
                'app-check-gta-session':'Проверить завершение сеанса GTA 6',
            }
            check_requests=[]
            def check_route(route):
                payload=route.request.post_data_json
                kind=payload['kind']
                assert kind in read_checks and payload['agentIds']==[pcid]
                assert not any(v for k,v in payload.items() if k.startswith('confirm') or k=='waitForDesktop')
                check_requests.append(kind)
                job_id=f'{len(check_requests)+100:032x}'
                fixtures['admin/agents'][0]['jobs']=[dict(id=job_id,kind=kind,state='completed',created=now,result='Fixture · '+kind)]
                route.fulfill(json=[dict(id=pcid,status='queued',jobId=job_id)])
            page.route(hold_path,check_route)
            picker.get_by_role('button',name='Диагностика',exact=True).click()
            for kind,title in read_checks.items():
                picker.get_by_role('button',name=title,exact=True).click()
                expect(page.locator('.command-selection strong')).to_have_text(title)
                if not check_requests:
                    expect(launch_once).to_be_disabled()
                    fixtures['admin/agents']=[{**station,'desktopAppsReady':True,'appsStatus':'ready'}]
                    page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                review_action(launch_once.click,title,'LAB-01')
                expect(page.locator('.batch-result')).to_contain_text('Fixture · '+kind)
            assert check_requests==list(read_checks) and not commands
            page.unroute(hold_path,check_route)
            picker.get_by_role('button',name='Игровые лаунчеры',exact=True).click()
            assert picker.locator('.command-card').count()==5
            # Roblox is a separate command. A generic app channel or Explorer handoff must not unlock it.
            roblox_title='Запустить Roblox с исправлением'
            roblox_posts=[]
            def roblox_route(route):
                body=route.request.post_data_json
                assert body==dict(kind='app-open-roblox',agentIds=[pcid],confirmInstallation=True),body
                roblox_posts.append(body)
                job_id=f'{len(roblox_posts)+5000:032x}'
                job=dict(id=job_id,kind=body['kind'],state='queued',created=now)
                if len(roblox_posts)==1:job.update(state='failed',result='Roblox · окно не подтверждено')
                fixtures['admin/agents'][0]['jobs']=[job]
                route.fulfill(json=[dict(id=pcid,status='queued',jobId=job_id)])
            page.route(hold_path,roblox_route)
            picker.get_by_role('button',name=roblox_title,exact=True).click()
            expect(launch_once).to_be_disabled()
            expect(page.locator('.command-selection')).to_contain_text('подписанный установщик')
            fixtures['admin/agents'][0].update(robloxLaunchReady=True,appsStatus='shell',launcherOpenReady=True)
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.command-targets')).to_contain_text('без повышения прав')
            expect(launch_once).to_be_disabled()
            fixtures['admin/agents'][0].update(appsStatus='ready',launcherOpenReady=False)
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(launch_once).to_be_enabled()
            page.evaluate('window.reviewAction=true')
            launch_once.click()
            expect(approval).to_contain_text('подписанный установщик Roblox')
            approval.get_by_role('button',name='Отмена',exact=True).click()
            assert not roblox_posts
            review_action(launch_once.click,roblox_title,'LAB-01','Вход в Roblox выполнит игрок')
            expect(page.locator('.batch-result')).to_contain_text('Roblox · окно не подтверждено')
            assert len(roblox_posts)==1
            page.unroute(hold_path,roblox_route)
            # LANGAME issues a single fixed title. Never dispatch from a search, a preview, or a cancelled review.
            issue_requests=[]
            def langame_route(route):
                body=route.request.post_data_json
                assert body==dict(kind='app-langame-cs2',agentIds=[pcid],confirmServicing=True),body
                issue_requests.append(body)
                job_id='cd'*16
                fixtures['admin/agents'][0]['jobs']=[dict(id=job_id,kind=body['kind'],state='failed',created=now,result='LANGAME · выдача не подтверждена')]
                route.fulfill(json=[dict(id=pcid,status='queued',jobId=job_id)])
            page.route(hold_path,langame_route)
            issue_title='Выдать Counter-Strike 2 через LANGAME'
            picker.get_by_role('button',name=issue_title,exact=True).click()
            page.evaluate('window.reviewAction=true')
            launch_once.click()
            expect(approval).to_contain_text(issue_title)
            expect(approval).to_contain_text('клубный аккаунт')
            approval.get_by_role('button',name='Отмена',exact=True).click()
            assert not issue_requests
            review_action(launch_once.click,issue_title,'LAB-01')
            expect(page.locator('.batch-result')).to_contain_text('LANGAME · выдача не подтверждена')
            assert len(issue_requests)==1
            page.unroute(hold_path,langame_route)
            fixtures['admin/agents']=[station]
            for action in ('Открыть лаунчер','Сайт лаунчера','Обновить лаунчер'):
                picker.get_by_role('button',name=action,exact=True).click()
                page.get_by_role('combobox',name='Лаунчер',exact=True).click()
                opening=action=='Открыть лаунчер'
                assert page.get_by_role('option').count()==(10 if opening else 8)
                for label in ('VODKA','GTA 6 через VODKA'):
                    expect(page.get_by_role('option',name=label,exact=True)).to_have_count(1 if opening else 0)
                page.get_by_role('option',name='Steam',exact=True).click()
            picker.get_by_role('button',name='Обновить лаунчер',exact=True).click()
            page.get_by_role('combobox',name='Лаунчер',exact=True).click()
            assert page.get_by_role('option').count()==8
            page.get_by_role('option',name='Battle.net',exact=True).click()
            expect(page.locator('.command-selection strong')).to_have_text('Обновить у издателя · Battle.net')
            page.get_by_role('combobox',name='Источник обновления').click()
            page.get_by_role('option',name='Профиль клуба · пилот',exact=True).click()
            expect(page.locator('.command-selection strong')).to_have_text('Обслужить Battle.net')
            # A claimed installer blocks dispatch but must still explain recovery on the selected PC.
            fixtures['admin/agents']=[{**station,'automationReady':False,'automationStatus':'claimed'}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            picker.get_by_role('searchbox',name='Поиск команды').fill('NVIDIA')
            picker.get_by_role('button',name='G HUB и NVIDIA',exact=True).click()
            component=page.get_by_role('combobox',name='Компонент',exact=True)
            component.click()
            page.get_by_role('option',name='Драйвер NVIDIA',exact=True).click()
            expect(component).to_have_text('Драйвер NVIDIA')
            expect(page.locator('.command-selection strong')).to_have_text('Обновление драйвера NVIDIA')
            worker_status=page.locator('.operations-inspector .worker-status')
            expect(worker_status).to_contain_text('Установка не завершена')
            wait_desktop=page.locator('.operations-inspector').get_by_role('checkbox',name='Выполнить после игры',exact=True)
            expect(wait_desktop).to_be_disabled()
            expect(worker_status).to_contain_text('В Setup Center от имени администратора выберите «Проверить незавершённую автоматизацию»')
            expect(page.get_by_role('button',name='Выполнить · 1 ПК',exact=True)).to_be_disabled()
            assert not commands
            # The station returns to on-demand after code 21. An inventory refresh cannot prove elevation.
            no_admin=dict(id='c'*32,kind='update-nvidia-driver',created=now,state='failed',
                          result='FlaUI Worker не получил права администратора (код 21). Установщик не запущен.')
            retry_pc={**station,'automationReady':False,'automationStatus':'on-demand',
                      'jobs':[no_admin,dict(id='d'*32,kind='update-nvidia-check',created=now,state='completed')]}
            fixtures['admin/agents']=[retry_pc]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(worker_status).to_contain_text('Последний запуск без прав · 21')
            expect(worker_status).to_have_attribute('data-ready','false')
            expect(page.get_by_role('button',name='Выполнить · 1 ПК',exact=True)).to_be_enabled()
            fixtures['admin/agents']=[{**retry_pc,'automationReady':True,'automationStatus':'ready'}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(worker_status).to_have_attribute('data-ready','true')
            expect(worker_status).not_to_contain_text('Последний запуск без прав')
            fixtures['admin/agents']=[station]
            picker.get_by_role('searchbox',name='Поиск команды').fill('Zapret')
            assert picker.locator('.command-card').count()>=5
            # The installed Agent can use the interactive Explorer even after an elevated setup.
            shell_pc={**station,'snapshot':{**station['snapshot'],'elevated':True},'zapretAllowed':True,
                      'desktopAppsReady':False,'launcherOpenReady':True,'appsStatus':'shell'}
            fixtures['admin/agents']=[shell_pc]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            page.locator('.compact-station-picker summary').click()
            first_pc.uncheck()
            run_app=page.get_by_role('button',name='Выполнить · 1 ПК')
            picker.get_by_role('searchbox',name='Поиск команды').fill('Обновить лаунчер')
            picker.get_by_role('button',name='Обновить лаунчер',exact=True).click()
            expect(first_pc).to_be_disabled()
            picker.get_by_role('searchbox',name='Поиск команды').fill('VODKA')
            picker.get_by_role('button',name='Открыть лаунчер',exact=True).click()
            for label in ('VODKA','GTA 6 через VODKA'):
                page.get_by_role('combobox',name='Лаунчер',exact=True).click()
                page.get_by_role('option',name=label,exact=True).click()
                expect(page.locator('.command-selection strong')).to_have_text('Открыть · '+label)
                expect(first_pc).to_be_disabled()
            mode=page.get_by_role('combobox',name='Режим запуска GTA 6',exact=True)
            expect(mode).to_have_text('Запустить GTA 6')
            local_pc={**station,'desktopAppsReady':True,'appsStatus':'ready'}
            for extended in (False,True):
                if extended:
                    mode.click()
                    page.get_by_role('option',name='Расширенный запуск',exact=True).click()
                    expect(page.locator('.command-selection strong')).to_have_text('Расширенный запуск · GTA 6 через VODKA')
                    expect(page.get_by_role('combobox',name='Лаунчер',exact=True)).to_have_text('GTA 6 через VODKA')
                    expect(first_pc).to_be_disabled()
                for blocked in (
                    {**local_pc,'serviceVersion':'1.1.33'},
                    {**local_pc,'snapshot':{**station['snapshot'],'agentVersion':'1.1.33'}},
                    {**local_pc,'appsStatus':'shell','launcherOpenReady':True},
                    {**local_pc,'snapshot':{**station['snapshot'],'elevated':True}},
                    shell_pc
                ):
                    fixtures['admin/agents']=[local_pc]
                    page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                    expect(first_pc).to_be_enabled()
                    fixtures['admin/agents']=[blocked]
                    page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                    expect(first_pc).to_be_disabled()
            assert not commands
            picker.get_by_role('searchbox',name='Поиск команды').fill('USB')
            picker.get_by_role('button',name='Переподключить USB',exact=True).click()
            for device in ('Гарнитура','Мышь','Клавиатура'):
                page.get_by_role('combobox',name='Тип устройства',exact=True).click()
                page.get_by_role('option',name=device,exact=True).click()
                expect(page.locator('.command-selection strong')).to_have_text('Переподключить USB · '+device)
                expect(first_pc).to_be_enabled()
                first_pc.check()
                expect(run_app).to_be_enabled()
                first_pc.uncheck()
            fixtures['admin/agents']=[{**shell_pc,'serviceVersion':'1.1.33'}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(first_pc).to_be_disabled()
            fixtures['admin/agents']=[shell_pc]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            picker.get_by_role('searchbox',name='Поиск команды').fill('Zapret')
            for action in ('Открыть YouTube','Запустить Discord','Остановить профиль F5'):
                picker.get_by_role('button',name=action,exact=True).click()
                assert picker.get_by_role('button',name=action,exact=True).get_attribute('aria-pressed')=='true'
                expect(first_pc).to_be_enabled()
                first_pc.check()
                expect(run_app).to_be_enabled()
                first_pc.uncheck()
            discord_command=picker.get_by_role('button',name='Запустить Discord',exact=True)
            expect(discord_command).to_contain_text('Discord Voice')
            expect(discord_command).to_contain_text('Голос проверьте в канале Discord')
            discord_command.click()
            fixtures['admin/agents']=[{**shell_pc,'launcherOpenReady':False,'appsStatus':'locked'}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(first_pc).to_be_disabled()
            fixtures['admin/agents']=[{**shell_pc,'online':False,'launcherOpenReady':False,'appsStatus':'stale'}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            picker.get_by_role('button',name='Остановить профиль F5',exact=True).click()
            expect(first_pc).to_be_enabled()
            picker.get_by_role('button',name='Запустить Discord',exact=True).click()
            expect(first_pc).to_be_disabled()
            fixtures['admin/agents']=[shell_pc]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            first_pc.check()
            page.locator('.compact-station-picker summary').click()
            fixtures['admin/agents']=[station]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            picker.get_by_role('button',name='Отключение Zapret и WARP',exact=True).click()
            page.get_by_role('combobox',name='Что отключить',exact=True).click()
            page.get_by_role('option',name='Отключить WARP и остановить Zapret',exact=True).click()
            expect(page.get_by_role('button',name='Выполнить · 1 ПК')).to_be_enabled()
            zapret_command=picker.get_by_role('button',name='Zapret и WARP',exact=True)
            expect(zapret_command).to_contain_text('Общий профиль для Discord и YouTube')
            expect(zapret_command).to_contain_text('без открытия приложений')
            zapret_command.click()
            network_note=page.locator('.operations-inspector .command-help[role="status"]')
            expect(network_note).to_contain_text('На одном ALT служба проверит ответ шлюза Discord (WebSocket HELLO)')
            expect(network_note).to_contain_text('доступ к обновлениям Discord и главной странице YouTube')
            expect(network_note).to_contain_text('Приложения не открываются. Вход в Discord и голосовая связь не проверяются')
            for version in ('1.1.34','1.1.42','1.1.33'):
                fixtures['admin/agents']=[{**station,'serviceVersion':version,'zapretAllowed':False}]
                page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                expect(network_note).to_contain_text('Служба '+version+'.')
                if version=='1.1.33':
                    expect(network_note).to_contain_text('может выбрать ALT только по Discord, без проверки YouTube')
                else:
                    expect(network_note).to_contain_text('Discord и YouTube проверяются на одном ALT без подтверждения ответа шлюза по WebSocket')
                expect(network_note).not_to_contain_text('WebSocket HELLO')
                expect(network_note).to_contain_text('обновите службу до 1.1.43')
            expect(page.get_by_role('region',name='Предварительная проверка команды')).to_contain_text('Zapret доступен только в России')
            expect(page.get_by_role('button',name='Выполнить · 1 ПК')).to_be_disabled()
            fixtures['admin/agents']=[{**station,'zapretAllowed':True}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            page.get_by_role('combobox',name='Подключение',exact=True).click()
            page.get_by_role('option',name='Zapret → WARP',exact=True).click()
            expect(page.get_by_role('region',name='Предварительная проверка команды').get_by_text('Нет профиля Zapret или пакета клуба',exact=True)).to_be_visible()
            expect(page.get_by_role('button',name='Выполнить · 1 ПК')).to_be_disabled()
            fixtures['admin/agents']=[{**station,'zapretAllowed':True,'apexNetworkReady':True,'warpFallbackReady':False,'networkIssues':{'warp':'mismatch'}}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.get_by_role('region',name='Предварительная проверка команды')).to_contain_text('WARP · версия клиента отличается от пакета клуба',timeout=8000)
            expect(page.get_by_role('button',name='Выполнить · 1 ПК')).to_be_disabled()
            fixtures['admin/agents']=[station]
            assert not page.get_by_role('combobox',name='Добавить ПК').count()
            picker.get_by_role('button',name='Рабочий стол',exact=True).click()
            picker.get_by_role('button',name='Открыть агент',exact=True).click()
            assert picker.get_by_role('button',name='Открыть агент',exact=True).get_attribute('aria-pressed')=='true'
            assert page.locator('.table-scroll').first.evaluate("n=>getComputedStyle(n).scrollbarWidth==='none'")
            assert page.locator('.compact-station-picker summary').evaluate("n=>getComputedStyle(n).listStyleType==='none'")
            page.screenshot(path=str(root/'react-commands.png'),full_page=True)
            preflight=page.get_by_role('region',name='Предварительная проверка команды')
            preflight.get_by_text('Доступен по каналу',exact=True).wait_for()
            preflight.get_by_text('Нет активных заданий',exact=True).wait_for()
            # A connected service cannot run an Agent action when the Agent loses contact.
            run_selected=page.get_by_role('button',name='Выполнить · 1 ПК')
            fixtures['admin/agents']=[{**station,'online':False}]
            expect(run_selected).to_be_disabled(timeout=8000)
            expect(preflight).to_contain_text('Агент не в сети')
            assert len(commands)==0
            fixtures['admin/agents']=[station]
            expect(run_selected).to_be_enabled(timeout=8000)
            page.get_by_role('button',name='Выполнить · 1 ПК').click()
            page.get_by_text('LAB-01 · В очереди',exact=True).wait_for()
            expect(page.locator('.batch-results')).to_contain_text('Открыть агент · Ответ получен')
            assert len(commands)==1 and commands[0]['kind']=='agent-fullscreen'
            page.get_by_text('Ожидаем запись задания в истории',exact=True).wait_for()
            expect(run_selected).to_be_disabled()
            expect(preflight).to_contain_text('В очереди')
            expect(page.get_by_text(re.compile('Недоступно среди выбранных'))).to_have_count(0)
            station['jobs']=[{'id':'b'*32,'kind':'agent-fullscreen','state':'queued','created':now}]
            page.get_by_role('button',name='Отменить задание',exact=True).click()
            page.get_by_text('LAB-01 · Отменено',exact=True).wait_for()
            assert page.get_by_role('button',name='Отменить задание',exact=True).count()==0
            # A separate in-flight response must not be reported as a lost connection.
            station['jobs']=[dict(id='b'*32,kind='agent-fullscreen',state='delivered',created=now)]
            expect(preflight).to_contain_text('Выполняется',timeout=8000)
            expect(run_selected).to_be_disabled()
            expect(page.get_by_text(re.compile('Недоступно среди выбранных'))).to_have_count(0)
            # Show actual worker feedback and count scenario steps in their own units.
            batch_result=page.locator('.batch-result')
            step_bar=batch_result.get_by_role('progressbar',name='Выполняется')
            for engine,step in [('FlaUI',1),('MSAA',2)]:
                message=f'{engine}: шаг {step}/3'
                station['jobs'][0]['progress']=message
                page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                expect(batch_result.get_by_text(message,exact=True)).to_be_visible(timeout=8000)
                caption=f'Шаг сценария {step} из 3'
                expect(batch_result.get_by_text(caption,exact=True)).to_be_visible()
                expect(step_bar).to_have_attribute('aria-valuetext',caption)
                expect(step_bar).to_have_attribute('max','3')
                expect(step_bar).to_have_attribute('value',str(step))
            # Delivered jobs can be asked to stop. Keep the PC busy until the actual result.
            cancel_pc='Отменить задание на LAB-01'
            expect(page.locator('.batch-result').get_by_role('button',name='Отменить задание',exact=True)).to_be_enabled()
            nav.get_by_role('link',name='Рабочие станции',exact=True).click()
            layout=page.get_by_role('group',name='Вид парка')
            for mode in ('Карточки','Список'):
                layout.get_by_role('button',name=mode,exact=True).click()
                expect(page.locator('.fleet-tile').get_by_role('button',name=cancel_pc,exact=True)).to_be_visible()
            page.get_by_role('button',name='LAB-01 · открыть компьютер',exact=True).click()
            expect(page.get_by_role('button',name=cancel_pc,exact=True)).to_be_enabled()
            page.get_by_role('tab',name='История команд',exact=True).click()
            expect(page.get_by_role('button',name='Отменить задание',exact=True)).to_be_enabled()
            page.get_by_role('button',name='Закрыть',exact=True).first.click()
            nav.get_by_role('link',name='Действия на ПК',exact=True).click()
            review_action(preflight.get_by_role('button',name=cancel_pc,exact=True).click,'LAB-01','Открыть агент')
            page.get_by_text('LAB-01 · Отмена запрошена',exact=True).wait_for()
            expect(preflight).to_contain_text('Отмена запрошена')
            expect(preflight.get_by_role('progressbar',name='Отмена запрошена')).to_have_attribute('value','62')
            expect(preflight.get_by_role('progressbar',name='Отмена запрошена')).to_have_attribute('max','100')
            expect(preflight.get_by_text('Шаг сценария 2 из 3',exact=True)).to_have_count(0)
            expect(page.get_by_role('button',name=re.compile('^Отменить задание'))).to_have_count(0)
            expect(run_selected).to_be_disabled()
            assert station['jobs'][0]['cancelRequested'] and station['jobs'][0]['state']=='delivered'
            # A late stop may race with normal completion on an older station.
            station['jobs']=[{'id':'b'*32,'kind':'agent-fullscreen','state':'completed','created':now,'result':'Fixture terminal result'}]
            page.get_by_text('LAB-01 · Завершено',exact=True).wait_for()
            page.get_by_text('Fixture terminal result',exact=True).wait_for()
            station['jobs']=[]
            station['remoteCommands']=True
            station['snapshot']={'machine':'LAB-01','os':'Windows fixture','agentVersion':'1.1.37',
                                 'maintenanceAllowed':False,'devices':[],'rgb':{'setupAvailable':True}}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            page.get_by_role('button',name='Подсветка',exact=True).click()
            for device in ('платы','памяти','мыши','клавиатуры'):
                expect(picker.get_by_role('button',name='Подсветка '+device,exact=True)).to_be_visible()
            expect(picker.get_by_role('button',name='Подсветка ПК',exact=True)).to_have_count(0)
            page.get_by_role('button',name='Подсветка памяти',exact=True).click()
            page.get_by_role('button',name='Цвет #38D6FF',exact=True).click()
            assert page.get_by_role('textbox',name='HEX цвета').input_value()=='#38D6FF'
            page.get_by_role('button',name='Выполнить · 1 ПК').click()
            page.get_by_text('LAB-01 · Завершено',exact=True).wait_for()
            assert len(commands)==2 and commands[-1]['kind']=='rgb-msi-dram' and commands[-1]['color']=='#38d6ff'
            search=page.get_by_role('searchbox',name='Поиск команды')
            search.fill('bios ssh')
            search.press('Enter')
            assert picker.get_by_role('button',name='Проверить SSH, BIOS и WoL',exact=True).get_attribute('aria-pressed')=='true'
            expect(page.get_by_text('Для этой операции нужен ровно один ПК.',exact=True)).to_have_count(0)
            page.get_by_role('button',name='Выполнить · 1 ПК').click()
            preparation_notice=page.get_by_text('Проверка подготовки назначена. Результат появится в карточке ПК на вкладке «История команд».',exact=True)
            preparation_notice.wait_for()
            assert len(commands)==2
            search.fill('FACEIT')
            search.press('Enter')
            expect(picker.get_by_role('button',name='Восстановить FACEIT AC',exact=True)).to_have_attribute('aria-pressed','true')
            expect(preparation_notice).to_have_count(0)
            with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                page.get_by_role('button',name='Выполнить · 1 ПК').click()
            assert commands[-1]['kind']=='fix-faceit-ac'
            page.get_by_text('LAB-01 · Завершено',exact=True).wait_for()
            nav.get_by_role('link',name='Настройки клуба',exact=True).click()
            page.get_by_role('link',name='Браузеры и сайты',exact=True).click()
            assert page.locator('.command-picker').count()==0
            browser_targets=page.locator('.mode-targets .recipient-picker')
            expect(browser_targets.get_by_role('button',name='Группа или диапазон')).to_be_visible()
            recipient_geometry(browser_targets)
            browser_targets.get_by_role('button',name='Группа или диапазон').click()
            scope.get_by_label('Номера ПК').fill('1')
            scope.get_by_role('button',name='Выбрать · 1',exact=True).click()
            expect(browser_targets.locator('summary')).to_contain_text('1 выбрано')
            heading=page.locator('.browser-heading').first
            page.mouse.move(0,0)
            foreground=heading.evaluate('el=>getComputedStyle(el).color')
            heading.hover()
            expect(heading).to_have_css('color',foreground)
            heading.focus()
            page.keyboard.press('Tab')
            page.keyboard.press('Shift+Tab')
            expect(heading).to_be_focused()
            expect(heading).to_have_css('outline-style','solid')
            page.get_by_role('switch',name='Включить · Все браузеры',exact=True).click()
            page.get_by_role('switch',name='Выключить · Все браузеры',exact=True).wait_for()
            page.get_by_role('switch',name='Выключить · Microsoft Edge',exact=True).click()
            page.get_by_role('switch',name='Включить · Все браузеры',exact=True).wait_for()
            page.get_by_role('switch',name='Включить · Microsoft Edge',exact=True).click()
            page.get_by_role('switch',name='Выключить · Все браузеры',exact=True).click()
            page.get_by_role('switch',name='Включить · Все браузеры',exact=True).wait_for()
            assert [c['kind'] for c in commands[2:]]==['fix-faceit-ac','browser-all-force','browser-edge-normal','browser-edge-force','browser-all-normal']
            station['browserModes']=[{**b,'clubState':b['state']} for b in station['browserModes']]
            nav.get_by_role('link',name='Действия на ПК',exact=True).click()
            picker.get_by_role('searchbox').fill('приватность')
            picker.get_by_role('button',name='Гостевая приватность',exact=True).click()
            assert page.get_by_role('button',name='Выполнить · 1 ПК').is_disabled()
            for name,mode in [('Microsoft Edge','Без инкогнито'),('Google Chrome','Инкогнито')]:
                page.get_by_role('combobox',name=name,exact=True).click()
                page.get_by_role('option',name=mode,exact=True).click()
            page.get_by_role('button',name='Выполнить · 1 ПК').click()
            page.get_by_text('LAB-01 · Завершено',exact=True).wait_for()
            assert commands[-1]['kind']=='browser-overrides'
            fixtures['admin/agents']=[{**shell_pc,'jobs':station['jobs']}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            picker.get_by_role('searchbox').fill('Discord')
            picker.get_by_role('button',name='Запустить Discord',exact=True).click()
            with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                run_app.click()
            assert commands[-1]['kind']=='app-discord' and commands[-1]['confirmNetwork'] and commands[-1]['color'] is None
            page.get_by_text('LAB-01 · Завершено',exact=True).wait_for()
            # This is a fixture. No installer runs. Inspect the actual consent prompt and request body.
            prior_jobs=station['jobs']
            station['automationStatus']='on-demand'
            fixtures['admin/agents']=[station]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            picker.get_by_role('searchbox').fill('NVIDIA')
            picker.get_by_role('button',name='G HUB и NVIDIA',exact=True).click()
            component.click()
            page.get_by_role('option',name='Драйвер NVIDIA',exact=True).click()
            expect(page.locator('.operations-inspector')).to_contain_text('подтвердите лицензию и передачу данных NVIDIA')
            expect(run_app).to_be_enabled()
            before_driver=len(commands)
            page.evaluate('window.reviewAction=true')
            run_app.click()
            expect(approval).to_contain_text('принимаете условия лицензии NVIDIA')
            expect(approval.get_by_role('button',name='Отмена',exact=True)).to_be_focused()
            approval.get_by_role('button',name='Отмена',exact=True).click()
            expect(approval).to_have_count(0)
            expect(run_app).to_be_focused()
            assert len(commands)==before_driver
            with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                review_action(run_app.click,'LAB-01','Game Ready 621.47 и NVIDIA App','принимаете условия лицензии NVIDIA',
                              'соглашаетесь передавать NVIDIA данные','прокрутит соглашение','Другие версии и новые условия подтвердите на ПК')
            assert len(commands)==before_driver+1 and commands[-1]['kind']=='update-nvidia-driver'
            page.get_by_text('LAB-01 · Завершено',exact=True).wait_for()
            component.click()
            page.get_by_role('option',name='NVIDIA App',exact=True).click()
            terms=page.get_by_role('region',name='Условия NVIDIA App')
            accept_app=terms.get_by_role('checkbox')
            expect(accept_app).not_to_be_checked()
            expect(terms).to_contain_text('NVIDIA получит сведения')
            expect(terms.get_by_role('link',name='Лицензия NVIDIA App')).to_have_attribute('href','https://www.nvidia.com/en-us/software/nvidia-app/terms/')
            expect(terms.get_by_role('link',name='Политика конфиденциальности')).to_have_attribute('href','https://www.nvidia.com/ru-ru/about-nvidia/privacy-policy/')
            expect(accept_app).to_be_disabled()
            expect(wait_desktop).to_be_disabled()
            expect(run_app).to_be_disabled()
            release=page.locator('html').get_attribute('data-release')
            prior_version=station['snapshot']['agentVersion']
            prior_service=station['serviceVersion']
            station['snapshot']['agentVersion']=release
            station['serviceVersion']=release
            fixtures['admin/agents']=[station]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(accept_app).to_be_enabled()
            accept_app.check()
            component.click()
            page.get_by_role('option',name='Драйвер NVIDIA',exact=True).click()
            component.click()
            page.get_by_role('option',name='NVIDIA App',exact=True).click()
            expect(accept_app).not_to_be_checked()
            accept_app.check()
            page.locator('.compact-station-picker summary').click()
            app_station=page.locator('.compact-station-picker').get_by_role('checkbox',name=re.compile('LAB-01'))
            app_station.uncheck()
            expect(accept_app).to_be_disabled()
            app_station.check()
            page.locator('.compact-station-picker summary').click()
            expect(accept_app).not_to_be_checked()
            accept_app.check()
            page.evaluate('window.reviewAction=true')
            run_app.click()
            expect(approval).to_contain_text('принимаете условия лицензии NVIDIA App')
            approval.get_by_role('button',name='Отмена',exact=True).click()
            expect(accept_app).not_to_be_checked()
            assert len(commands)==before_driver+1
            # Becoming ineligible while the confirmation is open invalidates this request.
            accept_app.check()
            run_app.click()
            expect(approval).to_contain_text('принимаете условия лицензии NVIDIA App')
            fixtures['admin/agents']=[{**station,'serviceVersion':'1.1.2'}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(accept_app).to_be_disabled()
            approval.get_by_role('button',name='Подтвердить',exact=True).click()
            expect(page.get_by_text('Состояние ПК изменилось. Проверьте выбор и повторите подтверждение.',exact=True)).to_be_visible()
            assert len(commands)==before_driver+1
            fixtures['admin/agents']=[station]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(accept_app).to_be_enabled()
            expect(accept_app).not_to_be_checked()
            accept_app.check()
            with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                review_action(run_app.click,'LAB-01','NVIDIA App 11.0.9.603','передачу данных NVIDIA','только для этой установки')
            assert commands[-1]['confirmNvidiaAppTerms'] is True
            expect(accept_app).to_be_enabled()
            expect(accept_app).not_to_be_checked()
            with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                review_action(run_app.click,'LAB-01','Обновление NVIDIA App','решение по лицензии и передаче данных принимают на ПК')
            assert len(commands)==before_driver+3 and commands[-1]['kind']=='update-nvidia-app'
            assert commands[-1]['confirmNvidiaAppTerms'] is False
            page.get_by_text('LAB-01 · Завершено',exact=True).wait_for()
            # Only the explicit single-PC option permits scheduling on an occupied desktop.
            # Explorer may report shell even during a game. Keep the normal cancellation route.
            station['automationStatus']='occupied'
            previous_apps_status=station.get('appsStatus')
            station['appsStatus']='shell'
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(worker_status).to_contain_text('Станция занята')
            expect(wait_desktop).not_to_be_checked()
            expect(run_app).to_be_disabled()
            wait_desktop.check()
            accept_app.check()
            page.locator('.compact-station-picker summary').click()
            app_station.uncheck()
            expect(wait_desktop).to_be_disabled()
            app_station.check()
            page.locator('.compact-station-picker summary').click()
            expect(accept_app).not_to_be_checked()
            expect(wait_desktop).not_to_be_checked()
            wait_desktop.check()
            for caption,kind,consent in [('G HUB','update-ghub','Обновление G HUB'),
                                         ('Драйвер NVIDIA','update-nvidia-driver','принимаете условия лицензии NVIDIA'),
                                         ('NVIDIA App','update-nvidia-app','только для этой установки')]:
                component.click()
                page.get_by_role('option',name=caption,exact=True).click()
                expect(wait_desktop).not_to_be_checked()
                expect(run_app).to_be_disabled()
                wait_desktop.check()
                if kind=='update-nvidia-app': accept_app.check()
                with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                    review_action(run_app.click,'LAB-01','Выполнить после игры','до 30 минут',consent)
                assert commands[-1]['kind']==kind and commands[-1]['waitForDesktop'] is True
                expect(batch_result).to_contain_text('LAB-01 · Ожидаем рабочий стол')
                expect(batch_result).to_contain_text('Срок ожидания — 30 минут')
                expect(wait_desktop).to_be_disabled()
                review_action(batch_result.get_by_role('button',name='Отменить задание',exact=True).click,'LAB-01','Отменить')
                expect(batch_result).to_contain_text('LAB-01 · Отменено')
                expect(wait_desktop).to_be_enabled()
                expect(wait_desktop).not_to_be_checked()
            if previous_apps_status is None: station.pop('appsStatus')
            else: station['appsStatus']=previous_apps_status
            station['snapshot']['agentVersion']=prior_version
            station['serviceVersion']=prior_service
            station['jobs']=prior_jobs
            station['automationStatus']='missing'
            # The policy editor snapshots selected stations. LAB-04 is outside the mapped zone.
            policy_pc={**station,'policyBrowsers':['edge','yandex','firefox','chrome'],'policyRgbReady':True,
                       'remoteCommands':True,'stationToolsReady':True,'desktopAppsReady':True,
                       'snapshot':{**station['snapshot'],'rgb':{'setupAvailable':True},'agentVersion':page.locator('html').get_attribute('data-release')}}
            fixtures['admin/agents']=[policy_pc,{**policy_pc,'id':'d'*32,'name':'LAB-04'},lighting,cli]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            fleet_tabs.get_by_role('tab',name='Политики',exact=True).click()
            policy=page.locator('div.policy-workspace')
            # Wait for the new fleet snapshot before selecting the mapped zone.
            expect(policy.get_by_text('LAB-04',exact=True)).to_be_visible(timeout=16000)
            expect(policy).to_contain_text('Исключено ПК с Linux · 1')
            expect(policy).to_contain_text('Для Linux доступна только подсветка')
            expect(policy.locator('.policy-machines button')).to_have_count(3)
            policy.locator('.policy-machines button').first.press('Escape')
            all_pcs=policy.get_by_role('button',name='Все ПК',exact=True)
            expect(all_pcs).to_be_hidden()
            policy.locator('.policy-scope-picker > summary').click()
            expect(all_pcs).to_be_visible()
            all_pcs.click()
            all_pcs.click()
            policy.get_by_role('button',name='Зона карты · Основной зал',exact=True).click()
            policy.get_by_role('button',name='Все браузеры · Инкогнито',exact=True).click()
            expect(policy.get_by_role('switch',name='Изменить цвет платы')).to_have_count(0)
            policy.get_by_role('button',name='Подсветка',exact=True).click()
            link=policy.get_by_role('button',name='Один цвет',exact=True)
            link.click()
            policy.get_by_role('button',name='Память · #FF666E',exact=True).click()
            expect(policy.locator('.policy-hex input:not([type=color])')).to_have_count(4)
            assert all(i.input_value()=='#FF666E' for i in policy.locator('.policy-hex input:not([type=color])').all())
            policy.get_by_role('switch',name='Изменить цвет мыши',exact=True).click()
            link.click()
            for device,label,color in [('Плата','платы','#38D6FF'),('Память','памяти','#AAFF00'),
                                       ('Мышь','мыши','#FF405F'),('Клавиатура','клавиатуры','#654321')]:
                toggle=policy.get_by_role('switch',name='Изменить цвет '+label,exact=True)
                toggle.click()
                expect(toggle).to_have_attribute('aria-checked','true')
                field=policy.get_by_role('textbox',name='HEX · '+device,exact=True)
                field.fill(color)
                field.press('Tab')
            # Linux keeps board and mouse only. Unsupported zones are visible before submission.
            linux_row=policy.get_by_role('button',name='LAB-GUI',exact=True)
            linux_row.click()
            policy.get_by_role('button',name='Проверить назначение',exact=True).click()
            mixed=page.get_by_role('dialog',name='Проверка назначения',exact=True)
            expect(mixed.locator('.policy-summary b')).to_have_text(['1 ПК','2 ПК','1 ПК','2 ПК','1 ПК'])
            expect(mixed).to_contain_text('FURY CTRL')
            mixed.get_by_role('button',name='Назад',exact=True).click()
            linux_row.click()
            policy.get_by_role('button',name='Рабочий стол',exact=True).click()
            # Preview a grid, then remove it so the source itself can receive wallpaper alone.
            template=policy.get_by_role('combobox',name='Эталон рабочего стола',exact=True)
            template.click()
            page.get_by_role('option',name=re.compile('^LAB-01')).click()
            policy.get_by_role('img',name=re.compile('^Сетка ярлыков')).wait_for()
            # A legacy capture may carry a list of links but cannot prove that it is complete.
            expect(policy.get_by_role('combobox',name='Перенос ярлыков')).to_have_count(0)
            expect(policy.locator('.desktop-sync-mode')).to_contain_text('Точная синхронизация')
            expect(policy.locator('.desktop-sync-mode')).to_contain_text('снимите полный эталон заново')
            legacy_align=policy.get_by_role('switch',name='Выровнять по сетке')
            expect(legacy_align).to_have_attribute('aria-checked','true')
            expect(legacy_align).to_be_disabled()
            expect(policy.locator('.desktop-sync-mode')).to_contain_text('Свободное размещение доступно после нового полного снимка')
            expect(policy.get_by_role('button',name='Проверить назначение')).to_be_disabled()
            template.click()
            policy.get_by_role('listbox',name='Эталон рабочего стола').get_by_role('option',name='Не менять',exact=True).click()
            policy.get_by_label('Файл обоев',exact=True).set_input_files({
                'name':'policy.png','mimeType':'image/png','buffer':page.screenshot()})
            expect(policy.get_by_role('combobox',name='Куда применить обои',exact=True)).to_contain_text('Рабочий стол')
            for width in (320,390,768,1024,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                assert policy.evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
            policy.get_by_role('button',name='Проверить назначение',exact=True).click()
            review=page.get_by_role('dialog',name='Проверка назначения',exact=True)
            review.wait_for()
            for width in (320,390,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert review.evaluate('e=>{const r=e.getBoundingClientRect();return r.left>=-1&&r.right<=innerWidth+1&&e.scrollWidth<=e.clientWidth+2}'),width
            assert not policy_requests and not policy_wallpapers
            with page.expect_response(lambda r:r.url.endswith('/station-policies') and r.request.method=='POST'), \
                 page.expect_response(lambda r:r.url.endswith('/desktop/rollout') and r.request.method=='POST'):
                review.get_by_role('button',name='Применить',exact=True).click()
            review.wait_for(state='hidden')
            assert len(policy_requests)==len(policy_wallpapers)==1
            # The 24-hour USB installation is separate from all other drafts.
            fixtures['admin/station-policies']=[]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            policy.get_by_role('button',name='Браузеры',exact=True).click()
            policy.get_by_role('button',name='Все браузеры · Инкогнито',exact=True).click()
            policy.get_by_role('button',name='Клавиатура',exact=True).click()
            policy.get_by_role('button',name='LAB-04',exact=True).click()
            expect(policy).to_contain_text('Без цифровой подписи')
            verify_policy=policy.get_by_role('button',name='Проверить назначение',exact=True)
            expect(policy.locator('.policy-action')).to_contain_text('Redragon 2.0 · 2',timeout=12000)
            verify_policy.click()
            enable_install=review.get_by_role('checkbox',name=re.compile('Разрешаю однократную установку'))
            assign=review.get_by_role('button',name='Назначить Redragon 2.0',exact=True)
            expect(assign).to_be_disabled()
            review.get_by_text('Контрольные суммы SHA-256',exact=True).click()
            for width in (320,390,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert review.evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
                assert policy.evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
            enable_install.check()
            review.get_by_role('button',name='Назад',exact=True).click()
            verify_policy.click()
            expect(enable_install).not_to_be_checked()
            expect(assign).to_be_disabled()
            enable_install.check()
            with page.expect_response(lambda r:r.url.endswith('/station-policies') and r.request.method=='POST'):
                assign.click()
            review.wait_for(state='hidden')
            assert len(policy_requests)==2 and len(policy_wallpapers)==1
            policy.get_by_role('button',name=re.compile('^Назначения')).click()
            history=page.get_by_role('dialog',name='Назначения',exact=True)
            expect(history.get_by_text('Redragon 2.0 при обнаружении · 24 ч',exact=True)).to_have_count(2)
            history.get_by_role('button',name='Закрыть',exact=True).click()
            policy.get_by_role('button',name=re.compile('^Браузеры')).click()
            expect(policy.get_by_role('button',name='Все браузеры · Инкогнито',exact=True)).to_have_attribute('aria-pressed','true')
            fixtures['admin/agents']=[station]
            fixtures['admin/station-policies']=[]
            nav.get_by_role('link',name='Настройки клуба',exact=True).click()
            page.get_by_role('link',name='Группы и зоны',exact=True).click()
            page.get_by_role('heading',name='Группы ПК',exact=True).wait_for()
            group_previous=fixtures['admin/station-groups']
            fixtures['admin/station-groups']={'revision':2,'groups':[
                {'id':'b'*32,'name':'VIP 12','club':'Fixture','tariffZone':'vip','agentIds':['b'*32]},
                {'id':'a'*32,'name':'ELITE 2','club':'Fixture','tariffZone':'elite','agentIds':[pcid]}]}
            fixtures['admin/agents']=[station,{**station,'id':'b'*32,'name':'LAB-02','online':False,'serviceOnline':False}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            panel=page.locator('.station-groups')
            view=panel.get_by_role('group',name='Вид таблицы · Группа / Связь')
            expect(view.get_by_role('button',name='Список',exact=True)).to_have_attribute('aria-pressed','true')
            elite_row=panel.locator('tbody tr').filter(has_text='ELITE 2')
            expect(elite_row).to_contain_text('1 / 1')
            expect(elite_row).to_contain_text('LAB-01')
            expect(elite_row.get_by_role('button',name='Изменить',exact=True)).to_be_enabled()
            expect(elite_row.get_by_role('button',name='На станциях',exact=True)).to_be_enabled()
            expect(elite_row.get_by_role('button',name='Назначить политики',exact=True)).to_be_enabled()
            elite_row.get_by_role('button',name='Изменить',exact=True).click()
            expect(page.get_by_role('dialog',name='Редактор группы')).to_be_visible()
            page.get_by_role('dialog',name='Редактор группы').get_by_role('button',name='Отмена',exact=True).click()
            panel.get_by_role('searchbox',name='Поиск групп').fill('LAB-02')
            expect(panel.locator('tbody tr')).to_have_count(1)
            expect(panel.locator('tbody tr')).to_contain_text('VIP 12')
            panel.get_by_role('searchbox',name='Поиск групп').fill('')
            expect(panel.locator('tbody tr')).to_have_count(2)
            for width in (1440,992,390):
                page.set_viewport_size({'width':width,'height':825})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                assert panel.locator('.record-table').evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
                if width==390:
                    assert panel.locator('.record-table').evaluate('e=>e.querySelector("tbody tr").getBoundingClientRect().top-e.getBoundingClientRect().top<30'),width
                page.screenshot(path=str(root/f'react-ux-group-list-{width}.png'),animations='disabled')
                view.get_by_role('button',name='Карточки',exact=True).click()
                expect(panel.locator('.record-grid tbody tr')).to_have_count(2)
                expect(elite_row.get_by_role('button',name='Изменить',exact=True)).to_be_enabled()
                if width==1440:
                    elite_row.get_by_role('button',name='Изменить',exact=True).click()
                    expect(page.get_by_role('dialog',name='Редактор группы')).to_be_visible()
                    page.get_by_role('dialog',name='Редактор группы').get_by_role('button',name='Отмена',exact=True).click()
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                page.screenshot(path=str(root/f'react-ux-group-cards-{width}.png'),animations='disabled')
                view.get_by_role('button',name='Список',exact=True).click()
            page.set_viewport_size({'width':1440,'height':850})
            fixtures['admin/station-groups']=group_previous
            fixtures['admin/agents']=[station]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            profile=fixtures['admin/desktop/layouts']['profiles'][0]
            png=page.evaluate('''() => {const canvas=document.createElement("canvas");canvas.width=canvas.height=32;
              const ctx=canvas.getContext("2d");ctx.fillStyle="#3fb790";ctx.fillRect(0,0,32,32);return canvas.toDataURL().split(",")[1];}''')
            wallpaper=page.evaluate('''() => {let c=document.createElement("canvas");c.width=160;c.height=90;
              const g=c.getContext("2d");g.fillStyle="#615aa0";g.fillRect(0,0,160,90);return c.toDataURL("image/jpeg").split(",")[1];}''')
            profile.update(hasDesktop=True,hasLock=True,canCopy=True,canSync=True,desktopSlideCount=7,lockSlideCount=13,
                           backdrops={'desktop':wallpaper,'lock':wallpaper})
            profile['archive']={'folders':[dict(key='Наборы',x=403,y=145),dict(key='Папка',x=831,y=399)],
                                'fileCount':12,'bytes':65536,'excluded':2}
            profile['grid'].update(width=1920,height=1032,stepX=76,stepY=100,icons=[
                {'key':'Steam.lnk','x':0,'y':0,'originalIconPng':png},
                {'key':'Apex.lnk','x':169,'y':267},
                {'key':'CS2.url','x':24*76,'y':900}],
                systemIcons=[dict(key='recycleBin',x=403,y=245,originalIconPng=png),dict(key='computer',x=1101,y=55)],
                programs=[{'name':'EA app','target':r'D:\Launchers\EA\EA.exe'}])
            station.update(stationToolsReady=True,remoteCommands=True,desktopAppsReady=True)
            station['snapshot']['agentVersion']=page.locator('html').get_attribute('data-release')
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            nav.get_by_role('link',name='Действия на ПК',exact=True).click()
            page.get_by_role('tab',name='Рабочий стол',exact=True).click()
            page.get_by_role('heading',name='Рабочий стол',exact=True).wait_for()
            expect(page.get_by_role('button',name='Содержимое и сетка',exact=True)).to_have_count(0)
            page.get_by_role('combobox',name='Эталон',exact=True).select_option(pcid)
            desktop=page.locator('.desk-panel')
            desktop.get_by_role('button',name='Снять эталон',exact=True).click()
            desktop.get_by_role('button',name='Сохранить эталон',exact=True).click()
            desktop.get_by_role('button',name='Новое задание',exact=True).click()
            assert state['photo_capture']
            desktop.get_by_role('button',name='Снять эталон',exact=True).click()
            folders=desktop.get_by_role('switch',name='Папки с содержимым')
            expect(folders).to_have_attribute('aria-checked','false')
            folders.click()
            review_action(desktop.get_by_role('button',name='Сохранить эталон').click,
                          'вложенные файлы','на сервер','точки повторного анализа','файлы регистрации F5',
                          'слайд-шоу','все изображения','1 000 изображений','512 МиБ')
            desktop.get_by_role('button',name='Новое задание',exact=True).click()
            assert state['folder_capture']
            preview_folder=desktop.locator('.desk-mini [title="Наборы"]')
            expect(preview_folder).to_have_attribute('data-folder','true')
            assert preview_folder.evaluate("e=>Math.abs(parseFloat(e.style.left)*19.2-403)<0.01")
            preview_free=desktop.locator('.desk-mini [title="Apex.lnk"]')
            assert preview_free.evaluate("e=>Math.abs(parseFloat(e.style.left)*19.2-169)<0.01&&Math.abs(parseFloat(e.style.top)*10.32-267)<0.01")
            expect(desktop).to_contain_text('Без значка в эталоне · 2')
            expect(desktop).to_contain_text('ярлыков 3')
            expect(desktop.locator('.desk-mini [data-system="recycleBin"] canvas')).to_have_count(1)
            expect(desktop.locator('.desk-mini [data-system="computer"] svg')).to_have_count(1)
            capture=page.get_by_role('button',name='Обновить значки и пути')
            expect(capture).to_be_enabled(timeout=9000)
            capture.click()
            page.get_by_text('Запрошены значки и пути',exact=False).wait_for()
            assert state['desktop_refreshed']
            expect(desktop.get_by_role('switch',name='Ремонт',exact=True)).to_have_count(0)
            expect(desktop.get_by_role('switch',name='Исправить пути',exact=True)).to_have_count(0)
            expect(desktop.get_by_text('Пути проверит синхронизация',exact=True)).to_be_visible()
            control=desktop.get_by_role('switch',name='Синхронизировать ярлыки по эталону',exact=True)
            assert control.evaluate('''b=>{let track=b.getBoundingClientRect(),thumb=b.firstElementChild.getBoundingClientRect();
              return track.width===40&&track.height===24&&thumb.width===16&&thumb.left>track.left&&thumb.right<track.right}''')
            page.get_by_role('button',name='Редактировать сетку').click()
            expect(desktop.get_by_role('switch',name='Применить к ПК')).to_have_count(0)
            stage=page.locator('.desktop-scroll')
            last=page.get_by_role('button',name='CS2.url',exact=True)
            for width in (1440,1024,390,1440):
                page.set_viewport_size({'width':width,'height':850})
                page.wait_for_function('''()=>{const el=document.querySelector('.desktop-scroll'),r=el.getBoundingClientRect();
                    const icon=el.querySelector('[aria-label="CS2.url"]').getBoundingClientRect();
                    return el.scrollWidth===el.clientWidth && el.scrollHeight===el.clientHeight &&
                        icon.right<=r.right+0.5 && icon.bottom<=r.bottom+0.5 && r.right<=innerWidth;}''')
            page.wait_for_function('''()=>document.querySelector('.desktop-icon canvas')?.width===32''')
            folder=desktop.get_by_role('button',name='Наборы',exact=True)
            folder.click()
            expect(desktop.get_by_role('textbox',name='Имя ярлыка')).to_have_count(0)
            expect(desktop.get_by_role('textbox',name='Цель ярлыка')).to_have_count(0)
            expect(desktop.get_by_label('Заменить значок')).to_have_count(0)
            expect(stage.get_by_role('img',name='Корзина')).to_have_count(1)
            expect(stage.get_by_role('button',name='Корзина')).to_have_count(0)
            folder.press('ArrowDown')
            expect(desktop).to_contain_text('Место занято системным значком «Корзина»')
            expect(desktop).to_contain_text('X 403 · Y 145')
            folder.press('ArrowRight')
            folder.press('Shift+ArrowDown')
            expect(desktop).to_contain_text('X 479 · Y 146')
            last.click()
            page.get_by_role('button',name='Увеличить',exact=True).click()
            assert stage.evaluate('el=>el.scrollWidth>el.clientWidth && el.scrollLeft>0')
            page.get_by_role('button',name='Уменьшить',exact=True).click()
            page.get_by_role('button',name='Масштаб 100%',exact=True).click()
            assert page.locator('.desktop-board').evaluate('el=>el.clientWidth===1920')
            assert folder.evaluate('e=>e.offsetLeft===479&&e.offsetTop===146')
            page.get_by_role('button',name='Вписать',exact=True).click()
            page.get_by_role('button',name='Выбрать игру Steam',exact=True).click()
            page.get_by_role('button',name=re.compile('Counter-Strike 2.*730')).click()
            icon=page.get_by_role('button',name='Steam.lnk',exact=True)
            icon.scroll_into_view_if_needed()
            box=icon.bounding_box()
            page.mouse.move(box['x']+16,box['y']+16)
            page.mouse.down()
            page.mouse.move(box['x']+box['width']*2+16,box['y']+box['height']+16,steps=6)
            page.mouse.up()
            page.get_by_role('button',name='Выбрать программу',exact=True).click()
            dialog=page.get_by_role('dialog',name='Программы · LAB-01')
            dialog.get_by_role('button',name=re.compile('Steam.*steam.exe')).wait_for()
            dialog.get_by_role('searchbox').fill('EA')
            dialog.get_by_role('button',name=re.compile('EA app.*EA.exe')).click()
            expect(page.get_by_role('textbox',name='Цель ярлыка')).to_have_value(r'D:\Launchers\EA\EA.exe')
            page.get_by_role('textbox',name='Имя ярлыка').fill('Игры')
            page.get_by_role('button',name='Сохранить сетку').click()
            page.get_by_text('Сетка сохранена.',exact=False).wait_for()
            # Combine layout and wallpaper. Only the current, available destination should receive them.
            target={**station,'id':'d'*32,'name':'LAB-04','stationToolsReady':True,'remoteCommands':True,
                    'snapshot':{**station['snapshot'],'agentVersion':page.locator('html').get_attribute('data-release')}}
            fixtures['admin/agents']=[station,target,{**target,'id':'e'*32,'name':'LAB-05','online':False}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            # Exact is the only current transfer mode. It includes every link, without self-target or a preceding repair.
            transfer=desktop.locator('.desktop-sync-mode')
            expect(desktop.get_by_role('combobox',name='Перенос ярлыков')).to_have_count(0)
            expect(transfer).to_contain_text('Точная синхронизация')
            expect(desktop.get_by_role('switch',name='Применить к ПК')).to_have_count(0)
            # After the default complete reference is pinned, a new revision requires an explicit review.
            expect(desktop.get_by_role('button',name='К получателям')).to_be_enabled()
            align=desktop.get_by_role('switch',name='Выровнять по сетке')
            expect(align).to_have_attribute('aria-checked','true')
            expect(align).to_be_disabled()
            # Contradictory metadata must not offer free positioning on an incomplete reference.
            profile.update(canSync=False)
            profile['grid']['rawCoordinates']=True
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(transfer).to_contain_text('снимите полный эталон заново',timeout=15000)
            expect(desktop.get_by_role('button',name='К получателям')).to_be_disabled()
            expect(align).to_be_disabled()
            profile['grid'].pop('rawCoordinates')
            profile['canSync']=True
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(desktop.get_by_role('button',name='К получателям')).to_be_enabled(timeout=15000)
            profile['capturedAt']=datetime.now(timezone.utc).isoformat()
            profile['grid']['rawCoordinates']=True
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            rebind=desktop.get_by_role('button',name='Подтвердить актуальный эталон',exact=True)
            expect(rebind).to_be_visible(timeout=15000)
            expect(desktop.get_by_role('button',name='К получателям')).to_be_disabled()
            rebind.click()
            expect(desktop.get_by_role('button',name='К получателям')).to_be_enabled()
            expect(align).to_be_enabled()
            expect(align).to_have_attribute('aria-checked','true')
            expect(desktop.get_by_role('switch',name='Исправить пути',exact=True)).to_have_count(0)
            expect(desktop.get_by_text('Пути проверит синхронизация',exact=True)).to_be_visible()
            expect(desktop).to_contain_text('Лишние .lnk и .url')
            for size in (390,1440):
                page.set_viewport_size({'width':size,'height':850})
                assert desktop.evaluate("p=>p.scrollWidth<=p.clientWidth+1")
                page.screenshot(path=str(root/f'react-ux-desktop-exact-{size}.png'),animations='disabled')
            desktop.get_by_role('button',name='К получателям').click()
            expect(desktop.get_by_role('button',name=re.compile('^Только на эталон'))).to_have_count(0)
            send_exact=desktop.get_by_role('button',name='Все доступные ПК · 1',exact=True)
            page.evaluate('window.reviewAction=true')
            send_exact.click()
            approval.get_by_role('button',name='Отмена').click()
            assert not state.get('desktop_exact')
            review_action(send_exact.click,'Точная синхронизация','LAB-01','LAB-04','в резервную папку','ярлык не создаётся','По сетке',
                          'папки с вложенными файлами','одноимённых папок','файлов 12','Файлы не запустятся')
            expect(desktop.get_by_role('row').filter(has_text='test-sync-result')).to_contain_text('Точная синхронизация')
            partial=desktop.get_by_role('row').filter(has_text='test-copy-partial')
            expect(partial).to_contain_text('Частично')
            expect(partial).to_contain_text('оставить лишние')
            assert state['desktop_exact']
            # Repeating delivery or temporarily suspending the grid must not silently switch to copy.
            desktop.get_by_role('button',name='Новое задание',exact=True).click()
            expect(transfer).to_contain_text('Точная синхронизация')
            grid_toggle=desktop.get_by_role('switch',name='Синхронизировать ярлыки по эталону',exact=True)
            grid_toggle.click()
            repair_toggle=desktop.get_by_role('switch',name='Исправить пути',exact=True)
            expect(repair_toggle).to_be_enabled()
            expect(repair_toggle).not_to_be_checked()
            repair_toggle.click()
            expect(desktop.get_by_role('switch',name='В карантин, если цель не найдена',exact=True)).to_be_enabled()
            repair_toggle.click()
            grid_toggle.click()
            expect(repair_toggle).to_have_count(0)
            expect(transfer).to_contain_text('Точная синхронизация')
            align.click()
            expect(align).to_have_attribute('aria-checked','false')
            expect(transfer).to_contain_text('Свободное размещение')
            expect(transfer).to_contain_text('отключите в Проводнике')
            # Loss of completeness after explicit OFF blocks sending but never changes the choice.
            profile['canSync']=False
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(transfer).to_contain_text('снимите полный эталон заново',timeout=15000)
            expect(align).to_have_attribute('aria-checked','false')
            expect(align).to_be_enabled()
            expect(desktop.get_by_role('button',name='К получателям')).to_be_disabled()
            align.click()
            expect(align).to_have_attribute('aria-checked','true')
            expect(align).to_be_disabled()
            profile['canSync']=True
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(align).to_be_enabled(timeout=15000)
            align.click()
            expect(align).to_have_attribute('aria-checked','false')
            desktop.get_by_role('button',name='Добавить фоны из эталона').click()
            expect(desktop.locator('.desk-photos')).to_contain_text('слайд-шоу целиком')
            desktop.get_by_role('button',name='К получателям').click()
            desktop.get_by_role('button',name='Настройка',exact=True).click()
            expect(transfer).to_contain_text('Точная синхронизация')
            desktop.get_by_role('button',name='К получателям').click()
            target_option=desktop.locator('.station-option').filter(has_text='LAB-04')
            if target_option.get_attribute('data-selected')!='true':target_option.click()
            send_selected=desktop.get_by_role('button',name='Отправить выбранным · 1',exact=True)
            review_action(send_selected.click,'Точная синхронизация','Свободные позиции','пропорционально масштабируются','в резервную папку','кадров — 7','кадров — 13')
            desktop.get_by_role('button',name='Новое задание',exact=True).click()
            assert state['desktop_exact_repeat']
            desktop.get_by_role('button',name='Обои',exact=True).click()
            desk_choice=desktop.get_by_role('button',name=re.compile('^Рабочий стол .*кадров — 7'))
            expect(desk_choice).to_have_attribute('aria-pressed','true')
            desk_choice.click()
            expect(desk_choice).to_have_attribute('aria-pressed','false')
            expect(desktop.get_by_role('button',name='Экран блокировки')).to_have_attribute('aria-pressed','true')
            for size in (390,1440):
                page.set_viewport_size({'width':size,'height':850})
                assert desktop.evaluate("p=>p.scrollWidth<=p.clientWidth+1")
            desktop.get_by_role('button',name='К получателям').click()
            desktop.get_by_role('button',name='Все доступные ПК · 1',exact=True).click()
            desktop.get_by_role('button',name='Новое задание',exact=True).click()
            assert state['saved_images_sent']
            page.get_by_role('button',name='Вместе',exact=True).click()
            expect(transfer).to_contain_text('Точная синхронизация')
            expect(align).to_have_attribute('aria-checked','false')
            align.click()
            expect(align).to_have_attribute('aria-checked','true')
            expect(desktop.get_by_role('combobox',name='Перенос ярлыков')).to_have_count(0)
            expect(transfer).to_contain_text('Точная синхронизация')
            desktop.get_by_role('button',name='Свой файл',exact=True).click()
            page.get_by_label('Изображение',exact=True).set_input_files({'name':'test.png','mimeType':'image/png','buffer':page.screenshot()})
            page.get_by_text('test.png',exact=True).wait_for()
            page.get_by_role('combobox',name='Куда установить').select_option('both')
            page.get_by_role('button',name='К получателям').click()
            review_action(page.get_by_role('button',name='Все доступные ПК · 1',exact=True).click,'Точная синхронизация','в резервную папку','LAB-04','Обои')
            page.get_by_text('Назначено на 1 из 1 ПК.',exact=True).wait_for()
            assert state['desktop_sent']
            # The policy path uses the same exact flags. Hiding the grid keeps the mode for the next send.
            page.get_by_role('tab',name='Политики',exact=True).click()
            policy=page.locator('div.policy-workspace')
            destination=policy.get_by_role('button',name='LAB-04',exact=True)
            if destination.get_attribute('aria-pressed')!='true':destination.click()
            policy.get_by_role('button',name='Рабочий стол',exact=True).click()
            policy.get_by_role('combobox',name='Эталон рабочего стола').click()
            policy.get_by_role('option',name=re.compile('^LAB-01')).click()
            expect(policy.locator('.policy-shortcut-map circle')).to_have_count(2)
            expect(policy.get_by_role('combobox',name='Перенос ярлыков')).to_have_count(0)
            expect(policy.locator('.desktop-sync-mode')).to_contain_text('Точная синхронизация')
            policy_align=policy.get_by_role('switch',name='Выровнять по сетке')
            expect(policy_align).to_have_attribute('aria-checked','true')
            profile['canSync']=False
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(policy.locator('.desktop-sync-mode')).to_contain_text('снимите полный эталон заново',timeout=15000)
            expect(policy_align).to_be_disabled()
            expect(policy.get_by_role('button',name='Проверить назначение')).to_be_disabled()
            profile['canSync']=True
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(policy_align).to_be_enabled(timeout=15000)
            policy_align.click()
            expect(policy_align).to_have_attribute('aria-checked','false')
            policy.get_by_role('combobox',name='Фоны из эталона').click()
            policy.get_by_role('option',name=re.compile('кадров — 7.*кадров — 13')).click()
            policy_grid=policy.get_by_role('switch',name='Синхронизировать ярлыки по эталону')
            policy_grid.click()
            policy_review=policy.get_by_role('button',name='Проверить назначение')
            expect(policy_review).to_be_enabled()
            policy_grid.click()
            expect(policy.locator('.desktop-sync-mode')).to_contain_text('Точная синхронизация')
            policy_review.click()
            policy_dialog=page.get_by_role('dialog',name='Проверка назначения')
            expect(policy_dialog).to_contain_text('кадров — 13')
            expect(policy_dialog).to_contain_text('Свободные позиции')
            expect(policy_dialog).to_contain_text('пропорционально масштабируются')
            with page.expect_response(lambda r:r.url.endswith('/desktop/rollout') and r.request.method=='POST'):
                policy_dialog.get_by_role('button',name='Применить с точной синхронизацией').click()
            policy_dialog.wait_for(state='hidden')
            # Removing a saved reference is a separate, revision-bound server operation.
            other_profile={**profile, 'sourceId':target['id'], 'sourceName':target['name']}
            fixtures['admin/desktop/layouts']['profiles'].append(other_profile)
            page.get_by_role('tab',name='Рабочий стол',exact=True).click()
            desktop=page.locator('.desk-panel')
            desktop.get_by_role('combobox',name='Эталон',exact=True).select_option(pcid)
            remove_reference=desktop.get_by_role('button',name='Удалить эталон',exact=True)
            expect(remove_reference).to_be_enabled()
            capture_task={'id':'f'*32,'agentId':pcid,'kind':'capture-content','state':'delivered','createdAt':now}
            fixtures['admin/desktop/layouts']['tasks'].append(capture_task)
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(remove_reference).to_be_disabled(timeout=15000)
            fixtures['admin/desktop/layouts']['tasks'].remove(capture_task)
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(remove_reference).to_be_enabled(timeout=15000)
            for width in (320,390,1440):
                page.set_viewport_size({'width':width,'height':850})
                remove_reference.scroll_into_view_if_needed()
                assert desktop.evaluate('el=>el.scrollWidth<=el.clientWidth+2'),width
                page.screenshot(path=str(root/f'react-ux-desktop-delete-{width}.png'),animations='disabled')
            page.evaluate('window.reviewAction=true')
            remove_reference.click()
            expect(approval).to_contain_text('LAB-01')
            expect(approval).to_contain_text('Только сохранённый эталон')
            expect(approval).to_contain_text('На самом ПК ничего не изменится')
            expect(approval).to_contain_text('Уже назначенные задания')
            approval.get_by_role('button',name='Отмена').click()
            expect(approval).to_have_count(0)
            assert not state.get('desktop_delete_calls')
            state['desktop_delete_conflict']=True
            remove_reference.click()
            approval.get_by_role('button',name='Подтвердить').click()
            expect(desktop).to_contain_text('Эталон изменился или снимается. Обновите список перед удалением.')
            assert state['desktop_delete_calls']==1
            expect(remove_reference).to_be_enabled()
            state['desktop_delete_conflict']=False
            remove_reference.click()
            approval.get_by_role('button',name='Подтвердить').click()
            expect(desktop).to_contain_text('Эталон LAB-01 удалён.')
            assert state['desktop_delete_calls']==2
            expect(desktop.get_by_role('combobox',name='Эталон',exact=True).locator('option[value="'+pcid+'"]')).not_to_contain_text('сохранён')
            expect(desktop.get_by_role('combobox',name='Эталон',exact=True).locator('option[value="'+target['id']+'"]')).to_contain_text('сохранён')
            assert fixtures['admin/desktop/layouts']['profiles']==[other_profile]
            assert fixtures['admin/desktop/layouts']['tasks']
            page.evaluate('window.reviewAction=false')
            fixtures['admin/agents/'+pcid+'/software']['sample']['games'].extend([
                dict(name='VODKA',launcher='Локальная папка (кандидат)',drive='D:'),
                dict(name='Grand Theft Auto VI (VODKA)',launcher='VODKA',drive='D:')
            ])
            fixtures['admin/agents']=[station]
            nav.get_by_role('link',name='Рабочие станции',exact=True).click()
            # Fleet search distinguishes a registered copy from a partial copy.
            before_search=len(commands)
            state['fleet_lookup_test']=True
            # The fleet stays physically still when a tool opens, switches or closes.
            fleet_metrics=lambda:page.evaluate("""() => {
                const b=document.querySelector('.fleet-body').getBoundingClientRect();
                return [document.documentElement.scrollHeight,document.documentElement.scrollWidth,b.top,b.height,b.width];
            }""")
            tools=page.get_by_role('group',name='Поиск по парку')
            game_button=tools.get_by_role('button',name='Найти игру на ПК')
            lookup=page.locator('.fleet-lookup-dialog')
            for width,height in ((1440,900),(1024,768),(992,600),(992,450),(390,844)):
                page.set_viewport_size({'width':width,'height':height})
                game_button.scroll_into_view_if_needed()
                baseline=fleet_metrics()
                assert baseline[0]<=height+2, (width,height,baseline)
                if width==992:
                    expect(page.locator('.fleet-columns')).to_be_visible()
                    assert page.locator('.compact-fleet .fleet-tile').first.bounding_box()['height']<100
                    headers=page.locator('.fleet-column-labels>span').evaluate_all('nodes=>nodes.map(n=>n.getBoundingClientRect().left)')
                    cells=page.locator('.compact-fleet .fleet-tile').first.evaluate('el=>[".fleet-identity",".fleet-connection",".fleet-versions",".fleet-health",".fleet-tile-bottom"].map(s=>el.querySelector(s).getBoundingClientRect().left)')
                    assert all(abs(a-b)<3 for a,b in zip(headers,cells)), (width,headers,cells)
                    assert page.locator('.compact-fleet .fleet-tile').first.evaluate('el=>el.scrollWidth<=el.clientWidth+2')

                page.screenshot(path=str(root/f'react-ux-search-closed-{width}-{height}.png'))
                with page.expect_response(lambda r:'/software/games?' in r.url and 'query=CS2' in r.url):
                    game_button.click()
                    expect(lookup.get_by_text('Введите название игры или ID для поиска по парку.')).to_be_visible()
                    expect(lookup.locator('table')).to_have_count(0)
                    lookup.get_by_role('textbox',name='Поиск игры по парку').fill('CS2')
                expect(lookup.get_by_text('Неполная установка',exact=True)).to_be_visible()
                expect(lookup.get_by_text('Манифест и папка',exact=True)).to_be_visible()
                expect(lookup.get_by_text('Совпадения · 2 записей на 1 ПК.',exact=False)).to_be_visible()
                assert all(abs(a-b)<3 for a,b in zip(baseline,fleet_metrics())), (width,height,baseline,fleet_metrics())
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2')
                page.screenshot(path=str(root/f'react-ux-search-open-{width}-{height}.png'))
                page.keyboard.press('Escape')
                expect(lookup).to_be_hidden()
                expect(game_button).to_be_focused()
                assert all(abs(a-b)<3 for a,b in zip(baseline,fleet_metrics()))
                filter_toggle=page.locator('.fleet-list .toggle-filters')
                filter_toggle.click()
                group=page.locator('.fleet-filter-fields').get_by_role('combobox',name='Группа')
                group.click()
                page.get_by_role('option',name='Без группы',exact=True).click()
                expect(filter_toggle).to_contain_text('1')
                assert all(abs(a-b)<3 for a,b in zip(baseline,fleet_metrics())), (width,height,'group selected',baseline,fleet_metrics())
                group.click()
                page.get_by_role('option',name='Все группы',exact=True).click()
                page.locator('.fleet-filter-fields').get_by_role('button',name='Готово').click()
                assert all(abs(a-b)<3 for a,b in zip(baseline,fleet_metrics()))
                game_button.click()
                expect(lookup.get_by_role('textbox',name='Поиск игры по парку')).to_have_value('CS2')
                lookup.get_by_role('textbox',name='Поиск игры по парку').fill('')
                expect(lookup.locator('table')).to_have_count(0)
                lookup.get_by_role('button',name='Закрыть поиск').click()
            page.set_viewport_size({'width':992,'height':600})
            baseline=fleet_metrics()
            toggle=page.locator('.fleet-list .toggle-filters')
            toggle.click()
            expect(toggle).to_have_attribute('aria-expanded','true')
            expect(page.locator('.fleet-filter-fields')).to_be_visible()
            assert all(abs(a-b)<3 for a,b in zip(baseline,fleet_metrics()))
            group=page.locator('.fleet-filter-fields').get_by_role('combobox',name='Группа')
            group.click()
            page.get_by_role('option',name='Без группы',exact=True).click()
            assert all(abs(a-b)<3 for a,b in zip(baseline,fleet_metrics()))
            group.click()
            page.get_by_role('option',name='Все группы',exact=True).click()
            assert all(abs(a-b)<3 for a,b in zip(baseline,fleet_metrics()))
            page.screenshot(path=str(root/'react-ux-fleet-filters-992.png'))
            page.keyboard.press('Escape')
            expect(toggle).to_have_attribute('aria-expanded','false')
            assert all(abs(a-b)<3 for a,b in zip(baseline,fleet_metrics()))
            game_button.click()
            lookup.get_by_role('textbox',name='Поиск игры по парку').fill('many')
            expect(lookup.get_by_text('Совпадения · 6775 записей на 45 ПК.',exact=False)).to_be_visible()
            assert lookup.locator('tbody tr').count()==25
            lookup.get_by_role('group',name='Страницы поиска игр').get_by_role('button',name='Следующая страница').click()
            expect(lookup.get_by_role('group',name='Страницы поиска игр')).to_contain_text('2 / 271')
            assert all(abs(a-b)<3 for a,b in zip(baseline,fleet_metrics()))
            page.screenshot(path=str(root/'react-ux-search-many-992.png'))
            lookup.get_by_role('textbox',name='Поиск игры по парку').fill('none')
            expect(lookup.get_by_text('Нет совпадений в доступных снимках.',exact=False)).to_be_visible()
            assert all(abs(a-b)<3 for a,b in zip(baseline,fleet_metrics()))
            lookup.get_by_role('button',name='Закрыть поиск').click()
            state.pop('fleet_lookup_test',None)
            page.set_viewport_size({'width':1440,'height':850})
            assert len(commands)==before_search
            # Combined picker must read all bounded pages, retain unknowns and never issue a command.
            state['seat_picker_test']=True
            second_id='e'*32
            fixtures['admin/hardware/seat-preferences']=[dict(id=pcid,name='LAB-01',club='Fixture',online=True,modeAt=now,width=1920,height=1080,hertz=144,detailAt=now,model='Synthetic panel',code='TEST',widthCm=54,heightCm=30,approxClass='24',passport=None,ramBytes=16*1024**3,gpus=[],lookups=[]),dict(id=second_id,name='LAB-UNKNOWN',club='Fixture',online=True,modeAt=None,width=None,height=None,hertz=None,detailAt=None,model=None,code=None,widthCm=None,heightCm=None,approxClass=None,passport=None,ramBytes=None,gpus=None,lookups=None)]
            tools.get_by_role('button',name='Подбор места').click()
            picker=lookup.get_by_role('region',name='Подбор места')
            expect(picker.get_by_text('Кандидаты: 2 по заданным параметрам',exact=False)).to_be_visible()
            expect(picker.get_by_text('Вероятно простаивает',exact=True)).to_be_visible()
            expect(picker.get_by_text('Активность неизвестна',exact=True)).to_be_visible()
            picker.get_by_label('Игра (необязательно)').fill('CS2')
            with page.expect_response(lambda r:'/software/games?' in r.url and 'page=1' in r.url):
                picker.get_by_role('button',name='Проверить опись').click()
            expect(picker.get_by_text('101 наблюдений',exact=False)).to_be_visible()
            expect(picker.get_by_text('Кандидаты: 1 по заданным параметрам',exact=False)).to_be_visible()
            expect(picker.get_by_text('Нет записи в доступной описи',exact=True)).to_be_visible()
            picker.get_by_label('Минимум Гц сейчас').select_option('240')
            expect(picker.get_by_text('Не подходит',exact=True)).to_be_visible()
            picker.get_by_label('Минимум Гц сейчас').select_option('')
            picker.get_by_label('Количество мест').select_option('2')
            picker.get_by_label('Рядом по схеме зала').check()
            expect(picker.get_by_text('Нет подтверждённой связной группы такого размера на схеме.',exact=True)).to_be_visible()
            # Evidence may wrap, but every rendered text fragment must stay in its own
            # cell; merely checking total document width missed real overlapping text.
            for width in (320,390,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'), width
                geometry=picker.locator('.seat-results').evaluate('''el=>{
                    const errors=[];
                    for (const row of el.querySelectorAll('tbody tr')) {
                        const cells=[...row.querySelectorAll('td')];
                        const boxes=cells.map(c=>c.getBoundingClientRect());
                        for(let i=0;i<cells.length;i++) {
                            const cell=cells[i],box=boxes[i];
                            if(cell.scrollWidth>cell.clientWidth+2) errors.push({kind:'cell overflow',text:cell.textContent,scroll:cell.scrollWidth,width:cell.clientWidth});
                            const text=document.createTreeWalker(cell,NodeFilter.SHOW_TEXT);
                            while(text.nextNode()) {
                                if(!text.currentNode.textContent.trim())continue;
                                const range=document.createRange();range.selectNodeContents(text.currentNode);
                                for(const r of range.getClientRects())if(r.width>0&&(r.left<box.left-1||r.right>box.right+1||r.top<box.top-1||r.bottom>box.bottom+1))errors.push({kind:'text outside cell',text:text.currentNode.textContent,rect:[r.left,r.right,r.top,r.bottom],cell:[box.left,box.right,box.top,box.bottom]});
                            }
                            for(let j=i+1;j<boxes.length;j++) {
                                const b=boxes[j];
                                if(Math.min(box.right,b.right)-Math.max(box.left,b.left)>1&&Math.min(box.bottom,b.bottom)-Math.max(box.top,b.top)>1)errors.push({kind:'overlapping cells',i,j});
                            }
                        }
                    }
                    return {rows:el.querySelectorAll('tbody tr').length,errors};
                }''')
                assert geometry['rows']==2 and not geometry['errors'], (width,geometry)
                lookup.screenshot(path=str(root/f'react-ux-seat-picker-{width}.png'))
            assert len(commands)==before_search
            lookup.get_by_role('button',name='Найти игру на ПК').click()
            expect(lookup.locator('.seat-picker')).to_be_hidden()
            lookup.get_by_role('button',name='Подбор места').click()
            expect(picker.get_by_label('Количество мест')).to_have_value('2')
            lookup.get_by_role('button',name='Закрыть поиск').click()
            state.pop('seat_picker_test',None)
            assert activity_hint_reads
            activity_hint_reads.clear()
            fixtures.pop('admin/hardware/seat-preferences',None)
            # Synthetic measured series only in the browser fixture; no runtime demo data.
            hardware_route='admin/agents/'+pcid+'/hardware'
            original_hardware=fixtures[hardware_route]
            measured_at=datetime.fromtimestamp(page.evaluate('Date.now()')/1000,timezone.utc)
            observed_history=[]
            for minute,cpu,ram,gpu in [(12,19,42,12),(10,32,49,21),(8,46,54,30),(6,None,None,None),(4,36,55,28),(2,51,58,43),(0,42,61,34)]:
                observed_history.append({'at':(measured_at-timedelta(minutes=minute)).isoformat(),'cpuLoad':cpu,'ramLoad':ram,'gpuLoad':gpu,'cpuTemperature':None if cpu is None else 45+cpu/4,'gpuTemperature':None if gpu is None else 41+gpu/3,'healthScore':None})
            fixtures[hardware_route]={'latest':{'at':measured_at.isoformat(),'sample':{'cpu':'Fixture CPU','cpuLoad':42,'cpuTemperature':55,'ramTotal':32000000000,'ramFree':12480000000,'gpus':[{'name':'Fixture GPU','load':34,'temperature':52,'usedMiB':4096,'totalMiB':8192}],'volumes':[]}},'history':observed_history}
            page.get_by_role('button',name=re.compile('^LAB-01')).click()
            page.get_by_role('heading',name='История измерений').wait_for()
            measured_chart=page.get_by_role('slider',name=re.compile('Процессор'))
            expect(measured_chart).to_be_visible()
            measured_chart.focus()
            measured_chart.press('End')
            expect(measured_chart.locator('.chart-point-tooltip')).to_be_visible()
            expect(measured_chart).to_have_attribute('aria-valuetext',re.compile('42'))
            for width in (1440,390,320):
                page.set_viewport_size({'width':width,'height':850})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2')
                page.screenshot(path=str(root/f'react-ux-ink-telemetry-{width}.png'))
            page.emulate_media(reduced_motion='reduce')
            expect(measured_chart.locator('.chart-point-tooltip')).to_have_css('animation-name','none')
            page.emulate_media(reduced_motion='no-preference')
            page.set_viewport_size({'width':1440,'height':850})
            fixtures[hardware_route]=original_hardware

            page.get_by_role('tab',name='Температуры',exact=True).click()
            page.get_by_role('heading',name='Температуры · °C').wait_for()
            tabs=page.get_by_role('tablist',name='Разделы компьютера')
            for width in (320,390):
                page.set_viewport_size({'width':width,'height':850})
                assert tabs.evaluate('el=>el.scrollWidth<=el.clientWidth+2')
                assert tabs.get_by_role('tab').evaluate_all('els=>els.every(el=>el.getBoundingClientRect().height>=43.5)')
            page.set_viewport_size({'width':1440,'height':850})

            tabs.get_by_role('tab',name='Обзор и графики').focus()
            tabs.get_by_role('tab',name='Обзор и графики').press('ArrowRight')
            assert tabs.get_by_role('tab',name='Программы и игры').get_attribute('aria-selected')=='true'
            tabs.get_by_role('tab',name='Программы и игры').press('Home')
            expect(tabs.get_by_role('tab',name='Обзор и графики')).to_have_attribute('aria-selected','true')
            page.get_by_role('tab',name='Программы и игры',exact=True).click()
            assert tabs.get_by_role('tab',name='Программы и игры').get_attribute('aria-selected')=='true'
            software_tabs=page.get_by_role('group',name='Установленное ПО')
            page.get_by_role('heading',name='EA app',exact=True).wait_for()
            page.get_by_role('heading',name='Ubisoft Connect',exact=True).wait_for()
            page.get_by_role('heading',name='GOG GALAXY',exact=True).wait_for()
            assert page.get_by_role('button',name='Обслужить клиент · Steam',exact=True).is_disabled()
            inventory=page.locator('.software-inventory')
            for width in (360,768,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert inventory.locator('.record-table').evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
                inventory.locator('.record-table').screenshot(path=str(root/f'react-ux-table-inventory-{width}.png'),animations='disabled')
            page.get_by_text('Сверка версий',exact=True).click()
            expect(page.get_by_role('combobox',name='Лаунчер',exact=True)).to_be_visible()
            page.get_by_text('Сверка версий',exact=True).click()
            inventory.get_by_role('button',name='Карточки',exact=True).click()
            inventory.get_by_text(r'D:\Steam\steam.exe',exact=True).wait_for()
            expect(inventory.locator('tbody tr').first.locator('.record-label')).to_have_text([
                'Лаунчер','Состояние','Версия','Диск','Действия','Путь клиента','Обнаружение','Активность','Версия для сравнения'])
            expect(inventory.get_by_role('button',name='Обновить у издателя · Steam',exact=True)).to_be_enabled()
            inventory.get_by_role('button',name='Открыть Steam',exact=True).click()
            page.get_by_text('команда поставлена в очередь. Результат появится в заданиях ПК.',exact=False).wait_for()
            assert commands.pop()['kind']=='app-open-steam'
            local=page.get_by_role('region',name='Локальный запуск VODKA')
            expect(local.get_by_text('Файлы обнаружены · D:',exact=True)).to_have_count(2)
            expect(local.get_by_role('button')).to_have_count(2)
            for label,kind in [('VODKA','app-open-vodka'),('GTA 6 через VODKA','app-open-gta6')]:
                button=local.get_by_role('button',name='Открыть '+label,exact=True)
                expect(button).to_be_enabled()
                # This scenario checks the queue acknowledgment separately from the terminal result.
                queued_fixture=None
                if kind=='app-open-gta6':
                    queued_fixture=dict(id='f5a1c0de000000000000000000000001',kind=kind,state='queued',created=datetime.now(timezone.utc).isoformat())
                    assert all(j['id']!=queued_fixture['id'] for j in station['jobs'])
                    state['launcher_queue_fixture']=queued_fixture
                with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST') as launch_response:
                    review_action(button.click,'Нужна локальная проверка SHA-256.', 'Поддерживается только обычный сеанс Windows.')
                if queued_fixture is not None:
                    assert launch_response.value.json()==[{'id':pcid,'status':'queued','jobId':queued_fixture['id']}], 'Queue fixture returned a reused or unrelated job ID'
                    assert station['jobs']==[queued_fixture] and queued_fixture['state']=='queued', 'Queue fixture published a terminal result before acknowledgment'
                    page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                    queued_card=page.get_by_role('region',name='Запуск GTA 6 через VODKA')
                    expect(queued_card).to_contain_text('В очереди')
                    expect(local.locator('button:disabled')).to_have_count(2)
                queue_notice=page.get_by_text('Открыть · '+label+' · команда поставлена в очередь.',exact=False)
                expect(queue_notice).to_be_visible()
                assert commands.pop()['kind']==kind
                if queued_fixture is not None:
                    queued_fixture.update(state='completed',result='Синтетическое завершение запуска.')
                    page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                    expect(queued_card).to_have_count(0)
                    expect(local).to_contain_text('GTA 6 · Запуск завершён')
                    expect(local).to_contain_text('Синтетическое завершение запуска.')
                    expect(local).to_contain_text('Задание '+queued_fixture['id'][:8])
                    expect(queue_notice).to_have_count(0)
                    expect(local.locator('button:enabled')).to_have_count(2)
            # LocalGameLaunch requires a single client, even if only one copy includes the game.
            installed_games=fixtures['admin/agents/'+pcid+'/software']['sample']['games']
            installed_games.append(dict(name='VODKA',launcher='Локальная папка (кандидат)',drive='C:'))
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(local.get_by_text('Найдено несколько копий VODKA',exact=True)).to_be_visible()
            expect(local.locator('button:disabled')).to_have_count(2)
            software_tabs.get_by_role('button',name='Игры',exact=True).click()
            # A user-local Player may be missing from machine inventory. Bind the receipt to the exact job.
            roblox=page.get_by_role('region',name='Roblox Player')
            open_roblox=roblox.get_by_role('button',name=roblox_title,exact=True)
            expect(open_roblox).to_be_disabled()
            previous_software_jobs=station['jobs']
            station['robloxLaunchReady']=True
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(open_roblox).to_be_enabled()
            page.route(hold_path,roblox_route)
            page.evaluate('window.reviewAction=true')
            open_roblox.click()
            expect(approval).to_contain_text('подписанный установщик Roblox')
            station['robloxLaunchReady']=False
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(open_roblox).to_be_disabled()
            approval.get_by_role('button',name='Подтвердить',exact=True).click()
            expect(page.get_by_text('Состояние ПК изменилось. Проверьте запуск заново.',exact=True)).to_be_visible()
            assert len(roblox_posts)==1
            station['robloxLaunchReady']=True
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            review_action(open_roblox.click,roblox_title,'LAB-01','подписанный установщик Roblox')
            expect(roblox).to_contain_text('Запуск Roblox в очереди')
            expect(open_roblox).to_be_disabled()
            assert len(roblox_posts)==2
            station['jobs'][0].update(state='delivered')
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(roblox).to_contain_text('Ждём подтверждения окна')
            station['jobs'][0].update(state='completed',result='Roblox · окно подтверждено')
            station['jobs'].append(dict(id='b'*32,kind='app-open-roblox',state='failed',created=now,result='Чужой результат'))
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(roblox).to_contain_text('Roblox · окно подтверждено')
            expect(roblox).not_to_contain_text('Чужой результат')
            for width in (1440,390,320):
                page.set_viewport_size(dict(width=width,height=850))
                assert roblox.evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
                roblox.screenshot(path=str(root/f'react-ux-roblox-{width}.png'),animations='disabled')
            page.set_viewport_size(dict(width=1440,height=850))
            page.unroute(hold_path,roblox_route)
            station.pop('robloxLaunchReady')
            station['jobs']=previous_software_jobs
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(open_roblox).to_be_disabled()
            gta=page.get_by_role('region',name='Локальная игра GTA 6')
            play_gta=gta.get_by_role('button',name='Запустить GTA 6',exact=True)
            expect(play_gta).to_be_disabled()
            plus_gta=gta.get_by_role('button',name='Расширенный запуск',exact=True)
            expect(plus_gta).to_be_disabled()
            expect(gta).to_contain_text('Найдено несколько копий VODKA')
            trust=gta.get_by_role('region',name='Доверие клуба к GTA 6')
            expect(trust).to_have_count(0)
            installed_games.pop()
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(play_gta).to_be_enabled()
            expect(gta).not_to_contain_text('Эталон клуба')
            previous_commands=len(commands)
            expect(plus_gta).to_be_enabled()
            club_options=gta.get_by_role('region',name='Настройки GTA 6 для клуба')
            for setting in ('Баланс','PS5 Pro','DLSS · Качество','Генерация 2×','120 FPS','«Конец пути» · 65 %'):
                expect(club_options).to_contain_text(setting)
            expect(club_options.get_by_role('switch',name='Комнаты Vice Link')).to_have_count(0)
            expect(gta.get_by_role('switch',name='Мультиплеер GTA · Vice Link')).to_have_count(0)
            def upload_starter():
                with page.expect_file_chooser() as picker:
                    club_options.get_by_role('button',name='Свой ZIP',exact=True).click()
                picker.value.set_files({'name':'starter.zip','mimeType':'application/zip','buffer':starter})
            with page.expect_response(lambda r:r.url.endswith('/admin/gta6') and r.request.method=='POST'):
                review_action(upload_starter,'Установить стартовый слот GTA 6','starter.zip','Личные сохранения гостей')
            expect(club_options).to_contain_text('Стартовый слот установлен для клуба.')
            expect(club_options).to_contain_text('Слот SARC0011 · SHA-256 '+slot_sha[:12])
            expect(club_options.get_by_role('button',name='Заменить ZIP',exact=True)).to_be_enabled()
            assert gta_changes==['admin/gta6'] and len(commands)==previous_commands
            # No club reference is required, including a mismatching legacy reference.
            fixtures[trust_path].update(observed='C'*64,configured=True,matched=False)
            expect(trust).to_have_count(0)
            expect(play_gta).to_be_enabled()
            expect(plus_gta).to_be_enabled()
            assert not game_trust_requests and len(commands)==previous_commands
            page.set_viewport_size({'width':1440,'height':850})
            search_games=page.get_by_label('Поиск игры')
            for term in ('GTA 6','GTA6'):
                search_games.fill(term)
                expect(page.get_by_role('cell',name='Grand Theft Auto VI (VODKA)',exact=True)).to_be_visible()
                expect(play_gta).to_be_enabled()
            search_games.fill('Counter-Strike')
            expect(gta).to_have_count(0)
            search_games.fill('')
            software_tabs.get_by_role('button',name='Лаунчеры',exact=True).click()
            expect(local.locator('button:enabled')).to_have_count(2)
            # Elapsed time and bytes read are observations, never a completion percentage.
            previous_jobs=station['jobs']
            launch=dict(id='e'*32,kind='app-open-gta6',state='queued',created=now)
            station['jobs']=[launch]
            def refresh_launch(**fields):
                launch.update(fields)
                page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            launch_card=page.get_by_role('region',name='Запуск GTA 6 через VODKA')
            refresh_launch()
            expect(launch_card).to_contain_text('В очереди')
            expect(launch_card.get_by_role('timer')).to_contain_text('С отправки')
            refresh_launch(state='delivered',progress='VODKA · Подготовка шейдеров · 02:13 · прочитано 15,2 ГБ')
            expect(launch_card).to_contain_text('Подготовка шейдеров')
            expect(launch_card).to_contain_text('прочитано 15,2 ГБ')
            expect(launch_card.get_by_role('timer')).to_contain_text('02:13')
            expect(launch_card).not_to_contain_text('%')
            assert launch_card.get_by_role('progressbar').get_attribute('aria-valuenow') is None
            expect(local.locator('button:disabled')).to_have_count(2)
            fixtures[trust_path].update(owner=True,configured=True,matched=True,observed='B'*64,approved='B'*64,sourceId=pcid)
            software_tabs.get_by_role('button',name='Игры',exact=True).click()
            expect(launch_card).to_contain_text('Подготовка шейдеров')
            expect(play_gta).to_be_disabled()
            expect(plus_gta).to_be_disabled()
            # Global multiplayer settings now live only in the room catalog, never in the station card.
            expect(club_options.get_by_role('switch',name='Комнаты Vice Link')).to_have_count(0)
            expect(gta.get_by_role('switch',name='Мультиплеер GTA · Vice Link')).to_have_count(0)
            expect(club_options.get_by_role('button',name='Заменить ZIP',exact=True)).to_be_disabled()
            expect(trust).to_have_count(0)
            for width in (320,390,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert launch_card.evaluate("e=>[e,...e.querySelectorAll('*')].every(x=>!x.clientWidth||x.scrollWidth<=x.clientWidth+2)"),width
                assert gta.evaluate("e=>[e,...e.querySelectorAll('*')].every(x=>!x.clientWidth||x.scrollWidth<=x.clientWidth+2)"),width
            refresh_launch(progress='VODKA · Подготовка шейдеров · 60:00')
            expect(launch_card.get_by_role('timer')).to_contain_text('60:00')
            expect(launch_card).not_to_contain_text('прочитано')
            refresh_launch(progress='VODKA · Запуск GTA 6')
            expect(launch_card).to_contain_text('Запуск GTA 6')
            refresh_launch(cancelRequested=True)
            expect(launch_card).to_contain_text('Отмена запрошена')
            refresh_launch(state='cancelled')
            expect(launch_card).to_have_count(0)
            expect(trust).to_have_count(0)
            expect(play_gta).to_be_enabled()
            with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                review_action(plus_gta.click,'Расширенный запуск','Быстрый вход в F5','личные сохранения','до 60 минут')
            assert commands.pop()['kind']=='app-open-gta6-plus'
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            enhanced_card=page.get_by_role('region',name='Расширенный запуск GTA 6 через VODKA',exact=True)
            expect(enhanced_card).to_contain_text('В очереди')
            expect(plus_gta).to_be_disabled()
            expect(play_gta).to_be_disabled()
            station['jobs'][0].update(state='completed',result='Настройки проверены, игровое окно подтверждено.')
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(enhanced_card).to_have_count(0)
            expect(gta).to_contain_text('Расширенный запуск · Запуск завершён')
            expect(gta).to_contain_text('Настройки проверены, игровое окно подтверждено.')
            expect(play_gta).to_be_enabled()
            state['refuse_gta']=True
            with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                review_action(play_gta.click,'GTA 6 через VODKA','до 60 минут')
            assert commands.pop()['kind']=='app-open-gta6'
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(gta).to_contain_text('Отказ запуска · нет доверия к сборке.')
            expect(gta).not_to_contain_text('Чужой результат.')
            software_tabs.get_by_role('button',name='Лаунчеры',exact=True).click()
            expect(local.locator('button:enabled')).to_have_count(2)
            expect(local).to_contain_text('Отказ запуска · нет доверия к сборке.')
            station['jobs']=previous_jobs
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            inventory.get_by_role('button',name='Список',exact=True).click()
            software_tabs.get_by_role('button',name='Программы',exact=True).click()
            page.get_by_role('heading',name='Logitech G HUB',exact=True).wait_for()
            page.get_by_text('Требуется обновление',exact=True).wait_for()
            inventory.get_by_role('button',name='Карточки',exact=True).click()
            card=inventory.locator('tbody tr').filter(has_text='Logitech G HUB')
            expect(card.locator('.record-label')).to_have_text([
                'Программа','Состояние','Версия','Обновление','Обнаружение','Активность','Версия для сравнения'])
            expect(card.locator('td').filter(has_text='Обнаружение').locator('.record-value')).to_have_text('Реестр Windows')
            expect(card.locator('td').filter(has_text='Версия для сравнения').locator('.record-value')).to_contain_text('2026.2.1')
            inventory.get_by_role('button',name='Список',exact=True).click()
            software_tabs.get_by_role('button',name='Античиты',exact=True).click()
            page.get_by_role('heading',name='Античиты',exact=True).wait_for()
            page.get_by_role('heading',name='Riot Vanguard · служба',exact=True).wait_for()
            page.get_by_text('Запись регистрации обнаружена',exact=True).wait_for()
            page.get_by_text('Не удалось проверить регистрацию',exact=True).wait_for()
            assert page.get_by_text('Известная запись не обнаружена',exact=True).count()==5
            software_tabs.get_by_role('button',name='Восстановление',exact=True).click()
            page.get_by_role('heading',name='Проверка: Steam',exact=True).wait_for()
            # Game telemetry alone is informational. The pending review still blocks a new repair.
            expect(page.locator('.repair-state[role="status"]')).to_have_text('Ожидает подтверждения')
            expect(page.locator('.repair-state[role="status"]')).to_have_attribute('data-state','waiting')
            expect(page.get_by_role('button',name='Проверить готовность')).to_have_count(0)
            page.get_by_text('Фактический результат не подтверждён',exact=True).wait_for()
            page.get_by_text('FlaUI: наблюдение индикатора проверки Steam — 42%. Это снимок, не подтверждение завершения.',exact=True).wait_for()
            page.get_by_text('Новые восстановления заблокированы до проверки результата предыдущего задания.',exact=True).wait_for()
            assert page.get_by_role('button',name='Зафиксировать итог',exact=True).is_disabled()
            assert page.get_by_role('button',name='Запросить проверку: PUBG: BATTLEGROUNDS',exact=True).is_disabled()
            assert page.get_by_role('button',name='Запросить обновление: PUBG: BATTLEGROUNDS',exact=True).is_disabled()
            assert page.get_by_role('button',name='Запросить обновление: Phasmophobia',exact=True).is_disabled()
            assert page.get_by_role('link',name='Официальная инструкция',exact=True).get_attribute('href')=='https://help.steampowered.com/ru/faqs/view/0C48-FCBD-DA71-93EB'
            software_tabs.get_by_role('button',name='Игры',exact=True).click()
            page.get_by_role('cell',name='123456',exact=True).wait_for()
            page.get_by_label('Поиск игры').fill('Counter-Strike')
            page.get_by_role('cell',name='Counter-Strike 2',exact=True).wait_for()
            assert page.get_by_role('cell',name='Fortnite',exact=True).count()==0
            page.get_by_role('button',name='Проверить ПО',exact=True).click()
            page.get_by_text(re.compile('Опись ПО обновлена')).wait_for()
            assert commands[-1]['kind']=='update-software-scan'
            page.get_by_role('tab',name='Система',exact=True).click()
            page.get_by_role('tab',name='Автозагрузка',exact=True).click()
            startup=page.get_by_role('switch',name='Автозагрузка · Steam')
            expect(startup).to_be_checked()
            expect(page.locator('.startup-item')).to_have_count(4)
            expect(page.locator('.startup-item [role=switch]')).to_have_count(1)
            expect(page.locator('.startup-item').filter(has_text='Logitech G HUB')).to_contain_text('Все пользователи')
            expect(page.locator('.startup-item').filter(has_text='MSI Center')).to_contain_text('Состояние неизвестно')
            page.get_by_role('button',name='Можно изменить',exact=True).click()
            expect(page.locator('.startup-item')).to_have_count(1)
            startup.click()
            expect(startup).not_to_be_checked(timeout=7000)
            page.get_by_role('tab',name='Система',exact=True).click()
            page.get_by_role('tab',name='Гостевой AI',exact=True).click()
            ai_switch=page.get_by_role('switch',name='Гостевой AI',exact=True)
            ai_switch.wait_for()
            assert ai_switch.get_attribute('aria-checked')=='false'
            fixtures['admin/guest-support/'+pcid]['accountsEnabled']=False
            page.get_by_role('tab',name='Гостевой режим',exact=True).click()
            guest_mode=page.locator('.station-guest-mode')
            account=guest_mode.get_by_role('switch',name='Гостевые аккаунты',exact=True)
            network=guest_mode.get_by_role('switch',name='Сетевая диагностика',exact=True)
            expect(account).not_to_be_checked()
            expect(network).to_be_disabled()
            internet=guest_mode.get_by_role('combobox',name='Интернет без входа на LAB-01')
            expect(internet).to_have_value('inherit')
            page.evaluate('window.reviewAction=true')
            internet.select_option('allow')
            approval.get_by_role('button',name='Отмена').click()
            expect(internet).to_have_value('inherit')
            assert not internet_requests
            def change_internet(value,label):
                review_action(lambda:internet.select_option(value),label,'LAB-01')
                expect(internet).to_have_value(value)
            change_internet('allow','Разрешить')
            assert internet_requests[-1]==dict(revision=0,enabled=False,overrides={pcid:True},confirm=True)
            expect(guest_mode).to_contain_text('включите гостевые аккаунты и сетевую диагностику')
            change_internet('deny','Запретить')
            change_internet('inherit','Как в клубе')
            assert internet_requests[-1]['overrides']=={} and not internet_requests[-1]['enabled']
            change_internet('allow','Разрешить')
            page.evaluate('window.reviewAction=true')
            account.click()
            expect(approval).to_contain_text('Гостевые аккаунты')
            approval.get_by_role('button',name='Отмена').click()
            expect(approval).to_have_count(0)
            assert fixtures['admin/guest-support/'+pcid]['accountsEnabled'] is False
            page.evaluate('window.reviewAction=false')
            review_action(account.click,'Включить','Гостевые аккаунты','LAB-01')
            expect(account).to_be_checked()
            assert not fixtures['admin/guest-support/'+pcid]['enabled']
            review_action(account.click,'Выключить','Гостевые аккаунты','сеанс гостя F5 завершится')
            expect(account).not_to_be_checked()
            page.get_by_role('tab',name='Гостевой AI',exact=True).click()
            expect(account).to_have_count(0)
            expect(network).to_have_count(0)
            ai_switch.click()
            page.get_by_role('switch',name='Гостевой AI',checked=True).wait_for()
            assert fixtures['admin/guest-support/'+pcid]['accountsEnabled'] is False
            page.get_by_role('tab',name='Гостевой режим',exact=True).click()
            expect(network).to_be_enabled()
            network.click()
            expect(network).to_be_checked()
            expect(account).not_to_be_checked()
            for width in (1393,1440,390):
                page.set_viewport_size({'width':width,'height':547 if width==1393 else 850})
                assert guest_mode.evaluate('el=>el.scrollWidth<=el.clientWidth+2'),width
                page.screenshot(path=str(root/f'react-ux-guest-mode-{width}.png'),animations='disabled')
            page.set_viewport_size({'width':1440,'height':850})
            page.get_by_role('tab',name='Гостевой AI',exact=True).click()
            expect(ai_switch).to_be_checked()
            expect(page.get_by_role('switch',name='Сетевая диагностика',exact=True)).to_have_count(0)
            widget=page.get_by_role('switch',name='Виджет на рабочем столе',exact=True)
            expect(widget).to_be_checked()
            widget.click()
            expect(widget).not_to_be_checked()
            expect(ai_switch).to_be_checked()
            widget.click()
            expect(widget).to_be_checked()
            expect(page.get_by_role('switch',name='Настройки экрана')).to_be_disabled()
            for title in ['Гостевые сценарии','Настройки экрана','Периферия','Окна и браузер']:
                control=page.get_by_role('switch',name=title,exact=True)
                control.click()
                expect(control).to_be_checked()
            fixtures['admin/guest-support/'+pcid+'/ai-profile']['runtime']={'at':now,'state':'unknown','probeIssue':'cli-missing'}
            page.get_by_role('tab',name='Модель и ресурсы').click()
            page.get_by_text('Не найден lms.exe',exact=False).wait_for()
            expect(page.locator('.ai-runtime')).to_contain_text('Ожидается безопасное окно подготовки')
            expect(page.locator('.ai-runtime')).to_have_attribute('data-state','waiting')
            fixtures['admin/guest-support/'+pcid+'/ai-profile']['runtime']={'at':now,'state':'busy','setupStage':'installing'}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.ai-runtime')).to_contain_text('Устанавливаем LM Studio',timeout=8000)
            expect(page.locator('.ai-runtime')).to_have_attribute('data-state','pending')
            progress_now=datetime.now(timezone.utc)
            observed=progress_now.isoformat(); started=(progress_now-timedelta(seconds=12)).isoformat()
            runtime_fixture=fixtures['admin/guest-support/'+pcid+'/ai-profile']
            runtime_fixture['runtime']={'at':observed,'state':'busy','setupStage':'installing','progress':{'phase':'runtime-download','startedAt':started,'bytesReceived':25*1024**2,'totalBytes':100*1024**2}}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.ai-runtime')).to_contain_text('Скачиваем LM Studio',timeout=8000)
            expect(page.get_by_role('progressbar',name='Скачиваем LM Studio')).to_have_attribute('value','25')
            expect(page.locator('.ai-model-progress')).to_contain_text('25 / 100 МиБ')
            expect(page.locator('.ai-model-progress')).to_contain_text('12 с')
            for width in (1440,390,320):
                page.set_viewport_size({'width':width,'height':850})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2')
                page.locator('.ai-profile-card').screenshot(path=str(root/f'react-ux-ai-progress-{width}.png'),animations='disabled')
            page.set_viewport_size({'width':1440,'height':850})
            runtime_fixture['runtime']={'at':observed,'state':'busy','progress':{'phase':'loading','startedAt':started}}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.ai-runtime')).to_contain_text('Загружаем модель в память',timeout=8000)
            expect(page.locator('.ai-model-progress')).to_contain_text('точное оставшееся время неизвестно')
            expect(page.locator('.ai-model-progress progress')).to_have_count(0)
            runtime_fixture['runtime']={'at':observed,'state':'busy','paused':True,'progress':{'phase':'loading','startedAt':started}}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.ai-runtime')).to_contain_text('AI на паузе',timeout=8000)
            expect(page.locator('.ai-model-progress')).to_have_count(0)
            runtime_fixture['runtime']={'at':observed,'state':'unloaded','prepared':None}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.ai-runtime')).to_contain_text('Модель не загружена',timeout=8000)
            expect(page.locator('.ai-model-progress')).to_have_count(0)
            runtime_fixture['runtime']={'at':observed,'state':'unloaded','prepared':True}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.ai-runtime')).to_contain_text('Модель недавно проверена на диске · загрузка по запросу',timeout=8000)
            expect(page.locator('.ai-model-progress')).to_have_count(0)
            runtime_fixture['runtime']={'at':observed,'state':'busy','progress':{'phase':'runtime-download','startedAt':started,'bytesReceived':25*1024**2,'totalBytes':100*1024**2}}
            expect(page.get_by_role('switch',name='Автоподбор профиля')).to_be_checked()
            expect(page.get_by_role('switch',name='Автозагрузка расширенной модели',exact=True)).not_to_be_checked()
            expect(page.get_by_role('switch',name='Автозагрузка модели',exact=True)).to_have_count(0)
            station['jobs']=[]
            nav.get_by_role('link',name='Помощник ИИ',exact=True).click()
            page.get_by_role('tab',name='Гостевой AI').click()
            expect(page.get_by_role('row').filter(has_text='LAB-01').get_by_role('progressbar',name='Скачиваем LM Studio')).to_have_attribute('value','25')
            assert page.locator('.page-content a:not(.destination)').count()==0
            expect(page.get_by_role('combobox',name='Модель на LAB-03')).to_be_disabled()
            expect(page.get_by_role('switch',name='Гостевой AI на LAB-03')).to_be_enabled()  # durable setting, even while offline
            page.get_by_role('combobox',name='Модель на LAB-01').select_option('economy')
            expect(page.get_by_role('combobox',name='Модель на LAB-01')).to_have_value('economy')
            expect(page.get_by_role('row').filter(has_text='LAB-01').get_by_role('cell',name='128 ток.',exact=True)).to_be_visible()
            toggle=page.get_by_role('switch',name='Гостевой AI на LAB-01')
            expect(toggle).to_be_checked()
            toggle.click()
            expect(toggle).not_to_be_checked()
            toggle.click()
            expect(toggle).to_be_checked()
            # Explicit mass action is scoped to the current canonical club and includes offline policy.
            state['bulk_guest_fixture']=True
            before=len(guest_policy_requests)
            page.get_by_role('checkbox',name='Выбрать LAB-01').check()
            page.get_by_role('checkbox',name='Выбрать LAB-03').check()
            page.evaluate('window.reviewAction=true')
            page.get_by_role('button',name='Включить выбранные').click()
            expect(approval).to_contain_text('2 ПК')
            approval.get_by_role('button',name='Отмена').click()
            expect(approval).to_have_count(0)
            page.evaluate('window.reviewAction=false')
            assert len(guest_policy_requests)==before
            review_action(page.get_by_role('button',name='Включить выбранные').click,'2 ПК','LAB-01','LAB-03','Без связи: 1')
            expect(page.get_by_text('Сохранено на сервере: 2 ПК')).to_be_visible()
            assert guest_policy_requests[before:]==[('admin/guest-support/config',{'agentIds':[pcid,'c'*32],'enabled':True,'confirmed':True})]
            expect(page.get_by_role('row').filter(has_text='FOREIGN')).to_have_count(0)
            for width in (1440,1280,1024,820,621,620,390,320):
                page.set_viewport_size({'width':width,'height':845})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                assert page.locator('.guest-policy-actions button').evaluate_all('''buttons=>buttons.length===4 && buttons.every(b=>b.offsetHeight>=40 && b.scrollWidth<=b.clientWidth+1)'''),width
                # A non-overflowing page can still hide the rights column or wrap PC names one letter per line.
                assert page.locator('.ai-fleet .record-table').evaluate('''table=>{
                    const edge=table.getBoundingClientRect().right;
                    return table.scrollWidth<=table.clientWidth+2 && [...table.querySelectorAll('tbody tr')].every(row=>{
                        const name=row.querySelector('.ai-machine b');
                        const rights=row.querySelector('a');
                        return name.getClientRects().length<=2 && rights.getBoundingClientRect().right<=edge+1;
                    });
                }'''),width
                if width<=620:
                    assert page.locator('.ai-fleet .record-table tbody tr').evaluate_all('''rows=>rows.every(r=>{const cells=[...r.children].map(c=>c.getBoundingClientRect()); const station=cells[0], context=cells[2], output=cells[3], state=cells[4], access=cells[5]; return station.right<=access.left+2 && station.bottom<=state.top+2 && context.right<=output.left+2})'''),width
                page.screenshot(path=str(root/f'react-ux-ai-bulk-{width}.png'),full_page=True,animations='disabled')
            page.set_viewport_size({'width':1440,'height':850})
            # Guest account management is separate, and disabling warns about F5 session termination.
            nav.get_by_role('link',name='Гости',exact=True).click()
            page.get_by_role('tab',name='Гостевой режим',exact=True).click()
            guest_table=page.get_by_role('heading',name='Гостевой режим',exact=True)
            expect(guest_table).to_be_visible()
            club_internet=page.get_by_role('switch',name='Интернет без входа в клубе')
            expect(club_internet).not_to_be_checked()
            state['internet_conflict']=True
            review_action(club_internet.click,'Разрешить','Исключения')
            expect(page.locator('.guest-internet')).to_contain_text('Настройки изменились')
            expect(page.locator('.guest-internet')).to_contain_text('Исключений · 2')
            expect(club_internet).not_to_be_checked()
            assert len(internet_requests)==5
            review_action(club_internet.click,'Разрешить','Исключения')
            expect(club_internet).to_be_checked()
            assert internet_requests[-1]==dict(revision=5,enabled=True,overrides={pcid:True,'c'*32:False},confirm=True)
            fixtures[internet_path]['canEdit']=False
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(club_internet).to_be_disabled()
            assert len(internet_requests)==6
            expect(page.get_by_role('switch',name='Гостевые аккаунты на LAB-UNKNOWN')).to_be_disabled()
            page.get_by_role('button',name='Выбрать все ПК клуба').click()
            expect(page.get_by_text('Выбрано ПК · 2 из 2')).to_be_visible()
            guest_search=page.locator('.guest-policy-fleet input[type=search]')
            guest_search.fill('LAB-03')
            expect(page.get_by_role('checkbox',name='Выбрать LAB-01')).to_have_count(0)
            expect(page.get_by_text('Выбрано ПК · 2 из 2')).to_be_visible()
            guest_search.clear()
            review_action(page.get_by_role('button',name='Включить выбранные').click,'2 ПК','LAB-01','LAB-03')
            expect(page.get_by_role('switch',name='Гостевые аккаунты на LAB-01')).to_be_checked()
            expect(page.get_by_role('switch',name='Гостевые аккаунты на LAB-03')).to_be_checked()
            assert guest_policy_requests[-1]==('admin/guest-support/accounts',{'agentIds':[pcid,'c'*32],'enabled':True,'confirmed':True})
            batch_internet=page.get_by_role('combobox',name='Интернет без входа на выбранных ПК')
            batch_network=page.get_by_role('combobox',name='Сетевая диагностика на выбранных ПК')
            expect(batch_internet).to_be_disabled()
            expect(batch_network).to_be_disabled()
            fixtures[internet_path]['canEdit']=True
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(batch_internet).to_be_enabled()
            review_action(lambda:batch_network.select_option('allow'),'сетевую диагностику','2 ПК','LAB-01','LAB-03')
            expect(page.locator('.guest-policy-results')).to_contain_text('Сохранено на сервере')
            assert guest_policy_requests[-1]==('admin/guest-support/network',{'agentIds':[pcid,'c'*32],'enabled':True,'confirmed':True})
            page.evaluate('window.reviewAction=true')
            batch_internet.select_option('allow')
            approval.get_by_role('button',name='Отмена').click()
            expect(approval).to_have_count(0)
            assert len(internet_requests)==6
            for index,(action,label,overrides) in enumerate([
                ('allow','Разрешить',{pcid:True,'c'*32:True}),
                ('deny','Запретить',{pcid:False,'c'*32:False}),
                ('inherit','Как в клубе',{}),
            ]):
                review_action(lambda:batch_internet.select_option(action),'2 ПК','LAB-01','LAB-03',label)
                expect(page.locator('.guest-internet')).to_contain_text('Сохранено · 2 ПК')
                assert internet_requests[-1]==dict(revision=6+index,enabled=True,overrides=overrides,confirm=True)
                permitted=0 if action=='deny' else 2
                expect(page.locator('.guest-internet-batch')).to_contain_text(f'По правилу разрешено · {permitted} из 2 ПК')
                expect(club_internet).to_be_checked()
            for width in (1440,390,320):
                page.set_viewport_size({'width':width,'height':845})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                page.locator('.guest-policy-fleet').screenshot(path=str(root/f'react-ux-internet-bulk-{width}.png'))
            page.set_viewport_size({'width':1440,'height':845})
            page.get_by_role('button',name='Снять выбор').click()
            review_action(page.get_by_role('switch',name='Гостевые аккаунты на LAB-03').click,'1 ПК','LAB-03','Активные сеансы гостя F5 завершатся')
            expect(page.get_by_role('switch',name='Гостевые аккаунты на LAB-03')).not_to_be_checked()
            expect(page.get_by_role('switch',name='Гостевые аккаунты на LAB-01')).to_be_checked()
            assert bulk_guest_states['c'*32]['enabled'] is True
            for width in (1440,390,320):
                page.set_viewport_size({'width':width,'height':845})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                page.screenshot(path=str(root/f'react-ux-guest-bulk-{width}.png'),full_page=True,animations='disabled')
            page.set_viewport_size({'width':1440,'height':850})
            nav.get_by_role('link',name='Помощник ИИ',exact=True).click()
            page.get_by_role('tab',name='Гостевой AI').click()
            expect(page.get_by_role('switch',name='Гостевой AI на LAB-01')).to_be_checked()
            expect(page.get_by_role('switch',name='Гостевой AI на LAB-03')).to_be_checked()
            state['bulk_guest_fixture']=False
            page.get_by_role('link',name='Настроить AI на LAB-01').click()
            expect(page.get_by_role('switch',name='Периферия')).to_be_checked()
            expect(page.get_by_role('switch',name='Гостевой AI')).to_be_checked()
            page.get_by_role('tab',name='История команд',exact=True).click()
            page.get_by_text('История команд пока пуста.').wait_for()
            page.get_by_role('button',name='Закрыть',exact=True).click()
            # A completed failure remains in history, but the live fleet indicator has a fixed,
            # absolute 30-second lifetime. The same stale snapshot must never renew it.
            # Anchor to the browser's clock, not a long-lived fixture timestamp.
            seen=datetime.fromtimestamp(page.evaluate('Date.now()')/1000,timezone.utc)
            older=(seen-timedelta(minutes=5)).isoformat()
            recent=(seen-timedelta(seconds=5)).isoformat()
            expires_at=int((seen+timedelta(seconds=25)).timestamp()*1000)
            recent_job={'id':'recent-job','kind':'inventory','state':'failed','created':older,'updated':recent,'result':'Синтетическая ошибка для проверки истории'}
            old_job={**recent_job,'id':'old-job','updated':older}
            pending_job={**recent_job,'id':'pending-job','state':'queued','created':seen.isoformat(),'updated':seen.isoformat()}
            old_id='e'*32
            pending_id='f'*32
            versions={'version':'1.2.1','state':'ready'}
            fixture_snapshot={**station['snapshot'],'agentVersion':'1.2.2'}
            fixtures['admin/agents']=[
                {**station,'jobs':[recent_job],'snapshot':fixture_snapshot,'serviceVersion':'1.2.2','updater':versions,'health':{'score':95,'coverage':100,'state':'good'}},
                {**station,'id':old_id,'name':'LAB-OLD','jobs':[old_job],'snapshot':{**fixture_snapshot,'machine':'LAB-OLD'},'serviceVersion':'1.2.2','updater':versions},
                {**station,'id':pending_id,'name':'LAB-ACTIVE','jobs':[pending_job,recent_job],'snapshot':{**fixture_snapshot,'machine':'LAB-ACTIVE'},'serviceVersion':'1.2.2','updater':versions},
            ]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(page.locator('.compact-fleet .fleet-tile')).to_have_count(3,timeout=9000)
            # data-seat-id is for movable cards only; data-pick-id identifies a
            # station in both compact rows and cards. Require every row to exist.
            recent_tile=page.locator('.compact-fleet .fleet-tile[data-pick-id="'+pcid+'"]')
            old_tile=page.locator('.compact-fleet .fleet-tile[data-pick-id="'+old_id+'"]')
            pending_tile=page.locator('.compact-fleet .fleet-tile[data-pick-id="'+pending_id+'"]')
            for fixture_tile in (recent_tile,old_tile,pending_tile):
                expect(fixture_tile).to_be_visible(timeout=9000)
            expect(recent_tile.locator('.seat-failed')).to_have_count(1,timeout=9000)
            assert page.evaluate('Date.now()')<expires_at
            expect(old_tile.locator('.seat-failed')).to_have_count(0)
            expect(pending_tile.locator('.seat-failed')).to_have_count(0)
            expect(recent_tile.locator('.fleet-version-cells')).to_contain_text('Agent / Service')
            expect(recent_tile.locator('.fleet-version-cells')).to_contain_text('1.2.2')
            expect(recent_tile.locator('.fleet-version-cells')).to_contain_text('1.2.1')
            expect(recent_tile.locator('.fleet-version-alert')).to_have_attribute('title',re.compile('Версия Updater отличается'))
            def assert_fleet_layout(width):
                # Using element geometry catches overlap/clipped labels that a
                # document scrollWidth assertion alone cannot detect.
                controls=page.locator('.page-header .header-actions > button:visible, .page-header .header-actions > .account-menu .menu-trigger:visible')
                boxes=controls.evaluate_all('nodes=>nodes.map(n=>{const r=n.getBoundingClientRect();return {x:r.x,y:r.y,w:r.width,h:r.height}})')
                assert len(boxes)==5, boxes
                for i,a in enumerate(boxes):
                    if width<=600:
                        assert a['w']>=43.5 and a['h']>=43.5, (width,a)
                    for b in boxes[i+1:]:
                        overlap_x=min(a['x']+a['w'],b['x']+b['w'])-max(a['x'],b['x'])
                        overlap_y=min(a['y']+a['h'],b['y']+b['h'])-max(a['y'],b['y'])
                        assert overlap_x<=1 or overlap_y<=1, ('header controls overlap',width,a,b)
                if width<=600:
                    expect(page.locator('.mode-toggle-label')).to_be_hidden()
                    expect(page.locator('.header-actions .design-button > span')).to_be_hidden()
                    expect(page.get_by_role('button',name='Простой режим',exact=True)).to_be_visible()
                for tile in (recent_tile,old_tile,pending_tile):
                    assert tile.evaluate('el=>el.scrollWidth <= el.clientWidth+2'), width
                    model=tile.locator('.fleet-identity .station-model').bounding_box()
                    label=tile.locator('.fleet-identity .fleet-tile-name strong').first.bounding_box()
                    assert model and label and model['x']+model['width']+2<=label['x'], ('station identity not side by side',width,model,label)
                    assert min(model['y']+model['height'],label['y']+label['height'])>max(model['y'],label['y']), ('station identity stacked',width,model,label)
                # Measure the actual warning glyph, its badge and version stack,
                # not just the parent card. The icon cannot drift at narrow widths.
                badge=recent_tile.locator('.fleet-version-alert')
                centers=badge.evaluate('''el=>{const a=el.getBoundingClientRect(),b=el.querySelector('svg').getBoundingClientRect(),c=el.previousElementSibling.getBoundingClientRect();return [Math.abs(a.x+a.width/2-b.x-b.width/2),Math.abs(a.y+a.height/2-b.y-b.height/2),Math.abs(a.y+a.height/2-c.y-c.height/2)]}''')
                assert max(centers)<=1.5, (width,centers)
                action=pending_tile.get_by_role('button',name='Отменить задание на LAB-ACTIVE',exact=True)
                assert action.evaluate('''el=>{const a=el.getBoundingClientRect(),b=el.querySelector('svg').getBoundingClientRect();return Math.abs(a.y+a.height/2-b.y-b.height/2)<=2}'''),width
                recent_tile.locator('.fleet-versions').screenshot(path=str(root/f'react-ux-version-icon-{width}.png'),animations='disabled')
                if width==1440:
                    header=page.locator('.fleet-column-labels > span').evaluate_all('nodes=>nodes.map(n=>n.getBoundingClientRect().left)')
                    assert len(header)==5
                    elements=['.fleet-identity','.fleet-connection','.fleet-versions','.fleet-health','.fleet-tile-bottom']
                    recent_main=recent_tile.locator('.fleet-tile-main').bounding_box()
                    for tile in (recent_tile,old_tile,pending_tile):
                        points=tile.evaluate('(el,selectors)=>selectors.map(s=>el.querySelector(s).getBoundingClientRect().left)',elements)
                        assert all(abs(a-b)<3 for a,b in zip(header,points)), ('fleet header/row misalignment',header,points)
                        main=tile.locator('.fleet-tile-main').bounding_box()
                        assert abs(main['width']-recent_main['width'])<2, ('active action changed row width',recent_main,main)
                    cancel_box=pending_tile.get_by_role('button',name='Отменить задание на LAB-ACTIVE',exact=True).bounding_box()
                    activity_box=pending_tile.locator('.fleet-tile-bottom').bounding_box()
                    assert cancel_box['x'] >= activity_box['x']+activity_box['width']-1, ('cancel overlaps activity',cancel_box,activity_box)
                    line_count=page.get_by_role('heading',name='Рабочие станции',exact=True).evaluate("(el)=>{const range=document.createRange();range.selectNodeContents(el);return new Set([...range.getClientRects()].filter(r=>r.width>0).map(r=>Math.round(r.top))).size}")
                    assert line_count==1, ('desktop title wraps unnecessarily',line_count)
            page.set_viewport_size({'width':1440,'height':850})
            assert_fleet_layout(1440)
            before_height=recent_tile.bounding_box()['height']
            assert before_height<120
            assert abs(pending_tile.bounding_box()['height']-before_height)<3, 'Action rail changed fixture row height'
            page.screenshot(path=str(root/'react-ux-fleet-recent-1440.png'))
            # Deliberately hold subsequent fleet reads: disappearance must be the
            # local deadline, not a fresh server snapshot or an API error.
            state['hold_fleet_reads']=True
            try:
                expect(recent_tile.locator('.seat-failed')).to_have_count(0,timeout=32000)
                assert page.evaluate('Date.now()')>=expires_at, 'Failure indicator expired before its real deadline'
                assert held_fleet, 'No fleet refresh was held; local expiry was not isolated'
                expect(recent_tile).to_be_visible()
                expect(old_tile).to_be_visible()
                expect(pending_tile).to_be_visible()
                assert abs(recent_tile.bounding_box()['height']-before_height)<2, 'Transient failure changed row height'
            finally:
                state.pop('hold_fleet_reads',None)
                for held in held_fleet:
                    held.fulfill(json=fixtures['admin/agents'])
                held_fleet.clear()
            expect(recent_tile.locator('.fleet-version-alert')).to_have_attribute('title',re.compile('Версия Updater отличается'))
            for width in (320,390,992,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'), width
                assert_fleet_layout(width)
                page.screenshot(path=str(root/f'react-ux-fleet-{width}.png'))
            recent_tile.locator('[data-pick-open]').click()
            page.get_by_role('tab',name='История команд',exact=True).click()
            expect(page.get_by_text('Синтетическая ошибка для проверки истории',exact=True)).to_be_visible()
            page.get_by_role('button',name='Закрыть',exact=True).click()
            fixtures['admin/agents']=[station]+[{**station,'id':f'{n:032x}','name':f'LAB-{n:02d}','online':False,'serviceOnline':True} for n in range(2,14)]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            pager=page.get_by_role('group',name='Страницы парка ПК')
            pager.get_by_text('1–12 из 13',exact=True).wait_for()
            page.get_by_role('button',name=re.compile('^Только Service')).click()
            expect(page.locator('.fleet-tools>h2')).to_have_text('12 из 13 ПК')
            assert page.locator('.fleet-tile[data-connection="service"]').count()==12
            assert page.locator('.compact-fleet .fleet-tile').first.bounding_box()['height']<120
            page.get_by_role('button',name='Карточки',exact=True).click()
            page.locator('.fleet-card-grid:not(.compact-fleet)').wait_for()
            # Cards in one row must share footer baselines; partial pages retain the same width.
            first_width=page.locator('.fleet-tile').first.bounding_box()['width']
            assert page.locator('.fleet-tile').evaluate_all("""nodes=>{const rows=new Map();for(const n of nodes){const top=Math.round(n.getBoundingClientRect().top);const y=n.querySelector('.fleet-tile-bottom').getBoundingClientRect().top;if(rows.has(top)&&Math.abs(rows.get(top)-y)>2)return false;rows.set(top,y);}return true;}""")
            reveal_fleet_filters()
            assert page.locator('.fleet-filters').evaluate("""el=>{const items=el.querySelectorAll('[role=combobox]');return items.length===4&&Array.from(items).every(n=>Math.abs(n.getBoundingClientRect().bottom-items[0].getBoundingClientRect().bottom)<2)}""")
            page.locator('.fleet-filter-fields').get_by_role('button',name='Готово').click()
            page.get_by_role('button',name=re.compile('^Все станции')).click()
            pager.get_by_text('1–12 из 13',exact=True).wait_for()
            relative_fleet_pager=lambda: pager.evaluate("e=>e.getBoundingClientRect().top-e.closest('.fleet-list').getBoundingClientRect().top")
            fleet_pager_top=relative_fleet_pager()
            pager.get_by_role('button',name='Следующая страница').click()
            page.get_by_role('button',name=re.compile('^LAB-13')).wait_for()
            assert abs(page.locator('.fleet-tile').first.bounding_box()['width']-first_width)<3, 'Single card stretched on final page'
            assert abs(relative_fleet_pager()-fleet_pager_top)<3, 'Fleet pagination jumped on partial page'
            fixtures['admin/agents']=[station]
            page.screenshot(path=str(root/'react-preview.png'),full_page=True)
            nav.get_by_role('link',name='Проблемы и логи',exact=True).click()
            page.get_by_role('tab',name='Операции',exact=True).click()
            page.get_by_text('Завершено',exact=True).last.wait_for()
            page.get_by_role('tab',name='Журнал событий').click()
            page.get_by_text('Fixture event',exact=True).wait_for()
            fixtures['admin/agents/'+pcid+'/events']=[
                dict(id='keyboard',at=now,source='agent',code='rgb-restore-keyboard-failed',jobId='keyboard-job',received=now),
                dict(id='mouse',at=now,source='agent',code='rgb-mouse-failed',jobId='rgb-job',received=now),
                dict(id='step',at=now,source='worker',code='worker-step-2',jobId='install-job',received=now)]
            page.get_by_role('combobox',name='Источник',exact=True).click()
            page.get_by_role('listbox').get_by_role('option',name=re.compile('^LAB-01')).click()
            expect(page.get_by_text('G HUB · не удалось изменить цвет мыши',exact=True)).to_be_visible()
            expect(page.get_by_text('rgb-job',exact=True)).to_be_visible()
            expect(page.get_by_text('Redragon · не удалось восстановить цвет клавиатуры',exact=True)).to_be_visible()
            expect(page.get_by_text('Шаг автоматизации №2',exact=True)).to_be_visible()
            assert page.get_by_role('heading',name='Централизованная диагностика').count()==0
            events=fixtures['admin/diagnostics/stations']
            events.append(dict(events[0],id='repeat',jobId='fixture-job'))
            page.get_by_role('tab',name='Журнал событий').press('ArrowRight')
            page.get_by_role('heading',name='Централизованная диагностика').wait_for()
            page.get_by_text('История · 2',exact=True).click()
            expect(page.locator('.issue-card')).to_have_count(1)
            expect(page.locator('.issue-card')).to_contain_text('fixture-job')
            page.get_by_text('error / heartbeat-registration-rejected',exact=True).wait_for()
            diagnostics=page.get_by_role('group',name='Источник диагностики')
            diagnostics.get_by_role('button',name='Сервер',exact=True).click()
            page.get_by_text('История · 1',exact=True).click()
            page.get_by_text('server / NAS_NETWORK_FAILED',exact=True).wait_for()
            diagnostics.get_by_role('button',name='Фоновые задачи').click()
            page.get_by_text('fleet-health',exact=True).wait_for()
            nav.get_by_role('link',name='Администрирование',exact=True).click()
            page.get_by_role('link',name='Хранилище',exact=True).click()
            page.get_by_role('heading',name='Файлы сервера').wait_for()
            page.get_by_role('navigation',name='Папки сервера').get_by_role('button',name='Развернуть Пакеты',exact=True).wait_for()
            assert not page.get_by_label('Пользователь SMB').count()
            assert not nas_requests, nas_requests
            page.get_by_role('button',name='Подключить NAS').click()
            page.get_by_role('button',name='Найти NAS',exact=True).click()
            page.get_by_text('Найден локальный IP: 192.168.9.252. TCP 445 доступен.').wait_for()
            page.get_by_role('button',name='Использовать серверный пароль').click()
            page.get_by_role('heading',name='Файлы NAS').wait_for()
            tree=page.get_by_role('navigation',name='Папки NAS')
            tree.get_by_role('button',name='Развернуть Пакеты',exact=True).click()
            tree.get_by_role('button',name='Открыть Пакеты/Steam',exact=True).wait_for()
            page.get_by_role('button',name='Копировать example.txt',exact=True).click()
            copy_dialog=page.get_by_role('dialog',name='Копировать')
            target=copy_dialog.get_by_role('navigation',name='Папка назначения')
            expect(target.get_by_role('button',name='Выбрать папку F5-DeviceOps')).to_be_disabled()
            target.get_by_role('button',name='Развернуть Пакеты',exact=True).click()
            target.get_by_role('button',name='Выбрать папку Пакеты/Steam',exact=True).click()
            copy_dialog.get_by_role('button',name='Копировать',exact=True).click()
            copy_dialog.wait_for(state='hidden')
            page.get_by_role('button',name='Переименовать example.txt',exact=True).click()
            page.get_by_label('Новое имя',exact=True).fill('renamed.txt')
            page.get_by_role('button',name='Переименовать',exact=True).click()
            page.get_by_role('button',name='Удалить renamed.txt',exact=True).wait_for()
            page.get_by_role('button',name='Корзина',exact=True).click()
            page.get_by_role('button',name='Восстановить deleted.txt',exact=True).click()
            page.get_by_text('Корзина пуста.',exact=True).wait_for()
            page.get_by_role('button',name='Предпросмотр renamed.txt',exact=True).click()
            page.get_by_text('<script>plain text</script>',exact=True).wait_for()
            assert page.locator('.nas-preview script').count()==0
            page.get_by_role('button',name='Закрыть предпросмотр').click()
            page.get_by_role('checkbox',name='Выбрать renamed.txt',exact=True).check()
            page.get_by_role('button',name='В корзину · 1',exact=True).click()
            page.get_by_role('button',name='Выполнить для выбранных',exact=True).click()
            page.get_by_text('Обработано: 1 из 1.',exact=False).wait_for()
            page.get_by_role('button',name='Перейти на диск сервера').click()
            page.get_by_role('heading',name='Файлы сервера').wait_for()
            assert not state['saved']
            assert nas_requests == ['admin/storage/defaults','admin/storage/discovery'], nas_requests
            page.get_by_role('button',name='Простой режим',exact=True).click()
            page.set_viewport_size({'width':1920,'height':1080})
            assert page.locator('.simple-shell .fleet-list').bounding_box()['width']>1800
            expect(page.locator('.simple-stats button')).to_have_count(5)
            quick_filters=page.locator('.simple-shell .toggle-filters')
            for size,height in ((1440,840),(1024,540),(390,840),(320,840),(320,540)):
                page.set_viewport_size({'width':size,'height':height})
                tabs=page.locator('.simple-shell .fleet-workspace-toolbar [role=tab]')
                expect(tabs).to_have_count(4)
                assert tabs.evaluate_all('rows=>rows.every(r=>r.getBoundingClientRect().left>=0 && r.getBoundingClientRect().right<=innerWidth)')
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
                quick_filters.click()
                panel=page.locator('#simple-filters')
                expect(panel).to_be_visible()
                # Wait until positioning is final. A moving popover can briefly miss its own trigger.
                panel.evaluate('el=>Promise.all(el.getAnimations().map(a=>a.finished))')
                assert quick_filters.evaluate('''b=>{
                    const r=b.getBoundingClientRect();
                    return b.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2));
                }'''),(size,height)
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')
                quick_filters.click()
                expect(page.locator('#simple-filters')).to_be_hidden()
            page.set_viewport_size({'width':1920,'height':1080})
            if page.evaluate('document.fullscreenEnabled'):
                page.get_by_role('button',name='На весь экран',exact=True).click()
                page.get_by_role('button',name='Выйти из полноэкранного режима').wait_for()
                assert page.evaluate('document.fullscreenElement===document.documentElement')
                page.get_by_role('button',name='Выйти из полноэкранного режима').click()
                page.get_by_role('button',name='На весь экран',exact=True).wait_for()
                assert page.evaluate('document.fullscreenElement===null')
            page.set_viewport_size({'width':1440,'height':850})
            page.get_by_role('tab',name='Команды',exact=True).click()
            expect(toast).to_be_visible()
            center.click()
            expect(report).to_have_count(0)
            expect(duration).to_have_value('5')
            expect(send_notice).to_be_disabled()
            notice_ui.get_by_role('button',name='К каталогу').click()
            grid=page.locator('.simple-shell .command-grid')
            assert grid.evaluate("e=>getComputedStyle(e).overflowY==='auto'&&e.scrollHeight>e.clientHeight")
            for width in (1440,390,320):
                page.set_viewport_size({'width':width,'height':850})
                command_bounds()
                page.wait_for_function("""()=>{
                    const grid=document.querySelector('.simple-shell .command-grid')
                    const active=grid.querySelector('[aria-pressed=true]').getBoundingClientRect()
                    const area=grid.getBoundingClientRect()
                    return active.top>=area.top-1 && active.bottom<=area.bottom+1
                }""",timeout=3000)
                grid.evaluate('e=>e.scrollTop=e.scrollHeight')
                assert grid.evaluate('e=>Math.abs(e.lastElementChild.getBoundingClientRect().bottom-e.getBoundingClientRect().bottom)<=2')
            page.set_viewport_size({'width':1440,'height':850})
            page.get_by_role('tab',name='Устройства',exact=True).click()
            page.get_by_role('combobox',name='Рабочая станция',exact=True).click()
            page.get_by_role('listbox').get_by_role('option',name=re.compile('^LAB-01')).click()
            page.get_by_role('button',name='Запросить инвентаризацию',exact=True).wait_for()
            before_devices=fixtures['admin/agents']
            fixtures['admin/agents']=[{**station,'peripheralLinks':links,'snapshot':{**station['snapshot'],'devices':previous_devices}}]
            page.reload()
            page.get_by_role('heading',name='Устройства станции',exact=True).wait_for()
            simple_devices=page.locator('.simple-devices')
            expect(simple_devices).to_contain_text('Gaming Keyboard')
            expect(simple_devices).not_to_contain_text('Logitech G403')
            expect(simple_devices).not_to_contain_text('Secondary HID Mouse')
            expect(simple_devices.locator('tbody tr')).to_have_count(2)
            fixtures['admin/agents']=before_devices
            assert page.get_by_role('navigation',name='Основные разделы').count()==0
            page.get_by_role('button',name='Запросить инвентаризацию',exact=True).click()
            assert page.locator('.command-selection strong').inner_text()=='Обновить инвентаризацию'
            page.get_by_role('button',name='Полная панель',exact=True).click()
            page.reload()
            page.get_by_role('button',name='Меню профиля').wait_for()
            page.evaluate("location.hash='operations'")
            page.get_by_text('Передача файла',exact=True).wait_for()
            page.get_by_text('После перезапуска сервера часть результатов неизвестна.',exact=False).wait_for()
            op_pager=page.get_by_role('group',name='Страницы операций')
            relative_op_pager=lambda: op_pager.evaluate("e=>e.getBoundingClientRect().top-e.closest('.operation-history').getBoundingClientRect().top")
            op_pager_top=relative_op_pager()
            with page.expect_request(lambda r:'/admin/operations/history?' in r.url and 'offset=50' in r.url):
                op_pager.get_by_role('button',name='Следующая страница').click()
            expect(page.locator('.operation-history tbody tr')).to_have_count(1)
            expect(page.locator('.operation-history tbody tr')).to_contain_text('Завершено')
            assert abs(relative_op_pager()-op_pager_top)<3, 'Operation pagination jumped on partial page'
            with page.expect_request(lambda r:'/admin/operations/history?' in r.url and 'offset=0' in r.url and 'status=unknown' in r.url):
                page.get_by_role('button',name=re.compile('^Исход неизвестен')).click()
            with page.expect_request(lambda r:'/admin/operations/history?' in r.url and 'query=NAS' in r.url):
                page.get_by_role('searchbox',name='Поиск операций').fill('NAS')
            page.get_by_role('button',name='Сбросить',exact=True).click()
            page.set_viewport_size({'width':390,'height':845})
            page.get_by_text('Передача файла',exact=True).wait_for()
            assert page.evaluate('document.documentElement.scrollWidth <= window.innerWidth')
            page.set_viewport_size({'width':1440,'height':850})
            fixtures['admin/agents']=[station,offline]
            page.evaluate("location.hash='incidents'")
            expect(nav.locator('a[href="#hardware"]')).to_have_attribute('aria-current','page')
            expect(page.get_by_role('tab',name='Инциденты',exact=True)).to_have_attribute('aria-selected','true')
            page.get_by_text('shutdown.exe',exact=False).wait_for()
            page.get_by_text('BugCheck: 0x00000116',exact=True).wait_for()
            page.get_by_text('Код PnP: 10',exact=True).wait_for()
            page.get_by_text('Правый аудиоканал · Сигнал не слышен или звучит неверно',exact=True).wait_for()
            page.get_by_text('fixture',exact=True).wait_for()
            page.get_by_text('Код причины 0x50001',exact=True).wait_for()
            page.get_by_text('fixture.exe · PID 4212',exact=True).wait_for()
            page.get_by_text('PID события · 3504',exact=True).wait_for()
            page.get_by_text('Неполные данные по 1 из 1 ПК',exact=False).wait_for()
            with page.expect_download() as downloaded:
                page.get_by_role('button',name='Сводка страницы').click()
            raw=downloaded.value.path().read_text(encoding='utf-8')
            report=json.loads(raw)
            assert report['rows'][0]['reason']=='0x50001' and report['rows'][1]['linkedToJob']
            assert all(value not in raw for value in ('LAB-01',pcid,'fixture','b'*32,'jobId','actor'))
            with page.expect_request(lambda r:'/admin/incidents?' in r.url and 'process=wmiprvse.exe' in r.url):
                page.get_by_role('button',name='Запросы WMI',exact=True).click()
            page.get_by_role('button',name='Процесс и код').click()
            reason=page.get_by_label('Код причины User32')
            reason.fill('4294967296')
            reason.press('Enter')
            page.get_by_text('Введите код от 0',exact=False).wait_for()
            reason.fill('0x50001')
            with page.expect_request(lambda r:'/admin/incidents?' in r.url and 'reasonCode=327681' in r.url):
                reason.press('Enter')
            page.get_by_role('button',name='Сбросить фильтры событий').click()
            page.get_by_role('combobox',name='Рабочая станция').click()
            with page.expect_request(lambda r:'/admin/incidents?' in r.url and 'id='+offline['id'] in r.url):
                page.get_by_role('option',name=re.compile('^LAB-03')).click()
            expect(page).to_have_url(re.compile('#incidents\\?pc='+offline['id']+'$'))
            page.reload()
            expect(page.get_by_role('combobox',name='Рабочая станция')).to_contain_text('LAB-03')
            for width in (390,320):
                page.set_viewport_size({'width':width,'height':845})
                page.get_by_text('Код причины 0x50001',exact=True).wait_for()
                page.get_by_text('fixture.exe · PID 4212',exact=True).wait_for()
                page.get_by_text('PID события · 3504',exact=True).wait_for()
                assert page.evaluate('document.documentElement.scrollWidth <= window.innerWidth')
            page.set_viewport_size({'width':1440,'height':850})
            fixtures['admin/agents']=[station]
            expect(nav.get_by_role('link',name='Клубные системы')).to_have_count(0)
            peer={**station,'id':'d'*32,'name':'LAB-02'}
            reference_hardware=fixtures['admin/agents/'+pcid+'/hardware']
            fixtures['admin/agents']=[station,peer]
            for machine,ram in [(station,32),(peer,16)]:
                fixtures['admin/agents/'+machine['id']+'/hardware']={'latest':{'at':now,'sample':{'ramTotal':ram*1024**3,'cpu':'i7-14700KF','gpus':[{'name':'NVIDIA GeForce RTX '+('4070 Ti SUPER' if ram==32 else '5080'),'totalMiB':16376 if ram==32 else 16303}]}},'history':[]}
            fixtures['admin/analytics']['games']=[{'name':'Fixture game'}]
            fixtures['admin/analytics/performance']={'minimumSamples':5,'stations':[{'id':pcid,'fps':120,'low1Fps':85,'samples':20},{'id':peer['id'],'fps':100,'low1Fps':80,'samples':20}]}
            nav.get_by_role('link',name='Проблемы и логи',exact=True).click()
            page.get_by_role('heading',name='ПК на обслуживание',exact=True).wait_for()
            expect(page.locator('.live-load .load-row')).to_have_count(1)
            expect(page.locator('.live-load .load-row')).to_contain_text('3 замера подряд')
            page.locator('.load-summary button').nth(1).click()
            expect(page.locator('.live-load .load-row')).to_have_count(2)
            nav.get_by_role('link',name='Инвентаризация',exact=True).click()
            page.get_by_role('button',name='FIXTURE-RAM',exact=False).click()
            page.get_by_role('heading',name='Где установлена эта модель').wait_for()
            page.get_by_role('button',name='К комплектующим').click()
            page.get_by_role('button',name='Сравнить ПК').click()
            page.get_by_role('combobox',name='Первый ПК').wait_for()
            page.get_by_role('combobox',name='Второй ПК').wait_for()
            page.get_by_text('LAB-01 быстрее в этой игре на 20 %',exact=False).wait_for()
            page.get_by_text('больше оперативной памяти',exact=False).wait_for()
            expect(page.locator('.monitor-vs td[data-lead=true]').filter(has_text='5080')).to_contain_text('Мощнее по классу')
            expect(page.locator('.monitor-vs tr').filter(has_text='Видеопамять').locator('[data-lead=true]')).to_have_count(0)
            page.get_by_role('button',name='Только различия').click()
            expect(page.locator('.monitor-vs')).not_to_contain_text('i7-14700KF')
            expect(page.locator('.monitor-vs')).to_contain_text('4070 Ti SUPER')
            page.get_by_role('button',name='Назад',exact=True).click()
            connected={'at':now,'devices':[{'kind':k,'since':now,'connected':True} for k in ('mouse','keyboard','monitor','headset')]}
            release=page.locator('html').get_attribute('data-release')
            keyboard_pc={**station,'online':True,'serviceOnline':True,'remoteCommands':True,'appsStatus':'ready',
                         'policyRgbReady':True,'peripheralLinks':connected,'serviceVersion':release,
                         'snapshot':{**station['snapshot'],'agentVersion':release},'jobs':[]}
            fixtures['admin/agents']=[keyboard_pc]
            fixtures['admin/agents/'+pcid+'/hardware']=reference_hardware
            fixtures['admin/analytics']['games']=[]
            nav.get_by_role('link',name='Проблемы и логи',exact=True).click()
            page.locator('button.monitor-name').filter(has_text='LAB-01').click()
            page.get_by_role('heading',name='Что проверить').wait_for()
            page.get_by_role('button',name='Оборудование и графики',exact=True).click()
            page.get_by_role('button',name='Периферия',exact=True).click()
            live_links=page.get_by_role('region',name='Подключение устройств')
            expect(live_links.locator('.link-status[data-state="online"]')).to_have_count(4)
            expect(live_links.locator('.link-status').filter(has_text='Наушники')).to_contain_text('Подключено')
            expect(live_links).to_contain_text('Слышимость проверяется отдельно')
            # Only the actual USB model can expose the unsigned package. No physical device is used.
            presence_path='admin/agents/'+pcid+'/peripheral-presence'
            presence=fixtures[presence_path]
            keyboard=page.locator('.hw-keyboard')
            install=keyboard.get_by_role('region',name='Установка Redragon 2.0')
            consent=install.get_by_role('checkbox')
            start_install=install.get_by_role('button',name='Установить Redragon 2.0')
            expect(keyboard.get_by_role('button',name='Проверить клавиатуру')).to_be_enabled()
            expect(keyboard.get_by_role('button',name='Загрузить в кэш')).to_be_enabled()
            expect(install).to_have_count(0)
            def observe_keyboard(model,instance):
                fixtures[presence_path]={**presence,'at':datetime.now(timezone.utc).isoformat(),'devices':[
                    *presence['devices'],dict(kind='keyboard',name=model,instance=instance*64,errorCode=0)]}
                page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            observe_keyboard('Gaming Keyboard','b')
            expect(page.locator('.hw-presence')).to_contain_text('Gaming Keyboard')
            expect(install).to_have_count(0)
            # Automatic inventory uses exact observations. A typed label must never grant a driver or lighting action.
            pending=page.get_by_role('region',name='Незарегистрированные устройства')
            expect(pending).to_contain_text('Gaming Keyboard')
            original_passports=fixtures['admin/peripheral-assets']
            auto_id='F5-K-000001CCDD'
            auto=dict(tag=auto_id,kind='keyboard',stationId=pcid,model='Gaming Keyboard',revision=1,automatic=True,
                      identity='local',instance='b'*64,updatedAt=now,history=[dict(at=now,fromStation=None,toStation=pcid)],
                      possibleAt=now,possibleFromStation='LAB-Old',nominalPerSwitch=None,nominalSource=None,
                      hints=[dict(at=now,fromStation='LAB-Old',toStation=pcid,basis='possible')])
            departed=dict(tag='F5-D-00EEF',kind='monitor',stationId='LAB-New',model='Screen fixture',revision=2,
                          automatic=True,identity='serial',instance='d'*64,updatedAt=now,
                          history=[dict(at=now,fromStation=pcid,toStation='LAB-New',basis='serial')],
                          hints=[dict(at=now,fromStation=pcid,toStation='LAB-Pending',basis='seen')])
            fixtures['admin/peripheral-assets']=[*original_passports,auto,departed]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            journal=page.get_by_role('region',name='Журнал перемещений')
            expect(journal).to_contain_text('Возможный перенос')
            expect(journal).to_contain_text('LAB-Old')
            expect(journal.get_by_role('combobox',name='Устройство')).to_have_count(0)
            expect(journal).not_to_contain_text('Регистрация')
            journal.get_by_role('button',name='Фильтры журнала').click()
            journal.get_by_role('combobox',name='Событие').select_option('')
            expect(journal).to_contain_text('Регистрация')
            journal.get_by_role('combobox',name='Устройство').select_option('monitor')
            journal.get_by_role('combobox',name='Событие').select_option('Замечено на ПК')
            expect(journal).to_contain_text('LAB-Pending')
            journal.locator('summary').filter(has_text='Замечено на ПК').first.click()
            expect(journal.locator('details[open]')).to_contain_text('Отключение на прежнем ПК не подтверждено')
            journal.get_by_role('combobox',name='Событие').select_option('Перенос')
            expect(journal).not_to_contain_text('LAB-Pending')
            event=journal.get_by_role('row').filter(has_text='Screen fixture').filter(has_text='LAB-New')
            expect(event).to_contain_text('LAB-01')
            expect(event).to_contain_text('LAB-New')
            event.locator('summary').click()
            expect(event.locator('details[open]')).to_contain_text('По серийному номеру')
            expect(journal).not_to_contain_text('LAB-Old')
            journal.get_by_label('Поиск в журнале').fill('Отсутствует')
            expect(event).to_have_count(0)
            journal.get_by_label('Поиск в журнале').clear()
            page.get_by_label('Показать перемещения').select_option('all')
            expect(event).to_be_visible()
            page.get_by_label('Показать перемещения').select_option('pc')
            label_posts=[]
            alias='Redragon Ucal Pro · K673RGB-PRO'
            def edit_caption(route):
                payload=route.request.post_data_json
                assert payload==dict(tag=auto_id,revision=1,stationId=pcid,kind='keyboard',instance='b'*64,
                    observedAt=fixtures[presence_path]['at'],model=alias,nominalPerSwitch=None,nominalSource=None,
                    editLabel=True,confirmed=True)
                label_posts.append(payload)
                auto.update(revision=2,model=alias,automatic=False)
                route.fulfill(json=auto)
            label_url='**/admin/peripheral-assets/assign'
            page.route(label_url,edit_caption)
            page.evaluate('window.reviewAction=true')
            page.get_by_role('button',name='Название в клубе · '+auto_id).click()
            editor=page.get_by_role('form',name='Название '+auto_id)
            editor.get_by_role('textbox').fill(alias)
            editor.get_by_role('button',name='Сохранить',exact=True).click()
            expect(keyboard).to_contain_text(alias)
            expect(page.locator('.hw-presence')).to_contain_text('Gaming Keyboard')
            expect(page.locator('.hw-presence')).to_contain_text('Название в клубе · '+alias)
            expect(install).to_have_count(0)
            expect(keyboard.get_by_role('button',name='Применить',exact=True)).to_be_disabled()
            expect(approval).to_have_count(0)
            assert len(label_posts)==1
            page.evaluate('window.reviewAction=false')
            page.unroute(label_url,edit_caption)
            fixtures['admin/peripheral-assets']=original_passports
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(keyboard).not_to_contain_text(alias)
            # Shared VID/PID must not become a confirmed model or unlock UCAL controls.
            observed=page.locator('.hw-presence')
            elf=observed.get_by_text('Возможная модель · Redragon Elf K649',exact=True)
            before_elf=len(commands)
            for suffix in ('', ' · REV 0105'):
                observe_keyboard('Gaming Keyboard · USB 258A:0049'+suffix,'b')
                expect(elf).to_be_visible()
                expect(observed).to_contain_text('модель не определена')
                expect(observed).to_contain_text('Сверьте модель по наклейке')
                expect(observed.get_by_role('link',name='ПО для Elf · K649-RGB 1.6.6')).to_have_attribute('href','https://redragon.ru/product/elf')
                expect(install).to_have_count(0)
                expect(keyboard.get_by_role('button',name='Применить',exact=True)).to_be_disabled()
            observe_keyboard('Gaming Keyboard · USB 258A:00490','b')
            expect(observed).to_contain_text('258A:00490')
            expect(elf).to_have_count(0)
            assert len(commands)==before_elf
            observe_keyboard('Redragon Ucal Pro · K673RGB-PRO','b')
            expect(install).to_contain_text('Без цифровой подписи')
            persist=keyboard.get_by_role('checkbox',name='Сохранять цвет в F5',exact=True)
            expect(persist).to_be_checked()
            persist.uncheck()
            expect(keyboard).to_contain_text('Временный режим')
            expect(consent).not_to_be_checked()
            expect(start_install).to_be_disabled()
            consent.check()
            expect(start_install).to_be_enabled()
            observe_keyboard('Redragon Ucal Pro · K673RGB-PRO-MAX','c')
            expect(install).to_contain_text('K673RGB-PRO-MAX')
            expect(persist).to_be_checked()
            expect(keyboard).to_contain_text('после следующего входа')
            expect(consent).not_to_be_checked()
            for old in ({'serviceVersion':'1.1.36'},{'snapshot':{**keyboard_pc['snapshot'],'agentVersion':'1.1.37'}}):
                fixtures['admin/agents']=[{**keyboard_pc,**old}]
                page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                expect(consent).to_be_disabled()
                if 'snapshot' in old:
                    expect(persist).to_have_count(0)
                    expect(keyboard.get_by_role('button',name='Применить',exact=True)).to_be_disabled()
                fixtures['admin/agents']=[keyboard_pc]
                page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
                expect(consent).to_be_enabled()
                expect(persist).to_be_checked()
            assert len(commands)==before_elf
            before_install=len(commands)
            page.evaluate('window.reviewAction=true')
            consent.check()
            start_install.click()
            expect(approval).to_contain_text('K673RGB-PRO-MAX')
            approval.get_by_role('button',name='Отмена',exact=True).click()
            expect(consent).not_to_be_checked()
            assert len(commands)==before_install
            consent.check()
            with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                review_action(start_install.click,'LAB-01','K673RGB-PRO-MAX','без цифровой подписи','SHA-256')
            expect(install).to_contain_text('Тестовый результат проверки Redragon 2.0')
            expect(consent).not_to_be_checked()
            expect(start_install).to_be_disabled()
            assert len(commands)==before_install+1
            expect(persist).to_be_checked()
            keyboard.get_by_role('textbox',name='HEX подсветки клавиатуры').fill('#123abc')
            assert len(commands)==before_install+1
            state['reject_keyboard_color']=True
            keyboard.get_by_role('button',name='Применить',exact=True).click()
            expect(keyboard).to_contain_text('Задание не принято · ПК занят')
            expect(persist).to_be_checked()
            assert len(commands)==before_install+2 and commands[-1]['kind']=='rgb-keyboard-persist'
            for kind in ('rgb-keyboard-persist','rgb-keyboard','rgb-keyboard-restore'):
                if kind=='rgb-keyboard':
                    persist.uncheck()
                    expect(keyboard).to_contain_text('При следующем входе F5 вернёт ранее сохранённый цвет, если он задан.')
                if kind=='rgb-keyboard-restore':
                    persist.check()
                label='Вернуть эффект' if kind=='rgb-keyboard-restore' else 'Применить'
                with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                    keyboard.get_by_role('button',name=label,exact=True).click()
                assert commands[-1]['kind']==kind
                expect(keyboard.get_by_text('Тестовый результат '+kind,exact=True)).to_be_visible()
            expect(persist).to_be_checked()
            fixtures[presence_path]={**presence,'at':datetime.now(timezone.utc).isoformat()}
            fixtures['admin/agents']=[station]
            mouse_passport=page.locator('.hw-passports').get_by_role('row').filter(has_text='F5-M-001').filter(has_text='Test mouse').first
            expect(mouse_passport.get_by_role('img', name='Мышь')).to_be_visible()
            mouse_passport.get_by_role('button',name='Открыть паспорт · Test mouse · F5-M-001',exact=True).click()
            page.get_by_text('ЛКМ · поколение 1',exact=True).wait_for()
            page.get_by_text('60.0% от указанного номинала',exact=False).wait_for()
            page.get_by_text('История обслуживания (1)',exact=True).wait_for()
            page.get_by_text('Мышь · PnP fixture mouse',exact=True).wait_for()
            page.get_by_text('Mute включён · 40%',exact=True).wait_for()
            expect(page.get_by_role('switch',name='Мониторинг Mute')).to_be_checked()
            page.get_by_role('button',name='Проверки за сутки',exact=True).click()
            queue=page.locator('section').filter(has=page.get_by_role('heading',name='Проверка устройств за 24 часа'))
            queue.get_by_text('Проверьте F2',exact=True).wait_for()
            queue.get_by_role('button',name='Снять предупреждение').click()
            queue.get_by_text('Предупреждений за сутки нет.').wait_for()
            queue.get_by_text('Наблюдения и настройки по ПК').click()
            expect(queue.get_by_label('Станция наблюдения')).to_have_count(0)
            with page.expect_response(lambda r:r.url.endswith('/device-use') and r.request.method=='POST'):
                queue.get_by_label('Считать использование в играх на этой станции',exact=True).click()
            expect(queue.get_by_label('Считать использование в играх на этой станции',exact=True)).to_be_checked()
            assert fixtures['admin/device-care'][0]['enabled']
            transition_box=queue.get_by_label('Частые наблюдения переходов кнопок (отдельное разрешение)')
            review_action(transition_box.click,'Включить частые выборочные замеры','гости уведомлены')
            expect(transition_box).to_be_checked()
            expect(queue.get_by_text('Проверьте повторяющиеся переходы')).to_be_visible()
            expect(queue.get_by_text('60 ↓ / 59 ↑ · 9 повт. / 3 срыв.',exact=True)).to_be_visible()
            expect(queue.get_by_text('Только локально',exact=True)).to_be_visible()
            for width in (320,390,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'), width
                assert queue.evaluate('el=>el.scrollWidth <= el.clientWidth+2'), width
                queue.screenshot(path=str(root/f'react-ux-peripheral-{width}.png'))
            page.set_viewport_size({'width':1440,'height':850})
            review_action(lambda:queue.get_by_role('button',name='Проверено, исправно').click(),'Вы лично проверили','не обнаружили неисправности')
            expect(queue.get_by_text('Оператор проверил, замечаний не выявил')).to_be_visible()
            expect(queue.get_by_text('Предупреждений за сутки нет.',exact=False)).to_be_visible()
            # Visit all authenticated routes without requiring real hardware.
            page.keyboard.press('Control+k')
            switcher.get_by_role('searchbox').fill('правила сайтов')
            switcher.get_by_role('link').first.click()
            expect(nav.locator('a[href="#stations"]')).not_to_have_attribute('aria-current','page')
            expect(nav.locator('a[href="#club"]')).to_have_attribute('aria-current','page')
            expect(page.get_by_role('button',name='Правила сайтов',exact=True)).to_have_attribute('aria-expanded','true')
            page.get_by_role('button',name='Режим браузеров',exact=True).click()
            page.locator('.browser-modes').wait_for()
            page.get_by_role('button',name='Правила сайтов',exact=True).click()
            page.get_by_role('button',name='Новая категория').wait_for()
            page.get_by_text('Загрузка не удалась. Сохранена предыдущая версия.',exact=True).wait_for()
            settings=page.locator('.browser-settings')
            def check_browser_width():
                for width in (320,390,768,1024,1440):
                    page.set_viewport_size({'width':width,'height':850})
                    assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'), width
                    assert settings.evaluate('el=>el.scrollWidth <= el.clientWidth+2'), width
            check_browser_width()
            page.get_by_text('Посмотреть домены из GitHub',exact=True).click()
            page.get_by_label('Найти в списке доменов').fill('two')
            expect(page.locator('.website-domain-list span')).to_have_text(['two.test'])
            page.locator('article').filter(has_text='manual.test').get_by_role('button',name='Изменить',exact=True).click()
            checkbox=page.get_by_role('checkbox',name='Добавлять актуальные домены из GitHub')
            expect(checkbox).to_be_checked()
            checkbox.uncheck()
            page.get_by_role('button',name='Проверка правил',exact=True).click()
            page.get_by_role('button',name='Правила сайтов',exact=True).click()
            expect(checkbox).not_to_be_checked()
            expect(page.locator('form.settings-form textarea')).to_have_value('manual.test')
            page.locator('form.settings-form').get_by_role('button',name='Отмена',exact=True).click()
            page.get_by_role('button',name='Читы в загрузках',exact=True).click()
            panel=page.locator('.download-policy')
            panel.get_by_text('Ошибка обновления. Сохранена предыдущая версия.').wait_for()
            panel.get_by_role('button',name='Обновить из GitHub').click()
            panel.get_by_text('Списки GitHub обновлены.').wait_for()
            check_browser_width()
            panel.get_by_label('Название чита').fill('ClubTest')
            panel.get_by_role('button',name='Добавить').click()
            panel.get_by_role('button',name='Изменить ClubTest').click()
            panel.get_by_label('Название чита').fill('ClubTest2')
            panel.get_by_role('button',name='Сохранить').click()
            panel.get_by_text('ClubTest2',exact=True).wait_for()
            panel.get_by_role('switch').click()
            expect(panel.get_by_role('switch')).not_to_be_checked()
            assert fixtures['admin/download-rules']['manual']==[{'game':'cs2','name':'ClubTest2'}]
            panel.get_by_role('button',name='Удалить ClubTest2').click()
            panel.get_by_text('Название удалено.').wait_for()
            assert fixtures['admin/download-rules']['manual']==[]
            page.get_by_role('button',name='Проверка правил',exact=True).click()
            page.get_by_text('Обнаружена внешняя политика браузера. F5 не перезаписывает её. · Chrome',exact=True).wait_for()
            matcher=page.get_by_role('combobox',name='Компьютер',exact=True)
            matcher.click()
            page.get_by_role('option',name=re.compile('^LAB-01')).click()
            expect(matcher).to_contain_text('LAB-01')
            page.get_by_label('Домен или URL',exact=True).fill('https://www.example.org/page')
            page.get_by_text('Совпадение: example.org. Применение ещё не подтверждено.',exact=True).wait_for()
            page.get_by_label('Домен или URL',exact=True).fill('notexample.org')
            page.get_by_text('Нет совпадения с назначенными правилами F5.',exact=True).wait_for()
            nav.get_by_role('link',name='Гости',exact=True).click()
            page.get_by_role('tab',name='Игровые комнаты',exact=True).click()
            expect(page.get_by_role('region',name='Каталог игровых комнат')).to_be_visible()
            # LAN activation remains club-wide. The language can be tried at one station without starting the game.
            original_menu_fleet=fixtures['admin/agents']
            report=dict(version='0.25.1-F5-ru.1',status='written',language='en',at=now)
            release=re.search(r"releaseVersion = '([^']+)'",(root/'src/config/release.ts').read_text()).group(1)
            menu_pc={**station,'online':True,'club':'Fixture','snapshot':{**station['snapshot'],'agentVersion':release,'viceLinkMenu':report}}
            fixtures['admin/agents']=[menu_pc,{**menu_pc,'id':'b'*32,'name':'LAB-02','online':False,
                'snapshot':{**menu_pc['snapshot'],'agentVersion':'1.4.0'}},{**menu_pc,'id':'c'*32,'name':'FOREIGN','club':'Other'}]
            page.get_by_role('button',name='Настройки мультиплеера',exact=True).click()
            vice=page.get_by_role('switch',name='Мультиплеер GTA · Vice Link',exact=True)
            expect(vice).not_to_be_checked()
            menu=page.get_by_role('combobox',name='Язык меню в клубе',exact=True)
            expect(menu).to_have_value('keep')
            expect(menu.locator('option[value=ru]')).to_have_count(0)
            pc_menu=page.get_by_role('region',name='Язык Vice Link на одном ПК')
            seat=pc_menu.get_by_role('combobox',name='Язык на одном ПК',exact=True)
            expect(seat.locator('option')).to_have_count(3)
            expect(pc_menu.get_by_role('combobox')).to_have_count(1)
            assert menu.bounding_box()['y'] < seat.bounding_box()['y']
            expect(page.locator('.gta-global-settings').get_by_role('switch')).to_have_count(1)
            expect(seat).not_to_contain_text('FOREIGN')
            seat.select_option(pcid)
            override=pc_menu.get_by_role('combobox',name='Язык на LAB-01',exact=True)
            expect(override).to_have_value('inherit')
            expect(override.locator('option[value=ru]')).to_have_count(0)
            expect(pc_menu).to_contain_text('Агент подтвердил · English')
            review_action(lambda: override.select_option('ar'),'только для LAB-01','العربية','Остальные ПК не изменятся')
            expect(override).to_have_value('ar')
            expect(pc_menu).to_contain_text('Сохранено для следующего запуска')
            expect(pc_menu.locator('.gta-menu-report')).to_have_attribute('data-verified','previous')
            page.screenshot(path=str(root/'react-ux-gta-multiplayer-station.png'),animations='disabled')
            expect(pc_menu).to_contain_text('Агент подтвердил · English')
            expect(menu).to_have_value('keep')
            state['menu_conflict']=True
            review_action(lambda: override.select_option('keep'),'только для LAB-01')
            expect(pc_menu).to_contain_text('Язык ПК или клуба уже изменился')
            expect(override).to_have_value('ar')
            state['menu_conflict']=False
            review_action(lambda: override.select_option('inherit'),'Вернуть настройку клуба','LAB-01')
            expect(override).to_have_value('inherit')
            state['old_menu_api']=True
            seat.select_option('b'*32)
            expect(pc_menu).to_contain_text('Обновите сервер')
            expect(pc_menu.get_by_role('combobox')).to_have_count(1)
            state['old_menu_api']=False
            seat.select_option('')
            seat.select_option('b'*32)
            offline_menu=pc_menu.get_by_role('combobox',name='Язык на LAB-02',exact=True)
            expect(offline_menu).to_have_value('inherit')
            expect(pc_menu).to_contain_text('проверьте обновление F5')
            expect(pc_menu).not_to_contain_text('Агент подтвердил')
            review_action(lambda: offline_menu.select_option('en'),'LAB-02','English')
            expect(offline_menu).to_have_value('en')
            assert vice_station_writes==[(pcid,'ar'),(pcid,'inherit'),('b'*32,'en')]
            expect(vice).not_to_be_checked()
            review_action(lambda: menu.select_option('ar'),'العربية','следующего запуска мультиплеера')
            expect(menu).to_have_value('ar')
            expect(vice).not_to_be_checked()
            previous_gta_changes=len(gta_changes)
            page.evaluate('window.reviewAction=true')
            vice.click()
            expect(approval).to_contain_text('для всего клуба')
            approval.get_by_role('button',name='Отмена').click()
            expect(approval).to_have_count(0)
            page.evaluate('window.reviewAction=false')
            assert len(gta_changes)==previous_gta_changes
            review_action(vice.click,'Vice Link 0.25.1','SHA-256','паролем')
            expect(vice).to_be_checked()
            seat.select_option('')
            expect(pc_menu.get_by_role('combobox')).to_have_count(1)
            for width in (1440,390,320):
                page.set_viewport_size({'width':width,'height':845})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                page.screenshot(path=str(root/f'react-ux-gta-multiplayer-{width}.png'),full_page=True,animations='disabled')
            page.set_viewport_size({'width':1440,'height':850})
            review_action(vice.click,'для всего клуба','Все комнаты GTA 6 в каталоге будут закрыты','не завершает')
            expect(vice).not_to_be_checked()
            assert gta_changes[-2:]==['admin/gta6/lan','admin/gta6/lan']
            expect(menu).to_have_value('ar')
            fixtures['admin/gta6']['viceLinkRussian']=True
            page.get_by_role('button',name='Каталог комнат',exact=True).click()
            page.get_by_role('button',name='Настройки мультиплеера',exact=True).click()
            expect(menu.locator('option[value=ru]')).to_have_count(1)
            review_action(lambda: menu.select_option('ru'),'Русский','следующего запуска мультиплеера')
            expect(menu).to_have_value('ru')
            report.update(status='unsupported',version='0.25.1',language=None)
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            seat.select_option(pcid)
            expect(override).to_have_value('inherit')
            expect(override.locator('option[value=ru]')).to_have_count(1)
            expect(pc_menu).to_contain_text('Модуль не поддерживает русский язык')
            report.update(status='error')
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(pc_menu).to_contain_text('Запись не подтверждена')
            menu_pc['snapshot']['viceLinkMenu']=None
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(pc_menu).to_contain_text('Отчёта пока нет')
            fixtures['admin/agents']=original_menu_fleet
            state['deny_gta_settings']=True
            page.get_by_role('button',name='Каталог комнат',exact=True).click()
            page.get_by_role('button',name='Настройки мультиплеера',exact=True).click()
            expect(page.get_by_text('Настройка недоступна. Требуется доступ владельца клуба.')).to_be_visible()
            expect(vice).to_have_count(0)
            expect(menu).to_have_count(0)
            state['deny_gta_settings']=False
            # Ordinary launch uses explicit recipients, readiness and actual software evidence.
            original_mass_fleet=fixtures['admin/agents']
            current_mass_time=datetime.now(timezone.utc).isoformat()
            ready_pc={**station,'club':'Fixture','online':True,'serviceOnline':True,'desktopAppsReady':True,'appsStatus':'ready','serviceVersion':'1.4.10','serviceLastSeen':current_mass_time,'jobs':[],'snapshot':{**station['snapshot'],'agentVersion':'1.4.10','elevated':False}}
            fixtures['admin/agents']=[ready_pc,{**ready_pc,'id':'b'*32,'name':'LAB-02','jobs':[]},{**ready_pc,'id':'c'*32,'name':'LAB-03','jobs':[]},{**ready_pc,'id':'d'*32,'name':'FOREIGN','club':'Foreign','jobs':[]}]
            original_mass_software=fixtures['admin/agents/'+pcid+'/software']
            good_software={'sample':{'at':current_mass_time,'games':[{'name':'VODKA','launcher':'Локальная папка (кандидат)','drive':'D:'},{'name':'Grand Theft Auto VI (VODKA)','launcher':'VODKA','drive':'D:'}]}}
            fixtures['admin/agents/'+pcid+'/software']=good_software
            fixtures['admin/agents/'+'b'*32+'/software']=good_software
            fixtures['admin/agents/'+'c'*32+'/software']={'sample':{'at':current_mass_time,'games':[]}}
            state['mass_gta_fixture']=True
            page.get_by_role('button',name='Запуск игр',exact=True).click()
            launch_panel=page.locator('.gta-global-launch')
            expect(launch_panel.get_by_role('button',name='Группа или диапазон')).to_be_visible()
            launch_panel.locator('.compact-station-picker>summary').click()
            for name in ['LAB-01','LAB-02','LAB-03']:
                launch_panel.get_by_role('checkbox',name=re.compile(name)).check()
            expect(launch_panel.get_by_role('checkbox',name=re.compile('FOREIGN'))).to_have_count(0)
            launch_action=launch_panel.get_by_role('button',name='Проверить и запустить GTA 6',exact=True)
            before_mass=len(commands)
            page.evaluate('window.reviewAction=true')
            launch_action.click()
            expect(approval).to_contain_text('2 ПК')
            expect(approval).to_contain_text('Пропущено 1: LAB-03')
            approval.get_by_role('button',name='Отмена').click()
            expect(approval).to_have_count(0)
            page.evaluate('window.reviewAction=false')
            assert len(commands)==before_mass
            review_action(launch_action.click,'2 ПК','LAB-01','LAB-02','Пропущено 1: LAB-03')
            expect(launch_panel.get_by_text('Задание принято',exact=True)).to_be_visible()
            expect(launch_panel.get_by_text('ПК занят',exact=True)).to_be_visible()
            expect(launch_panel.get_by_text('Проверка не пройдена',exact=True)).to_be_visible()
            expect(launch_panel.get_by_text('Агент подтвердил завершение',exact=True)).to_have_count(0)
            assert commands[before_mass:]==[{'agentIds':[pcid,'b'*32],'kind':'app-open-gta6','confirmInstallation':False}]
            expect(launch_panel).to_contain_text('подключается вручную')
            fixtures['admin/agents'][0]['jobs']=[dict(id='a'*32,kind='app-open-gta6',state='completed',created=now,result='Чужой результат')]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(launch_panel.get_by_text('Агент подтвердил завершение',exact=True)).to_have_count(0)
            fixtures['admin/agents'][0]['jobs']=[dict(id='e'*32,kind='app-open-gta6',state='completed',created=now,result='Синтетическое завершение')]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(launch_panel.get_by_text('Агент подтвердил завершение',exact=True)).to_be_visible(timeout=12000)
            for width in (1440,390,320):
                page.set_viewport_size({'width':width,'height':845})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                page.screenshot(path=str(root/f'react-ux-gta-mass-{width}.png'),full_page=True,animations='disabled')
            page.set_viewport_size({'width':1440,'height':850})
            state['mass_gta_fixture']=False
            fixtures['admin/agents']=original_mass_fleet
            fixtures['admin/agents/'+pcid+'/software']=original_mass_software
            del fixtures['admin/agents/'+'b'*32+'/software'];del fixtures['admin/agents/'+'c'*32+'/software']
            page.get_by_role('button',name='Создать комнату',exact=True).click()
            games=page.get_by_role('group',name='Игра для комнаты')
            expect(games.locator('svg.game-art')).to_have_count(3)
            games.get_by_role('button',name='Minecraft Java',exact=True).click()
            expect(page.get_by_role('spinbutton',name='Порт',exact=True)).to_have_count(0)
            page.get_by_role('combobox',name='Хост комнаты',exact=True).select_option(value=pcid)
            page.get_by_role('button',name='Параметры игры',exact=True).click()
            version=page.get_by_label('Версия Minecraft Java',exact=True)
            version.fill('../1.21')
            expect(page.get_by_role('button',name='Отправить задание хосту',exact=True)).to_be_disabled()
            page.get_by_role('group',name='Версии на хосте').get_by_role('button',name='1.21.4',exact=True).click()
            build=page.get_by_role('group',name='Готовые настройки комнаты').get_by_role('button',name=re.compile('Строительство'))
            build.click()
            expect(build).to_have_attribute('aria-pressed','true')
            expect(version).to_have_value('1.21.4')
            expect(page.get_by_role('combobox',name='Генерация',exact=True)).to_have_value('flat')
            page.get_by_role('button',name='Основное',exact=True).click()
            for title in ['Minecraft Java','Dota 2','Counter-Strike 2']:
                card=games.get_by_role('button',name=title,exact=True)
                card.hover()
                assert card.evaluate("el=>getComputedStyle(el).backgroundImage.includes('radial-gradient')")
                card.click()
                expect(card).to_have_attribute('aria-pressed','true')
                expect(games.locator('[aria-pressed=true]')).to_have_count(1)
            page.get_by_role('button',name='Параметры игры',exact=True).click()
            page.get_by_role('checkbox',name='Мираж',exact=True).wait_for()
            assert page.get_by_role('combobox',name='Режим',exact=True).evaluate('n=>n.selectedOptions[0].textContent')=='Соревновательный'
            page.get_by_role('button',name='Основное',exact=True).click()
            expect(page.get_by_role('combobox',name='Хост комнаты',exact=True).get_by_role('option',name='NO-GUEST')).to_have_count(0)
            page.get_by_role('combobox',name='Хост комнаты',exact=True).select_option(value=pcid)
            page.get_by_role('checkbox',name='Запустить CS2 автоматически на свободном рабочем столе',exact=True).check()
            page.get_by_role("button",name="Участники",exact=True).click()
            page.get_by_role('checkbox',name=re.compile('LAB-02')).check()
            page.get_by_role("button",name="Пресеты",exact=True).click()
            page.get_by_label('Название пресета',exact=True).fill('LAN preset')
            page.get_by_role('button',name='Сохранить текущие настройки',exact=True).click()
            page.get_by_text('LAN preset',exact=True).wait_for()
            page.get_by_role("button",name="Участники",exact=True).click()
            page.get_by_role('checkbox',name='Назначить команды',exact=True).check()
            page.get_by_role('button',name='Разделить поровну',exact=True).click()
            assert page.get_by_role('combobox',name='Команда LAB-01',exact=True).input_value()=='a'
            assert page.get_by_role('combobox',name='Команда LAB-02',exact=True).input_value()=='b'
            page.get_by_role('button',name='Отправить задание хосту',exact=True).click()
            page.get_by_text('Ожидает свободный рабочий стол',exact=True).wait_for()
            long_club='ОченьДлинноеНазваниеКлубаБезПробеловДляМобильнойПроверки'
            original_room_stations=fixtures['admin/game-rooms/control']['stations']
            fixtures['admin/game-rooms/control']['stations']=[{**r,'club':long_club} for r in original_room_stations]
            fixtures['admin/game-rooms/control']['rooms']=[
                {'hostId':pcid,'hostName':'LAB-01','game':'cs2','name':'Матч F5','expires':now,'locked':False,'members':[{'station':'LAB-02','state':'reported'},{'station':'LAB-03','state':'address-issued'}]},
                {'hostId':'b'*32,'hostName':'LAB-02','game':'gta6','name':'Закрытая гонка','expires':now,'locked':True,'ip':'192.0.2.77','port':7777,'password':'fixture-not-for-display'},
                {'hostId':'c'*32,'hostName':'LAB-03','game':'minecraft','name':'Длинное название мира Minecraft для проверки переноса','expires':now,'locked':False,'club':'Другой клуб'},
                {'hostId':'d'*32,'hostName':'LAB-04','game':'dota2','name':'Старое лобби','expires':now},
                {'hostId':'1'*32,'hostName':'LAB-05','game':'gta6','name':'Открытая гонка','expires':now,'locked':True,'openToClub':True,'roomInstance':'e'*32},
                {'hostId':'2'*32,'hostName':'LAB-06','game':'gta6','name':'Нет защиты GTA','expires':now,'locked':False,'openToClub':True,'roomInstance':'a'*32},
                {'hostId':'3'*32,'hostName':'LAB-07','game':'gta6','name':'Некорректный экземпляр GTA','expires':now,'locked':True,'openToClub':True,'roomInstance':'0'*32},
                {'hostId':'4'*32,'hostName':'LAB-08','game':'gta6','name':'Строковый флаг GTA','expires':now,'locked':True,'openToClub':'true','roomInstance':'b'*32}]
            fixtures['admin/game-rooms/control']['matchControls']=[{'hostId':pcid,'instance':'e'*32,'busy':False}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            page.get_by_role("button",name="Каталог комнат",exact=True).click()
            room_catalog=page.get_by_role('region',name='Каталог игровых комнат')
            room_rows=room_catalog.locator('.room-catalog-item')
            expect(room_rows).to_have_count(8)
            expect(room_rows.filter(has_text='Старое лобби')).to_have_attribute('data-access','unknown')
            expect(room_rows.filter(has_text='Закрытая гонка')).to_have_attribute('data-access','private')
            expect(room_rows.filter(has_text='Открытая гонка')).to_have_attribute('data-access','open')
            expect(room_rows.filter(has_text='Нет защиты GTA')).to_have_attribute('data-access','unknown')
            expect(room_rows.filter(has_text='Некорректный экземпляр GTA')).to_have_attribute('data-access','private')
            expect(room_rows.filter(has_text='Строковый флаг GTA')).to_have_attribute('data-access','private')
            expect(room_catalog).not_to_contain_text('e'*32)
            expect(room_rows.filter(has_text='Матч F5')).to_contain_text('Вход подтверждён: 1')
            expect(room_catalog).not_to_contain_text('192.0.2.77')
            expect(room_catalog).not_to_contain_text('fixture-not-for-display')
            expect(room_catalog).not_to_contain_text('7777')
            filters=room_catalog.get_by_role('group',name='Доступ к комнате')
            filters.get_by_role('button',name=re.compile('^Приватные')).click()
            expect(room_rows).to_have_count(3)
            expect(room_rows.filter(has_text='Закрытая гонка')).to_be_visible()
            filters.get_by_role('button',name=re.compile('^Открытые')).click()
            expect(room_rows).to_have_count(3)
            room_catalog.get_by_role('combobox',name='Игра в каталоге').select_option('gta6')
            expect(room_rows).to_have_count(1)
            expect(room_rows.first).to_contain_text('Открытая гонка')
            room_catalog.get_by_role('combobox',name='Игра в каталоге').select_option('dota2')
            expect(room_catalog.get_by_text('Нет комнат по выбранным фильтрам.')).to_be_visible()
            room_catalog.get_by_role('combobox',name='Игра в каталоге').select_option('gta6')
            filters.get_by_role('button',name=re.compile('^Приватные')).click()
            expect(room_rows).to_have_count(3)
            room_catalog.get_by_role('combobox',name='Игра в каталоге').select_option('all')
            filters.get_by_role('button',name=re.compile('^Неизвестно')).click()
            expect(room_rows).to_have_count(2)
            expect(room_rows.filter(has_text='Старое лобби')).to_be_visible()
            filters.get_by_role('button',name=re.compile('^Все')).click()
            expect(room_rows).to_have_count(8)
            expect(room_catalog.get_by_role('heading',name=re.compile('^'+long_club))).to_be_visible()
            for width,height in [(1393,547),(1440,845),(390,845),(320,845)]:
                page.set_viewport_size({'width':width,'height':height})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'),width
                assert room_catalog.evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
                assert room_rows.evaluate_all('rows=>rows.every(r=>r.scrollWidth<=r.clientWidth+2)'),width
                assert room_catalog.get_by_role('button',name='Закрыть в каталоге').evaluate_all('buttons=>buttons.every(b=>{const r=b.getBoundingClientRect();return r.left>=0&&r.right<=innerWidth+2;})'),width
                page.screenshot(path=str(root/f'react-ux-room-catalog-{width}.png'),full_page=True,animations='disabled')
            page.set_viewport_size({'width':1440,'height':850})
            active_room=room_rows.filter(has_text='Матч F5')
            active_room.get_by_role('button',name='Добавить участников',exact=True).click()
            active_room.get_by_role('checkbox',name=re.compile('LAB-02')).check()
            review_action(active_room.get_by_role('button',name='Отправить приглашения').click,'Отправить приглашения выбранным ПК (1)','LAB-02','Гости сами принимают приглашение')
            expect(page.get_by_text('Приглашения отправлены.')).to_be_visible()
            assert len(room_actions)==1 and room_actions[0][0]=='invite'
            page.evaluate('window.reviewAction=true')
            active_room.get_by_role('button',name='Закрыть в каталоге').click()
            expect(approval).to_contain_text('Игра останется запущенной')
            approval.get_by_role('button',name='Отмена').click()
            expect(approval).to_have_count(0)
            page.evaluate('window.reviewAction=false')
            assert len(room_actions)==1

            page.get_by_text('Управление матчем CS2',exact=True).click()
            page.get_by_role('combobox',name='Действие матча',exact=True).select_option('restart')
            page.get_by_label('Пароль RCON',exact=True).fill('fixture')
            page.get_by_role('button',name='Выполнить в матче',exact=True).click()
            page.get_by_text('Ответ RCON получен: Тестовый ответ',exact=True).wait_for()
            review_action(active_room.get_by_role('button',name='Закрыть в каталоге').click,'Закрыть комнату','Игра останется запущенной')
            expect(room_rows).to_have_count(7)
            assert len(room_actions)==2 and room_actions[-1][0]=='close'
            fixtures['admin/game-rooms/control']['stations']=original_room_stations

            page.get_by_role('navigation',name='Основные разделы').get_by_role('link',name='Гости',exact=True).click()
            page.get_by_role('tab',name='Обращения гостей').click()
            page.get_by_label('Поиск обращений').wait_for()
            page.go_back()
            expect(page.get_by_role('tab',name='Профили гостей')).to_have_attribute('aria-selected','true')
            page.get_by_label('Поиск гостя',exact=True).fill('TestGuest')
            page.get_by_role('button',name='Завершить сеанс TestGuest',exact=True).click()
            page.get_by_text('Без активного сеанса',exact=True).wait_for()
            expect(nav.locator('a[href="#clubmap"]')).to_have_count(0)
            fixtures['admin/accounts/me']={'personal':True,'owner':True,'name':'Владелец','login':'owner'}
            # Dense rankings, sparse telemetry, 2D/3D and keyboard navigation.
            analytics=fixtures['admin/analytics']
            daily=[dict(at=f'2026-12-{day:02d}T00:00:00Z',name='Dota 2',game=True,runningSeconds=3600,activeSeconds=day*200,observedStarts=day) for day in [1,2,3,6,7]]
            analytics.update(daily=daily,games=[dict(name='Dota 2',runningSeconds=18000,activeSeconds=3800,observedStarts=19,stations=1)],
                applications=[dict(name=f'App-{n}',runningSeconds=n*100,activeSeconds=n*40,observedStarts=n,stations=1) for n in range(1,21)],
                activity=[dict(id=pcid,name='LAB-01',activeSeconds=12200,gameSeconds=3800)])
            nav.get_by_role('link',name='Аналитика',exact=True).click()
            # Station activity is opt-in, advisory and independent of command selection.
            assert not activity_hint_reads
            before_hints=len(commands)
            hint_panel=page.locator('.station-activity-hint')
            hint_panel.locator('summary').click()
            expect(hint_panel.get_by_role('row',name=re.compile('HINT-1'))).to_contain_text('Вероятно занят')
            expect(hint_panel.get_by_role('row',name=re.compile('HINT-2'))).to_contain_text('Вероятно простаивает')
            expect(hint_panel.get_by_role('row',name=re.compile('HINT-3'))).to_contain_text('Неизвестно')
            expect(hint_panel.get_by_role('row',name=re.compile('HINT-4'))).to_contain_text('Оценка устарела')
            expect(hint_panel).to_contain_text('не данные LANGAME')
            page.set_viewport_size({'width':390,'height':845})
            assert page.evaluate('() => document.documentElement.scrollWidth <= innerWidth')
            page.set_viewport_size({'width':1440,'height':850})
            hint_panel.locator('.station-activity-table').screenshot(path=str(root/'react-ux-table-activity-1440.png'),animations='disabled')
            hint_panel.locator('summary').click()
            assert activity_hint_reads and len(commands)==before_hints
            graph=page.get_by_role('slider',name=re.compile('Динамика по дням'))
            expect(graph).to_have_attribute('data-mode','2d')
            assert graph.locator('.trend-line').count()==2, 'Missing days must break the curve'
            assert ' C' in graph.locator('.trend-line').first.get_attribute('d')
            expect(page.locator('.chart-readout')).to_contain_text('Последний замер')
            for width in [1440,390,320]:
                page.set_viewport_size({'width':width,'height':845})
                page.locator('.trend-panel').screenshot(path=str(root/f'react-trend-{width}.png'))
                # Allow ResizeObserver to settle without evaluating a dynamic script under CSP.
                for _ in range(20):
                    if page.evaluate('() => document.documentElement.scrollWidth <= innerWidth'):
                        break
                    page.wait_for_timeout(50)
                overflow=page.evaluate('''() => ({width:document.documentElement.scrollWidth, viewport:innerWidth, rows:Array.from(document.querySelectorAll('body *')).map(e=>({tag:e.tagName,cls:typeof e.className==='string'?e.className:'svg',right:Math.round(e.getBoundingClientRect().right),width:Math.round(e.getBoundingClientRect().width),scroll:e.scrollWidth})).filter(e=>e.right>innerWidth+2&&e.width>1).slice(0,30)})''')
                assert overflow['width'] <= overflow['viewport'], (width, overflow)
                page.screenshot(path=str(root/f'react-ux-analytics-{width}.png'))
            page.set_viewport_size({'width':1440,'height':850})
            graph.click()
            assert graph.evaluate("n=>getComputedStyle(n).outlineStyle==='none'")
            graph.press('Home')
            expect(graph).to_have_attribute('aria-valuenow','0')
            assert graph.evaluate("n=>getComputedStyle(n).outlineStyle!=='none'")
            page.get_by_role('button',name='Приблизить',exact=True).click()
            zoomed=graph.get_attribute('aria-valuemax')
            page.get_by_role('button',name='3D',exact=True).click()
            expect(graph).to_have_attribute('data-mode','3d')
            expect(graph).to_have_attribute('aria-valuemax',zoomed)
            graph.locator('.ribbon').first.wait_for()
            page.get_by_role('button',name='Весь период',exact=True).click()
            leaders=page.locator('.leaders')
            leaders.get_by_role('button',name='Станции',exact=True).click()
            ranked=leaders.locator('.leader').first
            expect(ranked.locator('.station-model-vector')).to_be_visible()
            expect(ranked.locator('.station-model-vector')).to_have_attribute('viewBox','0 0 64 64')
            leaders.get_by_role('button',name='Приложения',exact=True).click()
            expect(leaders.locator('.leader')).to_have_count(6)
            expect(leaders.get_by_role('button',name='Карточки')).to_have_count(0)
            leaders.get_by_role('button',name='Следующая страница').click()
            expect(leaders.locator('.as-list')).to_contain_text('App-14')
            page.get_by_role('button',name='По дням',exact=True).click()
            expect(page.locator('.trend-chart')).to_have_attribute('data-mode','3d')
            page.get_by_role('button',name='Карточки',exact=True).click()
            expect(page.locator('.record-grid tbody tr')).to_have_count(5)
            page.get_by_role('button',name='Список',exact=True).click()
            page.get_by_role('button',name='2D',exact=True).click()
            assert not page.locator('.ribbon').count()
            analytics['daily']=daily[:1]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            page.locator('.single-trend').wait_for()
            assert not page.locator('.trend-chart').count()
            page.get_by_role('button',name='Активность',exact=True).click()
            page.get_by_role('button',name='15:00 · 30 мин',exact=True).wait_for()
            fixtures['admin/analytics/frames']=[]
            fixtures['admin/analytics/performance']={'minimumSamples':5,'stations':[{'id':pcid,'name':'LAB-01','fps':128,'low1Fps':100,'samples':16,'status':'no-drop-detected','baselineSamples':10,'recentSamples':6}]}
            fixtures['admin/analytics/performance']['stations'].append(dict(id=peer['id'],name='LAB-02',fps=100,low1Fps=81,samples=14,status='no-drop-detected',baselineSamples=7,recentSamples=7))
            page.get_by_role('button',name='FPS',exact=True).click()
            page.get_by_role('button',name='Поменять ПК местами').click()
            expect(page.locator('.fps-metric').first.locator('strong')).to_have_text(['81','100'])
            row=page.locator('button.fps-station').filter(has_text='LAB-01')
            row.click()
            expect(row).to_have_attribute('aria-pressed','true')
            page.get_by_role('button',name='Показать замеры всех ПК').click()
            expect(row).to_have_attribute('aria-pressed','false')
            fixtures['admin/lan']['hosts']=[
                dict(ip='192.168.9.2',hostname=None,nameSource='none',deviceModel='MikroTik SwOS',deviceType='switch',
                     typeSource='http-fingerprint',reachable=True,ports=['HTTP'],checkedAt=now,lastSeen=now),
                dict(ip='192.168.9.51',hostname=None,nameSource='none',deviceModel='Tiandy',deviceType='video-device',
                     typeSource='neighbor',reachable=True,ports=['HTTP'],checkedAt=now,lastSeen=now)]
            for link in ['Проблемы и логи','Сеть клуба','Аналитика','Развёртывание F5','Сценарии','Гости','Администраторы','Документация API']:
                if link=='Администраторы':
                    fixtures['admin/accounts']=[{'id':'other','name':'Shift','login':'shift','enabled':True,'role':'admin'}]
                if link in ['Развёртывание F5','Администраторы','Документация API']:
                    nav.get_by_role('link',name='Администрирование',exact=True).click()
                    page.get_by_role('link',name=link,exact=True).wait_for()
                    for obsolete in ['Telegram','VPN LANGAME']:
                        expect(page.get_by_role('link',name=obsolete,exact=True)).to_have_count(0)
                    page.get_by_role('link',name=link,exact=True).click()
                elif link=='Сценарии':
                    nav.get_by_role('link',name='Действия на ПК',exact=True).click()
                    page.get_by_role('tab',name=link,exact=True).click()
                else:nav.get_by_role('link',name=link,exact=True).click()
                page.get_by_role('heading',level=1,name=link,exact=True).wait_for()
                if link=='Сценарии':
                    for obsolete in ['Пакеты и сценарии','Гостевые сценарии','Линейный редактор']:
                        expect(page.get_by_role('tab',name=obsolete,exact=True)).to_have_count(0)
                if link=='Администраторы':
                    expect(page.get_by_role('tab',name='LANGAME',exact=True)).to_have_count(0)
                    expect(page.get_by_label('Пароль LANGAME',exact=True)).to_have_count(0)
                    expect(page.get_by_role('tab',name='Приглашения Telegram',exact=True)).to_have_count(0)
                    for child in ['Локальный аккаунт','Мой профиль','Сотрудники']:
                        item=page.get_by_role('tab',name=child,exact=True)
                        item.click()
                        expect(item).to_have_attribute('aria-selected','true')
                        if child=='Сотрудники':
                            page.get_by_role('button',name='Сбросить пароль',exact=True).click()
                        # Account creation, profile changes and owner resets share the same bounds.
                        password=page.locator('.staff-workspace input[autocomplete="new-password"]')
                        expect(password).to_have_attribute('minlength','6')
                        expect(password).to_have_attribute('maxlength','128')
                        password.fill('abc12')
                        assert password.evaluate('el=>el.validity.tooShort'),child
                        password.fill('abc123')
                        assert password.evaluate('el=>el.validity.valid'),child
                        password.fill('x'*129)
                        assert len(password.input_value())==128,child
                    page.evaluate("location.hash='telegram'")
                    page.get_by_role('heading',level=1,name='Рабочие станции',exact=True).wait_for()
                    fixtures['admin/accounts']=[]
                if link=='Сеть клуба':
                    page.get_by_role('tab',name='Поиск в LAN',exact=True).click()
                    lan=page.locator('.lan-overview')
                    expect(lan).to_contain_text('MikroTik SwOS')
                    expect(lan).not_to_contain_text('unknown')
                    search=lan.get_by_role('searchbox',name='Поиск устройств')
                    search.fill('tian')
                    expect(lan).to_contain_text('Видеонаблюдение · вероятно')
                    expect(lan.locator('tbody tr')).to_have_count(1)
                    search.fill('')
                    lan.get_by_role('button',name='Карточки',exact=True).click()
                    edit=lan.get_by_role('button',name='Изменить подпись 192.168.9.2')
                    edit.click()
                    label=page.get_by_role('dialog',name='Подпись устройства')
                    label.get_by_role('textbox',name='Подпись').fill('Стойка 1')
                    label.get_by_role('button',name='Сохранить',exact=True).click()
                    lan.get_by_text('Стойка 1',exact=True).wait_for()
                    edit.click()
                    label.get_by_role('button',name='Сбросить подпись').click()
                    expect(lan.get_by_text('Стойка 1',exact=True)).to_have_count(0)
                    lan.get_by_role('button',name='Список',exact=True).click()
                    page.get_by_role('tab',name='Шлюзы и нагрузка').click()
                    expect(page.locator('.adapter-branches a')).to_have_count(2)
                    expect(page.locator('.adapter-branches')).to_contain_text('Пик · 90%')
                    page.get_by_role('tab',name='Трафик и адаптеры',exact=True).click()
                    expect(page.locator('.tool-state')).to_have_text(['Запущен','Не подтверждён','Нет данных']*2)
                    traffic_pc=page.get_by_role('button',name='Открыть трафик LAB-01')
                    expect(traffic_pc.locator('.network-tag')).to_have_text(['DE','VPN'])
                    expect(traffic_pc).to_have_attribute('title',re.compile('203.0.113.72'))
                    network_filters.get_by_role('button',name='VPN',exact=True).click()
                    expect(page.get_by_role('button',name='Открыть трафик LAB-04')).to_have_count(0)
                    network_filters.get_by_role('button',name='Вне России',exact=True).click()
                    expect(traffic_pc).to_be_visible()
                    network_filters.get_by_role('button',name='Сбросить сетевые фильтры').click()
                    page.get_by_role('checkbox',name='Выбрать LAB-01').check()
                    page.get_by_role('checkbox',name='Выбрать LAB-04').check()
                    page.get_by_role('combobox',name='Общий адаптер').click()
                    page.get_by_role('option',name='Ethernet',exact=True).click()
                    expect(page.get_by_role('button',name='Перезапустить',exact=True)).to_be_enabled()
                    page.get_by_role('button',name='Открыть трафик LAB-01').click()
                    page.get_by_role('cell',name='steam',exact=True).wait_for()
                    page.get_by_role('button',name='К списку',exact=True).click()
                    expect(page.get_by_role('checkbox',name='Выбрать доступные ПК')).to_be_checked()
                    page.get_by_role('button',name='Лимит на ПК',exact=True).click()
                    page.get_by_role('spinbutton',name='Отдача, Мбит/с').fill('120')
                    page.get_by_role('button',name='Применить на ПК',exact=True).click()
                    expect(page.locator('.traffic-feedback')).to_contain_text('2 из 2 успешно')
                    assert sorted(network_calls)==[pcid,traffic2['id']]
                    expect(nav.locator('a[href="#traffic"]')).to_have_attribute('aria-current','page')
                page.wait_for_timeout(350)
                assert not errors, errors
            nav.get_by_role('link',name='Администрирование',exact=True).click()
            page.get_by_role('link',name='Развёртывание F5',exact=True).click()
            page.get_by_role('tab',name='Первое подключение').click()
            page.get_by_role('heading',name='Первое подключение через Updater').wait_for()
            page.get_by_role('button',name='Скачать без SSH').wait_for()
            assert page.get_by_role('button',name='Скачать без SSH').is_disabled()
            assert page.get_by_role('button',name='Настроить политику SSH').is_disabled()
            expect(page.get_by_role('button',name='Linux x64')).to_have_count(0)
            expect(page.locator('a[href*="linux-x64"]')).to_have_count(0)
            fixtures['admin/bootstrap'].update(sshPublicKey='ssh-ed25519 fixture-public',sshSetup={'client':'ready','identity':'available','hostTrust':'empty','reason':None})
            page.get_by_role('button',name='Настроить политику SSH').click(timeout=15000)
            page.get_by_label('Обычный пользователь агента').fill('USER')
            page.get_by_label('Отдельный администратор SSH').fill('USER')
            assert page.get_by_role('button',name='Сохранить политику').is_disabled()
            page.get_by_text('Обычный пользователь и администратор SSH должны быть разными.',exact=True).wait_for()
            page.get_by_label('Отдельный администратор SSH').fill('operator')
            ssh_source=page.get_by_role('combobox',name='Источник OpenSSH для игровых ПК')
            expect(ssh_source).to_have_value('github')
            ssh_source.select_option('windows')
            refresh_opt=page.get_by_role('checkbox',name='Автоматически обновлять подтверждение SSH-входа')
            expect(refresh_opt).to_be_checked()
            state['ssh_refresh_opt_in']=True
            page.get_by_role('button',name='Сохранить политику').click()
            page.get_by_text('Политика SSH сохранена. Уже зарегистрированные ПК не переустанавливаются.').wait_for()
            page.get_by_role('button',name='Изменить политику SSH').click()
            expect(ssh_source).to_have_value('windows')
            expect(refresh_opt).to_be_checked()
            refresh_opt.uncheck()
            state['ssh_refresh_opt_in']=False
            page.get_by_role('button',name='Сохранить политику').click()
            expect(page.get_by_text('Автообновление подтверждения входа · выключено',exact=True)).to_be_visible()
            page.get_by_role('button',name='Изменить политику SSH').click()
            expect(refresh_opt).not_to_be_checked()
            page.get_by_role('button',name='Отмена',exact=True).click()
            state.pop('ssh_refresh_opt_in',None)
            assert page.get_by_label('Код с экрана Updater').count()==0
            host={'ip':'10.0.0.10','hostname':'LAB-10','reachable':True,'deviceType':'windows-workstation','ports':['SSH'],'nameSource':'dns','checkedAt':now}
            fixtures['admin/lan']['hosts']=[host,{**host,'ip':'10.0.0.11','hostname':'LAB-11','ports':[]},{**host,'ip':'10.0.0.12','hostname':'LAB-12','reachable':False}]
            fixtures['admin/lan']['hosts'].append({**host,'ip':'10.0.0.24','hostname':'LAB-01','stationId':pcid,'stationName':'LAB-01','ports':['SSH','WinRM HTTPS']})
            previous_remote=fixtures['admin/deployment/remote']
            fixtures['admin/deployment/remote']={**previous_remote,'ready':True,'networkOrigin':'https://server.example',
                'signedUpdateReady':True,'updaterFingerprint':'D'*64,'sshReady':True,'clubPolicy':{'club':'Fixture','agentUser':'USER','sshAdmin':'operator'}}
            page.get_by_role('tab',name='Удалённая установка').click()
            page.get_by_role('heading',name='Выберите компьютер',exact=True).wait_for()
            page.get_by_role('button',name=re.compile('^Причины недоступности')).click()
            page.get_by_role('button',name='Состояние LAB-11 · 10.0.0.11').click()
            diag=page.get_by_role('region',name='Диагностика LAB-11 · 10.0.0.11')
            expect(diag).to_contain_text('SSH · 22')
            expect(diag).to_contain_text('WinRM HTTPS · 5986')
            page.get_by_role('combobox',name='ПК для установки').click()
            expect(page.get_by_role('option',name=re.compile('^LAB-11'))).to_have_attribute('aria-disabled','true')
            expect(page.get_by_role('option',name=re.compile('^LAB-12'))).to_have_count(0)
            page.get_by_role('option',name=re.compile('^LAB-10')).click()
            page.get_by_role('heading',name='LAB-10 · 10.0.0.10',exact=True).wait_for()
            expect(page.get_by_role('button',name='Развернуть ПК',exact=True)).to_be_disabled()
            page.get_by_role('combobox',name='ПК для установки').click()
            page.get_by_role('option',name=re.compile('^LAB-01')).click()
            expect(page.locator('input[type=password]')).to_have_count(0)
            page.get_by_role('combobox',name='Канал подключения').select_option('SSH')
            review_action(page.get_by_role('button',name='Обновить через F5').click,'LAB-01','D'*64)
            page.get_by_text('Подписанный выпуск назначен.',exact=True).wait_for()
            fixtures['admin/deployment/remote']=previous_remote
            fixtures['admin/lan']['hosts']=[]
            expect(page.get_by_role('tab',name='Приёмка',exact=True)).to_have_count(0)
            nav.get_by_role('link',name='Действия на ПК',exact=True).click()
            page.get_by_role('tab',name='Сценарии',exact=True).click()
            fixtures['admin/agents']=[{**station,'automationStatus':'on-demand'}]
            for app,key in [('G HUB','ghub'),('MSI Center','msi')]:
                fixtures['admin/agents']=[{**station,'online':True,'jobs':[],'policyRgbReady':True,'snapshot':{'rgb':{'setupAvailable':True}}}]
                page.get_by_role('button',name='Настроить '+app,exact=True).click()
                page.get_by_role('combobox',name='ПК для настройки').click()
                page.get_by_role('option',name=re.compile('^LAB-01')).click()
                with page.expect_response(lambda r:r.url.endswith('/jobs/batch') and r.request.method=='POST'):
                    page.get_by_role('button',name='Запустить настройку '+app,exact=True).click()
                assert commands[-1]['kind']=='rgb-setup-'+key and commands[-1]['color'] is None
            fixtures['admin/agents']=[{**station,'automationStatus':'on-demand'}]
            page.get_by_role('button',name='Записать сценарий').click()
            source=page.get_by_role('combobox',name='Источник',exact=True)
            expect(source).to_have_value('application')
            source.select_option('free')
            expect(page.get_by_role('button',name='Начать запись')).to_be_disabled()
            page.get_by_role('combobox',name='ПК для записи или запуска').click()
            page.get_by_role('option',name=re.compile('^LAB-01')).click()
            page.get_by_role('button',name='Начать запись').click()
            expect(page.locator('.rec-chain button .rec-app')).to_have_text(['Example','Example · окно 2'])
            page.get_by_role('button',name='Ниже',exact=True).click()
            page.get_by_role('button',name='Сохранить',exact=True).click()
            page.get_by_text('Сценарий сохранён',exact=True).wait_for()
            scenario_scope=page.locator('.scenario-recipients .recipient-picker').get_by_role('button',name='Группа или диапазон',exact=True)
            expect(scenario_scope).to_be_visible()
            recipient_geometry(page.locator('.scenario-recipients .recipient-picker'))
            scenario_scope.click()
            scope.get_by_label('Номера ПК').fill('1')
            scope.get_by_role('button',name='Выбрать · 1',exact=True).click()
            expect(page.locator('.scenario-recipients .recipient-picker summary')).to_contain_text('Готовы · 1 из 1')
            page.get_by_role('button',name='Воспроизвести',exact=True).click()
            page.get_by_text('Воспроизведение завершено',exact=True).wait_for()
            page.get_by_role('button',name='К сценариям').click()
            page.get_by_role('button',name='Несколько окон',exact=True).click()
            expect(page.locator('.rec-chain button .rec-app')).to_have_text(['Example · окно 2','Example'])
            expect(page.locator('.rec-chain button').first).to_contain_text('Открыть')
            page.get_by_role('button',name='К сценариям').click()
            # Signed library scope uses replacement semantics; it may never dispatch or save before review.
            assigned=[]
            other='9'*32
            old_scenario_groups=fixtures['admin/station-groups']
            old_scenario_library=fixtures['admin/guest-scenario-library']
            fixtures['admin/agents']=[station,{**station,'id':other,'name':'LAB-09'}]
            fixtures['admin/station-groups']={'revision':91,'groups':[{'id':'b'*32,'name':'Fixture recipients','club':station['club'],'agentIds':[other]}]}
            signed_row={'scenario':{'id':'c'*32,'name':'Fixture signed scenario','dialog':'sound','expiresAt':expires,'steps':[]},'agentIds':[pcid],'revoked':False,'verified':True,'keyId':'fixture'}
            fixtures['admin/guest-scenario-library']={'keyId':'fixture','scenarios':[signed_row]}
            assign_url='**/api/v1/admin/guest-scenario-library/'+signed_row['scenario']['id']+'/assign'
            def assign_mock(route):
                body=route.request.post_data_json
                assert body=={'confirmed':True,'agentIds':[other],'expected':[pcid]},body
                assigned.append(body);signed_row['agentIds']=[other];route.fulfill(status=204)
            page.route(assign_url,assign_mock)
            page.get_by_role('button',name='Публикации',exact=True).click()
            page.get_by_role('button',name='Подписанные сценарии',exact=True).click()
            page.get_by_role('button',name='Назначить ПК',exact=True).click()
            assignment=page.locator('.scenario-recipients')
            assignment.locator('.recipient-picker').get_by_role('button',name='Группа или диапазон',exact=True).click()
            scope.get_by_role('button',name='Fixture recipients',exact=True).click()
            expect(scope).to_contain_text('LAB-09')
            scope.get_by_role('button',name='Выбрать · 1',exact=True).click()
            assignment.locator('summary').click()
            expect(assignment.get_by_role('checkbox',name=re.compile('LAB-09'))).to_be_checked()
            expect(assignment.get_by_role('checkbox',name=re.compile('LAB-01'))).not_to_be_checked()
            page.evaluate('window.reviewAction=true')
            page.get_by_role('button',name='Сохранить',exact=True).click()
            expect(approval).to_contain_text('Сохранить назначение на 1 ПК?')
            approval.get_by_role('button',name='Отмена').click()
            assert not assigned
            page.get_by_role('button',name='Сохранить',exact=True).click()
            approval.get_by_role('button',name='Подтвердить').click()
            expect(page.get_by_text('Назначение сохранено.',exact=True)).to_be_visible()
            assert len(assigned)==1
            page.evaluate('window.reviewAction=false')
            page.unroute(assign_url,assign_mock)
            page.get_by_role('button',name='К сценариям').click()
            fixtures['admin/station-groups']=old_scenario_groups
            fixtures['admin/guest-scenario-library']=old_scenario_library
            fixtures['admin/agents']=[station]
            page.get_by_text('Создать вручную',exact=True).click()
            page.get_by_role('button',name='Получить элементы окна').click()
            page.get_by_role('combobox',name='ПК для подключения').select_option(pcid)
            fixtures['studio-error']='uia-unsupported'
            page.get_by_role('button',name='Получить элементы окна').click()
            page.get_by_text('FlaUI запущен, но окно не поддерживает',exact=False).wait_for(timeout=4500)
            fixtures.pop('studio-error')
            page.get_by_role('button',name='Получить элементы окна').click()
            page.get_by_role('button',name='Наблюдать 1 минуту').click()
            page.get_by_role('button',name='Скачать наблюдения JSON').wait_for()
            page.get_by_role('button',name='Остановить поиск').click()
            expect(page.get_by_text('Сценарий приложения · 0 / 40')).to_be_visible()
            page.get_by_role('button',name=re.compile('Вкладка · Выбор')).click()
            page.get_by_text('1. Example · Вкладка · Выбор',exact=True).wait_for()
            page.get_by_role('button',name='К сценариям').click()
            page.get_by_text('Создать вручную',exact=True).click()
            page.get_by_role('button',name='С условиями',exact=True).click()
            page.get_by_role('button',name='+ Действие',exact=True).click()
            node=page.get_by_role('button',name='Действие 1, вход',exact=True)
            node.wait_for()
            expect(node.locator('.studio-node-title')).to_have_text('Открыть вкладку')
            expect(node.locator('.studio-node-object')).to_have_text('«Запись»')
            expect(node.locator('.studio-branch-destination')).to_have_text(['Нет связи']*3)
            element=page.locator('.studio-inspector select').first
            element.select_option(label='Кнопка · Свойства')
            expect(node.locator('.studio-node-title')).to_have_text('Нажать кнопку')
            expect(node.locator('.studio-node-object')).to_have_text('«Свойства»')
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
            assert entry.input_value()==values[1]
            page.get_by_text('Замечаний:',exact=False).wait_for()
            page.get_by_text(re.compile('^Шаблоны, название')).click()
            page.get_by_role('button',name=re.compile('^Быстрый сценарий')).click()
            page.get_by_text('Основные связи заполнены',exact=True).wait_for()
            assert page.locator('.studio-graph-node').count()==3
            start=page.get_by_role('button',name='Действие 1, вход',exact=True)
            expect(start.locator('.studio-branch-label')).to_have_text(['Успех','Ошибка','Таймаут'])
            expect(start.locator('.studio-branch-destination')).to_have_text(['2. Успех','3. Ошибка','3. Ошибка'])
            expect(start).to_have_attribute('aria-description',re.compile('Таймаут → 3. Завершение · Ошибка'))
            start.focus()
            page.keyboard.press('ArrowRight')
            assert start.get_attribute('transform')=='translate(60 40)'
            page.get_by_role('button',name='Упорядочить по связям',exact=True).click()
            assert start.get_attribute('transform')=='translate(40 40)'
            page.get_by_role('button',name='Соединить: Успех',exact=True).click()
            page.get_by_role('button',name='Завершение 3',exact=True).click()
            expect(start.locator('.studio-branch-destination').first).to_have_text('3. Ошибка')
            page.get_by_text('Замечаний:',exact=False).wait_for()
            page.get_by_role('button',name=re.compile('2.*нет пути от входа')).click()
            unreachable=page.get_by_role('button',name='Завершение 2',exact=True)
            assert unreachable.evaluate('el=>document.activeElement===el')
            assert unreachable.get_attribute('aria-pressed')=='true'
            start.click()
            page.get_by_role('button',name='Соединить: Успех',exact=True).click()
            page.get_by_role('button',name='Завершение 2',exact=True).click()
            page.get_by_text('Основные связи заполнены',exact=True).wait_for()
            page.screenshot(path=str(root/'react-studio.png'),full_page=True)
            page.get_by_role('button',name=re.compile('^Проверка и действие')).click()
            condition=page.get_by_role('button',name='Условие 1, вход',exact=True)
            expect(condition.locator('.studio-node-title')).to_have_text('Проверить вкладку')
            expect(condition.locator('.studio-branch-label')).to_have_text(['Истина','Ложь'])
            expect(condition.locator('.studio-branch-destination')).to_have_text(['2. Действие','4. Ошибка'])
            expect(condition).to_have_attribute('aria-description',re.compile('Истина → 2. Открыть вкладку «Запись»'))
            assert page.locator('.studio-graph-node').evaluate_all('''nodes=>nodes.every(node=>{
                const card=node.querySelector('rect').getBoundingClientRect()
                return [...node.querySelectorAll('text')].every(text=>{
                    const r=text.getBoundingClientRect()
                    return r.left>=card.left && r.right<=card.right && r.bottom<=card.bottom
                })
            })''')

            # SCN-01..04. Synthetic editor exercise only, no publication or station dispatch.
            page.set_viewport_size({'width':1441,'height':1013})
            graph_svg=page.locator('svg[aria-label="Граф сценария"]')
            def check_routes(count, edges):
                problems=graph_svg.evaluate("""(svg, [count, edges])=>{
                  const errors=[], cards=[...svg.querySelectorAll('.studio-graph-node')]
                  const paths=[...svg.querySelectorAll('path.studio-edge')]
                  if(cards.length!==count||paths.length!==edges) errors.push([cards.length,paths.length])
                  const boxes=new Map(cards.map(card=>{
                    const rect=card.querySelector('rect').getBoundingClientRect()
                    for(const text of card.querySelectorAll('text')){
                      const r=text.getBoundingClientRect()
                      if(r.left<rect.left||r.right>rect.right||r.top<rect.top||r.bottom>rect.bottom)
                        errors.push(text.textContent)
                    }
                    const view=svg.parentNode.getBoundingClientRect()
                    if(count===3 && (rect.left<view.left||rect.right>view.right)) errors.push('clipped')
                    return [card.dataset.nodeId,rect]
                  }))
                  for(const path of paths){
                    const length=path.getTotalLength(), matrix=path.getScreenCTM()
                    const at=d=>path.getPointAtLength(d).matrixTransform(matrix)
                    const {source,target,branch}=path.dataset
                    const start=at(0), end=at(length)
                    if(Math.abs(start.x-boxes.get(source).right)>1||Math.abs(end.x-boxes.get(target).left)>1||
                        at(1).x<=start.x||at(length-1).x>=end.x) errors.push(['ports',source,target,branch])
                    for(let d=0;d<length;d+=2){
                      const {x,y}=at(d)
                      for(const [id,b] of boxes){
                        if(id!==source&&id!==target&&x>b.left&&x<b.right&&y>b.top&&y<b.bottom)
                          errors.push([source,target,id])
                      }
                    }
                  }
                  return errors
                }""",[count,edges])
                assert not problems,problems[:3]
            def check_zoom(count, edges):
                check_routes(count,edges)
                page.get_by_role('button',name='Увеличить масштаб').click()
                expect(page.locator('.studio-canvas-tools .toolbar')).to_contain_text('100%')
                check_routes(count,edges)
                page.locator('.studio-canvas-tools').get_by_text('100%',exact=True).click()
            check_zoom(4,5)
            page.evaluate('window.reviewAction=true')
            template_names=['Гарнитура · открыть устройства воспроизведения','Гарнитура · открыть устройства записи',
                            'Мышь · открыть параметры указателя']
            template=page.locator('.studio-template strong')
            title=page.locator('.graph-settings input')
            title.fill('Проверка отмены')
            before=graph_svg.locator('.studio-graph-node').all_text_contents()
            template.filter(has_text=template_names[0]).click()
            approval.get_by_role('button',name='Отмена').click()
            expect(title).to_have_value('Проверка отмены')
            assert graph_svg.locator('.studio-graph-node').all_text_contents()==before
            page.evaluate('window.reviewAction=false')
            checked=[]
            def scenario_response(route):
                body=route.request.post_data_json
                if route.request.url.endswith('/validate'):
                    action,success,failure=body['nodes']
                    assert action['element']==dict(kind='tab',name=tab) and action['timeoutMs']==5000
                    assert action['next']==success['id'] and action['onFailure']==action['onTimeout']==failure['id']
                    checked.append(body)
                    return route.fulfill(json=dict(valid=True,longestActions=1,longestTimeoutMs=5000))
                assert body['graph']==checked[-1]
                action,success,failure=body['graph']['nodes']
                if not body['observations']:
                    return route.fulfill(json=dict(state='awaiting-observation',waitingFor=action['id'],
                                                   trace=[],actionCount=0,timeoutBudgetMs=0))
                assert body['observations']==[dict(nodeId=action['id'],outcome=outcome)]
                end=success if outcome=='success' else failure
                trace=[dict(nodeId=action['id'],kind='action',outcome=outcome,next=end['id']),
                       dict(nodeId=end['id'],kind='end',outcome=end['result'],next=None)]
                return route.fulfill(json=dict(state=end['result'],waitingFor=None,trace=trace,actionCount=1,timeoutBudgetMs=5000))
            scenario_url='**/api/v1/admin/guest-scenario-graph/*'
            page.route(scenario_url,scenario_response)
            validate=page.get_by_role('button',name='Проверить граф',exact=True)
            for name,tab in zip(template_names,['Воспроизведение','Запись','Параметры указателя']):
                template.filter(has_text=name).click()
                expect(start.locator('.studio-node-object')).to_have_text('«'+tab+'»')
                check_zoom(3,3)
                page.get_by_role('button',name='По ширине',exact=True).click()
                zoom=page.locator('.studio-canvas-tools .toolbar button').nth(1)
                assert int(zoom.inner_text().strip('%'))>=95
                check_routes(3,3)
                zoom.click()
                validate.click()
                for outcome,label,destination in [('success','Успех',2),('failure','Ошибка',3),('timeout','Таймаут',3)]:
                    page.get_by_role('button',name='Симуляция',exact=True).click()
                    page.get_by_text('Симуляция · Ожидает результата',exact=True).wait_for()
                    page.get_by_role('button',name=label,exact=True).click()
                    trace=page.locator('.studio-trace[aria-label="Маршрут симуляции"] button')
                    expect(trace).to_have_count(2)
                    expect(trace.first).to_contain_text('1. Открыть вкладку «'+tab+'» · '+label+' → узел '+str(destination))
                    expect(trace.last).to_contain_text(str(destination)+'. Завершение')
            assert len(checked)==3
            page.unroute(scenario_url,scenario_response)
            for caption in wheel_options:
                expect(element.locator('optgroup option')).to_have_count(4)
                element.select_option(label='Вкладка · '+caption)
                expect(start.locator('.studio-node-object')).to_have_text('«'+caption+'»')
                expect(start.locator('.studio-node-title')).to_have_text('Открыть вкладку')
            # Twelve cards, descending and leftward links, a five-action route, a join
            # reached by both the shortest and the longest path and a full row skipped.
            saved_graph=page.locator('.graph-settings select').first
            saved_graph.select_option('synthetic-graph')
            expect(graph_svg.locator('.studio-graph-node')).to_have_count(12)
            check_zoom(12,21)
            fifth=page.get_by_role('button',name='Действие 5',exact=True)
            expect(fifth).to_have_attribute('aria-invalid','true')
            expect(validate).to_be_disabled()
            page.locator('.studio-issue').filter(has_text='пятое действие').click()
            expect(fifth).to_be_focused()
            page.get_by_role('button',name='Упорядочить по связям').click()
            check_routes(12,21)

            page.set_viewport_size({'width':390,'height':844})
            menu=page.get_by_role('button',name='Разделы',exact=True)
            menu.click()
            assert menu.get_attribute('aria-expanded')=='true'
            page.get_by_role('link',name='Рабочие станции',exact=True).focus()
            page.keyboard.press('Escape')
            assert menu.get_attribute('aria-expanded')=='false'
            assert menu.evaluate('el=>document.activeElement===el')
            assert page.locator('#react-nav').is_hidden()
            menu.click()
            page.get_by_role('link',name='Рабочие станции',exact=True).click()
            page.get_by_role('button',name=re.compile('^LAB-01')).wait_for()
            assert page.locator('#react-nav').is_hidden()
            assert page.locator('#main-content').evaluate('el=>document.activeElement===el')
            assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2')
            tower=page.locator('.station-model-vector').first
            expect(tower).to_be_visible()
            expect(tower).to_have_attribute('viewBox','0 0 64 64')
            page.emulate_media(reduced_motion='reduce')
            expect(tower).to_have_css('transition-duration','0s')
            expect(tower).to_have_css('animation-name','none')
            menu.hover()
            assert menu.evaluate("el=>getComputedStyle(el).translate==='none' && getComputedStyle(el).transitionDuration==='0s'")
            assert page.locator('.page-content').evaluate("el=>getComputedStyle(el).animationName==='none'")
            page.set_viewport_size({'width':320,'height':700})
            assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2')
            menu.click()
            assert page.locator('#react-nav').is_visible()
            assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2')
            page.keyboard.press('Escape')
            assert menu.evaluate('el=>document.activeElement===el')
            page.set_viewport_size({'width':1440,'height':850})
            fixtures['admin/accounts/me']={'personal':True,'owner':True}
            # Manual Updater-only and recovery keep the actual guards; screenshots
            # exercise the compact empty state, selectable station and wrap-safe label.
            old_remote,old_agents,old_releases=fixtures['admin/deployment/remote'],fixtures['admin/agents'],fixtures['admin/releases']
            ssh_path='admin/agents/'+pcid+'/ssh-candidate'
            policy_path='admin/station-compatibility/'+pcid+'/policy'
            old_ssh,old_policy=fixtures.get(ssh_path),fixtures.get(policy_path)
            fixtures['admin/deployment/remote']={**old_remote,'updaterTransition':{'version':'1.1.3','club':'Fixture','releaseFingerprint':'A'*64,'filesPresent':True,'sshReady':True}}
            fixtures['admin/releases']={'versions':['1.4.10'],'targets':[]}
            fixtures['admin/agents']=[{**station,'online':False,'serviceOnline':False}]
            page.set_viewport_size({'width':1002,'height':778})
            page.evaluate("location.hash='releases'")
            page.get_by_role('tab',name='Переход Updater').click()
            transition=page.locator('.updater-transition')
            expect(transition.get_by_text('Нет станций для предварительной проверки',exact=True)).to_be_visible()
            expect(transition.get_by_text('Service не в сети: 1',exact=False)).to_be_visible()
            expect(transition.locator('.station-picker')).to_have_count(0)
            expect(transition.get_by_role('button',name='Запустить последовательную замену')).to_have_count(0)
            transition.get_by_text('Условия и сведения о комплекте').click()
            expect(transition.get_by_text('отпечаток ключа выпуска',exact=False)).to_be_visible()
            transition.get_by_text('Условия и сведения о комплекте').click()
            page.screenshot(path=str(root/'react-ux-updater-empty-1002.png'),animations='disabled')
            # Fresh synthetic binding, signed kit metadata and ordinary storage policy.
            stamp=datetime.now(timezone.utc).isoformat()
            fixtures[ssh_path]={'state':'candidate','fingerprint':'SHA256:fixture','at':stamp,'probeState':'verified','lastProbe':stamp}
            fixtures[policy_path]={'persistence':{'decision':{'state':'ordinary-declared','allowed':True,'reason':'Подтверждён обычный диск'}}}
            fixtures['admin/agents']=[{**station,'online':True,'serviceOnline':True}]
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(transition.locator('.station-picker')).to_be_visible(timeout=9000)
            check=transition.get_by_role('button',name='Проверить выбранные ПК')
            expect(check).to_be_disabled()
            transition.locator('.station-option').get_by_role('checkbox').check()
            expect(check).to_be_enabled()
            check.click()
            expect(transition.get_by_text('Готов к подтверждению',exact=True)).to_be_visible()
            consent=transition.get_by_role('checkbox',name='Подтверждаю замену только Updater в свободное окно обслуживания.')
            apply=transition.get_by_role('button',name='Запустить последовательную замену')
            expect(apply).to_be_disabled()
            for width,height in ((1002,778),(992,450),(390,844)):
                page.set_viewport_size({'width':width,'height':height})
                consent.scroll_into_view_if_needed()
                expect(consent).to_be_enabled()
                label=consent.locator('xpath=..')
                assert label.evaluate("""el=>{const box=el.querySelector('input').getBoundingClientRect(),text=el.querySelector('span').getBoundingClientRect();return box.right<=text.left&&Math.abs(box.top-text.top)<8}""")
                assert page.evaluate('document.documentElement.scrollWidth<=innerWidth+2')
                if width==992:
                    assert page.evaluate('document.documentElement.scrollHeight<=innerHeight+2')
                    assert transition.locator('.transition-body').evaluate('el=>el.clientHeight>0')
                    apply.scroll_into_view_if_needed()
                    assert apply.evaluate('el=>{const r=el.getBoundingClientRect();return r.top>=0&&r.bottom<=innerHeight+1}')
                page.screenshot(path=str(root/f'react-ux-updater-consent-{width}.png'),animations='disabled')
            consent.focus()
            consent.press('Space')
            expect(consent).to_be_checked()
            expect(apply).to_be_enabled()
            before_manual=len(commands)
            page.evaluate('window.reviewAction=true')
            apply.click()
            confirmation=page.get_by_role('dialog')
            expect(confirmation).to_contain_text('Заменить Updater на 1 ПК последовательно')
            confirmation.get_by_role('button',name='Отмена').click()
            page.evaluate('window.reviewAction=false')
            assert len(commands)==before_manual
            # Open from the other deployment tab at the short viewport directly,
            # then recheck and navigate to the action by keyboard.
            page.set_viewport_size({'width':992,'height':450})
            page.get_by_role('tab',name='Восстановление',exact=True).click()
            page.get_by_role('tab',name='Переход Updater',exact=True).click()
            transition.locator('.station-option').get_by_role('checkbox').check()
            transition.get_by_role('button',name='Проверить выбранные ПК').click()
            expect(transition.get_by_text('Готов к подтверждению',exact=True)).to_be_visible()
            assert transition.locator('.transition-body').evaluate('el=>el.clientHeight>0')
            evidence_row=transition.get_by_role('row').filter(has_text='Готов к подтверждению')
            evidence_row.scroll_into_view_if_needed()
            assert evidence_row.evaluate('el=>{const r=el.getBoundingClientRect(),p=el.closest(".updater-transition").getBoundingClientRect();return r.top>=p.top-1&&r.bottom<=p.bottom+1}')
            page.screenshot(path=str(root/'react-ux-updater-proof-992-450.png'),animations='disabled')
            consent=transition.get_by_role('checkbox',name='Подтверждаю замену только Updater в свободное окно обслуживания.')
            apply=transition.get_by_role('button',name='Запустить последовательную замену')
            consent.focus()
            consent.press('Space')
            expect(apply).to_be_enabled()
            consent.press('Tab')
            expect(apply).to_be_focused()
            assert apply.evaluate('el=>{const r=el.getBoundingClientRect();return r.top>=0&&r.bottom<=innerHeight+1}')
            assert page.evaluate('document.documentElement.scrollHeight<=innerHeight+2')
            page.screenshot(path=str(root/'react-ux-updater-direct-992-450.png'),animations='disabled')
            assert len(commands)==before_manual
            page.get_by_role('tab',name='Восстановление',exact=True).click()
            repair=page.locator('.release-workspace .settings-form')
            accept=repair.get_by_role('checkbox',name='Принимаю, что при откате могут вернуться повреждённые исходные файлы.')
            expect(accept).to_be_disabled()
            for width,height in ((997,580),(390,844)):
                page.set_viewport_size({'width':width,'height':height})
                accept.scroll_into_view_if_needed()
                label=accept.locator('xpath=..')
                assert label.evaluate("""el=>{const box=el.querySelector('input').getBoundingClientRect();const r=document.createRange();r.selectNodeContents(el);const fragments=[...r.getClientRects()].filter(x=>x.width>20);return fragments.some(x=>x.left>=box.right&&Math.abs(x.top-box.top)<10)}""")
                assert page.evaluate('document.documentElement.scrollWidth<=innerWidth+2')
                if width>850:
                    assert page.evaluate('document.documentElement.scrollHeight<=innerHeight+2')
                    action=repair.get_by_role('button',name='Назначить восстановление')
                    assert action.evaluate('e=>e.getBoundingClientRect().bottom<=innerHeight+1')
                    assert repair.get_by_role('heading').evaluate('e=>e.getBoundingClientRect().top>=0')
                page.screenshot(path=str(root/f'react-ux-recovery-consent-{width}.png'),animations='disabled')
            fixtures['admin/deployment/remote'],fixtures['admin/agents'],fixtures['admin/releases']=old_remote,old_agents,old_releases
            if old_ssh is None: fixtures.pop(ssh_path,None)
            else: fixtures[ssh_path]=old_ssh
            if old_policy is None: fixtures.pop(policy_path,None)
            else: fixtures[policy_path]=old_policy
            page.set_viewport_size({'width':1440,'height':850})
            page.evaluate("location.hash='stations'")
            # Actual admin deployment route, not a component left unreachable behind an alias.
            previous_agents,previous_releases=fixtures['admin/agents'],fixtures['admin/releases']
            stamp=datetime.now(timezone.utc);finished=(stamp-timedelta(seconds=10)).isoformat();fresh_stamp=stamp.isoformat()
            rollout_ids=[f'{n:032x}' for n in range(181,185)]
            confirmed={**station,'id':rollout_ids[0],'name':'LAB-OK','online':True,'serviceOnline':True,'lastSeen':fresh_stamp,'serviceLastSeen':fresh_stamp,'snapshot':{**station['snapshot'],'agentVersion':'1.4.10'},'serviceVersion':'1.4.10','jobs':[]}
            fixtures['admin/agents']=[confirmed,{**confirmed,'id':rollout_ids[1],'name':'LAB-WAIT','lastSeen':finished},{**confirmed,'id':rollout_ids[2],'name':'LAB-FAIL','serviceVersion':'1.4.1'},{**confirmed,'id':rollout_ids[3],'name':'LAB-OLD','serviceVersion':'1.4.1'}]
            idle_id='f'*32
            fixtures['admin/agents'].append({**confirmed,'id':idle_id,'name':'LAB-NO-TARGET'})
            fixtures['admin/station-compatibility/'+idle_id+'/policy']={'persistence':{'decision':{'state':'service-history-unsupported','allowed':False,'reason':'Для этой станции требуется обновление Service.'}}}
            fixtures['admin/agents/'+idle_id+'/legacy-transition']={'state':'disabled','target':'1.4.10','failures':0,'updatedAt':None,'detail':'Автоматический переход отключён политикой.','automatic':False,'canReset':False}
            def rollout_target(i,status,attempt=True):
                return dict(id=rollout_ids[i],version='1.4.10',state=status,detail='Синтетический отчёт',updated=finished,milestone='started' if status=='completed' else 'verified',attemptId=f'{i+123:032x}' if attempt else None,attemptConfirmed=attempt)
            fixtures['admin/releases']={'versions':['1.4.10'],'targets':[rollout_target(0,'completed'),rollout_target(1,'completed'),rollout_target(2,'failed'),rollout_target(3,'failed',False)]}
            safety_path='admin/station-compatibility/'+rollout_ids[2]+'/policy'
            fixtures[safety_path]={'policy':{'revision':0,'mode':'unknown'},'persistence':{'decision':{'allowed':False,'state':'event-history-unconfirmed','reason':'Свежая история UWF не подтверждена на Service и Updater. Для защищённой станции загрузка запрещена.'},'observation':{'version':'1.4.10','context':{'volumes':['C:']},'at':fresh_stamp},'approval':None}}
            state['rollout_fixture']=True
            before_rollout=len(commands)
            # Direct diagnostics link must follow the selected PC even without a route change.
            page.evaluate("id=>location.hash='releases?pc='+id",idle_id)
            expect(page.locator('.update-diagnosis')).to_contain_text('Service не передаёт историю UWF')
            page.evaluate("id=>location.hash='releases?pc='+id",rollout_ids[2])
            expect(page.locator('.update-diagnosis')).to_contain_text('История UWF не подтверждена')
            assert len(commands)==before_rollout
            page.evaluate("location.hash='releases'")
            expect(nav.locator('a[href="#admin"]')).to_have_attribute('aria-current','page')
            expect(page.get_by_role('tab',name='Обновления F5',exact=True)).to_have_attribute('aria-selected','true')
            expect(page.get_by_role('tab',name='Первое подключение',exact=True)).to_be_visible()
            expect(page.get_by_role('tab',name='Удалённая установка',exact=True)).to_be_visible()
            expect(page.get_by_role('tab',name='Назначить',exact=True)).to_have_count(0)
            rollout=page.locator('.release-workspace')
            expect(rollout.get_by_role('tab',name='Назначения',exact=True)).to_have_attribute('aria-selected','true')
            selector=rollout.get_by_role('combobox',name='Рабочая станция')
            selector.click()
            page.get_by_role('option',name='LAB-NO-TARGET',exact=False).click()
            expect(rollout.locator('.update-diagnosis')).to_contain_text('Service не передаёт историю UWF')
            expect(rollout.get_by_text('Для этой станции требуется обновление Service.')).to_be_visible()
            expect(rollout.get_by_text('Автоматический совместимый переход отключён',exact=True)).to_be_visible()
            expect(rollout.get_by_text('Автоматический переход отключён политикой.',exact=True)).to_be_visible()
            page.screenshot(path=str(root/'react-ux-rollout-legacy-disabled-1440.png'),full_page=True)
            expect(rollout.get_by_text('Для этого ПК назначения нет.',exact=False)).to_be_visible()
            selector.click()
            page.get_by_role('option',name='Все ПК',exact=True).click()
            ok=rollout.locator('.account-list article').filter(has_text='LAB-OK')
            waiting=rollout.locator('.account-list article').filter(has_text='LAB-WAIT')
            failed=rollout.locator('.account-list article').filter(has_text='LAB-FAIL')
            old=rollout.locator('.account-list article').filter(has_text='LAB-OLD')
            expect(ok).to_contain_text('Проверено после обновления')
            expect(waiting).to_contain_text('Ждём проверку после обновления')
            expect(failed.get_by_role('button',name='Повторить только этот ПК')).to_be_enabled()
            expect(old.get_by_role('button',name='Повторить только этот ПК')).to_have_count(0)
            expect(rollout.get_by_role('button',name='Повторить ошибки в выборке · 1')).to_be_enabled()
            for width in (320,390,1440):
                page.set_viewport_size({'width':width,'height':850})
                assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2'), width
                assert rollout.locator('.account-list article').evaluate_all('nodes=>nodes.every(e=>e.scrollWidth<=e.clientWidth+2)'),width
                assert rollout.locator(':scope > .ui-tabs').evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
                page.screenshot(path=str(root/f'react-ux-rollout-{width}.png'),full_page=True)
            failed.get_by_role('button',name='Проверить допуск').click()
            expect(rollout.locator('.update-diagnosis')).to_contain_text('История UWF не подтверждена')
            expect(rollout.get_by_text('Свежая история UWF не подтверждена на Service и Updater. Для защищённой станции загрузка запрещена.',exact=True)).to_be_visible()
            expect(rollout.get_by_text('Тома: C:',exact=False)).to_be_visible()
            assert not release_retry_requests and len(commands)==before_rollout
            page.screenshot(path=str(root/'react-ux-rollout-safety-1440.png'),full_page=True)
            automatic=fixtures[safety_path]['persistence']
            automatic['decision']={'allowed':True,'state':'event-corroborated-window','reason':'Вероятное отключение UWF по двум свежим наблюдениям. Сохранность каждого тома не измерена.','eventCorroborated':True,'until':(stamp+timedelta(minutes=5)).isoformat()}
            automatic['ssh']={'state':'likely-unprotected','observedAt':fresh_stamp}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(rollout.get_by_text('Автоматическая краткая сверка до',exact=False)).to_be_visible(timeout=15000)
            expect(rollout.get_by_text('Дополнительное SSH-наблюдение',exact=False)).to_be_visible()
            expect(rollout.get_by_text('Ручной допуск до',exact=False)).to_have_count(0)
            assert not release_retry_requests and len(commands)==before_rollout
            page.screenshot(path=str(root/'react-ux-rollout-safety-auto-1440.png'),full_page=True)
            automatic['decision']={'allowed':False,'state':'event-protection-warning','reason':'Свежая дополнительная SSH-проверка противоречит локальному отчёту. Допуск отозван.'}
            automatic['ssh']={'state':'conflict','observedAt':fresh_stamp}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(rollout.get_by_text('Свежая дополнительная SSH-проверка противоречит локальному отчёту. Допуск отозван.',exact=True)).to_be_visible(timeout=15000)
            expect(rollout.get_by_text('Автоматическая краткая сверка до',exact=False)).to_have_count(0)
            assert not release_retry_requests and len(commands)==before_rollout
            page.screenshot(path=str(root/'react-ux-rollout-safety-conflict-1440.png'),full_page=True)

            review_action(lambda:failed.get_by_role('button',name='Повторить только этот ПК').click(),'Повторить только 1 неудачных назначений','ПК не перезагружаются')
            expect(rollout.get_by_text('Повтор поставлен в очередь.',exact=False)).to_be_visible()
            assert len(release_retry_requests)==1 and len(commands)==before_rollout
            expect(failed.get_by_role('button',name='Повторить только этот ПК')).to_have_count(0)
            fixtures['admin/agents'],fixtures['admin/releases']=previous_agents,previous_releases
            fixtures.pop(safety_path,None);state.pop('rollout_fixture',None)
            # Legacy bookmarks return to stations. The mock rejects requests for retired APIs.
            page.evaluate("location.hash='langame-vpn'")
            page.get_by_role('heading',level=1,name='Рабочие станции',exact=True).wait_for()
            expect(page.get_by_label('API-токен LANGAME',exact=True)).to_have_count(0)
            expect(page.get_by_label('Файл переключателя VPN (.exe)')).to_have_count(0)
            page.evaluate("location.hash='stations?view=commands'")
            page.get_by_role('heading',name='Действия на ПК',exact=True).wait_for()
            picker=page.locator('.command-picker')
            picker.get_by_role('button',name='Сеть и подключения',exact=True).click()
            expect(picker.get_by_role('button',name='Сеть и подключения',exact=True)).to_have_attribute('aria-pressed','true')
            expect(picker.get_by_role('button',name='Переключить VPN (LANGAME)',exact=True)).to_have_count(0)
            expect(picker.get_by_role('button',name='Zapret и WARP',exact=True)).to_be_visible()
            # Preparation remains a compact report; routine jobs are not exposed as primary controls.
            prep_at=datetime.now(timezone.utc).isoformat()
            fixtures['admin/agents']=[station]
            fixtures['admin/agents/'+pcid+'/hardware']={'latest':{'at':prep_at,'sample':{
                'gpus':[],'disks':[],'volumes':[],'warnings':[],'preparationSupported':True,'preparationAutomatic':True,
                'preparationRecheck':{'stationId':pcid,'at':prep_at,'sshService':'running','sshPolicy':'unknown',
                    'board':'Fixture board','bios':'Fixture BIOS','wakeOnLan':'unknown','windowsWakeAdapters':[]}}},'history':[]}
            fixtures['admin/agents/'+pcid+'/legacy-transition']={'state':'not-required','target':'1.4.10','failures':0,'updatedAt':None,'detail':'Отдельный переход не требуется.','automatic':True,'canReset':False}
            page.evaluate("location.hash='hardware?pc="+pcid+"&section=preparation'")
            prep=page.locator('.preparation-overview')
            expect(prep.get_by_text('Отдельный совместимый переход не требуется',exact=True)).to_be_visible(timeout=15000)
            expect(prep.get_by_text('Отдельный переход не требуется.',exact=True)).to_be_visible()
            page.evaluate("location.hash='releases'")
            expect(page.get_by_role('tab',name='Обновления F5',exact=True)).to_be_visible()
            fixtures['admin/agents/'+pcid+'/legacy-transition']={'state':'quarantined','target':'1.4.10','failures':3,
                'updatedAt':prep_at,'detail':'Три подтверждённые неудачи перехода','automatic':True,'canReset':True}
            page.evaluate("location.hash='hardware?pc="+pcid+"&section=preparation'")
            prep=page.locator('.preparation-overview')
            expect(prep.get_by_text('Автоматическое обновление',exact=False)).to_be_visible(timeout=15000)
            expect(prep.get_by_text('Требуется ручной переход через ZIP',exact=True)).to_be_visible()
            expect(prep.get_by_text('подтверждённых неудач 3/3',exact=False)).to_be_visible()
            expect(prep.get_by_role('link',name='Ручной подписанный ZIP')).to_have_attribute('href','#deployment')
            expect(prep.get_by_role('button',name='Перепроверить конфигурацию',exact=True)).to_be_hidden()
            expect(prep.get_by_role('button',name='После проверки разрешить повтор',exact=True)).to_be_visible()
            for width in (1440,390,320):
                page.set_viewport_size({'width':width,'height':845})
                assert prep.evaluate('e=>e.scrollWidth<=e.clientWidth+2'),width
                page.screenshot(path=str(root/f'react-ux-preparation-auto-{width}.png'),full_page=True)
            page.set_viewport_size({'width':1440,'height':850})
            # Both station detail and preparation use the same supersession rule.
            fresh_prep=datetime.now(timezone.utc)
            observed_prep={**observation,'at':fresh_prep.isoformat(),'lastProbe':fresh_prep.isoformat(),
                'maintenance':{**old_maintenance},'console':None}
            fixtures[ssh_path]=observed_prep
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            prep_access=prep.locator('.prep-access')
            expect(prep_access).to_contain_text('Вход, GUID и права администратора подтверждены')
            expect(prep_access.locator('.ssh-maintenance')).to_have_count(0)
            fixtures[ssh_path]={**observed_prep,'probeState':'denied'}
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
            expect(prep_access.locator('.ssh-maintenance')).to_contain_text('Отчёт устарел.')
            fixtures[ssh_path]=old_ssh
            prep.get_by_text('Дополнительно · ручная перепроверка',exact=True).click()
            expect(prep.get_by_role('button',name='Перепроверить конфигурацию',exact=True)).to_be_enabled()
            page.get_by_role('button',name='Меню профиля').click()
            page.get_by_role('button',name='Выйти',exact=True).click()
            page.get_by_role('heading',name='Вход в F5 DeviceOps').wait_for()
            assert not state['active']
            assert sockets and not unexpected, unexpected
            assert not errors, errors
            browser.close()
    finally:
        server.shutdown()
        server.server_close()
print('PASS: React RC7 hashed assets, CSP, session, SignalR, 10 task destinations, grouped tabs, exact station selectors, Admin AI settings and dialogue, incident and guest AI fixtures, batch request, NAS discovery, full screen, 2D/3D charts and cards, responsive keyboard navigation, reduced motion and logout')
