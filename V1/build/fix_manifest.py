"""通过 Manifest 编辑器把应用配置改为：
  signInAudience = PersonalMicrosoftAccount
  allowPublicClient = true
并保存。优先级最高的目标：让个人 MSA 的设备码登录可用。
"""
import json, sys, time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"
APP_ID = "600a2182-209a-4405-b1c6-0f6de48514e7"

def log(*a): print(*a, flush=True)

def ev(s, js, tries=12, sleep=2):
    last = None
    for _ in range(tries):
        try:
            return s.evaluate(js)
        except Exception as e:
            last = e
            time.sleep(sleep)
    raise RuntimeError(str(last))

def main():
    with sync_playwright() as pw:
        ctx = pw.chromium.launch_persistent_context(
            PROFILE, channel="msedge", headless=False,
            ignore_default_args=["--enable-automation"])
        page = ctx.pages[0] if ctx.pages else ctx.new_page()

        log("打开 Manifest 页…")
        page.goto("https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/"
                  f"ApplicationMenuBlade/Manifest/appId/{APP_ID}",
                  wait_until="domcontentloaded")
        for i in range(25):
            time.sleep(4)
            try:
                t = ev(page, "document.body ? document.body.innerText : ''", tries=2, sleep=1)
            except Exception:
                continue
            if "登录" in t and "密码" in t:
                break
            if "清单" in t or "Manifest" in t or "signInAudience" in t:
                break
        log("落地:", page.url[:120])

        # 等 Monaco 编辑器就绪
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

        # 读、改、写
        raw = page.evaluate("monaco.editor.getModels()[0].getValue()")
        manifest = json.loads(raw)
        manifest["signInAudience"] = "PersonalMicrosoftAccount"
        manifest["allowPublicClient"] = True
        new_raw = json.dumps(manifest, indent=4, ensure_ascii=False)
        page.evaluate("(txt) => monaco.editor.getModels()[0].setValue(txt)", new_raw)
        log("manifest 已写入新值")
        time.sleep(2)

        # 点击保存
        saved = False
        for t in ["保存", "Save"]:
            for el in page.locator(f"text={t}").all():
                try:
                    if el.is_visible():
                        el.click(timeout=3000)
                        saved = True
                        log("点击保存:", t)
                        break
                except Exception:
                    continue
            if saved:
                break
        time.sleep(8)

        # 校验回读
        raw2 = page.evaluate("monaco.editor.getModels()[0].getValue()")
        m2 = json.loads(raw2)
        log("回读 signInAudience =", m2.get("signInAudience"),
            " allowPublicClient =", m2.get("allowPublicClient"), " saved_clicked =", saved)
        return 0 if (m2.get("signInAudience") == "PersonalMicrosoftAccount"
                     and m2.get("allowPublicClient") is True) else 1

try:
    sys.exit(main())
except Exception as e:
    log("FAILED:", e)
    sys.exit(1)
