"""从 CubeLauncher 应用页：JS 精确点击左侧『清单』→ Monaco 修改 → 保存 → 回读。"""
import json, sys, time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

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

CLICK_NAV = """
(item => {
    const els = Array.from(document.querySelectorAll('a, li, button, span'));
    for (const el of els) {
        const t = (el.innerText || '').trim();
        if (t === item) { el.click(); return true; }
    }
    return false;
})"""

NAV_ITEM = "清单"

def main():
    with sync_playwright() as pw:
        ctx = pw.chromium.launch_persistent_context(
            PROFILE, channel="msedge", headless=False,
            ignore_default_args=["--enable-automation"])
        page = ctx.pages[0] if ctx.pages else ctx.new_page()
        page.goto("https://portal.azure.com/#home", wait_until="domcontentloaded")
        # 等门户登录态就绪（可能经历一次 SSO 重定向）
        for _ in range(30):
            time.sleep(4)
            try:
                t = ev(page, "document.body ? document.body.innerText : ''", tries=2, sleep=1)
            except Exception:
                continue
            if ("Microsoft Azure" in t and "主页" in t) or "欢迎使用 Azure" in t:
                break
        time.sleep(6)

        # 确保在 CubeLauncher 应用页：找文本 600a2182
        t = ev(page, "document.body ? document.body.innerText : ''")
        if "600a2182" not in t:
            log("不在应用页，先回到列表…")
            def click_text(texts, timeout_s=20):
                deadline = time.time() + timeout_s
                while time.time() < deadline:
                    for txt in texts:
                        try:
                            for el in page.locator(f"text={txt}").all():
                                try:
                                    if el.is_visible():
                                        el.click(timeout=2000)
                                        log("点击:", txt)
                                        return True
                                except Exception:
                                    continue
                        except Exception:
                            pass
                    time.sleep(1)
                return False
            for el in page.query_selector_all("input"):
                try:
                    al = el.get_attribute("aria-label") or ""
                    if el.is_visible() and "搜索资源" in al:
                        el.click(); time.sleep(1); el.fill("应用注册"); break
                except Exception:
                    continue
            time.sleep(5)
            click_text(["应用注册"])
            time.sleep(8)
            click_text(["个人帐户中的应用程序", "查看目录中的所有应用程序"])
            time.sleep(8)
            if not click_text(["CubeLauncher"], timeout_s=30):
                log("正文:", ev(page, "document.body.innerText")[:600].replace("\n", " | "))
                raise RuntimeError("找不到 CubeLauncher")
            time.sleep(8)

        ok = None
        for _ in range(6):
            try:
                ok = page.evaluate(CLICK_NAV, NAV_ITEM)
            except Exception:
                ok = None
            if ok is not None:
                break
            time.sleep(3)
        log("nav 清单 click:", ok)
        time.sleep(8)
        t2 = ev(page, "document.body.innerText")
        log("当前页是否含 signInAudience:", "signInAudience" in t2)

        has_monaco = False
        for _ in range(15):
            time.sleep(3)
            try:
                has_monaco = bool(page.evaluate(
                    "typeof monaco !== 'undefined' && monaco.editor && monaco.editor.getModels().length > 0"))
            except Exception:
                pass
            if has_monaco:
                break
        log("monaco:", has_monaco)
        if not has_monaco:
            log("正文:", ev(page, "document.body.innerText")[:500].replace("\n", " | "))
            raise RuntimeError("Monaco 编辑器未加载")

        raw = page.evaluate("monaco.editor.getModels()[0].getValue()")
        manifest = json.loads(raw)
        manifest["signInAudience"] = "PersonalMicrosoftAccount"
        manifest["allowPublicClient"] = True
        page.evaluate("(txt) => monaco.editor.getModels()[0].setValue(txt)",
                      json.dumps(manifest, indent=4, ensure_ascii=False))
        log("manifest 已写入, signInAudience=PersonalMicrosoftAccount, allowPublicClient=true")
        time.sleep(2)

        # 保存按钮（清单页顶部工具条）
        clicked = ev(page, """(() => {
            for (const el of Array.from(document.querySelectorAll('button, [role=button], a'))) {
                const t = (el.innerText || '').trim().replace(/\\s+/g, ' ');
                if (['保存', 'Save'].includes(t) && el.offsetParent) { el.click(); return t; }
            } return '';
        })()""", tries=5)
        log("保存按钮:", clicked)
        time.sleep(10)

        raw2 = page.evaluate("monaco.editor.getModels()[0].getValue()")
        m2 = json.loads(raw2)
        ok2 = m2.get("signInAudience") == "PersonalMicrosoftAccount" and m2.get("allowPublicClient") is True
        log("回读: signInAudience =", m2.get("signInAudience"),
            " allowPublicClient =", m2.get("allowPublicClient"))
        log("RESULT:", "OK" if ok2 else "NOT_CONFIRMED")
        return 0 if ok2 else 1

try:
    sys.exit(main())
except Exception as e:
    log("FAILED:", e)
    sys.exit(1)
