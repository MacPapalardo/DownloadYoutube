using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LocalShortsDownloader
{
    class Program
    {
        private static readonly Regex ShortsRegex = new Regex(
            @"https?://(www\.|m\.)?youtube\.com/shorts/([a-zA-Z0-9_-]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly object ConsoleLock = new object();

        // Сборка полных ссылок на официальные релизы GitHub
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
            Console.Title = "Автономный загрузчик YouTube Shorts";

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string ytdlpPath = Path.Combine(baseDir, "yt-dlp.exe");

            bool isRestarted = args.Length >= 2 && args[0] == "--retry";

            if (!isRestarted)
            {
                EnsureAndUpdateDependenciesAsync(baseDir).GetAwaiter().GetResult();
            }

            if (!File.Exists(ytdlpPath))
            {
                PrintError("Не удалось загрузить 'yt-dlp.exe'. Проверьте подключение к интернету и перезапустите программу.");
                Console.ReadKey();
                return;
            }

            string authArg = ResolveAuthArgument(baseDir);

            if (isRestarted)
            {
                Console.ForegroundColor = ConsoleColor.Magenta;
                Console.WriteLine("[Перезапуск]: Приложение запущено в чистом процессе для повторной попытки...");
                Console.ResetColor();

                string retryUrl = args[1];
                ProcessUrl(retryUrl, ytdlpPath, authArg, allowSelfRestart: false);
            }

            while (true)
            {
                Console.WriteLine("=======================================================");
                Console.WriteLine(" Вставьте ссылку на YouTube Shorts (или 'exit' для выхода):");
                Console.Write("> ");

                string input = Console.ReadLine();

                if (string.IsNullOrWhiteSpace(input)) continue;
                if (input.Trim().Equals("exit", StringComparison.OrdinalIgnoreCase)) break;

                authArg = ResolveAuthArgument(baseDir);
                ProcessUrl(input.Trim(), ytdlpPath, authArg, allowSelfRestart: true);
                Console.WriteLine();
            }
        }

        static async Task EnsureAndUpdateDependenciesAsync(string baseDir)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("[Проверка зависимостей]: Проверка и обновление компонентов...");
            Console.ResetColor();

            using (HttpClient client = new HttpClient())
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("LocalShortsDownloader/1.0");
                client.Timeout = TimeSpan.FromMinutes(10);

                // 1. yt-dlp.exe
                string ytdlpPath = Path.Combine(baseDir, "yt-dlp.exe");
                if (!File.Exists(ytdlpPath))
                {
                    Console.WriteLine("  [yt-dlp]: Файл не найден. Скачивание с GitHub...");
                    await DownloadFileAsync(client, YtDlpDownloadUrl, ytdlpPath);
                }
                else
                {
                    Console.WriteLine("  [yt-dlp]: Проверка обновлений...");
                    RunProcess(ytdlpPath, "-U");
                }

                // 2. deno.exe
                string denoPath = Path.Combine(baseDir, "deno.exe");
                if (!File.Exists(denoPath))
                {
                    Console.WriteLine("  [deno]: Файл не найден. Скачивание и распаковка с GitHub...");
                    await DownloadAndExtractZipAsync(client, DenoDownloadUrl, baseDir, new string[] { "deno.exe" });
                }
                else
                {
                    Console.WriteLine("  [deno]: Проверка обновлений...");
                    RunProcess(denoPath, "upgrade");
                }

                // 3. ffmpeg.exe и ffprobe.exe
                string ffmpegPath = Path.Combine(baseDir, "ffmpeg.exe");
                string ffprobePath = Path.Combine(baseDir, "ffprobe.exe");
                string versionMarkerPath = Path.Combine(baseDir, "ffmpeg.version");

                string remoteSignature = await GetRemoteFileSignatureAsync(client, FfmpegDownloadUrl);
                string localSignature = File.Exists(versionMarkerPath) ? File.ReadAllText(versionMarkerPath).Trim() : string.Empty;

                bool needFfmpeg = !File.Exists(ffmpegPath) || !File.Exists(ffprobePath) ||
                                  (!string.IsNullOrEmpty(remoteSignature) && remoteSignature != localSignature);

                if (needFfmpeg)
                {
                    Console.WriteLine("  [ffmpeg/ffprobe]: Загрузка актуальной сборки (~100-190 МБ, подождите)...");
                    bool ok = await DownloadAndExtractZipAsync(client, FfmpegDownloadUrl, baseDir, new string[] { "ffmpeg.exe", "ffprobe.exe" });
                    if (ok && !string.IsNullOrEmpty(remoteSignature))
                    {
                        File.WriteAllText(versionMarkerPath, remoteSignature);
                    }
                }
                else
                {
                    Console.WriteLine("  [ffmpeg/ffprobe]: Установлена актуальная версия.");
                }
            }

            Console.WriteLine();
        }

        static async Task<string> GetRemoteFileSignatureAsync(HttpClient client, string url)
        {
            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Head, url))
                using (HttpResponseMessage response = await client.SendAsync(request))
                {
                    if (!response.IsSuccessStatusCode) return string.Empty;

                    string etag = response.Headers.ETag != null ? response.Headers.ETag.Tag : "";
                    string lastMod = response.Content.Headers.LastModified.HasValue
                        ? response.Content.Headers.LastModified.Value.ToUnixTimeSeconds().ToString()
                        : "";
                    long length = response.Content.Headers.ContentLength ?? 0;

                    return $"{etag}_{lastMod}_{length}";
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        static async Task<bool> DownloadFileAsync(HttpClient client, string url, string destinationPath)
        {
            string tempFile = destinationPath + ".tmp";
            try
            {
                using (HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    long? totalBytes = response.Content.Headers.ContentLength;

                    using (Stream contentStream = await response.Content.ReadAsStreamAsync())
                    using (FileStream fileStream = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        byte[] buffer = new byte[81920];
                        long totalRead = 0;
                        int bytesRead;
                        int lastPercent = -1;

                        while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                        {
                            await fileStream.WriteAsync(buffer, 0, bytesRead);
                            totalRead += bytesRead;

                            if (totalBytes.HasValue && totalBytes.Value > 0)
                            {
                                int percent = (int)((totalRead * 100L) / totalBytes.Value);
                                if (percent != lastPercent && percent % 10 == 0)
                                {
                                    Console.Write($"\r    Загружено: {percent}% ({totalRead / 1024 / 1024} МБ)   ");
                                    lastPercent = percent;
                                }
                            }
                        }
                        Console.WriteLine();
                    }
                }

                if (File.Exists(destinationPath)) File.Delete(destinationPath);
                File.Move(tempFile, destinationPath);
                return true;
            }
            catch (Exception ex)
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
                PrintWarning($"Ошибка загрузки ({url}): {ex.Message}");
                return false;
            }
        }

        static async Task<bool> DownloadAndExtractZipAsync(HttpClient client, string zipUrl, string targetDir, string[] exeNamesToExtract)
        {
            string tempZip = Path.Combine(targetDir, $"temp_{Guid.NewGuid():N}.zip");
            try
            {
                bool downloaded = await DownloadFileAsync(client, zipUrl, tempZip);
                if (!downloaded) return false;
                Console.WriteLine("    Распаковка файлов...");
                using (ZipArchive archive = ZipFile.OpenRead(tempZip))
                {
                    foreach (string exeName in exeNamesToExtract)
                    {
                        foreach (ZipArchiveEntry entry in archive.Entries)
                        {
                            if (entry.Name.Equals(exeName, StringComparison.OrdinalIgnoreCase))
                            {
                                string destFile = Path.Combine(targetDir, exeName);
                                string tempExe = destFile + ".new";
                                entry.ExtractToFile(tempExe, overwrite: true);
                                if (File.Exists(destFile)) File.Delete(destFile);
                                File.Move(tempExe, destFile);
                                Console.WriteLine($"    [Готово]: {exeName}");
                                break;
                            }
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                PrintWarning($"Ошибка распаковки архива: {ex.Message}");
                return false;
            }
            finally
            {
                if (File.Exists(tempZip))
                {
                    try { File.Delete(tempZip); } catch { }
                }
            }
        }
        static string ResolveAuthArgument(string baseDir)
        {
            string cookiesTxtPath = Path.Combine(baseDir, "cookies.txt");
            string settingsPath = Path.Combine(baseDir, "settings.txt");
            if (!File.Exists(settingsPath))
            {
                string defaultSettings =
                "# Настройки авторизации для LocalShortsDownloader\r\n" +
                "# 1. Если рядом с .exe положить файл cookies.txt, он будет использован автоматически.\r\n" +
                "# 2. Иначе берется браузер из параметра browser ниже (например: firefox или firefox:default-release)\r\n" +
                "# 3. Чтобы отключить авторизацию, укажите: browser=none\r\n" +
                "browser=firefox\r\n";
                File.WriteAllText(settingsPath, defaultSettings, Encoding.UTF8);
            }
            if (File.Exists(cookiesTxtPath) && new FileInfo(cookiesTxtPath).Length > 0)
            {
                Console.ForegroundColor = ConsoleColor.DarkCyan;
                Console.WriteLine("[Авторизация]: Используется внешний файл cookies.txt");
                Console.ResetColor();
                return $"--cookies \"{cookiesTxtPath}\"";
            }
            string browserValue = "firefox";
            foreach (string line in File.ReadAllLines(settingsPath, Encoding.UTF8))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("#") || string.IsNullOrEmpty(trimmed)) continue;
                if (trimmed.StartsWith("browser=", StringComparison.OrdinalIgnoreCase))
                {
                    browserValue = trimmed.Substring("browser=".Length).Trim();
                    break;
                }
            }
            if (string.IsNullOrEmpty(browserValue) || browserValue.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                Console.ForegroundColor = ConsoleColor.DarkCyan;
                Console.WriteLine("[Авторизация]: Отключена (режим без cookies)");
                Console.ResetColor();
                return string.Empty;
            }
            Console.ForegroundColor = ConsoleColor.DarkCyan;
            Console.WriteLine($"[Авторизация]: Используются cookies из браузера ({browserValue})");
            Console.ResetColor();
            return $"--cookies-from-browser {browserValue}";
        }
        static void ProcessUrl(string rawInput, string ytdlpPath, string authArg, bool allowSelfRestart)
        {
            Match match = ShortsRegex.Match(rawInput);
            if (match.Success)
            {
                string shortsUrl = match.Value;
                string videoId = match.Groups[2].Value;
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[Ссылка валидна]: {shortsUrl} (ID: {videoId})");
                Console.ResetColor();
                DownloadWithFallbacks(shortsUrl, videoId, ytdlpPath, authArg, allowSelfRestart);
            }
            else
            {
                PrintError("Неверный формат ссылки. Нужна ссылка вида youtube.com...");
            }
        }
        static void DownloadWithFallbacks(string url, string videoId, string ytdlpPath, string authArg, bool allowSelfRestart)
        {
            string downloadDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            string outputTemplate = Path.Combine(downloadDir, "%(uploader)s_[%(id)s].%(ext)s");
            string formatRule = "-f \"bv*[ext=mp4]+ba[ext=m4a]/bv*+ba\" --merge-output-format mp4";
            string networkRule = "--no-continue --socket-timeout 30 --retries 8 --fragment-retries 8 --extractor-retries 5";
            var strategies = new List<(string Name, string Args)>
            {
                ("Стратегия 1: Автовыбор клиента yt-dlp + Cookies + IPv4",
                $"{authArg} -4 {formatRule} {networkRule}"),
                ("Стратегия 2: Клиент TV / TV Downgraded + Cookies + IPv4",
                $"{authArg} -4 --extractor-args \"youtube:player_client=tv,tv_downgraded\" {formatRule} {networkRule}"),
                ("Стратегия 3: Клиенты Android VR / iOS (без Cookies, обход SABR)",
                $"--no-cache-dir -4 --extractor-args \"youtube:player_client=android_vr,ios\" {formatRule} {networkRule}"),
                ("Стратегия 4: Полный сетевой сброс (без принудительного IPv4) + Cookies",
                $"--no-cache-dir {authArg} {formatRule} {networkRule}")
            };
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
                    Console.WriteLine($"[Успешно]: Видео со звуком сохранено в {downloadDir}");
                    Console.ResetColor();
                    return;
                }
                PrintWarning($"Попытка {i + 1} не удалась.");
                KillStaleProcesses();
                CleanupBrokenFiles(downloadDir, videoId);
                if (i < strategies.Count - 1)
                {
                    Console.WriteLine("Сброс сетевой сессии (пауза 4 сек) перед следующей попыткой...");
                    Thread.Sleep(4000);
                }
            }
            if (allowSelfRestart)
            {
                RestartApplication(url);
                return;
            }
            PrintError("Все стратегии и полный перезапуск приложения не помогли. Видео действительно невозможно скачать.");
        }
        static void RestartApplication(string url)
        {
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Magenta;
            Console.WriteLine("[Критическая мера]: Все стратегии в текущем процессе не сработали.");
            Console.WriteLine("Выполняется полный перезапуск приложения через 3 секунды...");
            Console.ResetColor();
            KillStaleProcesses();
            Thread.Sleep(3000);
            try
            {
                string exePath = Assembly.GetExecutingAssembly().Location;
                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = $"--retry \"{url}\"",
                    UseShellExecute = true
                };
                Process.Start(startInfo);
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                PrintError($"Не удалось выполнить автоматический перезапуск: {ex.Message}");
            }
        }
        static void KillStaleProcesses()
        {
            string[] processNames = { "yt-dlp", "ffmpeg", "ffprobe", "deno" };
            foreach (string name in processNames)
            {
                try
                {
                    foreach (Process proc in Process.GetProcessesByName(name))
                    {
                        proc.Kill();
                        proc.WaitForExit(1000);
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
                string[] files = Directory.GetFiles(directory, $"*[{videoId}]*");
                foreach (string file in files)
                {
                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext == ".part" || ext == ".ytdl" || ext == ".temp" || Regex.IsMatch(file, @"\.f\d+\.(mp4|webm|m4a)$", RegexOptions.IgnoreCase))
                    {
                        File.Delete(file);
                        Console.WriteLine($"  [Очистка]: Удален поврежденный/временный файл {Path.GetFileName(file)}");
                    }
                }
            }
            catch (Exception ex)
            {
                PrintWarning($"Не удалось очистить временные файлы: {ex.Message}");
            }
        }
        static bool VerifyDownloadedFile(string directory, string videoId)
        {
            try
            {
                string[] files = Directory.GetFiles(directory, $"*[{videoId}]*");
                foreach (string file in files)
                {
                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext == ".mp4" || ext == ".mkv" || ext == ".webm")
                    {
                        FileInfo info = new FileInfo(file);
                        if (info.Exists && info.Length > 50 * 1024)
                            return true;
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
                process.OutputDataReceived += (sender, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        lock (ConsoleLock)
                        {
                            Console.WriteLine($"  {e.Data}");
                        }
                    }
                };
                process.ErrorDataReceived += (sender, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        lock (ConsoleLock)
                        {
                            Console.ForegroundColor = ConsoleColor.DarkYellow;
                            Console.WriteLine($"  [Log]: {e.Data}");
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
        static void PrintError(string message)
        {
            lock (ConsoleLock)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"[Ошибка]: {message}");
                Console.ResetColor();
            }
        }
        static void PrintWarning(string message)
        {
            lock (ConsoleLock)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[Предупреждение]: {message}");
                Console.ResetColor();
            }
        }
    }
}