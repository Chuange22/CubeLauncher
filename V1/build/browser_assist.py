"""CubeLauncher Entra 应用注册辅助：打开已安装的 Edge，用户人工登录后自动完成应用注册。
用法:
  python browser_assist.py login     # 打开 Azure 门户，等待用户自己登录完成
  python browser_assist.py register  # 登录状态已在，自动创建应用注册并打印 Client ID
"""
import sys, time, json
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"
APP_NAME = "CubeLauncher"

def launch(pw):
    return pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        args=["--start-maximized"], ignore_default_args=["--enable-automation"],
    )

def cmd_login():
    with sync_playwright() as pw:
        ctx = launch(pw)
        page = ctx.pages[0] if ctx.pages else ctx.new_page()
        page.goto("https://portal.azure.com/#home")
        print("已打开 Azure 门户。请在浏览器窗口里自己完成登录（我不会碰密码）。", flush=True)
        consecutive = 0
        for _ in range(240):  # 最多等 20 分钟
            time.sleep(5)
            try:
                url = page.url
                ok = url.startswith("https://portal.azure.com") and \
                     "login.microsoftonline" not in url and \
                     page.query_selector(".fxs-topbar, #web_containerTopbar, [data-automation-id='topbar'], .fxs-portal-main") is not None
                consecutive = consecutive + 1 if ok else 0
            except Exception:
                consecutive = 0
                try:
                    ctx = launch(pw)
                    page = ctx.pages[0]
                except Exception:
                    pass
                continue
            print("当前URL:", url, "| 连续命中", consecutive, flush=True)
            if consecutive >= 2:
                print("LOGGED_IN", flush=True)
                ctx.close()
                return 0
        print("TIMEOUT_WAITING_LOGIN", flush=True)
        return 1

def main():
    cmd = sys.argv[1] if len(sys.argv) > 1 else "login"
    if cmd == "login":
        sys.exit(cmd_login())
    print("unknown command", file=sys.stderr)
    sys.exit(2)

if __name__ == "__main__":
    main()
