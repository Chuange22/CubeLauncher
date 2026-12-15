"""探查门户主页搜索框与搜索结果。
"""
import time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    page.goto("https://portal.azure.com/#home")
    time.sleep(18)
    inputs = page.evaluate("""Array.from(document.querySelectorAll('input'))
        .map(i => ({al: i.getAttribute('aria-label'), ph: i.placeholder, id: i.id,
                    cls: (i.className||'').slice(0,80), vis: !!(i.offsetParent)}))
        .filter(o => o.vis)""")
    print("visible inputs:", inputs)
    # 直接在可见 input 中找最像搜索框的
    target = None
    for el in page.query_selector_all("input"):
        try:
            al = (el.get_attribute("aria-label") or "")
            if not el.is_visible():
                continue
            if "搜索" in al or "search" in al.lower() or "搜索" in (el.get_attribute("placeholder") or ""):
                target = el
                print("选中搜索框 aria-label:", al)
                break
        except Exception:
            continue
    if target:
        target.click()
        time.sleep(1)
        target.fill("应用注册")
        time.sleep(8)
        # 结果列表文字
        text = page.evaluate("document.body.innerText.slice(0, 1500)")
        print("TOP TEXT after search:")
        print(text)
        items = page.evaluate("""Array.from(document.querySelectorAll('[role=option],[role=listbox] *,a,li'))
            .map(e => (e.innerText || '').trim()).filter(t => t.includes('注册')).slice(0,20)""")
        print("候选结果:", items)
    ctx.close()
