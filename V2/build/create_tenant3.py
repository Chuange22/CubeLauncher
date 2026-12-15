"""门户路径：搜索 Microsoft Entra ID → 管理租户 → 创建 → 基本配置 → 审阅创建。
"""
import sys, time, random, string
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"
SUFFIX = "".join(random.choices(string.digits, k=6))
TENANT_DOMAIN = f"cubelauncher{SUFFIX}.onmicrosoft.com"
OUT_FILE = r"E:\高中作业\CubeLauncher\artifacts\tenant.txt"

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

def fill_by_label(scope, keys, value, timeout_s=25):
    deadline = time.time() + timeout_s
    while time.time() < deadline:
        for el in scope.query_selector_all("input"):
            try:
                if not el.is_visible() or not el.is_enabled():
                    continue
                al = ((el.get_attribute("aria-label") or "") + " " + (el.get_attribute("placeholder") or ""))
                if any(k in al for k in keys):
                    el.fill(value)
                    log("填写", keys[0], "=", value)
                    return True
            except Exception:
                continue
        time.sleep(2)
    return False

def main():
    with sync_playwright() as pw:
        ctx = pw.chromium.launch_persistent_context(
            PROFILE, channel="msedge", headless=False,
            ignore_default_args=["--enable-automation"])
        page = ctx.pages[0] if ctx.pages else ctx.new_page()

        log("回门户主页热身…")
        page.goto("https://portal.azure.com/#home")
        time.sleep(18)
        log("搜索 Microsoft Entra ID…")
        for el in page.query_selector_all("input"):
            try:
                al = el.get_attribute("aria-label") or ""
                if el.is_visible() and "搜索资源" in al:
                    el.click(); time.sleep(1); el.fill("Microsoft Entra ID")
                    break
            except Exception:
                continue
        time.sleep(5)
        if not click_text(page, ["Microsoft Entra ID"], timeout_s=15):
            log("搜索无果，正文:", ev(page, "document.body.innerText")[:500].replace("\n", " | "))
            # 备用直达
            page.goto("https://portal.azure.com/#view/Microsoft_AAD_IAM/ActiveDirectoryMenuBlade/~/Overview")
            time.sleep(15)
        time.sleep(10)
        log("Entra ID 概述页摘要:", ev(page, "document.body.innerText")[:400].replace("\n", " | "))

        log("打开 管理租户…")
        if not click_text(page, ["管理租户", "Manage tenants"], timeout_s=20):
            ev_dump = ev(page, "document.body.innerText")
            log("没找到管理租户，正文:", ev_dump[:600].replace("\n", " | "))
            page.goto("https://portal.azure.com/#view/Microsoft_AAD_IAM/HubMenuBlade/~/Users")
            time.sleep(12)
            click_text(page, ["管理租户", "Manage tenants"], timeout_s=15)
        time.sleep(8)
        log("管理租户页摘要:", ev(page, "document.body.innerText")[:400].replace("\n", " | "))

        if not click_text(page, ["创建", "+ 创建", "Create"], timeout_s=15):
            raise RuntimeError("管理租户页找不到 创建")
        time.sleep(8)
        log("创建页摘要:", ev(page, "document.body.innerText")[:500].replace("\n", " | "))

        # 租户类型：基本型 (Microsoft Entra ID)
        click_text(page, ["Microsoft Entra ID", "基本", "Basic"], timeout_s=10)
        time.sleep(3)
        click_text(page, ["选择", "Select", "下一步", "Next"], timeout_s=10)
        time.sleep(8)

        fill_by_label(page, ["组织名称", "Organization name"], "CubeLauncher")
        fill_by_label(page, ["初始域名", "Initial domain name"], f"cubelauncher{SUFFIX}")
        log("域名:", TENANT_DOMAIN)
        click_text(page, ["审阅 + 创建", "Review + create"], timeout_s=12)
        time.sleep(6)
        click_text(page, ["创建", "Create"], timeout_s=15)
        log("已提交，等待预配…")
        deadline = time.time() + 240
        final = ""
        while time.time() < deadline:
            time.sleep(10)
            try:
                final = ev(page, "document.body.innerText", tries=2, sleep=1)
            except Exception:
                continue
            if "已成功创建" in final or "完成" in final and "失败" not in final:
                break
        log("收尾摘要:", final[:500].replace("\n", " | "))
        with open(OUT_FILE, "w", encoding="utf-8") as f:
            f.write(TENANT_DOMAIN)
        log("DONE →", OUT_FILE)
        ctx.close()
        return 0

try:
    sys.exit(main())
except Exception as e:
    log("FAILED:", e)
    sys.exit(1)
