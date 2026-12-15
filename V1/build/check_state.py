"""读取当前浏览器 profile 各标签页状态，判断 M365 流程卡在哪。"""
import time, re
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

def ev(s, js, tries=6, sleep=2):
    for _ in range(tries):
        try:
            return s.evaluate(js)
        except Exception:
            time.sleep(sleep)
    return "(evaluate失败)"

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    print("已打开的标签页:")
    for i, p in enumerate(ctx.pages):
        try:
            print(f"[{i}] {p.url[:120]}")
        except Exception:
            pass
    # 找到 dev-program / microsoft365 相关页
    target = None
    for p in ctx.pages:
        u = p.url
        if any(k in u for k in ["dev-program", "microsoft365", "developer.microsoft",
                                 "signup", "admin.microsoft", "portal.azure", "entra.microsoft"]):
            target = p
            break
    if target is None:
        target = ctx.pages[0]
    time.sleep(5)
    text = ev(target, "document.body ? document.body.innerText : ''")
    m = re.search(r"[a-z0-9\-]{4,}\.onmicrosoft\.com", text)
    print("TARGET_PAGE:", target.url[:150])
    print("ONMICROSOFT:", m.group(0) if m else "无")
    print("PAGE_TEXT（前1200字）:")
    print(text[:1200])
    ctx.close()
