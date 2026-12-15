"""最后一次重试 Azure 门户的创建租户 blade（会话已热），失败则转 M365 开发者计划页交给用户。"""
import time, sys
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

def ev(s, js, tries=10, sleep=2):
    last = None
    for _ in range(tries):
        try:
            return s.evaluate(js)
        except Exception as e:
            last = e
            time.sleep(sleep)
    raise RuntimeError(str(last))

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    page.goto("https://portal.azure.com/#home", wait_until="domcontentloaded")
    time.sleep(20)  # 充分热身
    page.goto("https://portal.azure.com/#create/Microsoft.AzureActiveDirectory", wait_until="domcontentloaded")
    for i in range(20):
        time.sleep(4)
        try:
            t = ev(page, "document.body.innerText", tries=2, sleep=1)
        except Exception:
            continue
        if "无权访问" in t or "401" in t:
            print("BLOCKED_401")
            break
        if ("创建" in t and ("租户" in t or "Azure Active Directory" in t)) or "基本信息" in t:
            print("BLADE_READY")
            print(t[:600].replace("\n", " | "))
            break
    else:
        print("UNKNOWN_STATE")
    # 无论结果如何都保持浏览器打开的下一动作由外层决定
    ctx.close()
