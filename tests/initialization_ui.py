"""Isolated wizard UI contract; no actual credentials, Telegram, NAS or Windows services."""
from datetime import datetime, timedelta, timezone
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Thread
import shutil
import tempfile
from playwright.sync_api import sync_playwright

root = Path(__file__).resolve().parents[1]
dist = root / 'src/F5.Web/dist'

class Handler(SimpleHTTPRequestHandler):
    def log_message(self, *args): pass
    def do_GET(self):
        if self.path == '/setup':
            self.path = '/react/index.html'
        super().do_GET()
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
            page = browser.new_page(viewport={'width': 1280, 'height': 850})
            errors, unexpected, calls = [], [], []
            page.on('pageerror', lambda e: errors.append(str(e)))
            page.expose_function('cspViolation', lambda message: errors.append(message))
            page.add_init_script("document.addEventListener('securitypolicyviolation',e=>window.cspViolation(e.violatedDirective))")
            token = 'A' * 64
            expiry = (datetime.now(timezone.utc) + timedelta(minutes=20)).isoformat()
            state = {'club': {'name': None, 'conflict': False}, 'owner': None,
                     'existingAccounts': 0, 'pin': None, 'https': None,
                     'ssh': {'client': 'missing', 'identity': 'missing', 'reason': 'fixture'},
                     'telegram': [], 'link': None, 'nas': None, 'storageLocal': True}
            def mock(route):
                path = route.request.url.split('/api/v1/', 1)[-1]
                calls.append(path)
                if path == 'setup/session':
                    assert route.request.post_data_json.get('code') in ('A'*32,'B'*32)
                    if route.request.post_data_json.get('code') != 'A' * 32:
                        return route.fulfill(status=401, json={'error': 'Неверный код'})
                    return route.fulfill(json={'token': token, 'expiresAt': expiry})
                if not path.startswith('setup/') or route.request.headers.get('authorization') != 'Bearer ' + token:
                    unexpected.append(path)
                    return route.fulfill(status=403, json={})
                if path == 'setup/state':
                    return route.fulfill(json=state)
                if path == 'setup/club':
                    assert route.request.post_data_json == {'name': 'Fixture', 'confirm': True}
                    state['club']['name'] = 'Fixture'
                    return route.fulfill(status=204, body='')
                if path == 'setup/owner':
                    assert route.request.post_data_json == {'login':'owner', 'name':'Owner', 'password':'abc123',
                                                            'repeatPassword':'abc123', 'existing':False, 'confirm':True}
                    state.update(owner={'id':'fixture', 'login':'owner', 'name':'Owner', 'telegramLinked':False}, existingAccounts=1)
                    return route.fulfill(status=204, body='')
                if path == 'setup/nas':
                    assert route.request.post_data_json == {'root': r'\\nas\club', 'user': 'fixture', 'password': 'fixture-secret', 'confirm': True}
                    state.update(nas=r'\\nas\club', storageLocal=False)
                    return route.fulfill(status=204, body='')
                if path == 'setup/nas/local':
                    assert route.request.post_data_json == {'confirm': True}
                    state.update(nas=None, storageLocal=True)
                    return route.fulfill(status=204, body='')
                if path == 'setup/check':
                    return route.fulfill(json={'ready': False, 'missing': ['https', 'nas']})
                if path == 'setup/complete':
                    return route.fulfill(status=409, json={'error': 'Обязательные проверки не завершены.', 'missing': ['https', 'nas']})
                unexpected.append(path)
                return route.fulfill(status=404, json={})
            page.route('**/api/**', mock)
            page.goto(f'http://127.0.0.1:{server.server_port}/setup')
            page.get_by_role('heading', name='Настройте F5 Server').wait_for()
            before_help=list(calls)
            page.get_by_text('Справка по первичной настройке',exact=True).click()
            expect_help=page.locator('.setup-help')
            assert expect_help.get_attribute('open') is not None
            assert 'не передавайте его в чат' in expect_help.inner_text()
            assert calls==before_help
            page.get_by_text('Справка по первичной настройке',exact=True).click()
            guide=page.locator('.setup-entry').inner_text()
            assert 'Linux' not in guide and 'Windows' in guide and 'клавишу C' in guide and 'в терминале' in guide
            page.get_by_label('Одноразовый код').fill('123')
            page.get_by_role('button', name='Подтвердить локальный доступ').click()
            page.get_by_role('alert').filter(has_text='32 шестнадцатеричных').wait_for()
            assert 'setup/session' not in calls
            code=page.get_by_label('Одноразовый код')
            def paste(value):
                code.evaluate('''(field,value)=>{
                    const data=new DataTransfer();
                    data.setData('text/plain',value);
                    field.dispatchEvent(new ClipboardEvent('paste',{clipboardData:data,bubbles:true,cancelable:true}));
                }''',value)
            paste('a'*33)
            assert not code.input_value() and 'setup/session' not in calls
            paste('a'*31+'z')
            assert not code.input_value() and 'setup/session' not in calls
            code.fill('b'*32)
            page.get_by_role('button', name='Подтвердить локальный доступ').click()
            page.get_by_role('alert').filter(has_text='Неверный код').wait_for()
            assert page.get_by_label('Одноразовый код').input_value() == ''
            paste(' \t'+'a'*32+' \r\n')
            assert code.input_value()=='A'*32
            page.get_by_role('button', name='Подтвердить локальный доступ').click()
            page.get_by_label('Название клуба', exact=True).fill('Fixture')
            page.get_by_text('Подтверждаю название клуба.', exact=True).click()
            page.get_by_role('button', name='Сохранить клуб').click()
            page.get_by_text('Клуб подтверждён.', exact=True).wait_for()
            page.get_by_role('button', name='4 Старший администратор').click()
            page.get_by_label('Логин', exact=True).fill('owner')
            page.get_by_label('Имя', exact=True).fill('Owner')
            password=page.get_by_label('Пароль', exact=True)
            repeat=page.get_by_label('Повтор пароля', exact=True)
            for field in (password,repeat):
                assert field.get_attribute('minlength')=='6' and field.get_attribute('maxlength')=='128'
                field.fill('abc12')
            page.get_by_text('Подтверждаю выбор старшего администратора.', exact=True).click()
            page.get_by_role('button',name='Подтвердить владельца').click()
            page.get_by_role('alert').filter(has_text='Минимум 6 символов').wait_for()
            assert 'setup/owner' not in calls
            password.fill('abc123')
            repeat.fill('abc456')
            page.get_by_role('button',name='Подтвердить владельца').click()
            page.get_by_role('alert').filter(has_text='Пароли не совпадают').wait_for()
            assert 'setup/owner' not in calls
            repeat.fill('abc123')
            page.get_by_role('button',name='Подтвердить владельца').click()
            page.get_by_text('Владелец подтверждён.', exact=True).wait_for()
            assert calls.count('setup/owner') == 1
            storage = page.get_by_role('button', name='8 Хранилище')
            storage.click()
            assert not page.get_by_label('Логин SMB',exact=True).count()
            page.get_by_role('button', name='Продолжить без NAS').click()
            page.get_by_role('button', name='Проверить готовность').click()
            page.get_by_text('✕ Диск сервера', exact=True).wait_for()
            assert not any(path.startswith('setup/nas') for path in calls)
            storage.click()
            page.get_by_role('button', name='Подключить NAS').click()
            root_field=page.get_by_label('UNC-путь',exact=True)
            assert root_field.get_attribute('placeholder') == r'\\nas\club'
            root_field.fill(r'\\\\nas\\club')
            page.get_by_label('Логин SMB',exact=True).fill('fixture')
            page.get_by_label('Пароль SMB',exact=True).fill('fixture-secret')
            page.get_by_text('Подтверждаю сетевой ресурс и реквизиты.',exact=True).click()
            page.get_by_role('button',name='Проверить и сохранить NAS').click()
            page.get_by_role('alert').filter(has_text='только сервер и имя общей папки').wait_for()
            assert 'setup/nas' not in calls
            root_field.fill(r'\\nas\club')
            page.get_by_role('button',name='Проверить и сохранить NAS').click()
            page.get_by_text('NAS проверен и сохранён.', exact=True).wait_for()
            page.get_by_role('button',name='Продолжить с NAS').click()
            assert 'setup/nas/local' not in calls
            page.get_by_role('button', name='Проверить готовность').click()
            page.get_by_text('Есть незавершённые проверки.', exact=True).wait_for()
            page.get_by_text('✕ NAS', exact=True).wait_for()
            storage.click()
            switch = page.get_by_role('button', name='Перейти на диск сервера')
            confirm = page.get_by_role('dialog', name='Подтверждение действия')
            switch.click()
            confirm.get_by_text('Перейти на диск сервера?', exact=False).wait_for()
            confirm.get_by_role('button', name='Отмена', exact=True).click()
            assert 'setup/nas/local' not in calls
            switch.click()
            confirm.get_by_role('button', name='Подтвердить', exact=True).click()
            page.get_by_role('button', name='Продолжить без NAS').click()
            assert calls.count('setup/nas/local') == 1
            page.get_by_text('Подтверждаю завершение настройки. Сервер выполнит окончательную проверку.', exact=True).click()
            page.get_by_role('button', name='Завершить инициализацию').click()
            page.get_by_role('alert').filter(has_text='Обязательные проверки не завершены.').wait_for()
            assert page.url.endswith('/setup')
            assert page.evaluate('localStorage.length + sessionStorage.length') == 0
            page.set_viewport_size({'width': 360, 'height': 760})
            assert page.evaluate('document.documentElement.scrollWidth <= innerWidth + 1')
            page.get_by_role('button', name='Закрыть сеанс').click()
            page.get_by_role('heading', name='Настройте F5 Server').wait_for()
            assert not unexpected, unexpected
            assert not errors, errors
            assert 'setup/complete' in calls
            browser.close()
    finally:
        server.shutdown()
        server.server_close()
print('PASS: setup wizard, isolated session, server refusal, responsive layout and strict CSP')
