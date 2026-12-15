"""诊断 v2：等待页面稳定后读取页面状态。"""
import time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    if "portal.azure" not in page.url and "login.microsoft" not in page.url:
        page.goto("https://portal.azure.com/#home")
    last_url = None
    stable = 0
    for i in range(24):  # 最多 2 分钟
        time.sleep(5)
        try:
            url = page.url
        except Exception:
            continue
        print(f"[{i}] {url}")
        if url == last_url:
            stable += 1
        else:
            stable = 0
        last_url = url
        if stable >= 2:
            break
    print("FINAL_URL:", page.url)
    print("TITLE:", page.title())
    for attempt in range(3):
        try:
            text = page.evaluate(
                "document.body ? document.body.innerText.slice(0, 3000) : '(no body)'")
            print("BODY:")
            print(text)
            break
        except Exception as e:
            print("读取失败，重试:", e)
            time.sleep(5)
    for f in page.frames:
        print("FRAME:", f.url[:200])
    ctx.close()
