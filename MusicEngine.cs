using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LiteBrowser
{
    public class MusicItem
    {
        public string Url { get; set; } = "";
        public string Provider { get; set; } = "";   // yt | sp | sc | yandex
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string? Thumb { get; set; }
        public double Duration { get; set; }
    }

    /// <summary>
    /// Плеер: список треков + скрытый крошечный WebView2, в котором крутятся
    /// встроенные плееры YouTube / Spotify / SoundCloud (управляются через JS-API).
    /// </summary>
    public sealed class MusicEngine : IDisposable
    {
        static readonly HttpClient http = MakeHttp();
        static HttpClient MakeHttp()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
            h.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru,en;q=0.8");
            return h;
        }

        readonly string file, playerDir, stateFile;
        int resumeIdx = -1;
        double resumePos;
        DateTime lastStateSave = DateTime.MinValue;
        readonly Grid host;
        readonly Func<CoreWebView2Environment?> getEnv;
        readonly Random rng = new();

        public readonly List<MusicItem> Items = new();
        public int Index = -1;
        public bool Playing, Shuffle, Repeat;
        public double Pos, Dur, Volume = 0.8;
        public string Status = "";
        public Action<MusicItem>? OpenExternal;
        public bool FadeEnabled;                    // плавное включение/выключение/переключение

        public event Action? Changed;
        public event Action? Ticked;

        WebView2? view;
        int fadeGen;
        Task<bool>? initTask;
        int loadedIdx = -1;
        DateTime loadedAt = DateTime.MinValue;

        public MusicEngine(string dataDir, Grid host, Func<CoreWebView2Environment?> getEnv)
        {
            this.host = host;
            this.getEnv = getEnv;
            file = Path.Combine(dataDir, "music.json");
            stateFile = Path.Combine(dataDir, "music-state.json");
            playerDir = Path.Combine(dataDir, "player");
        }

        // ---------- список ----------
        public void Load()
        {
            try
            {
                if (File.Exists(file))
                {
                    var l = JsonSerializer.Deserialize<List<MusicItem>>(SecureFile.Read(file));
                    if (l != null) Items.AddRange(l);
                }
            }
            catch { }
            if (Items.Count > 0) Index = 0;

            // последний трек и позиция в нём
            try
            {
                if (Items.Count > 0 && File.Exists(stateFile))
                {
                    using var d = JsonDocument.Parse(SecureFile.Read(stateFile));
                    int i = d.RootElement.GetProperty("Index").GetInt32();
                    double p = d.RootElement.GetProperty("Pos").GetDouble();
                    if (i >= 0 && i < Items.Count)
                    {
                        Index = i;
                        Dur = Items[i].Duration;
                        Pos = resumePos = Math.Max(0, p);
                        resumeIdx = i;
                    }
                }
            }
            catch { }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                SecureFile.Write(file, JsonSerializer.Serialize(Items));
            }
            catch { }
        }

        public void SaveState()
        {
            lastStateSave = DateTime.UtcNow;
            try
            {
                if (Index < 0 || Index >= Items.Count) return;
                Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
                SecureFile.Write(stateFile, JsonSerializer.Serialize(new { Index, Pos }));
            }
            catch { }
        }

        async Task ResumeSeek(int i, double sec)
        {
            await Task.Delay(1800);
            if (loadedIdx == i)
                await Js("lb.seek(" + sec.ToString("F1", CultureInfo.InvariantCulture) + ")");
        }

        public async Task<string?> Add(string url)
        {
            url = url.Trim();
            var it = Parse(url);
            if (it == null) return "Поддерживаются ссылки YouTube, Spotify, SoundCloud и Яндекс Музыки.";
            if (Items.Any(x => x.Provider == it.Provider && x.Id == it.Id)) return "Эта ссылка уже есть в списке.";
            _ = EnsureView();                 // пока тянем название, плеер уже готовится
            await FillMeta(it);
            Items.Add(it);
            if (Index < 0) { Index = 0; Dur = Items[0].Duration; }
            Save();
            Changed?.Invoke();
            if (it.Provider == "yt" && it.Duration <= 0) _ = FillYtDuration(it);   // не задерживает добавление
            return null;
        }

        // Прогрев: создаём скрытый плеер заранее, чтобы первый трек стартовал сразу
        public void Warm()
        {
            if (Items.Count > 0) _ = EnsureView();
        }

        // Длительность YouTube берём из начала страницы видео: читаем поток только до нужного места
        // (раньше качалась страница целиком, и добавление трека занимало много секунд).
        async Task FillYtDuration(MusicItem it)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var resp = await http.GetAsync("https://www.youtube.com/watch?v=" + it.Id,
                                                     HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if (!resp.IsSuccessStatusCode) return;
                using var st = await resp.Content.ReadAsStreamAsync(cts.Token);
                var buf = new byte[16384];
                var sb = new System.Text.StringBuilder();
                int total = 0, n;
                while (total < 700_000 && (n = await st.ReadAsync(buf, 0, buf.Length, cts.Token)) > 0)
                {
                    total += n;
                    sb.Append(System.Text.Encoding.UTF8.GetString(buf, 0, n));
                    var m = Regex.Match(sb.ToString(), "\"lengthSeconds\":\"(\\d+)\"");
                    if (!m.Success) continue;
                    double d = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    if (d > 0 && Items.Contains(it))
                    {
                        it.Duration = d;
                        if (Index >= 0 && Index < Items.Count && ReferenceEquals(Items[Index], it) && Dur <= 0) Dur = d;
                        Save();
                        Changed?.Invoke();
                    }
                    return;
                }
            }
            catch { }
        }

        public async Task Remove(MusicItem it)
        {
            int i = Items.IndexOf(it);
            if (i < 0) return;
            bool wasCurrent = i == Index;
            Items.RemoveAt(i);
            resumeIdx = -1;
            if (wasCurrent)
            {
                if (loadedIdx == i) await Js("lb.pause()");
                loadedIdx = -1;
                Playing = false;
                Pos = 0;
                Index = Items.Count > 0 ? Math.Min(i, Items.Count - 1) : -1;
                Dur = Index >= 0 ? Items[Index].Duration : 0;
            }
            else
            {
                if (i < Index) Index--;
                if (i < loadedIdx) loadedIdx--;
            }
            Save();
            Changed?.Invoke();
        }

        // ---------- ссылки ----------
        static MusicItem? Parse(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
            string h = u.Host.ToLowerInvariant();

            if (h.EndsWith("youtube.com") || h == "youtu.be" || h.EndsWith("youtube-nocookie.com"))
            {
                var m = Regex.Match(url, @"(?:v=|youtu\.be/|shorts/|embed/|live/)([A-Za-z0-9_-]{11})");
                return m.Success ? new MusicItem { Url = url, Provider = "yt", Id = m.Groups[1].Value } : null;
            }
            if (h.EndsWith("spotify.com"))
            {
                var m = Regex.Match(u.AbsolutePath, @"/(track|episode|album|playlist|show)/([A-Za-z0-9]+)");
                return m.Success ? new MusicItem { Url = url, Provider = "sp", Id = $"spotify:{m.Groups[1].Value}:{m.Groups[2].Value}" } : null;
            }
            if (h.EndsWith("soundcloud.com"))
                return new MusicItem { Url = url, Provider = "sc", Id = url };
            if (h.Contains("music.yandex"))
                return new MusicItem { Url = url, Provider = "yandex", Id = u.AbsolutePath };
            return null;
        }

        static async Task FillMeta(MusicItem it)
        {
            string? title = null, thumb = null;
            try
            {
                switch (it.Provider)
                {
                    case "yt":
                        {
                            string j = await http.GetStringAsync("https://www.youtube.com/oembed?format=json&url=" +
                                Uri.EscapeDataString("https://www.youtube.com/watch?v=" + it.Id));
                            using var d = JsonDocument.Parse(j);
                            title = d.RootElement.GetProperty("title").GetString();
                            thumb = $"https://i.ytimg.com/vi/{it.Id}/mqdefault.jpg";
                            break;
                        }
                    case "sp":
                    case "sc":
                        {
                            string api = it.Provider == "sp"
                                ? "https://open.spotify.com/oembed?url="
                                : "https://soundcloud.com/oembed?format=json&url=";
                            string j = await http.GetStringAsync(api + Uri.EscapeDataString(it.Url));
                            using var d = JsonDocument.Parse(j);
                            title = d.RootElement.GetProperty("title").GetString();
                            if (d.RootElement.TryGetProperty("thumbnail_url", out var t)) thumb = t.GetString();
                            break;
                        }
                    case "yandex":
                        {
                            string html = await http.GetStringAsync(it.Url);
                            var mt = Regex.Match(html, @"<title>(.*?)</title>", RegexOptions.Singleline);
                            if (mt.Success) title = System.Net.WebUtility.HtmlDecode(mt.Groups[1].Value).Trim();
                            var mi = Regex.Match(html, "property=\"og:image\" content=\"([^\"]+)\"");
                            if (mi.Success) thumb = mi.Groups[1].Value;
                            break;
                        }
                }
            }
            catch { }
            it.Title = string.IsNullOrWhiteSpace(title) ? it.Url : title!;
            it.Thumb = thumb;
        }

        // ---------- управление ----------
        public async Task PlayIndex(int i)
        {
            if (i < 0 || i >= Items.Count) return;
            var it = Items[i];
            bool wasPlaying = Playing && loadedIdx >= 0;
            fadeGen++;
            Index = i;
            Pos = 0;
            Dur = it.Duration;
            Status = "";

            if (it.Provider == "yandex")
            {
                Playing = false;
                loadedIdx = -1;
                await Js("lb.pause()");
                OpenExternal?.Invoke(it);
                Status = "Яндекс Музыка открыта во вкладке (управление недоступно)";
                Changed?.Invoke();
                return;
            }

            if (!await EnsureView())
            {
                Status = "Не удалось запустить плеер";
                Changed?.Invoke();
                return;
            }

            int v = (int)Math.Round(Volume * 100);

            // плавное переключение: сначала приглушаем текущий трек
            if (FadeEnabled && wasPlaying)
            {
                Changed?.Invoke();
                if (!await Fade(v, 0, 300)) return;
            }

            loadedIdx = i;
            Playing = true;
            loadedAt = DateTime.UtcNow;
            int start = FadeEnabled ? 0 : v;
            await Js($"lb.load({Q(it.Provider)},{Q(it.Id)},{start})");
            if (resumeIdx == i && resumePos > 1)
            {
                double rp = resumePos;
                resumeIdx = -1;
                _ = ResumeSeek(i, rp);
            }
            resumeIdx = -1;
            Changed?.Invoke();
            if (FadeEnabled) await Fade(0, v, 600, true);
        }

        public async Task Toggle()
        {
            if (Items.Count == 0) return;
            if (Index < 0) Index = 0;
            if (loadedIdx != Index) { await PlayIndex(Index); return; }

            int v = (int)Math.Round(Volume * 100);
            if (Playing)
            {
                Playing = false;
                Changed?.Invoke();
                if (FadeEnabled && !await Fade(v, 0, 350)) return;
                await Js("lb.pause()");
                if (FadeEnabled) await Js($"lb.vol({v})");
            }
            else
            {
                Playing = true;
                loadedAt = DateTime.UtcNow;
                Changed?.Invoke();
                if (FadeEnabled) await Js("lb.raw(0)");
                await Js("lb.play()");
                if (FadeEnabled) await Fade(0, v, 450, true);
            }
        }

        // плавное изменение громкости (false — если его перебила другая команда)
        async Task<bool> Fade(double from, double to, int ms, bool commit = false)
        {
            int gen = ++fadeGen;
            int steps = Math.Max(1, ms / 40);
            for (int i = 1; i <= steps; i++)
            {
                if (gen != fadeGen) return false;
                int v = (int)Math.Round(from + (to - from) * i / steps);
                await Js(i == steps && commit ? $"lb.vol({v})" : $"lb.raw({v})");
                await Task.Delay(ms / steps);
            }
            return gen == fadeGen;
        }

        public async Task Pause()
        {
            Playing = false;
            await Js("lb.pause()");
            Changed?.Invoke();
        }

        public async Task Next(bool auto = false)
        {
            if (Items.Count == 0) return;
            int n;
            if (Shuffle && Items.Count > 1)
            {
                do n = rng.Next(Items.Count); while (n == Index);
            }
            else
            {
                n = Index + 1;
                if (n >= Items.Count)
                {
                    if (Repeat) n = 0;
                    else
                    {
                        if (auto) { Playing = false; Pos = 0; Changed?.Invoke(); return; }
                        n = 0;
                    }
                }
            }
            await PlayIndex(n);
        }

        public async Task Prev()
        {
            if (Items.Count == 0) return;
            if (Pos > 3 && loadedIdx == Index) { await Seek(0); return; }
            int n = Index - 1;
            if (n < 0) n = Items.Count - 1;
            await PlayIndex(n);
        }

        public async Task Seek(double frac)
        {
            if (Dur <= 0 || loadedIdx != Index) return;
            double sec = Dur * Math.Clamp(frac, 0, 1);
            Pos = sec;
            await Js("lb.seek(" + sec.ToString("F1", CultureInfo.InvariantCulture) + ")");
        }

        public async Task SetVolume(double v)
        {
            Volume = Math.Clamp(v, 0, 1);
            await Js("lb.vol(" + (int)Math.Round(Volume * 100) + ")");
        }

        // ---------- скрытый плеер ----------
        Task<bool> EnsureView() => initTask ??= InitView();

        async Task<bool> InitView()
        {
            try
            {
                var env = getEnv();
                if (env == null) { initTask = null; return false; }

                view = new WebView2
                {
                    Width = 2, Height = 2,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    IsHitTestVisible = false
                };
                host.Children.Add(view);
                await view.EnsureCoreWebView2Async(env);

                var c = view.CoreWebView2;
                Directory.CreateDirectory(playerDir);
                File.WriteAllText(Path.Combine(playerDir, "player.html"), PlayerHtml);
                c.SetVirtualHostNameToFolderMapping("lb.local", playerDir, CoreWebView2HostResourceAccessKind.Allow);
                c.WebMessageReceived += OnMessage;

                var tcs = new TaskCompletionSource<bool>();
                EventHandler<CoreWebView2NavigationCompletedEventArgs>? h = null;
                h = (_, _) => { c.NavigationCompleted -= h; tcs.TrySetResult(true); };
                c.NavigationCompleted += h;
                c.Navigate("https://lb.local/player.html");
                await tcs.Task;
                return true;
            }
            catch (Exception ex)
            {
                Status = "Плеер: " + ex.Message;
                initTask = null;
                return false;
            }
        }

        async Task Js(string script)
        {
            if (view?.CoreWebView2 == null) return;
            try { await view.CoreWebView2.ExecuteScriptAsync(script); } catch { }
        }

        static string Q(string s) => JsonSerializer.Serialize(s);

        void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                using var d = JsonDocument.Parse(e.TryGetWebMessageAsString());
                var r = d.RootElement;
                string t = r.GetProperty("t").GetString() ?? "";

                if (t == "tick")
                {
                    if (loadedIdx != Index || loadedIdx < 0) return;
                    Pos = r.GetProperty("pos").GetDouble();
                    double dur = r.GetProperty("dur").GetDouble();
                    bool pl = r.GetProperty("playing").GetBoolean();

                    bool changed = false;
                    if (dur > 0 && Math.Abs(Dur - dur) > 0.5)
                    {
                        Dur = dur;
                        if (Math.Abs(Items[Index].Duration - dur) > 1) { Items[Index].Duration = dur; Save(); }
                        changed = true;
                    }
                    bool grace = (DateTime.UtcNow - loadedAt).TotalSeconds < 3;
                    if (Playing != pl && !(grace && !pl)) { Playing = pl; changed = true; }
                    if (changed) Changed?.Invoke();
                    Ticked?.Invoke();
                    if ((DateTime.UtcNow - lastStateSave).TotalSeconds > 5) SaveState();
                }
                else if (t == "ended")
                {
                    _ = Next(true);
                }
                else if (t == "error")
                {
                    Status = "Не удалось воспроизвести (автор запретил встраивание?)";
                    Playing = false;
                    Changed?.Invoke();
                }
            }
            catch { }
        }

        public void Dispose()
        {
            SaveState();
            try { view?.Dispose(); } catch { }
        }

        // ---------- страница плеера ----------
        const string PlayerHtml = """
<!doctype html>
<html><head><meta charset="utf-8"><title>player</title>
<meta name="referrer" content="strict-origin-when-cross-origin">
<style>html,body{margin:0;background:#000;overflow:hidden}iframe{border:0}</style></head>
<body>
<div id="yt"></div><div id="sp"></div><div id="scbox"></div>
<script>
var post=function(o){try{chrome.webview.postMessage(JSON.stringify(o));}catch(e){}};
var prov=null,vol=80;
var yt=null,ytReady=false,ytCur=null,ytInit=null;
var sp=null,spApi=null,spPending=null,spState=null,spEnded=false;
var sc=null,scState=null,scPending=null;

/* ---------- YouTube ---------- */
var s1=document.createElement('script');s1.src='https://www.youtube.com/iframe_api';document.head.appendChild(s1);
window.onYouTubeIframeAPIReady=function(){ if(ytCur){ytLoad(ytCur);} };
function ytLoad(id){
  ytCur=id;
  if(!(window.YT&&YT.Player)) return;
  if(yt&&ytReady){ yt.loadVideoById(id); yt.setVolume(vol); return; }
  if(yt) return;
  ytInit=id;
  yt=new YT.Player('yt',{width:'320',height:'180',videoId:id,
    playerVars:{autoplay:1,playsinline:1,origin:location.origin},
    events:{
      onReady:function(e){ytReady=true;e.target.setVolume(vol);if(ytCur&&ytCur!==ytInit)e.target.loadVideoById(ytCur);},
      onStateChange:function(e){if(e.data===0)post({t:'ended'});},
      onError:function(e){post({t:'error',code:e.data});}
    }});
}

/* ---------- Spotify ---------- */
var spLoading=false;
function needSp(){ if(spLoading)return; spLoading=true; var s2=document.createElement('script');s2.src='https://open.spotify.com/embed/iframe-api/v1';s2.async=true;document.head.appendChild(s2); }
window.onSpotifyIframeApiReady=function(api){ spApi=api; if(spPending){var u=spPending;spPending=null;spLoad(u);} };
function spLoad(uri){
  if(!spApi){spPending=uri;needSp();return;}
  spEnded=false;spState=null;
  if(sp){ sp.loadUri(uri); setTimeout(function(){try{sp.play();}catch(e){}},700); return; }
  spApi.createController(document.getElementById('sp'),{uri:uri,width:300,height:80},function(c){
    sp=c;
    c.addListener('ready',function(){try{c.play();}catch(e){}});
    c.addListener('playback_update',function(e){
      var d=e.data;
      spState={pos:d.position/1000,dur:d.duration/1000,paused:(d.isPaused&&!d.isBuffering)};
      if(!spEnded&&d.duration>0&&d.position>=d.duration-300&&d.isPaused){spEnded=true;post({t:'ended'});}
    });
  });
}

/* ---------- SoundCloud ---------- */
var scLoading=false;
function needSc(){ if(scLoading)return; scLoading=true; var s3=document.createElement('script');s3.src='https://w.soundcloud.com/player/api.js';document.head.appendChild(s3); }
function scLoad(url){
  if(!(window.SC&&SC.Widget)){needSc();scPending=url;setTimeout(function(){if(scPending){var u=scPending;scPending=null;scLoad(u);}},500);return;}
  scState=null;
  if(sc){ sc.load(url,{auto_play:true}); return; }
  var f=document.createElement('iframe');f.id='scf';f.width='300';f.height='120';f.allow='autoplay';
  f.src='https://w.soundcloud.com/player/?auto_play=true&url='+encodeURIComponent(url);
  document.getElementById('scbox').appendChild(f);
  sc=SC.Widget(f);
  sc.bind(SC.Widget.Events.READY,function(){sc.setVolume(vol);});
  sc.bind(SC.Widget.Events.PLAY,function(){
    if(!scState)scState={pos:0,dur:0,playing:true};
    scState.playing=true;
    sc.getDuration(function(d){if(scState)scState.dur=d/1000;});
  });
  sc.bind(SC.Widget.Events.PAUSE,function(){if(scState)scState.playing=false;});
  sc.bind(SC.Widget.Events.PLAY_PROGRESS,function(e){
    if(!scState)scState={pos:0,dur:0,playing:true};
    scState.pos=e.currentPosition/1000;
  });
  sc.bind(SC.Widget.Events.FINISH,function(){post({t:'ended'});});
}

function pauseOthers(p){
  try{
    if(p!=='yt'&&yt&&yt.pauseVideo)yt.pauseVideo();
    if(p!=='sp'&&sp)sp.pause();
    if(p!=='sc'&&sc)sc.pause();
  }catch(e){}
}

var lb={
  load:function(p,id,v){vol=v;pauseOthers(p);prov=p;
    if(p==='yt')ytLoad(id);else if(p==='sp')spLoad(id);else if(p==='sc')scLoad(id);},
  play:function(){try{
    if(prov==='yt'&&yt&&yt.playVideo)yt.playVideo();
    else if(prov==='sp'&&sp){if(sp.resume)sp.resume();else sp.play();}
    else if(prov==='sc'&&sc)sc.play();}catch(e){}},
  pause:function(){try{
    if(yt&&yt.pauseVideo)yt.pauseVideo();
    if(sp)sp.pause();
    if(sc)sc.pause();}catch(e){}},
  seek:function(s){try{
    if(prov==='yt'&&yt&&yt.seekTo)yt.seekTo(s,true);
    else if(prov==='sp'&&sp)sp.seek(s);
    else if(prov==='sc'&&sc)sc.seekTo(s*1000);}catch(e){}},
  raw:function(v){try{
    if(yt&&yt.setVolume)yt.setVolume(v);
    if(sc)sc.setVolume(v);}catch(e){}},
  vol:function(v){vol=v;try{
    if(yt&&yt.setVolume)yt.setVolume(v);
    if(sc)sc.setVolume(v);}catch(e){}}
};

setInterval(function(){
  var pos=0,dur=0,pl=false;
  try{
    if(prov==='yt'&&yt&&yt.getCurrentTime){pos=yt.getCurrentTime()||0;dur=yt.getDuration()||0;var st=yt.getPlayerState();pl=(st===1||st===3);}
    else if(prov==='sp'&&spState){pos=spState.pos;dur=spState.dur;pl=!spState.paused;}
    else if(prov==='sc'&&scState){pos=scState.pos;dur=scState.dur;pl=scState.playing;}
  }catch(e){}
  post({t:'tick',pos:pos,dur:dur,playing:pl});
},500);
</script>
</body></html>
""";
    }

    /// <summary>Тонкий ползунок как на макете: линия + белый круг.</summary>
    public class MiniSlider : FrameworkElement
    {
        static readonly Brush TrackBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255)));
        static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

        double val;
        bool dragging;

        public event Action<double>? Changed;      // пока тянем
        public event Action<double>? Committed;    // отпустили

        public bool IsDragging => dragging;

        public double Value
        {
            get => val;
            set { val = Math.Clamp(value, 0, 1); InvalidateVisual(); }
        }

        public MiniSlider() { Cursor = Cursors.Hand; }

        protected override Size MeasureOverride(Size a) =>
            new Size(double.IsInfinity(a.Width) ? 120 : a.Width, 24);

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight, cy = h / 2;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            dc.DrawRoundedRectangle(TrackBrush, null, new Rect(0, cy - 2.5, w, 5), 2.5, 2.5);
            double x = Math.Clamp(val * Math.Max(0, w - 18) + 9, 9, Math.Max(9, w - 9));
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(0, cy - 2.5, x, 5), 2.5, 2.5);
            dc.DrawEllipse(Brushes.White, null, new Point(x, cy), 9, 9);
        }

        void SetFrom(double x)
        {
            val = Math.Clamp((x - 9) / Math.Max(1, ActualWidth - 18), 0, 1);
            InvalidateVisual();
            Changed?.Invoke(val);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            dragging = true;
            CaptureMouse();
            SetFrom(e.GetPosition(this).X);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging) SetFrom(e.GetPosition(this).X);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            ReleaseMouseCapture();
            Committed?.Invoke(val);
            e.Handled = true;
        }
    }
}
