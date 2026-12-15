"""探查应用注册列表页结构。"""
import time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    page.goto("https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade")
    for i in range(12):
        time.sleep(5)
        urls = [f.url[:100] for f in page.frames]
        print(f"[{i*5}s] {len(page.frames)} frames: {urls}")
        if any("reactblade" in u or "sandbox" in u for u in urls):
            break
    time.sleep(10)
    print("TOP URL:", page.url)
    try:
        ready = page.evaluate("document.readyState")
        print("readyState:", ready)
    except Exception as e:
        print("eval err:", e)
    for i, f in enumerate(page.frames):
        print(f"FRAME[{i}]: {f.url[:160]}")
    for i, f in enumerate(page.frames):
        try:
            text = f.evaluate("document.body ? document.body.innerText.slice(0,600) : ''")
        except Exception as e:
            text = f"<err {e}>"
        if text and text.strip():
            print(f"--- FRAME[{i}] TEXT ---")
            print(text)
    # 列出按钮候选
    for i, f in enumerate(page.frames):
        try:
            btns = f.evaluate("""Array.from(document.querySelectorAll('button,[role=button],a'))
                .map(b => (b.innerText || b.ariaLabel || '').trim())
                .filter(t => t.length > 0).slice(0, 40)""")
        except Exception:
            continue
        if btns:
            print(f"--- FRAME[{i}] BUTTONS ---")
            for b in btns:
                print("  *", repr(b))
    ctx.close()
