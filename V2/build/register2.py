"""Azure 门户自动注册应用（强容错版）：主页 → 搜索应用注册 → 新注册 →
仅个人账户 → 允许公共客户端流 → 输出 Client ID。
"""
import re, sys, time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"
APP_NAME = "CubeLauncher"
OUT_FILE = r"E:\高中作业\CubeLauncher\artifacts\client_id.txt"

def log(*a): print(*a, flush=True)

def ev(scope, js, tries=20, sleep=2):
    """SPA 导航期间 evaluate 会抛 Execution context destroyed，重试到成功。"""
    last = None
    for _ in range(tries):
        try:
            return scope.evaluate(js)
        except Exception as e:
            last = e
            time.sleep(sleep)
    raise RuntimeError(f"evaluate 持续失败: {last}")

def wait_quiet(scope, seconds=12):
    time.sleep(seconds)

def click_text(scope, texts, timeout_s=20, also_hidden=False):
    deadline = time.time() + timeout_s
    while time.time() < deadline:
        for t in texts:
            try:
                els = scope.locator(f"text={t}").all()
                for el in els:
                    try:
                        if el.is_visible() or also_hidden:
                            el.click(timeout=2000)
                            log("点击:", t)
                            return True
                    except Exception:
                        continue
            except Exception:
                pass
        time.sleep(1)
    return False

def frames_matching(page, key):
    return [f for f in page.frames if key in f.url]

def blade(page, timeout_s=60):
    deadline = time.time() + timeout_s
    while time.time() < deadline:
        fs = frames_matching(page, "reactblade")
        if fs:
            return fs[-1]
        time.sleep(2)
    raise RuntimeError("reactblade 未出现")

def wait_content(page, min_len=150, timeout_s=60):
    """等 blade 从骨架屏加载出真实内容，并返回 frame。"""
    deadline = time.time() + timeout_s
    seen = 0
    while time.time() < deadline:
        f = blade(page, timeout_s=10)
        try:
            t = f.evaluate("document.body ? document.body.innerText.trim() : ''")
            seen = max(seen, len(t))
            if len(t) >= min_len:
                return f
        except Exception:
            pass
        time.sleep(3)
    raise RuntimeError(f"blade 内容一直为空 (max={seen})")

