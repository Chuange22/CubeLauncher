"""打开 M365 开发者计划页，让用户自己填写加入表单，检测到拿到租户后退出。"""
import time, re, sys
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    page.goto("https://developer.microsoft.com/zh-cn/microsoft-365/dev-program")
    print("已打开 M365 开发者计划页。请按指引操作：")
    print("1) 页面若要求登录，登录你的微软账号（3683116695@qq.com）")
    print("2) 点 立即加入/Join now，填国家、公司等随便合理内容")
    print("3) 若让你选沙盒：选「即时沙盒/Instant sandbox」，设管理员用户名和密码")
    print('4) 完成设置后告诉我，或者说一声「拿到了」')
    print("")
    print("（此窗口先保持打开，检测到 *.onmicrosoft.com 域名的租户后我会自动继续）", flush=True)
    deadline = time.time() + 1800
    while time.time() < deadline:
        time.sleep(8)
        for p in ctx.pages:
            try:
                t = p.evaluate("document.body ? document.body.innerText : ''")
            except Exception:
                continue
            m = re.search(r"[a-z0-9\-]{4,}\.onmicrosoft\.com", t)
            if m:
                print("TENANT_FOUND:", m.group(0), flush=True)
                ctx.close()
                sys.exit(0)
    print("TIMEOUT", flush=True)
    sys.exit(1)
