"""在 blade iframe 内点击『免费试用版』卡片的『开始』→ 等注册表单 → 常驻。"""
import time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

CLICK_JS = """
(() => {
    const has = (el) => { let p = el; for (let i = 0; i < 12 && p; i++) {
        p = p.parentElement; if (p && p.innerText && p.innerText.includes('免费试用版')) return p.innerText.slice(0,120); } return ''; };
    const els = Array.from(document.querySelectorAll('button, a, [role=button]'));
    for (const el of els) {
        const t = (el.innerText || '').trim().replace(/\\s+/g, ' ');
        if (!t) continue;
        const ctx = has(el);
        if (ctx && t.includes('开始')) { el.click(); return ctx; }
    }
    return '';
})()"""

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
    page.goto("https://portal.azure.com/#home", wait_until="domcontentloaded")
    for i in range(25):
        time.sleep(4)
        found = False
        for f in page.frames:
            t = ev(f, "document.body ? document.body.innerText : ''", tries=2, sleep=1)
            if "免费试用版" in t:
                found = True
                break
        if found:
            break
    clicked = ""
    for f in page.frames:
        t = ev(f, "document.body ? document.body.innerText : ''", tries=2, sleep=1)
        if "免费试用版" not in t:
            continue
        clicked = ev(f, CLICK_JS, tries=3, sleep=2)
        if clicked:
            print("点击卡片:", clicked, flush=True)
            break
    if not clicked:
        print("未点到，当前帧:", [f.url[:90] for f in page.frames], flush=True)
    for i in range(25):
        time.sleep(4)
        if "signup.azure.com" in page.url:
            break
    print("落地:", page.url[:140], flush=True)
    t = ev(page, "document.body ? document.body.innerText : ''", tries=3, sleep=2)
    print("页面文字:", t[:500].replace("\n", " | "), flush=True)
    try:
        while True:
            time.sleep(30)
    except KeyboardInterrupt:
        pass
