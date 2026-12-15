"""读取注册表单各字段值/校验错误，诊断『下一步』按钮禁用原因。"""
import time
from playwright.sync_api import sync_playwright

PROFILE = r"E:\高中作业\CubeLauncher\artifacts\edge-profile"

def ev(s, js, tries=8, sleep=2):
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
    time.sleep(8)
    print("URL:", page.url[:120])
    data = ev(page, """
    (() => {
        const out = {errors: [], fields: [], buttons: []};
        // 字段与错误信息
        document.querySelectorAll('input, select').forEach(el => {
            const al = el.getAttribute('aria-label') || el.name || el.id || el.placeholder || '';
            const err = el.getAttribute('aria-invalid') || '';
            out.fields.push({label: al, value: (el.value||'').slice(0,40), invalid: err});
        });
        document.querySelectorAll('[role=alert], .error, [class*=error]').forEach(el => {
            const t = (el.innerText||'').trim();
            if (t && t.length < 200) out.errors.push(t);
        });
        document.querySelectorAll('button').forEach(b => {
            const t = (b.innerText||'').trim();
            if (t) out.buttons.push({text: t, disabled: b.disabled});
        });
        return JSON.stringify(out);
    })()""")
    print("表单状态:", data)
    ctx.close()
