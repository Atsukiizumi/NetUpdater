using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NetUpdater
{
    /// <summary>
    /// 主程序这一侧的更新客户端：向更新源检查版本、下载包并校验、把更新器启动起来。
    /// 替换文件由 NetUpdater.exe 在主程序退出后完成（见 UpdateApplyEngine）。
    /// </summary>
    public sealed class UpdateManager : IDisposable
    {
        public const string DefaultUpdaterFileName = "NetUpdater.exe";
        public const string CheckTimeoutError = "连接更新服务器超时";
        private const int BufferSize = 81920;

        private readonly object _sync = new object();
        private HttpClient _http;

        public UpdateManager(UpdateOptions options)
        {
            if (options == null) throw new ArgumentNullException("options");
            Options = options;
        }

        public UpdateOptions Options { get; private set; }

        /// <summary>程序目录（绝对路径）。</summary>
        public string InstallDirectory
        {
            // 不用 AppContext.BaseDirectory：它在 .NET Framework 4.5 里不是公开类型（4.6 才公开）
            get { return UpdateApplyEngine.NormalizeDirectory(Options.InstallDirectory ?? AppDomain.CurrentDomain.BaseDirectory); }
        }

        /// <summary>更新器的暂存、下载和备份目录。</summary>
        public string WorkDirectory
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Options.WorkDirectory)) return Path.GetFullPath(Options.WorkDirectory);
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DefaultAppName(), "Update");
            }
        }

        public string DownloadDirectory
        {
            get { return Path.Combine(WorkDirectory, "download"); }
        }

        /// <summary>程序目录当前用户写不写得了；写不了时更新器需要管理员权限。</summary>
        public bool NeedsElevation
        {
            get { return !UpdateApplyEngine.HasWriteAccess(InstallDirectory); }
        }

        private HttpClient Http
        {
            get
            {
                lock (_sync)
                {
                    if (_http == null)
                    {
                        // 更新服务器一般在内网，默认不走系统代理；超时逐次请求控制，这里不设总超时
                        _http = new HttpClient(new HttpClientHandler { UseProxy = Options.UseProxy, AllowAutoRedirect = true }, true)
                        {
                            Timeout = Timeout.InfiniteTimeSpan
                        };
                    }
                    return _http;
                }
            }
        }

        /// <summary>
        /// 检查更新。includeCurrentVersion = false 时不报当前版本，更新源会直接给完整包。
        /// 失败不抛异常，原因在 UpdateCheckResult.Error 里。
        /// </summary>
        public async Task<UpdateCheckResult> CheckAsync(bool includeCurrentVersion = true, CancellationToken token = default(CancellationToken))
        {
            if (Options.Source == null) return new UpdateCheckResult { Error = "还没有配置更新源" };
            try
            {
                UpdateCheckResult result = await Options.Source.CheckAsync(new UpdateCheckContext(Options, Http, includeCurrentVersion, token)).ConfigureAwait(false);
                return result ?? new UpdateCheckResult { Error = "更新源没有返回结果" };
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult { Error = HttpErrors.Describe(ex) };
            }
        }

        // ---------------- 下载 ----------------

        /// <summary>
        /// 下载（或从共享目录复制）更新包到工作目录并校验 SHA256，返回 zip 路径；校验不过直接抛异常。
        /// </summary>
        public async Task<string> DownloadAsync(UpdateInfo info, IProgress<DownloadProgress> progress, CancellationToken token = default(CancellationToken))
        {
            if (info == null) throw new ArgumentNullException("info");
            Uri uri = ResolveDownloadUri(info.DownloadUrl);
            string fallbackName = MakeSafeFileName(DefaultAppName(), "app") + "_" + MakeSafeFileName(info.TargetVersion, "new") + ".zip";
            string target = Path.Combine(DownloadDirectory, MakeSafeFileName(info.Filename, fallbackName));
            string temp = target + ".part";
            Directory.CreateDirectory(DownloadDirectory);
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(Options.DownloadTimeout);
                    try
                    {
                        if (uri.IsFile)
                        {
                            await CopyFileAsync(uri.LocalPath, temp, progress, timeout.Token).ConfigureAwait(false);
                        }
                        else
                        {
                            await DownloadHttpAsync(uri, temp, info.Size, progress, timeout.Token).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException ex)
                    {
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException("下载更新包超时（" + (int)Options.DownloadTimeout.TotalSeconds + " 秒）", ex);
                    }
                }

                if (!string.IsNullOrEmpty(info.Hash)
                    && !string.Equals(UpdatePackage.Sha256File(temp), info.Hash.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("下载的更新包校验失败（SHA256 不一致），文件可能在传输中损坏，请重试。");
                }
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
                return target;
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }

        private async Task DownloadHttpAsync(Uri uri, string temp, long knownSize, IProgress<DownloadProgress> progress, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                if (Options.ConfigureRequest != null) Options.ConfigureRequest(request);
                using (HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        // 撤回（410）、应用停用（403）这些原因服务器写在错误正文里，读出来告诉用户
                        string body;
                        try { body = await response.Content.ReadAsStringAsync().ConfigureAwait(false); }
                        catch { body = null; }
                        throw new InvalidOperationException("下载失败：" + HttpErrors.StatusText(response.StatusCode, body, "更新服务器上找不到这个更新包（可能已被撤回），请重新检查更新"));
                    }
                    long? contentLength = response.Content.Headers.ContentLength;
                    using (Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, true))
                    {
                        await CopyAsync(input, output, contentLength ?? knownSize, contentLength.HasValue, progress, token).ConfigureAwait(false);
                    }
                }
            }
        }

        private static async Task CopyFileAsync(string source, string temp, IProgress<DownloadProgress> progress, CancellationToken token)
        {
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, true))
            using (Stream input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, true))
            {
                await CopyAsync(input, output, input.Length, true, progress, token).ConfigureAwait(false);
            }
        }

        private static async Task CopyAsync(Stream input, Stream output, long total, bool enforceLength, IProgress<DownloadProgress> progress, CancellationToken token)
        {
            var buffer = new byte[BufferSize];
            var state = new DownloadProgress { Total = total };
            long received = 0, nextReport = 0;
            int lastPercent = -1, read;
            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                received += read;
                state.Received = received;
                int percent = state.Percent;
                // 知道总大小时按百分比回报；不知道时每 256 KB 回报一次
                if (progress != null && (percent != lastPercent || received >= nextReport))
                {
                    lastPercent = percent;
                    nextReport = received + 262144;
                    progress.Report(state);
                }
            }
            await output.FlushAsync(token).ConfigureAwait(false);
            if (enforceLength && received != total)
            {
                throw new InvalidOperationException("下载不完整（收到 " + FormatSize(received) + "，应为 " + FormatSize(total) + "），请重试。");
            }
        }

        /// <summary>下载地址是 http(s) 地址或本地 / 共享目录路径；不合法时抛 InvalidOperationException。</summary>
        public static Uri ResolveDownloadUri(string downloadUrl)
        {
            string url = (downloadUrl ?? string.Empty).Trim();
            if (url.Length == 0) throw new InvalidOperationException("更新源没有给下载地址");
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                Uri web;
                if (Uri.TryCreate(url, UriKind.Absolute, out web)) return web;
                throw new InvalidOperationException("下载地址无效：" + url);
            }
            string path = url;
            if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                Uri fileUri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out fileUri) || !fileUri.IsFile) throw new InvalidOperationException("下载地址无效：" + url);
                path = fileUri.LocalPath;
            }
            if (!Path.IsPathRooted(path)) throw new InvalidOperationException("下载地址不是绝对路径：" + url);
            if (!File.Exists(path)) throw new InvalidOperationException("找不到更新包文件：" + path);
            return new Uri(path);
        }

        /// <summary>下载到的是补丁包时，确认它是本工具的补丁格式、并且适用于当前版本。</summary>
        public bool IsUsablePatch(string zipPath)
        {
            try
            {
                UpdateManifestData manifest = UpdateManifest.ReadFromZip(zipPath);
                string current = Options.CurrentVersion ?? string.Empty;
                return manifest != null
                    && string.Equals(manifest.Kind, UpdateManifest.KindPatch, StringComparison.OrdinalIgnoreCase)
                    && (manifest.From == null || manifest.From.Length == 0 || Array.IndexOf(manifest.From, current) >= 0);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>把名字里不能用在文件名里的字符换成下划线；没有可用的字符时用 fallback。</summary>
        public static string MakeSafeFileName(string name, string fallback)
        {
            if (string.IsNullOrEmpty(name)) return fallback;
            var sb = new StringBuilder(name.Length);
            foreach (char c in name) sb.Append(IsFileNameChar(c) ? c : '_');
            string cleaned = sb.ToString().Trim().TrimEnd('.');
            return cleaned.Length == 0 ? fallback : cleaned;
        }

        private static bool IsFileNameChar(char c)
        {
            return c != '/' && c != '\\' && Array.IndexOf(Path.GetInvalidFileNameChars(), c) < 0;
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0") + " KB";
            return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
        }

        // ---------------- 交给更新器 ----------------

        /// <summary>拼出交给更新器的任务。hostProcessId 是更新器要等它退出的进程，默认是当前进程。</summary>
        public UpdateJob CreateJob(string packagePath, UpdateInfo info, int hostProcessId = 0)
        {
            if (info == null) throw new ArgumentNullException("info");
            return new UpdateJob
            {
                AppName = Options.AppName,
                InstallDirectory = InstallDirectory,
                PackagePath = Path.GetFullPath(packagePath),
                WorkDirectory = WorkDirectory,
                ExpectedSha256 = info.Hash,
                CurrentVersion = Options.CurrentVersion,
                TargetVersion = info.TargetVersion,
                Rules = Options.Rules,
                RestartFileName = Options.RestartAfterUpdate ? (Options.RestartFileName ?? HostFileName()) : null,
                RestartArguments = Options.RestartArguments,
                WaitProcessId = hostProcessId > 0 ? hostProcessId : Process.GetCurrentProcess().Id
            };
        }

        /// <summary>
        /// 把更新器复制到工作目录并启动。它会等主进程退出后替换文件，再重新启动主程序。
        /// 调用方在它返回之后应立即退出程序。
        /// </summary>
        public Process StartUpdater(string packagePath, UpdateInfo info, int hostProcessId = 0)
        {
            return StartUpdater(CreateJob(packagePath, info, hostProcessId));
        }

        public Process StartUpdater(UpdateJob job)
        {
            if (job == null) throw new ArgumentNullException("job");
            string updaterFileName = string.IsNullOrWhiteSpace(Options.UpdaterFileName) ? DefaultUpdaterFileName : Options.UpdaterFileName;
            string source = Path.Combine(UpdateApplyEngine.NormalizeDirectory(job.InstallDirectory), updaterFileName);
            if (!File.Exists(source))
            {
                throw new InvalidOperationException("找不到更新器 " + updaterFileName + "，它应该和主程序放在同一目录。");
            }
            string work = Path.GetFullPath(job.WorkDirectory);
            Directory.CreateDirectory(work);
            string target = DeployUpdater(source, work, updaterFileName);
            string jobPath = Path.Combine(work, UpdateJob.FileName);
            job.Save(jobPath);
            // 任务写进文件而不是放在命令行里：路径、规则里有空格和引号也不怕，提权后环境变量变了也不受影响
            var startInfo = new ProcessStartInfo(target, "apply --job " + Quote(jobPath))
            {
                UseShellExecute = true,
                WorkingDirectory = work,
                CreateNoWindow = true
            };
            if (!UpdateApplyEngine.HasWriteAccess(UpdateApplyEngine.NormalizeDirectory(job.InstallDirectory))) startInfo.Verb = "runas";
            try
            {
                return Process.Start(startInfo);
            }
            catch
            {
                TryDeleteFile(jobPath);
                throw;
            }
        }

        private string DeployUpdater(string source, string work, string updaterFileName)
        {
            string target = Path.Combine(work, updaterFileName);
            string deployed;
            try
            {
                File.Copy(source, target, true);
                deployed = target;
            }
            catch (IOException)
            {
                // 上一次的更新器还没退出、占着文件：换个文件名
                string name = Path.GetFileNameWithoutExtension(updaterFileName);
                string extension = Path.GetExtension(updaterFileName);
                string alternate = Path.Combine(work, name + "." + Process.GetCurrentProcess().Id + extension);
                File.Copy(source, alternate, true);
                deployed = alternate;
            }
            // exe 旁边的 .config（声明运行时版本）有就一起带上
            try
            {
                if (File.Exists(source + ".config")) File.Copy(source + ".config", deployed + ".config", true);
            }
            catch
            {
            }
            return deployed;
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private string DefaultAppName()
        {
            string name = (Options.AppName ?? string.Empty).Trim();
            if (name.Length == 0) name = Path.GetFileNameWithoutExtension(HostFileName());
            string safe = MakeSafeFileName(name, string.Empty);
            return safe.Length == 0 ? "NetUpdater" : safe;
        }

        private static string HostFileName()
        {
            try
            {
                return Path.GetFileName(Process.GetCurrentProcess().MainModule.FileName);
            }
            catch
            {
                return "NetUpdater.exe";
            }
        }

        internal static string Quote(string value)
        {
            return "\"" + (value ?? string.Empty).Replace("\"", "\\\"") + "\"";
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_http != null)
                {
                    _http.Dispose();
                    _http = null;
                }
            }
        }
    }
}
