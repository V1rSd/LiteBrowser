using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.Web.WebView2.Core;

namespace LiteBrowser
{
    public enum ScanOutcome { Clean, Removed, Threat, Skipped }

    public sealed record CrxInfo(string Version, string Codebase, string? Hash);

    public partial class MainWindow
    {
        // =====================================================================
        //  Автообновление расширений напрямую из Chrome Web Store.
        //  Так же, как это делает сам Chrome: спрашиваем у сервера «есть ли версия новее
        //  установленной», скачиваем, проверяем SHA-256 (если сервер его дал) и ставим.
        // =====================================================================
        static readonly TimeSpan ExtCheckEvery = TimeSpan.FromHours(6);
        DispatcherTimer? extTimer;
        bool extChecking;

        void StartExtensionUpdates()
        {
            extTimer = new DispatcherTimer { Interval = ExtCheckEvery };
            extTimer.Tick += async (_, _) => await UpdateExtensions(false);
            extTimer.Start();
            _ = FirstExtensionCheck();
        }

        async Task FirstExtensionCheck()
        {
            await Task.Delay(TimeSpan.FromSeconds(30));   // не мешаем запуску
            if (DateTime.UtcNow - cfg.LastExtCheck >= ExtCheckEvery)
                await UpdateExtensions(false);
        }

        async void ExtUpdate_Click(object s, RoutedEventArgs e)
        {
            ExtStatus.Text = "Проверяю обновления...";
            await UpdateExtensions(true);
        }

        async Task UpdateExtensions(bool manual)
        {
            if (extChecking) return;
            extChecking = true;
            int updated = 0, failed = 0, total = 0;
            try
            {
                string root = Path.Combine(DataDir, "extensions");
                if (Directory.Exists(root))
                {
                    foreach (var dir in Directory.GetDirectories(root))
                    {
                        string id = Path.GetFileName(dir);
                        if (id.EndsWith(".new")) { try { Directory.Delete(dir, true); } catch { } continue; }
                        if (!Regex.IsMatch(id, "^[a-p]{32}$")) continue;
                        total++;
                        try { if (await UpdateOneExtension(id, dir)) updated++; }
                        catch { failed++; }
                    }
                }
                if (failed < total || total == 0)
                {
                    cfg.LastExtCheck = DateTime.UtcNow;
                    SaveSettings();
                }
                if (updated > 0) await RefreshExtensions();

                string msg = updated > 0 ? $"Обновлено расширений: {updated}. Откройте страницы заново." +
                                     (lastCrxVerified ? "" : " (сервер не прислал SHA-256, проверка суммы не выполнена)")
                           : failed > 0 && failed == total ? "Не удалось проверить обновления (нет сети?)."
                           : "Все расширения актуальны.";
                if (manual || updated > 0) ExtStatus.Text = msg;
            }
            finally { extChecking = false; }
        }

        bool lastCrxVerified;

