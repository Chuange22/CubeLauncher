"""打开门户主页 → 点击『免费试用版 开始』→ 等待跳到注册表单 → 常驻。"""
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
    print("门户主页打开", flush=True)
    # 等主页横幅出现
    for i in range(30):
        time.sleep(4)
        t = ev(page, "document.body ? document.body.innerText : ''", tries=2, sleep=1)
        if "免费试用" in t:
            break
    else:
        print("主页无免费试用横幅; 当前页:", page.url[:120], flush=True)
    # 点击所有可见且文字恰为"开始"的按钮中，位于免费试用卡片附近的那个。
    clicked = False
    buttons = page.locator("button").all()
    for el in buttons:
        try:
            if el.is_visible() and (el.inner_text() or "").strip() == "开始":
                # 向上找父卡片是否包含"免费试用版"
                inside = el.evaluate(
                    "e => e.closest('a,div') ? (e.closest('a') ? e.closest('a').innerText : (e.parentElement.parentElement ? e.parentElement.parentElement.innerText : '')) : ''") or ""
                card = el.evaluate("e => {let p = e; for(let i=0;i<6 && p;i++){p=p.parentElement; if(p && p.innerText && p.innerText.includes('免费试用')) return p.innerText;} return '';}") or ""
                if "免费试用" in card or "试用" in inside:
                    el.click()
                    clicked = True
                    print("点击了『开始』", flush=True)
                    break
        except Exception:
            continue
    if not clicked:
        # 兜底：文本匹配 '免费试用版' 区域任意可点元素
        for el in page.locator("text=免费试用").all():
            try:
                if el.is_visible():
                    el.click()
                    print("点击了『免费试用』文本", flush=True)
                    clicked = True
                    break
            except Exception:
                continue
    # 等注册表单出现（signup.azure.com）
    for i in range(20):
        time.sleep(4)
        if "signup.azure.com" in page.url:
            break
    print("落地页:", page.url[:140], flush=True)
    t = ev(page, "document.body ? document.body.innerText : ''", tries=3, sleep=2)
    print("页面文字:", t[:400].replace("\n", " | "), flush=True)
    try:
        while True:
            time.sleep(30)
    except KeyboardInterrupt:
        pass
