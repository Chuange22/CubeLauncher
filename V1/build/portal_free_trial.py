"""从已登录的 Azure 门户主页点『Azure 免费试用版 开始』横幅，并常驻。"""
import time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

def ev(s, js, tries=10, sleep=2):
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
    page.goto("https://portal.azure.com/#home", wait_until="domcontentloaded")
    clicked = False
    for i in range(25):
        time.sleep(4)
        t = ev(page, "document.body ? document.body.innerText : ''", tries=2, sleep=1)
        if "免费试用" in t or "免费试用版" in t:
            # 找"免费试用"卡片附近的 开始 按钮
            for el in page.locator("button").all():
                try:
                    txt = (el.inner_text() or "").strip()
                    if txt == "开始" and el.is_visible():
                        el.click()
                        clicked = True
                        break
                except Exception:
                    continue
            if clicked:
                break
    print("已点击门户内免费试用入口:", clicked, flush=True)
    print("当前页:", page.url[:120], flush=True)
    try:
        while True:
            time.sleep(30)
    except KeyboardInterrupt:
        pass
