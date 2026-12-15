"""打开 Azure 免费账户页并保持窗口常驻，不监控。"""
import time, sys
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    if "azure.microsoft.com" not in page.url:
        page.goto("https://azure.microsoft.com/zh-cn/free/", wait_until="domcontentloaded")
    print("已打开 Azure 免费账户页，窗口保持常驻", flush=True)
    try:
        while True:
            time.sleep(30)
    except KeyboardInterrupt:
        pass
