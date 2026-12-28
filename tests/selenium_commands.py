"""Run the built command panel with real Selenium against an isolated loopback API only."""

import json
import os
import shutil
import tempfile
from datetime import datetime, timezone
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Thread
from urllib.parse import urlsplit

from selenium import webdriver
from selenium.webdriver.chrome.service import Service
from selenium.webdriver.common.by import By
from selenium.webdriver.common.keys import Keys
from selenium.webdriver.support.ui import WebDriverWait

pc, other = 'a' * 32, 'b' * 32
old_job, new_job = 'c' * 32, 'd' * 32
action = 'app-open-tlauncher'
label = 'Открыть · TLauncher'
now = datetime.now(timezone.utc).isoformat()
station = dict(id=pc, name='LAB-01', club='Fixture', online=True, serviceOnline=True,
               desktopAppsReady=True, appsStatus='ready', lastSeen=now, serviceLastSeen=now,
               snapshot=dict(machine='LAB-01', os='Windows fixture', devices=[]),
               jobs=[dict(id=old_job, kind=action, state='completed', created=now, result='OLD JOB')])
second = {**station, 'id': other, 'name': 'LAB-02', 'jobs': []}
fixtures = {
    '/api/v1/admin/session': dict(accountId='1' * 32, token='f5-session:fixture', role='admin', name='Fixture'),
    '/api/v1/admin/agents': [station, second],
    '/api/v1/admin/station-groups': dict(revision=0, groups=[]),
    '/api/v1/admin/download-alerts': [],
}
requests = []
preparations = []
station['jobs'].insert(0, dict(id='e' * 32, kind='preparation-recheck', state='completed', created=now))


