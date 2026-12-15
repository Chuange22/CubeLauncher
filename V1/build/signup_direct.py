"""直接打开 Azure 免费试用注册表单（已登录会话）→ 常驻。"""
import time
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
    page.goto("https://signup.azure.com/signup?offer=ms-azr-0003p&l=zh-cn",
              wait_until="domcontentloaded")
    for i in range(20):
        time.sleep(4)
        t = ev(page, "document.body ? document.body.innerText : ''", tries=2, sleep=1)
        if len(t) > 200:
            break
    print("落地:", page.url[:140], flush=True)
    print("页面文字:", t[:600].replace("\n", " | "), flush=True)
    try:
        while True:
            time.sleep(30)
    except KeyboardInterrupt:
        pass
