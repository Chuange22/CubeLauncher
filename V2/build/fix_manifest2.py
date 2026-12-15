"""门户导航：搜索应用注册 → CubeLauncher → 清单 → 修改 signInAudience/allowPublicClient → 保存。"""
import json, sys, time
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

def main():
    with sync_playwright() as pw:
        ctx = pw.chromium.launch_persistent_context(
            PROFILE, channel="msedge", headless=False,
            ignore_default_args=["--enable-automation"])
        page = ctx.pages[0] if ctx.pages else ctx.new_page()

        log("门户主页…")
        page.goto("https://portal.azure.com/#home", wait_until="domcontentloaded")
        time.sleep(18)
        log("搜索应用注册…")
        for _ in range(15):
            try:
                for el in page.query_selector_all("input"):
                    try:
                        al = el.get_attribute("aria-label") or ""
                        if el.is_visible() and "搜索资源" in al:
                            el.click(); time.sleep(1); el.fill("应用注册")
                            break
                    except Exception:
                        continue
                else:
                    time.sleep(3)
                    continue
                break
            except Exception:
                time.sleep(3)
        time.sleep(5)
        click_text(page, ["应用注册"], timeout_s=15)
        time.sleep(10)

        # 列表默认在"拥有的应用程序"页签，可能为空 → 切到看全部
        click_text(page, ["查看目录中的所有应用程序", "个人帐户中的应用程序",
                          "所有应用程序"], timeout_s=15)
        time.sleep(10)

        log("点击 CubeLauncher 应用…")
        if not click_text(page, [APP_NAME], timeout_s=30):
            log("正文:", ev(page, "document.body.innerText")[:800].replace("\n", " | "))
            raise RuntimeError("找不到 CubeLauncher 应用")
        time.sleep(10)
        log("概述页摘要:", ev(page, "document.body.innerText")[:300].replace("\n", " | "))

        log("打开 清单…")
        if not click_text(page, ["清单", "Manifest"], timeout_s=20):
            log("左侧菜单:", ev(page, "Array.from(document.querySelectorAll('a,button')).map(e=>(e.innerText||'').trim()).filter(t=>t).slice(0,40)"))
            raise RuntimeError("找不到 清单 菜单")
        time.sleep(10)

        has_monaco = False
        for _ in range(20):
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
            log("正文:", ev(page, "document.body.innerText")[:600].replace("\n", " | "))
            raise RuntimeError("Monaco 编辑器未加载")

        raw = page.evaluate("monaco.editor.getModels()[0].getValue()")
        manifest = json.loads(raw)
        manifest["signInAudience"] = "PersonalMicrosoftAccount"
        manifest["allowPublicClient"] = True
        page.evaluate("(txt) => monaco.editor.getModels()[0].setValue(txt)",
                      json.dumps(manifest, indent=4, ensure_ascii=False))
        log("manifest 已写入")
        time.sleep(2)
        saved = click_text(page, ["保存", "Save"], timeout_s=15)
        time.sleep(10)

            # 回读验证
        raw2 = page.evaluate("monaco.editor.getModels()[0].getValue()")
        m2 = json.loads(raw2)
        log("回读: signInAudience =", m2.get("signInAudience"),
            " allowPublicClient =", m2.get("allowPublicClient"), " 保存点击 =", saved)
        ok = m2.get("signInAudience") == "PersonalMicrosoftAccount" and m2.get("allowPublicClient") is True
        log("RESULT:", "OK" if ok else "NOT_CONFIRMED")
        return 0 if ok else 1

try:
    sys.exit(main())
except Exception as e:
    log("FAILED:", e)
    sys.exit(1)
