"""探查 Entra 管理中心左侧导航，逐层展开找到 管理租户。"""
import time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

def ev(scope, js, tries=10, sleep=2):
    for _ in range(tries):
        try:
            return scope.evaluate(js)
        except Exception:
            time.sleep(sleep)
    return ""

def click_text(scope, texts, timeout_s=15):
    deadline = time.time() + timeout_s
    while time.time() < deadline:
        for t in texts:
            try:
                for el in scope.locator(f"text={t}").all():
                    try:
                        if el.is_visible():
                            el.click(timeout=2000)
                            return t
                    except Exception:
                        continue
            except Exception:
                pass
        time.sleep(1)
    return None

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    page.goto("https://entra.microsoft.com/#home")
    time.sleep(15)
    print("URL:", page.url)

    nav = ev(page, """Array.from(document.querySelectorAll('nav a, [role=navigation] a, .fxs-sidebar a, a'))
        .map(a => a.innerText.trim()).filter(t => t && t.length < 30).slice(0, 60)""")
    print("导航候选:", nav)

    r = click_text(page, ["标识", "Identity"])
    print("点击 标识:", r)
    time.sleep(6)
    r = click_text(page, ["概述", "Overview"])
    print("点击 概述:", r)
    time.sleep(10)
    t = ev(page, "document.body.innerText")
    print("正文摘要:", t[:700].replace("\n", " | "))
    links = ev(page, """Array.from(document.querySelectorAll('a,button'))
        .map(a => (a.innerText || a.getAttribute('aria-label') || '').trim())
        .filter(t => t.includes('租户') || t.includes('tenant') || t.includes('TENANT'))
        .slice(0, 20)""")
    print("含'租户'控件:", links)
    ctx.close()