class Fixture(SimpleHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def reply(self, body):
        content = json.dumps(body).encode()
        self.send_response(200)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Cache-Control', 'no-store')
        self.send_header('Content-Length', str(len(content)))
        self.end_headers()
        self.wfile.write(content)

    def do_GET(self):
        path = urlsplit(self.path).path
        if path in fixtures:
            self.reply(fixtures[path])
        else:
            super().do_GET()

    def do_POST(self):
        if self.path == f'/api/v1/admin/agents/{pc}/hardware/preparation-recheck':
            preparations.append(json.loads(self.rfile.read(int(self.headers['Content-Length']))))
            self.reply([dict(id=pc, status='queued', jobId='f' * 32)])
            return
        if self.path != '/api/v1/admin/jobs/batch':
            self.send_error(404)
            return
        command = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        requests.append(command)
        if command['agentIds'] != [pc] or command['kind'] != action:
            self.send_error(400)
            return
        station['jobs'].append(dict(id=new_job, kind=action, state='completed', created=now, result='NEW JOB'))
        self.reply([dict(id=pc, status='queued', jobId=new_job)])


def verify(driver, origin):
    wait = WebDriverWait(driver, 18, poll_frequency=0.15)

    def visible(selector):
        return [e for e in driver.find_elements(By.CSS_SELECTOR, selector) if e.is_displayed()]

    def unique(selector):
        def read(_):
            matches = visible(selector)
            assert len(matches) <= 1, selector
            return matches[0] if matches else False
        return wait.until(read, selector)

    driver.get(origin + '/react/#stations?view=commands')
    panel = '#fleet-panel-commands'
    unique(panel)
    search = unique(panel + ' .command-picker input[type=search]')
    search.send_keys('инвентаризацию', Keys.ENTER)
    unique('.command-selection[data-command=inventory]')
    search.send_keys('SMART')
    unique('.command-card[aria-label=SMART]')
    assert not visible('.dispatch-action button') and not visible('.command-card[aria-pressed=true]')
    search.send_keys(Keys.CONTROL, 'a', Keys.NULL, 'TLauncher')
    unique(f'.command-card[data-command="{action}"]').click()
    submit = panel + ' .dispatch-action button'
    dialog = 'dialog.action-dialog[open]'
    unique(panel + ' .command-targets summary').click()
    unique(f'.station-option[data-station-id="{other}"] [role=checkbox]').click()
    unique(submit).click()
    wrong = unique(dialog + ' .dialog-message').text
    assert label in wrong and 'LAB-02' in wrong and 'LAB-01' not in wrong
    unique(dialog + ' .dialog-abort').click()
    assert not requests
    unique(f'.station-option[data-station-id="{pc}"] [role=checkbox]').click()
    unique(panel + ' .command-targets summary').click()

    # A fleet update during confirmation cannot silently change the target list.
    unique(submit).click()
    unique(dialog)
    second['online'] = False
    wait.until(lambda _: 'Агент не в сети' in unique('.batch-preflight').text)
    unique(dialog + ' .dialog-accept').click()
    wait.until(lambda _: not visible(dialog))
    unique('.feedback.error')
    assert not requests

    # Switching tabs must cancel the prompt even when the original tab is restored.
    tab = driver.current_window_handle
    unique(submit).click()
    unique(dialog)
    driver.switch_to.new_window('tab')
    driver.close()
    driver.switch_to.window(tab)
    wait.until(lambda _: not visible(dialog))
    assert not requests

    unique(submit).click()
    # Read twice without clicking. A single visible panel and exact IDs are required.
    def review():
        unique(panel)
        card = unique(panel + ' .command-card[aria-pressed=true]')
        inspector = unique(panel + ' .command-selection')
        launcher = unique(panel + ' .operations-inspector [role=combobox]')
        assert unique(submit).text == 'Выполнить · 1 ПК' and unique(submit).is_enabled()
        assert 'LAB-01' in unique(panel + ' .command-targets p').text
        message = unique(dialog + ' .dialog-message').text
        assert card.get_attribute('data-command') == inspector.get_attribute('data-command') == action
        assert label in card.text and label in inspector.text and launcher.text == 'TLauncher'
        assert 'Steam' not in message and label in message
        assert 'ПК: LAB-01\n' in message and 'Будут пропущены · LAB-02' in message
        return message

    assert review() == review()
    assert not requests
    unique(dialog + ' .dialog-accept').click()
    receipt = unique(f'.batch-result[data-station-id="{pc}"][data-state=completed]')
    assert len(requests) == 1 and requests[0]['agentIds'] == [pc] and requests[0]['kind'] == action
    assert receipt.get_attribute('data-job-id') == new_job and 'NEW JOB' in receipt.text
    assert 'OLD JOB' not in receipt.text
    driver.get(origin + '/react/#stations?pc=' + pc + '&tab=jobs')
    history = unique(f'.diagnostic-row[data-station-id="{pc}"][data-job-id="{new_job}"]')
    assert history.get_attribute('data-command') == action and 'NEW JOB' in history.text
    assert len(requests) == 1 and not preparations

    # An allowlisted repeat creates a new, explicit approval on the special route.
    unique('.diagnostic-row[data-command=preparation-recheck] button').click()
    unique(panel)
    assert not preparations
    assert unique(panel + ' .command-selection').get_attribute('data-command') == 'preparation-recheck'
    assert unique(panel + ' .command-targets p').text == 'LAB-01'
    unique(submit).click()
    prompt = unique(dialog + ' .dialog-message').text
    assert 'Проверить SSH, BIOS и WoL' in prompt and 'LAB-01' in prompt and 'LAB-02' not in prompt
    unique(dialog + ' .dialog-accept').click()
    unique('.batch-result[data-command=preparation-recheck]')
    assert preparations == [{'confirm': True}] and len(requests) == 1


with tempfile.TemporaryDirectory() as root:
    shutil.copytree(Path(__file__).resolve().parents[1] / 'src/F5.Web/dist', Path(root) / 'react')
    with ThreadingHTTPServer(('127.0.0.1', 0), partial(Fixture, directory=root)) as server:
        Thread(target=server.serve_forever, daemon=True).start()
        try:
            options = webdriver.ChromeOptions()
            options.binary_location = os.environ['CHROME']
            options.add_argument('--headless=new')
            options.add_argument('--window-size=1440,920')
            options.add_argument('--disable-background-networking')
            options.add_argument('--no-sandbox')  # Disposable Linux CI profile, loopback fixture only.
            with webdriver.Chrome(service=Service(os.environ['DRIVER']), options=options) as browser:
                verify(browser, 'http://127.0.0.1:' + str(server.server_port))
        finally:
            server.shutdown()
print('PASS: Selenium command selection, scope changes, focus loss and exact job history')
