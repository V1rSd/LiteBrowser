using System;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace LiteBrowser
{
    /// <summary>Только F12: полупрозрачная панель «Код элемента» вместо стандартного окна DevTools.</summary>
    public partial class MainWindow
    {
        InspectorWindow? insp;
        bool inspOpen;

        // Внутри страницы F12 ловится скриптом (WebView2 забирает клавиши себе) и передаётся сюда сообщением
        const string InspectToggleMsg = "lb-inspect:toggle";
        const string InspectHotkeyScript =
            "(()=>{try{addEventListener('keydown',function(e){var k=e.key;" +
            "if(k==='F12'){" +
            "e.preventDefault();e.stopImmediatePropagation();" +
            "try{window.chrome.webview.postMessage('" + InspectToggleMsg + "');}catch(_){}}},true);}catch(_){}})();";

        bool IsInspectHotkey(KeyEventArgs e) => e.Key == Key.F12;

        void ToggleInspector()
        {
            if (inspOpen) { CloseInspector(); return; }
            if (!IsLoaded) return;
            if (insp == null)
            {
                insp = new InspectorWindow { Owner = this };
                insp.CloseRequested += CloseInspector;
            }
            inspOpen = true;
            PositionInspector();
            insp.ShowAnimated();
            PositionInspector();
            _ = insp.Attach(current?.View?.CoreWebView2);
        }

        void CloseInspector()
        {
            if (!inspOpen || insp == null) return;
            inspOpen = false;
            insp.Deactivate();
            try { current?.View?.Focus(); } catch { }
        }

        void PositionInspector()
        {
            if (!inspOpen || insp == null || !IsLoaded) return;
            var src = PresentationSource.FromVisual(ViewHost);
            if (src?.CompositionTarget == null) return;
            var tl = src.CompositionTarget.TransformFromDevice.Transform(ViewHost.PointToScreen(new Point(0, 0)));
            insp.DockTo(new Rect(tl.X, tl.Y, ViewHost.ActualWidth, ViewHost.ActualHeight));
        }

        void InspectorOnTabChanged()
        {
            if (inspOpen && insp != null) _ = insp.Attach(current?.View?.CoreWebView2);
        }

        /// <summary>Подключает к вкладке: отключает стандартный DevTools, ловит F12 в странице, обновляет дерево после загрузки.</summary>
        async System.Threading.Tasks.Task SetupInspector(CoreWebView2 c, BrowserTab tab)
        {
            c.Settings.AreDevToolsEnabled = false;
            c.WebMessageReceived += (_, e) =>
            {
                try
                {
                    if (e.TryGetWebMessageAsString() == InspectToggleMsg && tab == current)
                        Dispatcher.BeginInvoke(new Action(ToggleInspector));
                }
                catch { }
            };
            c.NavigationCompleted += (_, _) => { if (inspOpen && tab == current) insp?.RequestRefresh(); };
            try { await c.AddScriptToExecuteOnDocumentCreatedAsync(InspectHotkeyScript); }
            catch { }
        }
    }
}
