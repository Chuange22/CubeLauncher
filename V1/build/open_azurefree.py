"""打开 Azure 免费账户注册页；保持窗口打开；用订阅页真实存在订阅作为完成判据。"""
import time, sys
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    page.goto("https://azure.microsoft.com/zh-cn/free/", wait_until="domcontentloaded")
    print("已打开 Azure 免费账户页（这个窗口不要关）", flush=True)
    deadline = time.time() + 3600
    while time.time() < deadline:
        time.sleep(30)
        try:
            probe = ctx.new_page()
            probe.goto("https://portal.azure.com/#view/Microsoft_Azure_Billing/SubscriptionsBlade",
                       wait_until="domcontentloaded", timeout=45000)
            time.sleep(12)
            t = probe.evaluate("document.body ? document.body.innerText : ''")
            has_sub = ("免费试用" in t and "没有可供显示的订阅" not in t
                       and "你没有可显示" not in t) or "Free Trial" in t or "现用现付" in t
            probe.close()
        except Exception:
            has_sub = False
        print("订阅检测:", "有" if has_sub else "无", flush=True)
        if has_sub:
            print("AZURE_SUBSCRIPTION_READY", flush=True)
            sys.exit(0)
    print("TIMEOUT", flush=True)
    sys.exit(1)