def main():
    with sync_playwright() as pw:
        ctx = pw.chromium.launch_persistent_context(
            PROFILE, channel="msedge", headless=False,
            ignore_default_args=["--enable-automation"])
        page = ctx.pages[0] if ctx.pages else ctx.new_page()

        log("A. 打开主页并等待稳定…")
        if "portal.azure.com" not in page.url:
            page.goto("https://portal.azure.com/#home")
        for _ in range(30):
            try:
                page.evaluate("1")
                if page.query_selector(".fxs-topbar, #web_containerTopbar, #web_container"):
                    break
            except Exception:
                pass
            time.sleep(3)
        wait_quiet(page, 10)
        log("主页就绪")

        log("B. 全局搜索 应用注册…")
        ev(page, "1")
        search = None
        inputs = ev(page, """Array.from(document.querySelectorAll('input'))
            .filter(i => i.offsetParent)
            .map(i => i.getAttribute('aria-label') || i.placeholder || '')""")
        log("可见输入框:", inputs)
        for el in page.query_selector_all("input"):
            try:
                if not el.is_visible():
                    continue
                al = (el.get_attribute("aria-label") or el.get_attribute("placeholder") or "")
                if "搜索" in al or "search" in al.lower():
                    search = el
                    break
            except Exception:
                continue
        if search is None:
            raise RuntimeError("找不到全局搜索框")
        search.click()
        time.sleep(1)
        search.fill("应用注册")
        # 等待并点击结果
        if not click_text(page, ["应用注册"], timeout_s=15):
            log("搜索后正文:", ev(page, "document.body.innerText.slice(0,1200)"))
            raise RuntimeError("搜索无结果")
        time.sleep(5)
        log("搜索结果点击后正文:", ev(page, "document.body.innerText.slice(0,800)").replace("\n", " | "))
        log("当前帧:", [f.url[:90] for f in page.frames])
        frame = page  # blade 直接渲染在顶层文档
        log("已进入应用注册列表 blade:", frame.url[:80])

        log("C. 点击 新注册…")
        if not click_text(frame, ["新注册", "New registration"], timeout_s=25):
            log("blade 正文:", ev(frame, "document.body.innerText.slice(0,1000)"))
            raise RuntimeError("找不到 新注册")
        time.sleep(6)
        frame = page

        log("D. 填写表单…")
        done = False
        deadline = time.time() + 60
        while time.time() < deadline and not done:
            inputs = ev(frame, """Array.from(document.querySelectorAll('input'))
                .filter(i => i.offsetParent && !i.disabled)
                .map(i => ({al: i.getAttribute('aria-label'), name: i.name, ph: i.placeholder}))""", tries=3)
            log("候选输入框:", inputs)
            for el in frame.query_selector_all("input"):
                try:
                    if not el.is_visible() or not el.is_enabled():
                        continue
                    al = el.get_attribute("aria-label") or ""
                    if "名称" in al or al.lower() == "name":
                        el.fill(APP_NAME)
                        done = True
                        log("名称已填:", al)
                        break
                except Exception:
                    continue
            if done:
                break
            time.sleep(4)
        if not done:
            log("页面正文:", ev(frame, "document.body.innerText.slice(0,1000)"))
            raise RuntimeError("名称输入框未出现")

        if not click_text(frame, ["仅个人 Microsoft 账户", "仅个人Microsoft账户",
                                  "Personal Microsoft accounts only"], timeout_s=10):
            labels = ev(frame, "Array.from(document.querySelectorAll('label')).map(l=>l.innerText)")
            log("可见 label(未见个人选项):", labels)
        # 提交注册
        if not click_text(frame, ["注册", "Register"], timeout_s=10):
            raise RuntimeError("找不到提交 注册 按钮")
        log("已提交，等待创建…")
        time.sleep(25)

        log("E. 读取 Client ID…")
        client_id = None
        for _ in range(15):
            try:
                alltext = ""
                for f in page.frames:
                    try:
                        alltext += f.evaluate("document.body ? document.body.innerText : ''") + "\n"
                    except Exception:
                        pass
                m = re.search(r"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", alltext)
                if m and m.group(0).lower() != "f8cdef31-a31e-4b4a-93e4-5f571e91255a":
                    client_id = m.group(0)
                    break
            except Exception:
                pass
            time.sleep(5)
        if not client_id:
            raise RuntimeError("读不到 Client ID")
        log("CLIENT_ID:", client_id)

        log("F. 开启 允许公共客户端流…")
        page.goto("https://portal.azure.com/#view/Microsoft_AAD_RegisteredApps/AuthenticationBlade")
        time.sleep(15)
        frame = blade(page)
        click_text(frame, [APP_NAME], timeout_s=8)
        time.sleep(6)
        frame = blade(page)
        text = ev(frame, "document.body.innerText")
        log("身份验证页摘要:", text[:400].replace("\n", " | "))
        click_text(frame, ["允许公共客户端流", "Allow public client flows"], timeout_s=10)
        time.sleep(3)
        # 选择"是"
        click_text(frame, ["是", "Yes"], timeout_s=8)
        time.sleep(2)
        saved = click_text(frame, ["保存", "Save"], timeout_s=8)
        time.sleep(6)
        log("保存:", saved)

        with open(OUT_FILE, "w", encoding="utf-8") as f:
            f.write(client_id)
        log("DONE →", OUT_FILE)
        ctx.close()
        return 0

try:
    sys.exit(main())
except Exception as e:
    log("FAILED:", e)
    sys.exit(1)