        // Спрашивает у Chrome Web Store, какая версия актуальна (null — обновления нет)
        async Task<CrxInfo?> QueryCrx(string id, string curVersion)
        {
            string url = "https://clients2.google.com/service/update2/crx?prodversion=" + ProdVersion() +
                         "&acceptformat=crx2,crx3&x=" + Uri.EscapeDataString($"id={id}&v={curVersion}&uc");
            var xml = XDocument.Parse(await http.GetStringAsync(url));
            var uc = xml.Descendants().FirstOrDefault(x => x.Name.LocalName == "updatecheck");
            if (uc == null || (string?)uc.Attribute("status") == "noupdate") return null;

            string? code = (string?)uc.Attribute("codebase");
            string? ver = (string?)uc.Attribute("version");
            if (code == null || ver == null) return null;
            if (!code.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;   // только https
            return new CrxInfo(ver, code, (string?)uc.Attribute("hash_sha256"));
        }

        // Скачивает файл расширения и сверяет SHA-256, если сервер его указал. Несовпадение — ошибка.
        async Task<byte[]> FetchCrx(CrxInfo info)
        {
            byte[] data = await http.GetByteArrayAsync(info.Codebase);
            if (!string.IsNullOrEmpty(info.Hash))
            {
                string actual = Convert.ToHexString(SHA256.HashData(data));
                if (!actual.Equals(info.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Контрольная сумма SHA-256 не совпала, файл отклонён");
            }
            lastCrxVerified = !string.IsNullOrEmpty(info.Hash);
            return data;
        }

        async Task<bool> UpdateOneExtension(string id, string dir)
        {
            string manifest = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifest)) return false;
            string cur;
            using (var d = JsonDocument.Parse(File.ReadAllText(manifest)))
                cur = d.RootElement.GetProperty("version").GetString() ?? "0";

            var info = await QueryCrx(id, cur);
            if (info == null || !IsNewer(info.Version, cur)) return false;
            byte[] data = await FetchCrx(info);
            await InstallCrxData(id, data);
            return true;
        }

        static bool IsNewer(string a, string b)
        {
            static int[] P(string s) => s.Split('.')
                .Select(x => int.TryParse(new string(x.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0)
                .ToArray();
            var pa = P(a);
            var pb = P(b);
            for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
            {
                int va = i < pa.Length ? pa[i] : 0, vb = i < pb.Length ? pb[i] : 0;
                if (va != vb) return va > vb;
            }
            return false;
        }

        // Распаковка во временную папку и подмена: если что-то пошло не так, старая версия остаётся
        async Task InstallCrxData(string id, byte[] data)
        {
            int off = CrxZipOffset(data);
            string dir = Path.Combine(DataDir, "extensions", id);
            string tmp = dir + ".new";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            using (var zip = new ZipArchive(new MemoryStream(data, off, data.Length - off)))
                zip.ExtractToDirectory(tmp);
            string meta = Path.Combine(tmp, "_metadata");
            if (Directory.Exists(meta)) Directory.Delete(meta, true);
            if (!File.Exists(Path.Combine(tmp, "manifest.json")))
            {
                Directory.Delete(tmp, true);
                throw new InvalidDataException("В архиве нет manifest.json");
            }
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.Move(tmp, dir);

            var p = await GetProfile();
            await p.AddBrowserExtensionAsync(dir);
        }

        // =====================================================================
        //  Предупреждение при установке расширения из папки
        // =====================================================================
        bool ConfirmLocalExtension(string folder)
        {
            string name = Path.GetFileName(folder.TrimEnd('\\', '/'));
            string version = "";
            bool allSites = false;
            string manifest = Path.Combine(folder, "manifest.json");
            if (!File.Exists(manifest))
            {
                MessageBox.Show(this, "В этой папке нет файла manifest.json. Выберите папку с распакованным расширением.",
                    "Расширение из папки", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
            try
            {
                using var d = JsonDocument.Parse(File.ReadAllText(manifest));
                var r = d.RootElement;
                if (r.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } nm && !nm.StartsWith("__MSG_"))
                    name = nm;
                if (r.TryGetProperty("version", out var v)) version = v.GetString() ?? "";
                foreach (var key in new[] { "permissions", "host_permissions" })
                    if (r.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                        foreach (var item in arr.EnumerateArray())
                        {
                            string s = item.GetString() ?? "";
                            if (s == "<all_urls>" || s == "*://*/*" || s == "http://*/*" || s == "https://*/*") allSites = true;
                        }
                if (r.TryGetProperty("content_scripts", out var cs) && cs.ValueKind == JsonValueKind.Array)
                    foreach (var script in cs.EnumerateArray())
                        if (script.TryGetProperty("matches", out var m) && m.ValueKind == JsonValueKind.Array)
                            foreach (var item in m.EnumerateArray())
                            {
                                string s = item.GetString() ?? "";
                                if (s == "<all_urls>" || s == "*://*/*" || s == "http://*/*" || s == "https://*/*") allSites = true;
                            }
            }
            catch { /* нечитаемый manifest — всё равно предупреждаем */ }

            string text = $"Расширение: {name}" + (version.Length > 0 ? $" (версия {version})" : "") + "\n\n" +
                "Оно не проверялось магазином и не будет обновляться автоматически.\n" +
                "Расширение может читать и менять страницы, которые вы открываете, " +
                "в том числе видеть данные, которые вы на них вводите." +
                (allSites ? "\n\n⚠ Это расширение запрашивает доступ ко ВСЕМ сайтам." : "") +
                "\n\nУстанавливайте только если доверяете источнику. Установить?";
            return MessageBox.Show(this, text, "Расширение из папки — предупреждение",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        // =====================================================================
        //  Блокировка опасных адресов при переходе (с любой страницы, а не только из адресной строки)
        // =====================================================================
        static readonly HashSet<string> SafeSchemes = new(StringComparer.OrdinalIgnoreCase)
        {
            "http", "https", "about", "blob", "chrome-extension", "chrome-error", "mailto", "tel"
        };

        void CheckNavigation(BrowserTab tab, CoreWebView2NavigationStartingEventArgs a)
        {
            if (!Uri.TryCreate(a.Uri, UriKind.Absolute, out var u)) { a.Cancel = true; return; }
            if (SafeSchemes.Contains(u.Scheme)) return;

            // file: разрешён только для адреса, который пользователь сам ввёл в адресную строку
            if (u.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase) && tab.AllowedFile != null &&
                Uri.TryCreate(tab.AllowedFile, UriKind.Absolute, out var allowed) &&
                string.Equals(u.GetLeftPart(UriPartial.Query), allowed.GetLeftPart(UriPartial.Query),
                              StringComparison.OrdinalIgnoreCase))
                return;

            a.Cancel = true;
            if (a.IsUserInitiated)
            {
                string scheme = u.Scheme;
                Dispatcher.BeginInvoke(new Action(() =>
                    MessageBox.Show(this, $"Переход заблокирован: адреса вида «{scheme}:» небезопасны.",
                        "Защита", MessageBoxButton.OK, MessageBoxImage.Warning)));
            }
        }

        // =====================================================================
        //  Проверка скачанных файлов через Microsoft Defender (MpCmdRun.exe)
        // =====================================================================
        async Task ScanDownload(DownloadItem it)
        {
            RenderDownloadsIfOpen();
            var (outcome, note) = await DefenderScan(it.FilePath);
            it.Note = note;
            it.State = outcome is ScanOutcome.Clean or ScanOutcome.Skipped ? "done" : "threat";
            SaveDownloads();
            RenderDownloadsIfOpen();
        }

        static string? FindMpCmdRun()
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string a = Path.Combine(pf, "Windows Defender", "MpCmdRun.exe");
            if (File.Exists(a)) return a;
            string platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                                           "Microsoft", "Windows Defender", "Platform");
            if (Directory.Exists(platform))
                foreach (var dir in Directory.GetDirectories(platform).OrderByDescending(d => d))
                {
                    string c = Path.Combine(dir, "MpCmdRun.exe");
                    if (File.Exists(c)) return c;
                }
            return null;
        }

        static async Task<(ScanOutcome, string)> DefenderScan(string path)
        {
            try
            {
                if (!File.Exists(path)) return (ScanOutcome.Skipped, "не проверено: файл не найден");
                if (new FileInfo(path).Length > 2L * 1024 * 1024 * 1024)
                    return (ScanOutcome.Skipped, "не проверено: файл слишком большой");
                string? exe = FindMpCmdRun();
                if (exe == null) return (ScanOutcome.Skipped, "не проверено: Defender не найден");

                var psi = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                foreach (var arg in new[] { "-Scan", "-ScanType", "3", "-File", path }) psi.ArgumentList.Add(arg);

                using var p = Process.Start(psi);
                if (p == null) return (ScanOutcome.Skipped, "не проверено: не удалось запустить Defender");
                _ = p.StandardOutput.ReadToEndAsync();
                _ = p.StandardError.ReadToEndAsync();
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                try { await p.WaitForExitAsync(cts.Token); }
                catch (OperationCanceledException)
                {
                    try { p.Kill(true); } catch { }
                    return (ScanOutcome.Skipped, "не проверено: проверка заняла слишком много времени");
                }

                // Код 0 бывает и при «чисто», и при «угроза найдена и удалена» — различаем по наличию файла
                if (!File.Exists(path)) return (ScanOutcome.Removed, "Defender обнаружил угрозу и удалил файл");
                if (p.ExitCode == 0) return (ScanOutcome.Clean, "проверено Defender");
                return (ScanOutcome.Threat, "Defender сообщил об угрозе или ошибке проверки. Не открывайте файл");
            }
            catch { return (ScanOutcome.Skipped, "не проверено: не удалось запустить проверку"); }
        }

        // =====================================================================
        //  Менеджер паролей и автозаполнение: встроенный в движок Microsoft Edge (WebView2).
        //  Обновляется вместе с WebView2 Runtime автоматически через Windows/Edge.
        // =====================================================================
        void ApplyPasswordSettings(CoreWebView2 c)
        {
            c.Settings.IsPasswordAutosaveEnabled = cfg.PasswordManager;
            c.Settings.IsGeneralAutofillEnabled = cfg.PasswordManager;
        }

        void PwToggle_Click(object s, RoutedEventArgs e)
        {
            cfg.PasswordManager = !cfg.PasswordManager;
            SaveSettings();
            RefreshDataSettings();
            foreach (var t in tabs)
                if (t.View?.CoreWebView2 != null) ApplyPasswordSettings(t.View.CoreWebView2);
        }

        async void PwClear_Click(object s, RoutedEventArgs e)
        {
            var r = MessageBox.Show(this,
                "Удалить все сохранённые пароли и данные автозаполнения из этого браузера?\nОтменить это нельзя.",
                "Очистка данных", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) return;
            try
            {
                var p = await GetProfile();
                await p.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.PasswordAutosave |
                                               CoreWebView2BrowsingDataKinds.GeneralAutofill);
                PwStatus.Text = "Сохранённые пароли и данные форм удалены.";
            }
            catch (Exception ex) { PwStatus.Text = "Ошибка: " + ex.Message; }
        }
    }
}
