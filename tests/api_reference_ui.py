"""Mount the real API panel offline under production CSP, with no administrator login."""
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
import os
import json
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory
from threading import Thread
from urllib.parse import urlparse

from playwright.sync_api import expect, sync_playwright

root = Path(__file__).resolve().parents[1]
web = root / "src/F5.Web"
spec = (root / "src/F5.Server/wwwroot/openapi.json").read_text(encoding="utf-8")


class Handler(SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def end_headers(self):
        self.send_header("Content-Security-Policy", "default-src 'self'; style-src 'self'; script-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'")
        super().end_headers()


def build_reference(folder):
    """Bundle the panel with the production styles in their original order."""
    (folder / "index.html").write_text('<html lang="ru"><meta charset="utf-8"><div id="root"></div><script type="module" src="/mount.tsx"></script></html>', encoding="utf-8")
    main = (web / "src/main.tsx").read_text(encoding="utf-8")
    imports = re.findall(r"^import ['\"]\./([^'\"]+\.css)['\"]", main, re.M)
    assert imports
    entry = "\n".join(f"import '../src/{path}';" for path in imports)
    entry += """
import { createRoot } from 'react-dom/client';
import { ApiPanel } from '../src/features/docs/ApiPanel';
createRoot(document.getElementById('root')!).render(<ApiPanel/>);
"""
    (folder / "mount.tsx").write_text(entry, encoding="utf-8")
    subprocess.run(["node", str(web / "node_modules/vite/bin/vite.js"), "build", "--logLevel", "error"], cwd=folder, check=True)


def exercise(browser, url):
    expect.set_options(timeout=20000)
    page = browser.new_page(viewport={"width": 1180, "height": 780})
    errors, requests = [], []
    page.on("pageerror", lambda error: errors.append(str(error)))
    page.on("console", lambda msg: errors.append(msg.text) if "content security policy" in msg.text.lower() else None)

    def serve(route):
        path = urlparse(route.request.url).path
        if path == "/api/openapi.json":
            requests.append((route.request.method, path))
            return route.fulfill(body=spec, content_type="application/json")
        if path.startswith("/api/") or not route.request.url.startswith(url):
            errors.append(route.request.url)
            return route.abort()
        return route.continue_()

    page.route("**/*", serve)
    page.goto(url + "#api?operation=get_health")
    expect(page.locator(".ref-path code")).to_have_text("/api/health")
    page.get_by_role("button", name="Ответы", exact=True).click()
    page.get_by_text("Пример JSON", exact=True).click()
    expect(page.locator("pre")).to_contain_text('"status": "ok"')
    page.get_by_role("button", name="500", exact=True).click()
    expect(page.locator(".ref-detail")).to_contain_text("X-F5-Error-Id")
    page.get_by_label("HTTP-метод").select_option("post")
    page.get_by_label("Поиск API").fill("/admin/station-groups")
    expect(page.locator(".ref-list button")).to_have_count(1)
    expect(page.locator(".ref-path code")).to_have_text("/api/v1/admin/station-groups")
    page.get_by_role("button", name="Модель StationGroupUpdate").click()
    expect(page.locator(".ref-detail h2")).to_have_text("StationGroupUpdate")
    page.locator(".ref-detail summary").filter(has_text="groups").first.click()
    expect(page.locator(".ref-detail")).to_contain_text("agentIds")
    page.locator(".ref-detail .ref-link").filter(has_text="/api/v1/admin/station-groups").click()
    expect(page.locator(".ref-path code")).to_have_text("/api/v1/admin/station-groups")
    page.get_by_role("button", name="HTTP", exact=True).click()
    expect(page.locator("pre")).to_contain_text("POST /api/v1/admin/station-groups HTTP/1.1")
    expect(page.locator("pre")).to_contain_text("Authorization: Bearer {token}")
    page.get_by_role("button", name="OpenAPI", exact=True).click()
    expect(page.locator("pre")).to_contain_text("operationId")
    page.get_by_label("Поиск API").fill("no-such-route-404")
    expect(page.locator(".ref-detail")).to_contain_text("Совпадений нет")
    page.get_by_role("button", name="Сбросить фильтры").click()
    deprecated = next((path, op["operationId"]) for path, methods in json.loads(spec)["paths"].items() for op in methods.values() if isinstance(op, dict) and op.get("deprecated") and all(not isinstance(other, dict) or other.get("deprecated") for other in methods.values()))
    search = page.get_by_label("Поиск API")
    search.fill(deprecated[0])
    expect(page.locator(".ref-list button").filter(has_text=deprecated[0])).to_have_count(0)
    page.get_by_label("Архивные методы").check()
    search.fill(deprecated[0])
    expect(page.locator(".ref-list button").filter(has_text=deprecated[0]).first).to_be_visible()
    page.get_by_label("Архивные методы").uncheck()
    page.get_by_label("Раздел API").select_option(label="Состояние сервера")
    expect(page.locator(".ref-list button")).to_have_count(2)
    for width in [1400, 980, 600, 375]:
        page.set_viewport_size({"width": width, "height": 840})
        assert page.evaluate("document.documentElement.scrollWidth <= innerWidth"), width
    assert requests == [("GET", "/api/openapi.json")], requests
    assert not errors, errors
    page.close()


with TemporaryDirectory(dir=web) as temp:
    folder = Path(temp)
    build_reference(folder)
    handler = partial(Handler, directory=folder / "dist")
    with ThreadingHTTPServer(("127.0.0.1", 0), handler) as server:
        Thread(target=server.serve_forever, daemon=True).start()
        try:
            with sync_playwright() as playwright:
                browser = playwright.chromium.launch(headless=True, executable_path=os.getenv("F5_CHROMIUM"))
                exercise(browser, f"http://127.0.0.1:{server.server_port}/")
                browser.close()
        finally:
            server.shutdown()
print("PASS: offline API reference, navigation, examples, errors, local model links, responsive layout and read-only CSP")
