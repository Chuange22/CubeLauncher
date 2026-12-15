"""打开 M365 开发者计划控制面板并读取状态。"""
import time, re
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

def ev(s, js, tries=8, sleep=2):
    for _ in range(tries):
        try:
            return s.evaluate(js)
        except Exception:
            time.sleep(sleep)
    return ""

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    page.goto("https://developer.microsoft.com/zh-cn/microsoft-365/profile", wait_until="domcontentloaded")
    for i in range(20):
        time.sleep(4)
        t = ev(page, "document.body ? document.body.innerText : ''", tries=2, sleep=1)
        if len(t) > 300:
            break
    print("URL:", page.url[:120])
    m = re.search(r"[a-z0-9\-]{4,}\.onmicrosoft\.com", t)
    print("ONMICROSOFT:", m.group(0) if m else "无")
    print("TEXT:")
    print(t[:1500])
    ctx.close()
