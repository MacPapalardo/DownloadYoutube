using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalShortsDownloader
{
    class Program
    {
        // Поддержка www, ://youtube.com и стандартных /shorts/
        private static readonly Regex ShortsRegex = new Regex(
            @"https?://(www\.|m\.)?youtube\.com/shorts/[a-zA-Z0-9_-]+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        static void Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding = Encoding.UTF8;
            Console.Title = "Автономный загрузчик YouTube Shorts";

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string ytdlpPath = Path.Combine(baseDir, "yt-dlp.exe");
            string ffmpegPath = Path.Combine(baseDir, "ffmpeg.exe");

            if (!File.Exists(ytdlpPath))
            {
                PrintError($"Файл 'yt-dlp.exe' не найден в папке: {baseDir}");
                Console.ReadKey();
                return;
            }

            if (!File.Exists(ffmpegPath))
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("[Предупреждение]: 'ffmpeg.exe' не найден. Видео в высоком качестве может скачаться без звука или не склеиться в MP4.");
                Console.ResetColor();
            }

            // Автообновление yt-dlp при старте (критично для работы с YouTube)
            UpdateYtDlp(ytdlpPath);

            while (true)
            {
                Console.WriteLine("=======================================================");
                Console.WriteLine(" Вставьте ссылку на YouTube Shorts (или 'exit' для выхода):");
                Console.Write("> ");

                string input = Console.ReadLine();

                if (string.IsNullOrWhiteSpace(input)) continue;
                if (input.Trim().Equals("exit", StringComparison.OrdinalIgnoreCase)) break;

                Match match = ShortsRegex.Match(input.Trim());
                if (match.Success)
                {
                    string shortsUrl = match.Value;
                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine($"[Ссылка валидна]: {shortsUrl}");
                    Console.ResetColor();

                    DownloadShorts(shortsUrl, ytdlpPath);
                }
                else
                {
                    PrintError("Неверный формат ссылки. Нужна ссылка вида ://youtube.com...");
                }

                Console.WriteLine();
            }
        }

        static void UpdateYtDlp(string ytdlpPath)
        {
            Console.WriteLine("[Проверка обновлений yt-dlp]...");
            RunProcess(ytdlpPath, "-U");
        }

        /*static void DownloadShorts(string url, string ytdlpPath)
        {
            // Универсальный путь к папке "Загрузки" текущего пользователя Windows
            string downloadDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            string outputTemplate = Path.Combine(downloadDir, "%(uploader)s_[%(id)s].%(ext)s");

            Console.WriteLine("[Статус]: Запуск скачивания...");

            // --retries 10 и --fragment-retries 10 спасают при нестабильном соединении
            // --no-part предотвращает зависание недокачанных .part файлов
            string arguments = $"-f \"bv*+ba/b\" --merge-output-format mp4 --retries 10 --fragment-retries 10 -o \"{outputTemplate}\" \"{url}\"";

            int exitCode = RunProcess(ytdlpPath, arguments);

            if (exitCode == 0)
            {
                Console.ForegroundColor = ConsoleColor.Cyan;
                Console.WriteLine($"[Успешно]: Видео сохранено в {downloadDir}");
                Console.ResetColor();
            }
            else
            {
                PrintError($"Скачивание завершилось с ошибкой (код {exitCode}). Проверьте текст ошибки выше.");
            }
        }*/

        static void DownloadShorts(string url, string ytdlpPath)
        {
            // Универсальный путь к папке "Загрузки" текущего пользователя Windows
            string downloadDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            string outputTemplate = Path.Combine(downloadDir, "%(uploader)s_[%(id)s].%(ext)s");

            Console.WriteLine("[Статус]: Запуск скачивания с использованием cookies...");

            // --cookies-from-browser firefox берет сессию напрямую из установленного Firefox
            // -4 и player_client=tv,web помогают обойти ошибку HTTP 503
            string arguments = $"--cookies-from-browser firefox -4 --extractor-args \"youtube:player_client=tv_embedded\" -f \"bv*+ba/b\" --merge-output-format mp4 --retries 10 --fragment-retries 10 -o \"{outputTemplate}\" \"{url}\"";

            int exitCode = RunProcess(ytdlpPath, arguments);

            if (exitCode == 0)
            {
                Console.ForegroundColor = ConsoleColor.Cyan;
                Console.WriteLine($"[Успешно]: Видео сохранено в {downloadDir}");
                Console.ResetColor();
            }
            else
            {
                PrintError($"Скачивание завершилось с ошибкой (код {exitCode}). Проверьте текст ошибки выше.");
            }
        }

        // Безопасный запуск процесса без зависания буферов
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
                // Асинхронное чтение обоих потоков предотвращает Deadlock
                process.OutputDataReceived += (sender, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                        Console.WriteLine($"  {e.Data}");
                };

                process.ErrorDataReceived += (sender, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        Console.ForegroundColor = ConsoleColor.DarkYellow;
                        Console.WriteLine($"  [Log]: {e.Data}");
                        Console.ResetColor();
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
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"[Ошибка]: {message}");
            Console.ResetColor();
        }
    }
}
