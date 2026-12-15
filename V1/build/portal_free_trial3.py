"""门户主页 → 精确点击『免费试用版』卡片的『开始』→ 等待注册表单 → 常驻。"""
import time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

def ev(s, js, tries=12, sleep=2):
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
        t = ev(page, "document.body ? document.body.innerText : ''", tries=2, sleep=1)
        if "免费试用" in t:
            break
    clicked = page.evaluate("""
        (() => {
            const els = Array.from(document.querySelectorAll('button, a, [role=button]'));
            for (const el of els) {
                const t = (el.innerText || '').trim();
                if (t !== '开始') continue;
                let p = el;
                for (let i = 0; i < 10 && p; i++) {
                    p = p.parentElement;
                    if (p && p.innerText && p.innerText.includes('免费试用版')) {
                        el.click();
                        return p.innerText.slice(0, 120);
                    }
                }
            }
            return '';
        })()""")
    print("点击卡片:", clicked, flush=True)
    for i in range(25):
        time.sleep(4)
        print(f"[{i*4}s] {page.url[:120]}", flush=True)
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
