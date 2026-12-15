"""进入门户主页后通过全局搜索打开"应用注册"，再探查结构。"""
import time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    print("回到主页…")
    page.goto("https://portal.azure.com/#home")
    time.sleep(20)
    print("主页 URL:", page.url)
    # 找到顶部全局搜索框（aria-label 常为 '搜索资源、服务和文档'）
    search = None
    for sel in ["input[aria-label*='搜索资源']", "input[aria-label*='Search resources']",
                "input[placeholder*='搜索资源']", "input[placeholder*='Search resources']"]:
        search = page.query_selector(sel)
        if search:
            break
    if search is None:
        # 退化为任何可见的页面级 input
        for el in page.query_selector_all("input"):
            try:
                if el.is_visible():
                    search = el
                    break
            except Exception:
                pass
    if search is None:
        print("未找到搜索框")
    else:
        search.click()
        page.keyboard.type("应用注册", delay=60)
        time.sleep(6)
        # 点击搜索结果："应用注册"（服务）
        clicked = False
        for t in ["应用注册", "App registrations"]:
            try:
                el = page.locator(f"text={t}").first
                if el.count() > 0 and el.is_visible():
                    el.click(timeout=3000)
                    clicked = True
                    print("点击了搜索结果:", t)
                    break
            except Exception:
                pass
        if not clicked:
            print("没有可点的搜索结果")
    for i in range(10):
        time.sleep(5)
        urls = [f.url[:110] for f in page.frames]
        print(f"[{i*5}s] frames={len(urls)}")
        for u in urls:
            print("   ", u)
        if any("reactblade" in u or "sandbox" in u for u in urls):
            break
    print("TOP URL:", page.url)
    ctx.close()
