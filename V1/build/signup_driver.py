"""常驻驱动：打开注册表单并保持窗口；轮询 build/cmd.txt 执行指令：
  diag        —— 读取表单字段/错误/按钮状态写入 build/result.txt
  click:文本  —— 点击可见文本
  url         —— 打印当前 URL 到 result.txt
"""
import time, os, json
from playwright.sync_api import sync_playwright

BASE = r"E:\高中作业\CubeLauncher\build"
CMD = os.path.join(BASE, "cmd.txt")
RESULT = os.path.join(BASE, "result.txt")
PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

def ev(s, js, tries=6, sleep=2):
    for _ in range(tries):
        try:
            return s.evaluate(js)
        except Exception:
            time.sleep(sleep)
    return None

with sync_playwright() as pw:
    ctx = pw.chromium.launch_persistent_context(
        PROFILE, channel="msedge", headless=False,
        ignore_default_args=["--enable-automation"])
    page = ctx.pages[0] if ctx.pages else ctx.new_page()
    if "signup.azure.com" not in page.url:
        page.goto("https://signup.azure.com/signup?offer=ms-azr-0003p&l=zh-cn",
                  wait_until="domcontentloaded")
    print("driver ready", flush=True)

    while True:
        time.sleep(3)
        if not os.path.exists(CMD):
            continue
        try:
            cmd = open(CMD, encoding="utf-8").read().strip()
        except Exception:
            continue
        os.remove(CMD)
        out = {}
        if cmd == "diag":
            out = ev(page, """
            (() => {
                const out = {errors: [], fields: [], buttons: [], url: location.href};
                document.querySelectorAll('input, select, textarea').forEach(el => {
                    const al = el.getAttribute('aria-label') || el.name || el.id || el.placeholder || el.tagName;
                    out.fields.push({label: String(al).slice(0,60),
                                     value: String(el.value||'').slice(0,50),
                                     disabled: !!el.disabled, invalid: el.getAttribute('aria-invalid')||''});
                });
                document.querySelectorAll('[role=alert], .error-message, [class*=error], [class*=Error]').forEach(el => {
                    const t = (el.innerText||'').trim();
                    if (t && t.length < 300 && !out.errors.includes(t)) out.errors.push(t);
                });
                document.querySelectorAll('button, [role=button]').forEach(b => {
                    const t = (b.innerText||'').trim().replace(/\\s+/g,' ');
                    if (t) out.buttons.push({text: t.slice(0,40), disabled: !!b.disabled});
                });
                return JSON.stringify(out);
            })()""")
        elif cmd.startswith("click:"):
            text = cmd[6:]
            ok = False
            for el in page.locator(f"text={text}").all():
                try:
                    if el.is_visible() and el.is_enabled():
                        el.click(timeout=2000)
                        ok = True
                        break
                except Exception:
                    continue
            out = json.dumps({"clicked": ok, "text": text}, ensure_ascii=False)
        elif cmd == "url":
            out = json.dumps({"url": page.url}, ensure_ascii=False)
        with open(RESULT, "w", encoding="utf-8") as f:
            f.write(out or "{}")
        print("cmd done:", cmd[:30], flush=True)
