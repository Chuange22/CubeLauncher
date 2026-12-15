"""经 Entra 管理中心创建免费租户。"""
import sys, time, random, string
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"
SUFFIX = "".join(random.choices(string.digits, k=6))
TENANT_DOMAIN = f"cubelauncher{SUFFIX}.onmicrosoft.com"
OUT_FILE = r"E:\高中作业\CubeLauncher\artifacts\tenant.txt"

def log(*a): print(*a, flush=True)

def ev(scope, js, tries=15, sleep=2):
    last = None
    for _ in range(tries):
        try:
            return scope.evaluate(js)
        except Exception as e:
            last = e
            time.sleep(sleep)
    raise RuntimeError(f"evaluate 失败: {last}")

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

        log("1) 打开 Entra 管理中心…")
        page.goto("https://entra.microsoft.com/")
        for i in range(20):
            time.sleep(4)
            try:
                url = page.url
                t = ev(page, "document.body.innerText", tries=2, sleep=1)
                log(f"[{i}] url={url[:80]} len={len(t)}")
                if len(t) > 300 and "Microsoft Entra" in t:
                    break
            except Exception:
                pass
        if "login.microsoftonline" in page.url:
            print("NEED_MANUAL_LOGIN — 请在弹出的窗口里完成登录")
            for i in range(60):
                time.sleep(5)
                if "login.microsoftonline" not in page.url:
                    break
        log("Entra 就绪:", page.url[:100])

        log("2) 进入 管理租户…")
        # 概述页顶部有"管理租户"tab；也可直接走 URL
        page.goto("https://entra.microsoft.com/#view/Microsoft_AAD_IAM/DirectoriesBlade.ReactView")
        for i in range(15):
            time.sleep(4)
            t = ev(page, "document.body.innerText", tries=2, sleep=1)
            if "管理租户" in t or "创建" in t:
                break
        log("租户页摘要:", ev(page, "document.body.innerText")[:400].replace("\n", " | "))

        if not click_text(page, ["创建", "Create tenant", "创建租户"], timeout_s=15):
            raise RuntimeError("找不到 创建 入口")
        time.sleep(8)

        log("3) 租户类型…")
        t = ev(page, "document.body.innerText")
        log("类型页摘要:", t[:400].replace("\n", " | "))
        click_text(page, ["Microsoft Entra ID"], timeout_s=10)
        time.sleep(3)
        click_text(page, ["选择", "Select"], timeout_s=10)
        time.sleep(8)

        log("4) 填写信息…")
        filled_org = filled_dom = False
        for _ in range(15):
            for el in page.query_selector_all("input"):
                try:
                    if not el.is_visible() or not el.is_enabled():
                        continue
                    al = ((el.get_attribute("aria-label") or "") + " " +
                          (el.get_attribute("placeholder") or "") + " " +
                          (el.get_attribute("name") or ""))
                    if not filled_org and "组织名称" in al:
                        el.fill("CubeLauncher"); filled_org = True; log("组织名称=CubeLauncher")
                    elif not filled_dom and ("初始域名" in al or "Initial domain" in al):
                        el.fill(f"cubelauncher{SUFFIX}"); filled_dom = True; log("初始域名=", TENANT_DOMAIN)
                except Exception:
                    continue
            if filled_org and filled_dom:
                break
            time.sleep(3)
        log("填写状态:", filled_org, filled_dom)
        click_text(page, ["审阅 + 创建", "Review + create"], timeout_s=10)
        time.sleep(6)
        t = ev(page, "document.body.innerText")
        log("审阅页摘要:", t[:500].replace("\n", " | "))
        click_text(page, ["创建", "Create"], timeout_s=15)
        log("已提交，等待预配…")
        deadline = time.time() + 240
        while time.time() < deadline:
            time.sleep(10)
            t = ev(page, "document.body.innerText", tries=2, sleep=1)
            if "已成功创建" in t or "已创建" in t or "正在预配" not in t and "错误" not in t and "创建" in t and "完成" in t:
                break
        log("收尾页面摘要:", ev(page, "document.body.innerText")[:500].replace("\n", " | "))
        with open(OUT_FILE, "w", encoding="utf-8") as f:
            f.write(TENANT_DOMAIN)
        log("DONE(域名候选) →", OUT_FILE)
        ctx.close()
        return 0

try:
    sys.exit(main())
except Exception as e:
    log("FAILED:", e)
    sys.exit(1)
