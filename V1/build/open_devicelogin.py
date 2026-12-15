"""在已登录的 Edge profile 里打开 device login 页并保持窗口。"""
import time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"
with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    page.goto("https://login.microsoft.com/device", wait_until="domcontentloaded")
    print("device login 页已打开", flush=True)
    try:
        while True:
            time.sleep(30)
    except KeyboardInterrupt:
        pass
