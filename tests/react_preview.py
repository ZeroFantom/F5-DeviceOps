"""Static React preview, strict CSP and isolated fake API. No real credentials."""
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
            errors = []
            page.on('pageerror', lambda e: errors.append(str(e)))
            page.expose_function('cspViolation', lambda message: errors.append(message))
            page.add_init_script("document.addEventListener('securitypolicyviolation',e=>window.cspViolation(e.violatedDirective+' '+e.blockedURI))")
            token = 'f5-session:fixture'
            expires = (datetime.now(timezone.utc) + timedelta(minutes=30)).isoformat()
            session = {'token': token, 'role': 'admin', 'expiresAt': expires, 'name': 'Fixture'}
            def mock(route):
                path = route.request.url.split('?')[0].split('/api/v1/', 1)[1]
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
                assert method == 'GET'
                assert route.request.headers.get('authorization') == 'Bearer ' + token
                if not state['active']: return route.fulfill(status=401)
                if path == 'admin/agents':
                    return route.fulfill(json=[{'id':'one','name':'LAB-01','club':'Fixture','online':True,'serviceOnline':True}])
                if path == 'admin/operations':
                    return route.fulfill(json=[{'id':'op','kind':'fixture','status':'completed','stage':'Готово'}])
                if path == 'admin/events':
                    return route.fulfill(json=[{'id':'event','kind':'audit','message':'Fixture event'}])
                return route.fulfill(status=404)
            state = {'active': False}
            page.route('**/api/**', mock)
            page.goto(f'http://127.0.0.1:{server.server_port}/react/')
            page.get_by_role('heading', name='Вход в F5 DeviceOps').wait_for()
            page.locator('input[name=login]').fill('fixture')
            page.locator('input[name=secret]').fill('test-only')
            page.get_by_role('button', name='Войти').click()
            page.get_by_text('LAB-01', exact=True).wait_for()
            assert page.locator('nav a').count() == 16
            assert page.locator('nav a').evaluate_all("nodes=>nodes.every(n=>n.querySelectorAll('svg').length===1 && ['none','normal'].includes(getComputedStyle(n,'::before').content))")
            assert page.locator('nav').evaluate("n=>getComputedStyle(n).scrollbarWidth==='none'")
            page.get_by_role('textbox', name='Поиск').fill('missing')
            page.get_by_text('Нет данных по текущему фильтру.').wait_for()
            page.get_by_role('textbox', name='Поиск').fill('')
            page.get_by_text('LAB-01', exact=True).wait_for()
            page.screenshot(path=str(root/'react-preview.png'), full_page=True)
            page.get_by_role('link', name='Центр операций').click()
            page.get_by_text('completed · Готово').wait_for()
            page.get_by_role('link', name='Журнал событий').click()
            page.get_by_text('Fixture event').wait_for()
            page.get_by_role('link', name='Хранилище').click()
            assert page.get_by_role('link', name='Открыть раздел').get_attribute('href') == '/#storage'
            page.reload()
            page.get_by_role('button', name='Выйти').wait_for()
            page.set_viewport_size({'width':390,'height':844})
            page.get_by_role('button', name='Разделы').click()
            page.get_by_role('link', name='Рабочие станции').click()
            page.get_by_text('LAB-01', exact=True).wait_for()
            assert page.locator('nav').is_hidden()
            assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+2')
            page.get_by_role('button', name='Выйти').click()
            page.get_by_role('heading', name='Вход в F5 DeviceOps').wait_for()
            assert not state['active']
            assert not errors, errors
            browser.close()
    finally:
        server.shutdown()
        server.server_close()
print('PASS: React preview build, hashed assets, CSP, session, 16 single-icon routes, three read-only pages, mobile and logout')
