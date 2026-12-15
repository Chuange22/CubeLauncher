"""在默认目录内重新注册 CubeLauncher，创建时选『仅个人 Microsoft 帐户』，
然后开启公共客户端流，输出新 Client ID。
"""
import json, re, sys, time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"
APP_NAME = "CubeLauncher"

def log(*a): print(*a, flush=True)

def ev(s, js, tries=15, sleep=2):
    last = None
    for _ in range(tries):
        try:
            return s.evaluate(js)
        except Exception as e:
            last = e
            time.sleep(sleep)
    raise RuntimeError(str(last))

def click_text(scope, texts, timeout_s=20):
    deadline = time.time() + timeout_s
    while time.time() < deadline:
        for t in texts:
            try:
                for el in scope.locator(f"text={t}").all():
                    try:
                        if el.is_visible():
                            el.click(timeout=2000)
                            log("点击:", t)
                            return True
                    except Exception:
                        continue
            except Exception:
                pass
        time.sleep(1)
    return False

def js_click_exact(scope, target, tries=6):
    for _ in range(tries):
        try:
            r = scope.evaluate("""(target => {
                for (const el of Array.from(document.querySelectorAll('*'))) {
                    if (el.children.length === 0 && (el.innerText || '').trim() === target) {
                        el.click(); return true;
                    }
                } return false; })()""", target)
            if r:
                return True
        except Exception:
            pass
        time.sleep(2)
    return False

def main():
    with sync_playwright() as pw:
        ctx = pw.chromium.launch_persistent_context(
            PROFILE, channel="msedge", headless=False,
            ignore_default_args=["--enable-automation"])
        page = ctx.pages[0] if ctx.pages else ctx.new_page()

        log("预热门户…")
        page.goto("https://portal.azure.com/#home", wait_until="domcontentloaded")
        for _ in range(30):
            time.sleep(4)
            t = ev(page, "document.body ? document.body.innerText : ''", tries=2, sleep=1)
            if "Microsoft Azure" in t and "主页" in t:
                break

        log("搜索 应用注册…")
        for el in page.query_selector_all("input"):
            try:
                al = el.get_attribute("aria-label") or ""
                if el.is_visible() and "搜索资源" in al:
                    el.click(); time.sleep(1); el.fill("应用注册"); break
            except Exception:
                continue
        time.sleep(5)
        click_text(page, ["应用注册"])
        time.sleep(12)

        log("点击 新注册…")
        if not click_text(page, ["新注册", "New registration"], timeout_s=30):
            log("正文:", ev(page, "document.body.innerText")[:500].replace("\n", " | "))
            raise RuntimeError("找不到 新注册")
        time.sleep(10)

        log("填名称 / 选仅个人账户…")
        filled = False
        for _ in range(20):
            for el in page.query_selector_all("input"):
                try:
                    if not el.is_visible() or not el.is_enabled():
                        continue
                    al = el.get_attribute("aria-label") or ""
                    if "名称" in al:
                        el.fill(APP_NAME)
                        log("名称已填")
                        filled = True
                        break
                except Exception:
                    continue
            if filled:
                break
            time.sleep(4)
        if not filled:
            raise RuntimeError("名称框未出现")

        clicked_radio = js_click_exact(page, "仅个人 Microsoft 帐户") or \
                        js_click_exact(page, "Personal Microsoft accounts only") or \
                        js_click_exact(page, "个人 Microsoft 帐户")
        log("账户类型点击:", clicked_radio)
        # dump 账户类型区确认
        labels = ev(page, "Array.from(document.querySelectorAll('label')).map(l=>l.innerText.trim()).filter(t=>t)")
        log("可见label:", labels)

        if not click_text(page, ["注册", "Register"], timeout_s=15):
            raise RuntimeError("找不到 注册 提交按钮")
        log("已提交注册…")
        time.sleep(25)

        log("读取 Client ID…")
        client_id = None
        for _ in range(12):
            allt = ""
            for f in page.frames:
                try:
                    allt += f.evaluate("document.body ? document.body.innerText : ''") + "\n"
                except Exception:
                    pass
            m = re.search(r"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", allt)
            if m:
                client_id = m.group(0)
                break
            time.sleep(5)
        if not client_id:
            raise RuntimeError("读不到 Client ID")
        log("NEW_CLIENT_ID:", client_id)

        log("开公共客户端流…")
        if not click_text(page, ["身份验证", "Authentication", "Authentication (Preview)"], timeout_s=20):
            raise RuntimeError("打开身份验证失败")
        time.sleep(12)
        t = ev(page, "document.body.innerText")
        log("身份验证页摘要:", t[:400].replace("\n", " | "))
        # “支持的帐户类型”应当已经是 个人 Microsoft 帐户
        log("支持类型含个人帐户:", "个人 Microsoft" in t.replace("\u200b",""))
        # 允许公共客户端流: 是
        ok_yes = click_text(page, ["是", "Yes"], timeout_s=10)
        time.sleep(3)
        ok_save = click_text(page, ["保存", "Save"], timeout_s=10)
        time.sleep(8)
        t2 = ev(page, "document.body.innerText")
        log("保存后摘要:", t2[:400].replace("\n", " | "))

        with open(r"E:\高中作业\CubeLauncher\artifacts\client_id.txt", "w") as f:
            f.write(client_id)
        log("DONE", client_id)
        return 0

try:
    sys.exit(main())
except Exception as e:
    log("FAILED:", e)
    sys.exit(1)
