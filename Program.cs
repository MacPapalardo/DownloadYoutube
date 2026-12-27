using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LocalShortsDownloader
{
    public enum AuthMode { Browser, CookiesFile, None }
    public enum DownloadFormatMode { VideoAndAudio, AudioOnlyMp3, AudioOnlyM4a, VideoOnly }
    public enum FileNameTemplateMode { ChannelAndId, VideoIdOnly, DateTime, ChannelAndTitle, TitleOnly }

    public class ConsoleAppSettings
    {
        public AuthMode AuthType { get; set; } = AuthMode.Browser;
        public string BrowserName { get; set; } = "firefox";
        public string DownloadDirectory { get; set; }
        public DownloadFormatMode FormatMode { get; set; } = DownloadFormatMode.VideoAndAudio;
        public FileNameTemplateMode FileNameMode { get; set; } = FileNameTemplateMode.ChannelAndId;

        public bool UseStrategy1 { get; set; } = true;
        public bool UseStrategy2 { get; set; } = true;
        public bool UseStrategy3 { get; set; } = true;
        public bool UseStrategy4 { get; set; } = true;

        public bool AutoSessionReset { get; set; } = true;

        public ConsoleAppSettings()
        {
            DownloadDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        public static ConsoleAppSettings Load(string baseDir)
        {
            var s = new ConsoleAppSettings();
            string settingsPath = Path.Combine(baseDir, "settings.txt");
            string cookiesPath = Path.Combine(baseDir, "cookies.txt");
            bool hasCookies = File.Exists(cookiesPath) && new FileInfo(cookiesPath).Length > 0;

            if (!File.Exists(settingsPath))
            {
                if (hasCookies) s.AuthType = AuthMode.CookiesFile;
                s.Save(baseDir);
                return s;
            }

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string rawLine in File.ReadAllLines(settingsPath, Encoding.UTF8))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq > 0)
                    map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }

            if (map.TryGetValue("browser", out string bVal))
            {
                if (bVal.Equals("none", StringComparison.OrdinalIgnoreCase)) s.AuthType = AuthMode.None;
                else { s.BrowserName = bVal; s.AuthType = AuthMode.Browser; }
            }

            if (map.TryGetValue("auth_mode", out string aVal) && Enum.TryParse(aVal, true, out AuthMode pAuth))
                s.AuthType = pAuth;
            else if (hasCookies && !map.ContainsKey("auth_mode"))
                s.AuthType = AuthMode.CookiesFile;

            if (map.TryGetValue("download_dir", out string dVal) && !string.IsNullOrWhiteSpace(dVal))
                s.DownloadDirectory = dVal;

            if (map.TryGetValue("format", out string fVal) && Enum.TryParse(fVal, true, out DownloadFormatMode pFmt))
                s.FormatMode = pFmt;

            if (map.TryGetValue("filename_mode", out string fnVal) && Enum.TryParse(fnVal, true, out FileNameTemplateMode pFn))
                s.FileNameMode = pFn;

            if (map.TryGetValue("strategies", out string stVal))
            {
                var parts = stVal.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToHashSet();
                s.UseStrategy1 = parts.Contains("1");
                s.UseStrategy2 = parts.Contains("2");
                s.UseStrategy3 = parts.Contains("3");
                s.UseStrategy4 = parts.Contains("4");
                if (!s.UseStrategy1 && !s.UseStrategy2 && !s.UseStrategy3 && !s.UseStrategy4) s.UseStrategy1 = true;
            }

            if (map.TryGetValue("auto_reset", out string rVal) && bool.TryParse(rVal, out bool bReset))
                s.AutoSessionReset = bReset;

            return s;
        }

        public void Save(string baseDir)
        {
            string settingsPath = Path.Combine(baseDir, "settings.txt");
            var strats = new List<string>();
            if (UseStrategy1) strats.Add("1");
            if (UseStrategy2) strats.Add("2");
            if (UseStrategy3) strats.Add("3");
            if (UseStrategy4) strats.Add("4");
            if (strats.Count == 0) strats.Add("1");

            string browserLine = AuthType == AuthMode.None ? "none" : (string.IsNullOrWhiteSpace(BrowserName) ? "firefox" : BrowserName.Trim());

            var sb = new StringBuilder();
            sb.AppendLine("# Конфигурация LocalShortsDownloader");
            sb.AppendLine("# auth_mode: Browser | CookiesFile | None");
            sb.AppendLine($"auth_mode={AuthType}");
            sb.AppendLine($"browser={browserLine}");
            sb.AppendLine($"download_dir={DownloadDirectory}");
            sb.AppendLine("# format: VideoAndAudio | AudioOnlyMp3 | AudioOnlyM4a | VideoOnly");
            sb.AppendLine($"format={FormatMode}");
            sb.AppendLine("# filename_mode: ChannelAndId | VideoIdOnly | DateTime | ChannelAndTitle | TitleOnly");
            sb.AppendLine($"filename_mode={FileNameMode}");
            sb.AppendLine($"strategies={string.Join(",", strats)}");
            sb.AppendLine($"auto_reset={AutoSessionReset}");

            File.WriteAllText(settingsPath, sb.ToString(), Encoding.UTF8);
        }
    }

    class Program
    {
        private static readonly Regex YoutubeRegex = new Regex(
            @"https?://(?:www\.|m\.)?(?:youtube\.com/(?:shorts/|watch\?(?:[^&\s]+&)*v=)|youtu\.be/)([a-zA-Z0-9_-]{11})",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly object ConsoleLock = new object();

        private static readonly string YtDlpDownloadUrl = string.Join("/",
            "https:/", "github.com", "yt-dlp", "yt-dlp", "releases", "latest", "download", "yt-dlp.exe");

        private static readonly string DenoDownloadUrl = string.Join("/",
            "https:/", "github.com", "denoland", "deno", "releases", "latest", "download", "deno-x86_64-pc-windows-msvc.zip");

        private static readonly string FfmpegDownloadUrl = string.Join("/",
            "https:/", "github.com", "yt-dlp", "FFmpeg-Builds", "releases", "download", "latest", "ffmpeg-master-latest-win64-gpl.zip");

        static void Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls13;
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;
            Console.Title = "Автономный загрузчик YouTube (Shorts & Video)";

            string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string ytdlpPath = Path.Combine(baseDir, "yt-dlp.exe");

            ConsoleAppSettings settings = ConsoleAppSettings.Load(baseDir);
            EnsureAndUpdateDependenciesAsync(baseDir).GetAwaiter().GetResult();

            if (!File.Exists(ytdlpPath))
            {
                PrintError("Не удалось загрузить 'yt-dlp.exe'. Проверьте подключение к интернету и перезапустите программу.");
                Console.ReadKey();
                return;
            }

            PrintCurrentConfig(settings);

            while (true)
            {
                Console.WriteLine("=======================================================");
                Console.WriteLine(" Вставьте ссылку на YouTube (или 'reset' / 'exit'):");
                Console.Write("> ");

                string input = Console.ReadLine();
                if (string.IsNullOrWhiteSpace(input)) continue;

                string cmd = input.Trim();
                if (cmd.Equals("exit", StringComparison.OrdinalIgnoreCase)) break;

                if (cmd.Equals("reset", StringComparison.OrdinalIgnoreCase))
                {
                    PerformSoftSessionReset(ytdlpPath);
                    continue;
                }

                settings = ConsoleAppSettings.Load(baseDir);
                ProcessUrl(cmd, baseDir, ytdlpPath, settings);
                Console.WriteLine();
            }
        }

        static void PrintCurrentConfig(ConsoleAppSettings s)
        {
            Console.ForegroundColor = ConsoleColor.DarkCyan;
            Console.WriteLine($"[Настройки]: Папка: {s.DownloadDirectory}");
            Console.WriteLine($"[Настройки]: Авторизация: {s.AuthType} ({s.BrowserName}) | Формат: {s.FormatMode} | Имя: {s.FileNameMode}");
            Console.ResetColor();
        }
        static void ProcessUrl(string rawInput, string baseDir, string ytdlpPath, ConsoleAppSettings settings)
        {
            Match match = YoutubeRegex.Match(rawInput);
            if (!match.Success)
            {
                PrintError("Неверный формат ссылки. Нужна ссылка вида https://youtube.com..., https://youtube.com... или youtu.be/...");
                return;
            }

            string videoUrl = match.Value;
            string videoId = match.Groups[1].Value;

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"[Ссылка валидна]: {videoUrl} (ID: {videoId})");
            Console.ResetColor();

            bool ok = DownloadWithFallbacks(videoUrl, videoId, baseDir, ytdlpPath, settings);

            if (!ok && settings.AutoSessionReset)
            {
                PrintWarning("Все выбранные стратегии не сработали. Выполняется автосброс сессии (1 раз)...");
                PerformSoftSessionReset(ytdlpPath);
                ok = DownloadWithFallbacks(videoUrl, videoId, baseDir, ytdlpPath, settings);
            }

            if (!ok)
            {
                PrintError("Не удалось скачать видео после всех попыток.");
            }
        }

        static bool DownloadWithFallbacks(string url, string videoId, string baseDir, string ytdlpPath, ConsoleAppSettings settings)
        {
            string downloadDir = settings.DownloadDirectory;
            if (!Directory.Exists(downloadDir))
            {
                try { Directory.CreateDirectory(downloadDir); } catch { }
            }

            string authArg = ResolveAuthArgument(baseDir, settings);
            string outputTemplate = BuildOutputTemplate(downloadDir, settings);
            string formatRule = BuildFormatRule(baseDir, settings) + " --windows-filenames";
            string networkRule = "--no-playlist --no-continue --socket-timeout 30 --retries 8 --fragment-retries 8 --extractor-retries 5";

            var strategies = new List<(string Name, string Args)>();
            if (settings.UseStrategy1)
                strategies.Add(("Стратегия 1: Автовыбор клиента yt-dlp + Cookies + IPv4", $"{authArg} -4 {formatRule} {networkRule}"));
            if (settings.UseStrategy2)
                strategies.Add(("Стратегия 2: Клиент TV / TV Downgraded + Cookies + IPv4", $"{authArg} -4 --extractor-args \"youtube:player_client=tv,tv_downgraded\" {formatRule} {networkRule}"));
            if (settings.UseStrategy3)
                strategies.Add(("Стратегия 3: Клиенты Android VR / Web Creator (без Cookies)", $"--no-cache-dir -4 --extractor-args \"youtube:player_client=android_vr,web_creator\" {formatRule} {networkRule}"));
            if (settings.UseStrategy4)
                strategies.Add(("Стратегия 4: Полный сетевой сброс (без IPv4) + Cookies", $"--no-cache-dir {authArg} {formatRule} {networkRule}"));
            if (strategies.Count == 0)
                strategies.Add(("Стратегия 1: Автовыбор клиента yt-dlp + Cookies + IPv4", $"{authArg} -4 {formatRule} {networkRule}"));

            for (int i = 0; i < strategies.Count; i++)
            {
                var strategy = strategies[i];
                Console.WriteLine();
                Console.ForegroundColor = ConsoleColor.Cyan;
                Console.WriteLine($"[Попытка {i + 1}/{strategies.Count}]: {strategy.Name}");
                Console.ResetColor();

                KillStaleProcesses();
                CleanupBrokenFiles(downloadDir, videoId);

                string fullArguments = $"{strategy.Args} -o \"{outputTemplate}\" \"{url}\"";
                int exitCode = RunProcess(ytdlpPath, fullArguments);

                if (exitCode == 0 && VerifyDownloadedFile(downloadDir, videoId))
                {
                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine($"[Успешно]: Файл сохранён в {downloadDir}");
                    Console.ResetColor();
                    return true;
                }

                PrintWarning($"Попытка {i + 1} не удалась.");
                KillStaleProcesses();
                CleanupBrokenFiles(downloadDir, videoId);

                if (i < strategies.Count - 1)
                {
                    Console.WriteLine("Пауза 3 сек перед следующей попыткой...");
                    Thread.Sleep(3000);
                }
            }

            return false;
        }

        static string ResolveAuthArgument(string baseDir, ConsoleAppSettings settings)
        {
            switch (settings.AuthType)
            {
                case AuthMode.CookiesFile:
                    string cookiesPath = Path.Combine(baseDir, "cookies.txt");
                    if (File.Exists(cookiesPath) && new FileInfo(cookiesPath).Length > 0)
                        return $"--cookies \"{cookiesPath}\"";
                    PrintWarning("Выбран режим CookiesFile, но файл cookies.txt не найден или пуст.");
                    return string.Empty;

                case AuthMode.Browser:
                    string browser = string.IsNullOrWhiteSpace(settings.BrowserName) ? "firefox" : settings.BrowserName.Trim();
                    return $"--cookies-from-browser {browser}";

                default:
                    return string.Empty;
            }
        }

        static string BuildFormatRule(string baseDir, ConsoleAppSettings settings)
        {
            switch (settings.FormatMode)
            {
                case DownloadFormatMode.AudioOnlyMp3:
                    return $"-f \"ba/b\" -x --audio-format mp3 --audio-quality 0 --ffmpeg-location \"{baseDir}\"";
                case DownloadFormatMode.AudioOnlyM4a:
                    return $"-f \"ba[ext=m4a]/ba\" --ffmpeg-location \"{baseDir}\"";
                case DownloadFormatMode.VideoOnly:
                    return $"-f \"bv*[ext=mp4]/bv*\" --remux-video mp4 --ffmpeg-location \"{baseDir}\"";
                default:
                    return $"-f \"bv*[ext=mp4]+ba[ext=m4a]/bv*+ba\" --merge-output-format mp4 --ffmpeg-location \"{baseDir}\"";
            }
        }

        static string BuildOutputTemplate(string targetDir, ConsoleAppSettings settings)
        {
            string pattern;
            switch (settings.FileNameMode)
            {
                case FileNameTemplateMode.VideoIdOnly:
                    pattern = "%(id)s.%(ext)s";
                    break;
                case FileNameTemplateMode.DateTime:
                    pattern = $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_[%(id)s].%(ext)s";
                    break;
                case FileNameTemplateMode.ChannelAndTitle:
                    pattern = "%(uploader,channel|Unknown)s - %(title).80s [%(id)s].%(ext)s";
                    break;
                case FileNameTemplateMode.TitleOnly:
                    pattern = "%(title).100s [%(id)s].%(ext)s";
                    break;
                default:
                    pattern = "%(uploader,channel,title).60s_[%(id)s].%(ext)s";
                    break;
            }
            return Path.Combine(targetDir, pattern);
        }

        static void PerformSoftSessionReset(string ytdlpPath)
        {
            Console.ForegroundColor = ConsoleColor.Magenta;
            Console.WriteLine("[Сброс сессии]: Очистка кэша yt-dlp и сетевых соединений...");
            Console.ResetColor();

            KillStaleProcesses();
            if (File.Exists(ytdlpPath))
                RunProcess(ytdlpPath, "--rm-cache-dir");

            ServicePointManager.DnsRefreshTimeout = 0;
            Thread.Sleep(3000);
        }

        static async Task EnsureAndUpdateDependenciesAsync(string baseDir)
        {
            string ytdlpPath = Path.Combine(baseDir, "yt-dlp.exe");
            string denoPath = Path.Combine(baseDir, "deno.exe");
            string ffmpegPath = Path.Combine(baseDir, "ffmpeg.exe");
            string ffprobePath = Path.Combine(baseDir, "ffprobe.exe");
            string updateMarkerPath = Path.Combine(baseDir, "last_update.txt");

            if (File.Exists(ytdlpPath) && File.Exists(denoPath) && File.Exists(ffmpegPath) && File.Exists(updateMarkerPath))
            {
                if (DateTime.TryParse(File.ReadAllText(updateMarkerPath).Trim(), out DateTime lastCheck) &&
                    (DateTime.UtcNow - lastCheck).TotalHours < 24)
                {
                    return;
                }
            }

            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("[Проверка зависимостей]: Проверка и обновление компонентов...");
            Console.ResetColor();

            using (HttpClient client = new HttpClient())
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("LocalShortsDownloader/2.0");
                client.Timeout = TimeSpan.FromMinutes(10);

                string ytdlpSigPath = Path.Combine(baseDir, "ytdlp.version");
                string remoteYtSig = await GetRemoteFileSignatureAsync(client, YtDlpDownloadUrl);
                string localYtSig = File.Exists(ytdlpSigPath) ? File.ReadAllText(ytdlpSigPath).Trim() : string.Empty;

                if (!File.Exists(ytdlpPath) || (!string.IsNullOrEmpty(remoteYtSig) && remoteYtSig != localYtSig))
                {
                    Console.WriteLine("  [yt-dlp]: Загрузка актуальной версии с GitHub...");
                    if (await DownloadFileAsync(client, YtDlpDownloadUrl, ytdlpPath) && !string.IsNullOrEmpty(remoteYtSig))
                        File.WriteAllText(ytdlpSigPath, remoteYtSig);
                }

                if (!File.Exists(denoPath))
                {
                    Console.WriteLine("  [deno]: Скачивание и распаковка с GitHub...");
                    await DownloadAndExtractZipAsync(client, DenoDownloadUrl, baseDir, new[] { "deno.exe" });
                }
                else
                {
                    RunProcess(denoPath, "upgrade");
                }
                string ffmpegSigPath = Path.Combine(baseDir, "ffmpeg.version");
                string remoteFfSig = await GetRemoteFileSignatureAsync(client, FfmpegDownloadUrl);
                string localFfSig = File.Exists(ffmpegSigPath) ? File.ReadAllText(ffmpegSigPath).Trim() : string.Empty;
                if (!File.Exists(ffmpegPath) || !File.Exists(ffprobePath) || (!string.IsNullOrEmpty(remoteFfSig) && remoteFfSig != localFfSig))
                {
                    Console.WriteLine("  [ffmpeg/ffprobe]: Загрузка актуальной сборки (~100-190 МБ)...");
                    if (
                        await DownloadAndExtractZipAsync(client, FfmpegDownloadUrl, baseDir, new[] { "ffmpeg.exe", "ffprobe.exe" }) && !string.IsNullOrEmpty(remoteFfSig))
                        File.WriteAllText(ffmpegSigPath, remoteFfSig);
                }
            }
            File.WriteAllText(updateMarkerPath, DateTime.UtcNow.ToString("O"));
            Console.WriteLine();
        }
        static async Task<string> GetRemoteFileSignatureAsync(HttpClient client, string url)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Head, url))
                using (var resp = await client.SendAsync(req))
                {
                    if (!resp.IsSuccessStatusCode) return string.Empty;
                    string etag = resp.Headers.ETag != null ? resp.Headers.ETag.Tag : "";
                    string mod = resp.Content.Headers.LastModified.HasValue ? resp.Content.Headers.LastModified.Value.ToUnixTimeSeconds().ToString() : "";
                    long len = resp.Content.Headers.ContentLength ?? 0;
                    return $"{etag}{mod}{len}";
                }
            }
            catch { return string.Empty; }
        }
        static async Task<bool> DownloadFileAsync(HttpClient client, string url, string destPath)
        {
            string temp = destPath + ".tmp";
            try
            {
                using (var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                {
                    resp.EnsureSuccessStatusCode();
                    using (var cs = await resp.Content.ReadAsStreamAsync())
                    using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        await cs.CopyToAsync(fs);
                    }
                }
                if (File.Exists(destPath)) File.Delete(destPath);
                File.Move(temp, destPath);
                return true;
            }
            catch (Exception ex)
            {
                if (File.Exists(temp)) File.Delete(temp);
                PrintWarning($"Ошибка загрузки ({url}): {ex.Message}");
                return false;
            }
        }
        static async Task<bool> DownloadAndExtractZipAsync(HttpClient client, string zipUrl, string targetDir, string[] exeNames)
        {
            string tempZip = Path.Combine(targetDir, $"temp_{Guid.NewGuid():N}.zip");
            try
            {
                if (!await DownloadFileAsync(client, zipUrl, tempZip)) return false;
                using (ZipArchive archive = ZipFile.OpenRead(tempZip))
                {
                    foreach (string exe in exeNames)
                    {
                        var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals(exe, StringComparison.OrdinalIgnoreCase));
                        if (entry != null)
                        {
                            string dest = Path.Combine(targetDir, exe);
                            string tempExe = dest + ".new";
                            entry.ExtractToFile(tempExe, true);
                            if (File.Exists(dest)) File.Delete(dest);
                            File.Move(tempExe, dest);
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                PrintWarning($"Ошибка распаковки: {ex.Message}");
                return false;
            }
            finally
            {
                if (File.Exists(tempZip)) try { File.Delete(tempZip); } catch { }
            }
        }
        static void KillStaleProcesses()
        {
            foreach (string name in new[] { "yt-dlp", "ffmpeg", "ffprobe", "deno" })
            {
                try
                {
                    foreach (Process p in Process.GetProcessesByName(name))
                    {
                        p.Kill();
                        p.WaitForExit(1000);
                    }
                }
                catch { }
            }
        }
        static void CleanupBrokenFiles(string directory, string videoId)
        {
            try
            {
                if (!Directory.Exists(directory)) return;
                string marker = (char)91 + videoId + (char)93;
                foreach (string file in Directory.GetFiles(directory, "*" + videoId + "*"))
                {
                    string name = Path.GetFileName(file);
                    if (!name.Contains(marker) && !name.StartsWith(videoId + ".", StringComparison.OrdinalIgnoreCase)) continue;

                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext == ".part" || ext == ".ytdl" || ext == ".temp" ||
                        Regex.IsMatch(file, @"\.f\d+\.(mp4|webm|m4a)$", RegexOptions.IgnoreCase))
                    {
                        File.Delete(file);
                    }
                }
            }
            catch { }
        }

        static bool VerifyDownloadedFile(string directory, string videoId)
        {
            try
            {
                if (!Directory.Exists(directory)) return false;
                string marker = (char)91 + videoId + (char)93;
                foreach (string file in Directory.GetFiles(directory, "*" + videoId + "*"))
                {
                    string name = Path.GetFileName(file);
                    if (!name.Contains(marker) && !name.StartsWith(videoId + ".", StringComparison.OrdinalIgnoreCase)) continue;

                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext == ".mp4" || ext == ".mkv" || ext == ".webm" || ext == ".m4a" || ext == ".mp3")
                    {
                        FileInfo info = new FileInfo(file);
                        if (info.Exists && info.Length > 20 * 1024) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        static int RunProcess(string fileName, string arguments)
        {
            ProcessStartInfo startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            startInfo.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            using (Process process = new Process { StartInfo = startInfo })
            {
                process.OutputDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        lock (ConsoleLock) Console.WriteLine($"  {e.Data}");
                    }
                };
                process.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        string clean = Regex.Replace(e.Data, @"\x1B[[0-9;]*[mK]", string.Empty);
                        lock (ConsoleLock)
                        {
                            Console.ForegroundColor = ConsoleColor.DarkYellow;
                            Console.WriteLine($"  [Log]: {clean}");
                            Console.ResetColor();
                        }
                    }
                };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                return process.ExitCode;
            }
        }
        static void PrintWarning(string msg)
        {
            lock (ConsoleLock)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[Предупреждение]: {msg}");
                Console.ResetColor();
            }
        }
        static void PrintError(string msg)
        {
            lock (ConsoleLock)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"[Ошибка]: {msg}");
                Console.ResetColor();
            }
        }
    }
}