"""创建免费的 Microsoft Entra 租户（不是 Azure 订阅，不收费），
用于承载 CubeLauncher 的应用注册。创建过程无需绑卡。
"""
import re, sys, time, random, string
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

def fill_by_label(scope, label_keys, value, timeout_s=30):
    deadline = time.time() + timeout_s
    while time.time() < deadline:
        for el in scope.query_selector_all("input"):
            try:
                if not el.is_visible() or not el.is_enabled():
                    continue
                al = (el.get_attribute("aria-label") or "") + " " + (el.get_attribute("placeholder") or "") + " " + (el.get_attribute("name") or "")
                if any(k in al for k in label_keys):
                    el.fill(value)
                    log("填入", label_keys[0], "=", value)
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

        log("1) 打开 创建租户 页面…")
        page.goto("https://portal.azure.com/#create/Microsoft.AzureActiveDirectory")
        for _ in range(20):
            time.sleep(3)
            try:
                t = ev(page, "document.body.innerText", tries=2, sleep=1)
                if len(t) > 400 and ("租户" in t or "Entra" in t):
                    break
            except Exception:
                pass
        log("页面就绪")

        log("2) 选择 Microsoft Entra ID 租户类型…")
        t = ev(page, "document.body.innerText")
        log("摘要:", t[:500].replace("\n", " | "))
        # 两个磁贴: Microsoft Entra ID / Azure AD B2C，各自带“创建”链接
        clicked = False
        try:
            tiles = page.locator("text=Microsoft Entra ID").all()
            for tile in tiles:
                if tile.is_visible():
                    tile.click(timeout=3000)
                    clicked = True
                    break
        except Exception:
            pass
        log("选中 Entra ID 磁贴:", clicked)
        if not click_text(page, ["创建"], timeout_s=15):
            click_text(page, ["下一步", "Next"], timeout_s=10)
        time.sleep(8)

        log("3) 填写租户信息…")
        fill_by_label(page, ["组织名称", "Organization name"], "CubeLauncher")
        fill_by_label(page, ["初始域名", "Initial domain name"], f"cubelauncher{SUFFIX}")
        log("域名:", TENANT_DOMAIN)
        # 国家/地区保持默认
        if not click_text(page, ["审阅 + 创建", "Review + create"], timeout_s=15):
            click_text(page, ["下一步", "Next"], timeout_s=8)
            time.sleep(3)
            click_text(page, ["审阅 + 创建", "Review + create"], timeout_s=10)
        time.sleep(6)
        click_text(page, ["创建", "Create"], timeout_s=15)
        log("已提交创建，等待预配（约1-3分钟）…")

        deadline = time.time() + 240
        done = False
        while time.time() < deadline:
            time.sleep(10)
            try:
                t = ev(page, "document.body.innerText", tries=2, sleep=1)
            except Exception:
                continue
            if "已成功创建" in t or "已创建" in t or "完成" in t:
                done = True
                break
            if TENANT_DOMAIN.split(".")[0] in t:
                done = True
                break
        log("创建完成:", done, "(即使此处False也可能后台已完成)")

        log("4) 写入租户信息")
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
