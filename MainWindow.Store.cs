using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace LiteBrowser
{
    public partial class MainWindow
    {
        // =====================================================================
        //  Chrome Web Store: кнопка «Установить / Добавить в Chrome».
        //  В WebView2 нет внутреннего API Chrome (chrome.webstorePrivate), на которое опирается
        //  штатная кнопка, поэтому она ничего не делает. Скрипт ниже перехватывает нажатие,
        //  а установку выполняет сам браузер (InstallCrx: скачивание, проверка SHA-256, подключение).
        // =====================================================================
        const string InstallMsgPrefix = "lb-install:";

        static bool IsStoreUrl(string? url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return false;
            return u.Host.Equals("chromewebstore.google.com", StringComparison.OrdinalIgnoreCase) ||
                   (u.Host.Equals("chrome.google.com", StringComparison.OrdinalIgnoreCase) &&
                    u.AbsolutePath.StartsWith("/webstore", StringComparison.OrdinalIgnoreCase));
        }

        // Версия «Chrome», которую мы называем серверу при запросе CRX: берём версию движка WebView2,
        // иначе новые расширения (min_chrome_version) не отдаются.
        string ProdVersion()
        {
            try
            {
                var m = Regex.Match(env?.BrowserVersionString ?? "", @"^\d+(\.\d+){1,3}");
                if (m.Success)
                {
                    var parts = m.Value.Split('.');
                    var full = new string[4];
                    for (int i = 0; i < 4; i++) full[i] = i < parts.Length ? parts[i] : "0";
                    return string.Join(".", full);
                }
            }
            catch { }
            return "140.0.0.0";
        }

        async Task AttachStoreBridge(CoreWebView2 c)
        {
            c.WebMessageReceived += (_, e) => OnPageMessage(c, e);
            try { await c.AddScriptToExecuteOnDocumentCreatedAsync(StoreScript); }
            catch { }
        }

        async void OnPageMessage(CoreWebView2 c, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string msg;
            try { msg = e.TryGetWebMessageAsString(); }
            catch { return; }
            if (msg == null || !msg.StartsWith(InstallMsgPrefix, StringComparison.Ordinal)) return;
            if (!IsStoreUrl(e.Source)) return;                       // принимаем только от страниц магазина

            string id = msg.Substring(InstallMsgPrefix.Length).Trim();
            if (!Regex.IsMatch(id, "^[a-p]{32}$")) return;

            void Say(string state, string text)
            {
                try { c.PostWebMessageAsString("lb-ext:" + state + "|" + text); } catch { }
            }

            Say("busy", "Устанавливаю расширение…");
            try
            {
                await InstallCrx(id);
                Say("ok", "Готово! Расширение установлено. Обновите открытые страницы.");
                if (overlayOpen && ExtPanel.Visibility == Visibility.Visible) await RefreshExtensions();
            }
            catch (Exception ex)
            {
                Say("err", "Не удалось установить: " + ex.Message);
            }
        }

        // Скрипт выполняется на каждой странице, но работает только на сайте Chrome Web Store
        const string StoreScript = """
(function(){
try{
  var h=location.hostname;
  var isStore=(h==='chromewebstore.google.com')||(h==='chrome.google.com'&&location.pathname.indexOf('/webstore')===0);
  if(!isStore||window.__lbStore) return;
  window.__lbStore=true;

  function extId(){
    var m=location.pathname.match(/\/detail\/(?:[^\/]+\/)?([a-p]{32})(?:[\/?#]|$)/);
    return m?m[1]:null;
  }
  function send(id){
    try{ window.chrome.webview.postMessage('lb-install:'+id); }
    catch(e){ toast('Не удалось связаться с браузером',true); }
  }

  var RE=/(add to chrom|add to edge|install|установить|добавить в chrom|añadir a chrom|instalar|ajouter à chrom|installer|zu chrome hinzufügen|installieren|aggiungi a chrom|installa|添加至|安装|インストール|설치)/i;
  var NO=/(remove|удалить|убрать|eliminar|supprimer|entfernen|rimuovi|移除)/i;

  /* Перехват нажатия на штатную кнопку магазина */
  document.addEventListener('click',function(ev){
    var id=extId(); if(!id) return;
    var t=ev.target; if(!t||!t.closest) return;
    var b=t.closest('button,[role="button"],a');
    if(!b||b.id==='lb-install-btn') return;
    var txt=(b.innerText||b.textContent||'').replace(/\s+/g,' ').trim();
    if(!txt||txt.length>48||NO.test(txt)||!RE.test(txt)) return;
    ev.preventDefault(); ev.stopPropagation(); ev.stopImmediatePropagation();
    send(id);
  },true);

  /* Запасная кнопка: работает, даже если магазин поменяет вёрстку или скроет свою кнопку */
  var btn=null,box=null,timer=null;
  function toast(text,err){
    if(!box){
      box=document.createElement('div');
      box.style.cssText='position:fixed;right:18px;bottom:78px;max-width:320px;padding:12px 16px;border-radius:12px;'+
        'font:14px/1.35 system-ui,Segoe UI,Arial,sans-serif;color:#fff;z-index:2147483647;'+
        'box-shadow:0 6px 24px rgba(0,0,0,.35);display:none';
      document.documentElement.appendChild(box);
    }
    box.style.background=err?'#b3261e':'#2d6a4f';
    box.textContent=text; box.style.display='block';
    clearTimeout(timer);
    timer=setTimeout(function(){box.style.display='none';},err?9000:6000);
  }
  function ensureBtn(){
    var id=extId();
    if(!id){ if(btn) btn.style.display='none'; return; }
    if(!btn){
      btn=document.createElement('button');
      btn.id='lb-install-btn'; btn.type='button';
      btn.textContent='Установить в Lite Browser';
      btn.style.cssText='position:fixed;right:18px;bottom:22px;padding:12px 18px;border:0;border-radius:12px;'+
        'font:600 14px system-ui,Segoe UI,Arial,sans-serif;color:#fff;background:#1a73e8;cursor:pointer;'+
        'z-index:2147483647;box-shadow:0 6px 24px rgba(0,0,0,.35)';
      btn.addEventListener('click',function(e){
        e.preventDefault(); e.stopPropagation();
        var cur=extId(); if(cur) send(cur);
      });
      document.documentElement.appendChild(btn);
    }
    btn.style.display='block';
  }
  setInterval(ensureBtn,700);
  ensureBtn();

  try{
    window.chrome.webview.addEventListener('message',function(ev){
      var d=ev.data;
      if(typeof d!=='string'||d.indexOf('lb-ext:')!==0) return;
      var i=d.indexOf('|'), state=d.substring(7,i), text=d.substring(i+1);
      if(btn){
        btn.disabled=(state==='busy'); btn.style.opacity=(state==='busy')?'.6':'1';
        btn.textContent=(state==='busy')?'Устанавливаю…':'Установить в Lite Browser';
      }
      toast(text,state==='err');
    });
  }catch(e){}
}catch(e){}
})();
""";
    }
}
