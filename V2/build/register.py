"""在已登录的 Azure 门户中自动完成应用注册，打印 Application (client) ID。
步骤：应用注册列表 → 新注册 → 名称 + 仅个人 Microsoft 账户 → 注册
→ 身份验证 → 允许公共客户端流=是 → 保存 →activated 概述读取 Client ID。
"""
import re, sys, time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"
APP_NAME = "CubeLauncher"
OUT_FILE = r"E:\高中作业\CubeLauncher\artifacts\client_id.txt"

def log(*a): print(*a, flush=True)

def react_frame(page, timeout_ms=30000):
    """找到门户的 React blade iframe。"""
    deadline = time.time() + timeout_ms / 1000
    while time.time() < deadline:
        for f in page.frames:
            if "reactblade" in f.url:
                return f
        time.sleep(1)
    raise RuntimeError("找不到门户 blade iframe")

def dismiss_popups(page):
    for sel in ["button:has-text('跳过')", "button:has-text('以后再说')",
                "button:has-text('知道了')", "button:has-text('关闭')",
                "button:has-text('取消')", "button:has-text('Got it')"]:
        try:
            el = page.query_selector(sel)
            if el and el.is_visible():
                el.click(timeout=1500)
                log("关闭弹窗:", sel)
        except Exception:
            pass

def click_text(scope, texts, timeout_ms=20000):
    deadline = time.time() + timeout_ms / 1000
    while time.time() < deadline:
        for t in texts:
            try:
                el = scope.locator(f"text={t}").first
                if el.count() > 0 and el.is_visible():
                    el.click(timeout=2000)
                    log("点击:", t)
                    return True
            except Exception:
                pass
        time.sleep(1)
    return False

def cmd_register():
    with sync_playwright() as pw:
        ctx = pw.chromium.launch_persistent_context(
            PROFILE, channel="msedge", headless=False,
            ignore_default_args=["--enable-automation"])
        page = ctx.pages[0] if ctx.pages else ctx.new_page()

        log("1) 打开应用注册列表…")
        page.goto("https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade")
        time.sleep(10)
        dismiss_popups(page)
        try:
            page.keyboard.press("Escape")
        except Exception:
            pass
        frame = react_frame(page)
        log("blade 就绪:", frame.url[:80])

        if not click_text(frame, ["新注册", "新增注册", "New registration"]):
            log("BODY:", frame.evaluate("document.body.innerText.slice(0,800)"))
            raise RuntimeError("找不到 新注册 按钮")

        log("2) 填写注册表单…")
        frame = react_frame(page)
        time.sleep(4)
        # 名称输入框
        name_input = None
        for sel in ["input[aria-label*='名称']", "input[placeholder*='名称']",
                    "input[aria-label*='Name']", "input[name='displayName']"]:
            el = frame.query_selector(sel)
            if el:
                name_input = el
                break
        if name_input is None:
            inputs = frame.query_selector_all("input[type='text'], input:not([type])")
            name_input = inputs[0] if inputs else None
        if name_input is None:
            raise RuntimeError("找不到名称输入框")
        name_input.fill(APP_NAME)
        log("名称 =", APP_NAME)

        # 账户类型：仅个人 Microsoft 账户
        if not click_text(frame, ["仅个人 Microsoft 账户", "Personal Microsoft accounts only",
                                  "仅个人Microsoft账户"]):
            # 可能默认就是该选项；记录当前电台状态
            radios = frame.evaluate(
                "Array.from(document.querySelectorAll('label')).map(l=>l.innerText).slice(0,20)")
            log("可见 label:", radios)

        # 提交
        if not click_text(frame, ["注册", "Register"], timeout_ms=10000):
            raise RuntimeError("找不到 注册 按钮")
        log("已提交注册，等待创建…")
        time.sleep(20)
        dismiss_popups(page)

        log("3) 读取应用程序(客户端)ID…")
        text = ""
        for _ in range(10):
            frame = react_frame(page)
            text = frame.evaluate("document.body.innerText")
            m = re.search(r"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", text)
            if m:
                break
            time.sleep(4)
        m = re.search(r"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", text)
        if not m:
            log("BODY:", text[:1200])
            raise RuntimeError("读不到 Client ID")
        client_id = m.group(0)
        log("CLIENT_ID:", client_id)

        log("4) 打开 身份验证 设置公共客户端流…")
        page.goto("https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/AuthenticationBlade")
        time.sleep(10)
        # 身份验证 blade 需要展示当前应用；门户通常会记住最近应用。若显示"选择应用"列表，点击 CubeLauncher。
        frame = react_frame(page)
        click_text(frame, [APP_NAME], timeout_ms=8000)
        time.sleep(6)
        frame = react_frame(page)
        # 允许公共客户端流 -> 是
        if not click_text(frame, ["允许公共客户端流", "Allow public client flows"]):
            log("身份验证页 BODY:", frame.evaluate("document.body.innerText.slice(0,1000)"))
        time.sleep(3)
        # “是”开关
        toggled = click_text(frame, ["是", "Yes"], timeout_ms=8000)
        time.sleep(2)
        saved = click_text(frame, ["保存", "Save"], timeout_ms=8000)
        time.sleep(5)
        log("公共客户端流设置: toggle=%s save=%s" % (toggled, saved))

        with open(OUT_FILE, "w", encoding="utf-8") as f:
            f.write(client_id)
        log("DONE client_id 已写入", OUT_FILE)
        ctx.close()
        return 0

if __name__ == "__main__":
    try:
        sys.exit(cmd_register())
    except Exception as e:
        log("FAILED:", e)
        sys.exit(1)
