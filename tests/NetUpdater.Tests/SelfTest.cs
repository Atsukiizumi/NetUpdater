using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace NetUpdater.Tests
{
    /// <summary>
    /// 自检：不用测试框架，逐项检查并打印 [OK] / [FAIL]，有失败时退出码为 1。
    /// 覆盖：更新后台接口、下载校验、打包、完整 / 补丁安装、保护规则、回滚、真更新器进程、发布、静态清单、命令行工具。
    /// </summary>
    public static partial class SelfTest
    {
        private static int _pass;
        private static int _fail;
        private static string _updaterExe;
        private static string _toolOutput;
        private static bool _toolPending;

        public static int Run(string[] args)
        {
            _pass = 0;
            _fail = 0;
            _updaterExe = args != null && args.Length > 0 && File.Exists(args[0]) ? Path.GetFullPath(args[0]) : FindUpdaterExe();
            string root = Path.Combine(Path.GetTempPath(), "NetUpdater.Tests", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(root);
            try
            {
                using (var server = new FakeUpdateServer())
                {
                    TestCheckApi(server, root);
                    TestDownloadAndPatchCheck(server, root);
                    string v111Zip, installDir;
                    TestPackAndApply(root, out v111Zip, out installDir);
                    TestHashMismatchAndRollback(root, installDir);
                    TestRealUpdaterExe(root, installDir);
                    TestPublish(server, v111Zip);
                    TestManifestSource(server, root);
                    TestRulesAndJobs(root);
                    TestTools(root);
                    TestVersionMath();
                }
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
            Console.WriteLine();
            Console.WriteLine("NetUpdater 自检：" + _pass + " 通过，" + _fail + " 失败");
            return _fail == 0 ? 0 : 1;
        }

        // ---------------- 辅助 ----------------

        private static string FindUpdaterExe()
        {
            string fromEnvironment = Environment.GetEnvironmentVariable("NETUPDATER_EXE");
            if (!string.IsNullOrEmpty(fromEnvironment) && File.Exists(fromEnvironment)) return Path.GetFullPath(fromEnvironment);
            // 构建时拷到了自检程序旁边；宿主程序的开发工具把自己的目录当工作目录时也从那里找
            string own = Path.GetDirectoryName(typeof(SelfTest).Assembly.Location);
            foreach (string candidate in new[] { Path.Combine(own, "NetUpdater.exe"), Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "NetUpdater.exe") })
            {
                if (File.Exists(candidate)) return candidate;
            }
            // 源码目录结构：从输出目录往上找 src/NetUpdater/bin/<配置>/NetUpdater.exe
            DirectoryInfo directory = new DirectoryInfo(own);
            for (int i = 0; i < 6 && directory != null; i++, directory = directory.Parent)
            {
                foreach (string configuration in new[] { "Debug", "Release" })
                {
                    string candidate = Path.Combine(directory.FullName, "src", "NetUpdater", "bin", configuration, "NetUpdater.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }

        private static void Check(string name, bool ok, string detail = null)
        {
            // 只把「本次检查之前最后一次工具运行」的输出附在失败信息里，免得张冠李戴
            string toolOutput = _toolPending ? _toolOutput : null;
            _toolPending = false;
            if (ok)
            {
                _pass++;
                Console.WriteLine("  [OK] " + name);
            }
            else
            {
                _fail++;
                Console.WriteLine("  [FAIL] " + name);
                if (!string.IsNullOrEmpty(detail)) Console.WriteLine("        实际：" + detail);
                if (!string.IsNullOrEmpty(toolOutput)) Console.WriteLine("        工具输出：" + toolOutput.Trim().Replace("\n", "\n        "));
            }
        }

        private static UpdateManager Manager(string root, string currentVersion, IUpdateSource source, string workSubdirectory = "work")
        {
            return new UpdateManager(new UpdateOptions
            {
                AppName = "MyApp",
                AppId = "app-demo",
                CurrentVersion = currentVersion,
                InstallDirectory = root,
                WorkDirectory = Path.Combine(root, workSubdirectory),
                Source = source
            });
        }

        /// <summary>跑命令行工具，输出先收起来，检查失败时才打印出来。</summary>
        private static int RunTool(params string[] args)
        {
            TextWriter original = Console.Out;
            var capture = new StringBuilder();
            try
            {
                Console.SetOut(new StringWriter(capture));
                return NetUpdater.Tools.ToolApplication.Run(args);
            }
            finally
            {
                Console.SetOut(original);
                _toolOutput = capture.ToString();
                _toolPending = true;
            }
        }

        private static int RunUpdater(string arguments)
        {
            using (Process process = Process.Start(new ProcessStartInfo(_updaterExe, arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }))
            {
                string output = process.StandardOutput.ReadToEnd();
                output += process.StandardError.ReadToEnd();
                if (!process.WaitForExit(60000))
                {
                    process.Kill();
                    throw new TimeoutException("更新器没有退出：" + arguments);
                }
                if (output.Trim().Length > 0) Console.WriteLine("        更新器输出：" + output.Trim().Replace("\n", "\n        "));
                return process.ExitCode;
            }
        }

        /// <summary>示例规则：数据目录不动，插件模板改过就保留，按扩展名清理旧程序文件。和标签打印工具用的规则同构。</summary>
        private static ApplyRules SampleRules()
        {
            return new ApplyRules
            {
                ProtectedPaths = new[] { "Data", "log", "config" },
                KeepIfModifiedPatterns = new[] { "plugins/*/templates/**" },
                StaleExtensions = new[] { ".dll", ".exe", ".pdb", ".config" },
                KeepBackups = 3
            };
        }

        private static string WriteRulesFile(string root)
        {
            string path = Path.Combine(root, "rules.json");
            File.WriteAllText(path, Json.Prettify(Json.ToJson(SampleRules())), new UTF8Encoding(false));
            return path;
        }

        private static Dictionary<string, string> Pairs(params string[] pairs)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) map[pairs[i]] = pairs[i + 1];
            return map;
        }

        private static void WriteTree(string root, IDictionary<string, string> files)
        {
            foreach (KeyValuePair<string, string> file in files)
            {
                string path = Path.Combine(root, file.Key.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, file.Value, new UTF8Encoding(false));
            }
        }

        private static string ReadText(string root, string relativePath)
        {
            return File.ReadAllText(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        }

        private static bool Exists(string root, string relativePath)
        {
            return File.Exists(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        }

        private static UpdateManifestFile MakeFileEntry(string path, string content)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            return new UpdateManifestFile { Path = path, Size = bytes.Length, Sha256 = UpdatePackage.HashBytes(bytes) };
        }

        private static UpdateManifestFile[] MakeEntries(IDictionary<string, string> files)
        {
            var entries = new List<UpdateManifestFile>();
            foreach (KeyValuePair<string, string> file in files) entries.Add(MakeFileEntry(file.Key, file.Value));
            return entries.ToArray();
        }

        private static void WriteZip(string zipPath, UpdateManifestData manifest, IDictionary<string, string> files)
        {
            var entries = new List<PackageEntry>();
            foreach (KeyValuePair<string, string> file in files) entries.Add(PackageEntry.FromBytes(file.Key, Encoding.UTF8.GetBytes(file.Value)));
            entries.Add(PackageEntry.FromBytes(UpdateManifest.FileName, Encoding.UTF8.GetBytes(UpdateManifest.ToJson(manifest))));
            UpdatePackage.Create(zipPath, entries);
        }

        /// <summary>手工拼一个 zip（可以放非法条目）。</summary>
        private static void WriteRawZip(string zipPath, params string[] entryNames)
        {
            using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, false, Encoding.UTF8))
            {
                foreach (string name in entryNames)
                {
                    using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false))) writer.Write("x");
                }
            }
        }

        private static string Quote(string value)
        {
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        private static FakeUpdateServer.Response ServeFile(FakeUpdateServer.Request request, string root, string prefix, string contentType)
        {
            if (!request.Target.StartsWith(prefix, StringComparison.Ordinal)) return FakeUpdateServer.Response.Error(404, "not_found", "no such file");
            string relative = Uri.UnescapeDataString(request.Target.Substring(prefix.Length));
            string path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            string rootPrefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            {
                return FakeUpdateServer.Response.Error(404, "not_found", "no such file");
            }
            return new FakeUpdateServer.Response { ContentType = contentType, Body = File.ReadAllBytes(path) };
        }

        // ---------------- 1. 更新后台接口：检查 ----------------

        private static void TestCheckApi(FakeUpdateServer server, string root)
        {
            Console.WriteLine("== 1. 更新后台接口：检查 ==");
            var source = new GinUpdateAdminSource { ServerUrl = server.BaseUrl };
            string lastTarget = null;
            server.Handler = request =>
            {
                lastTarget = request.Target;
                return FakeUpdateServer.Response.Json(
                    "{\"decision\":\"full\",\"reason\":\"no_patch\",\"target_version\":\"1.2.0\",\"versions_behind\":2,"
                    + "\"force_update\":true,\"filename\":\"pkg.zip\",\"size\":1024,\"download_url\":\"/dl/pkg.zip\","
                    + "\"hash\":\"abcd\",\"notes\":[{\"version\":\"1.2.0\",\"notes\":\"修复打印\"},{\"version\":\"1.1.0\",\"notes\":\"新增设计器\"}]}");
            };
            using (UpdateManager manager = Manager(root, "1.0.0", source))
            {
                UpdateCheckResult r1 = manager.CheckAsync().GetAwaiter().GetResult();
                Check("检查完整包成功", r1.Succeeded, r1.Error);
                Check("携带 app_id 与版本参数", lastTarget != null && lastTarget.Contains("app_id=app-demo") && lastTarget.Contains("current_version=1.0.0"), lastTarget);
                Check("解析版本 / 强制 / 说明 / 相对下载地址",
                    r1.Info.TargetVersion == "1.2.0" && r1.Info.ForceUpdate && r1.Info.Notes.Count == 2 && r1.Info.Notes[0].Notes == "修复打印"
                    && r1.Info.Filename == "pkg.zip" && r1.Info.Size == 1024 && r1.Info.VersionsBehind == 2 && r1.Info.DownloadUrl == server.BaseUrl + "/dl/pkg.zip",
                    r1.Info.DownloadUrl + " / " + r1.Info.Notes.Count + " 条说明");

                server.Handler = request =>
                {
                    lastTarget = request.Target;
                    return FakeUpdateServer.Response.Json(
                        "{\"decision\":\"patch\",\"reason\":\"patch_matched\",\"target_version\":\"1.0.1\",\"versions_behind\":1,"
                        + "\"force_update\":false,\"filename\":\"p.zip\",\"size\":512,\"download_url\":\"/dl/p.zip\",\"hash\":\"1234\"}");
                };
                UpdateCheckResult r2 = manager.CheckAsync().GetAwaiter().GetResult();
                Check("识别补丁包", r2.Succeeded && r2.Info.IsAvailable && r2.Info.IsPatch && r2.Info.PackageKindText == "补丁包", r2.Error);

                UpdateCheckResult r2b = manager.CheckAsync(false).GetAwaiter().GetResult();
                Check("不带当前版本再问一次时不出现 current_version", r2b.Succeeded && lastTarget != null && lastTarget.Contains("app_id=app-demo") && !lastTarget.Contains("current_version"), lastTarget);

                server.Handler = request => FakeUpdateServer.Response.Json("{\"decision\":\"up_to_date\",\"reason\":\"current\",\"target_version\":\"1.0.0\"}");
                UpdateCheckResult r3 = manager.CheckAsync().GetAwaiter().GetResult();
                Check("已是最新版", r3.Succeeded && !r3.Info.IsAvailable && r3.Info.ReasonText == "已是最新版本");

                server.Handler = request => FakeUpdateServer.Response.Error(404, "app_not_found", "app not registered");
                UpdateCheckResult r4 = manager.CheckAsync().GetAwaiter().GetResult();
                Check("未登记应用返回标记", !r4.Succeeded && r4.AppNotRegistered && r4.Error.Contains("app-demo"));

                server.Handler = request => FakeUpdateServer.Response.Error(500, "internal", "boom");
                UpdateCheckResult r5 = manager.CheckAsync().GetAwaiter().GetResult();
                Check("服务端 500 判失败", !r5.Succeeded && !r5.AppNotRegistered && r5.Error.Contains("500") && r5.Error.Contains("boom"));

                // 真实后台的三种答复：应用登记了但还没发布过完整包（404 no_release）；版本号不是 x.y.z（400）；请求太频繁（429）
                server.Handler = request => FakeUpdateServer.Response.Error(404, "no_release", "no full versions found for this app");
                UpdateCheckResult r5a = manager.CheckAsync().GetAwaiter().GetResult();
                Check("应用登记了但还没发布更新包时说明原因，不算未登记", !r5a.Succeeded && !r5a.AppNotRegistered && r5a.Error == "更新服务器上还没有发布本应用的更新包", r5a.Error);

                server.Handler = request => FakeUpdateServer.Response.Error(400, "invalid_version", "invalid current_version format: invalid semantic version format");
                UpdateCheckResult r5b = manager.CheckAsync().GetAwaiter().GetResult();
                Check("版本号格式不对时提示要三段式版本号", !r5b.Succeeded && r5b.Error.Contains("x.y.z") && r5b.Error.Contains("invalid_version"), r5b.Error);

                server.Handler = request => FakeUpdateServer.Response.Error(429, "rate_limited", "too many requests");
                UpdateCheckResult r5c = manager.CheckAsync().GetAwaiter().GetResult();
                Check("请求太频繁被拒时提示稍后再试", !r5c.Succeeded && r5c.Error.Contains("稍等几秒") && r5c.Error.Contains("429"), r5c.Error);

                server.Handler = request => FakeUpdateServer.Response.Json("{\"code\":0,\"data\":{\"decision\":\"up_to_date\",\"reason\":\"ahead\",\"target_version\":\"1.0.0\"}}");
                UpdateCheckResult r6 = manager.CheckAsync().GetAwaiter().GetResult();
                Check("答复包在 data 里也能解析", r6.Succeeded && !r6.Info.IsAvailable && r6.Info.ReasonText == "当前版本比更新服务器上的还新");

                server.Handler = request => FakeUpdateServer.Response.Json(
                    "{\"decision\":\"full\",\"target_version\":\"1.1.0\",\"download_url\":\"https://files.example.com/a%20b.zip\",\"changelog\":\"修复若干问题\",\"notes\":\"<b>加粗</b> & 特殊字符\"}");
                UpdateCheckResult r7 = manager.CheckAsync().GetAwaiter().GetResult();
                Check("绝对下载地址原样保留；字符串 notes 能解析",
                    r7.Succeeded && r7.Info.DownloadUrl == "https://files.example.com/a%20b.zip" && r7.Info.Notes.Count == 1 && r7.Info.Notes[0].Notes == "<b>加粗</b> & 特殊字符");

                server.Handler = request => FakeUpdateServer.Response.Json("{\"decision\":\"full\",\"target_version\":\"1.1.0\",\"download_url\":\"/a.zip\",\"changelog\":\"修复若干问题\"}");
                UpdateCheckResult r8 = manager.CheckAsync().GetAwaiter().GetResult();
                Check("没有 notes 时用 changelog", r8.Succeeded && r8.Info.Notes.Count == 1 && r8.Info.Notes[0].Notes == "修复若干问题");

                server.Handler = request => FakeUpdateServer.Response.Json("{\"decision\":\"full\",\"target_version\":\"1.1.0\",\"download_url\":\"/a.zip\"}");
                UpdateCheckResult r9 = manager.CheckAsync().GetAwaiter().GetResult();
                Check("既没有 notes 也没有 changelog 时说明为空", r9.Succeeded && r9.Info.Notes.Count == 0);

                using (UpdateManager timeout = new UpdateManager(new UpdateOptions { AppId = "app-demo", CurrentVersion = "1.0.0", InstallDirectory = root, WorkDirectory = Path.Combine(root, "work-timeout"), Source = new GinUpdateAdminSource { ServerUrl = server.BaseUrl }, CheckTimeout = TimeSpan.FromMilliseconds(400) }))
                {
                    server.Handler = request =>
                    {
                        Thread.Sleep(1500);
                        return FakeUpdateServer.Response.Json("{}");
                    };
                    UpdateCheckResult slow = timeout.CheckAsync().GetAwaiter().GetResult();
                    Check("超时报“连接更新服务器超时”", !slow.Succeeded && slow.Error == UpdateManager.CheckTimeoutError);
                }
            }

            using (UpdateManager blank = Manager(root, "1.0.0", new GinUpdateAdminSource()))
            {
                UpdateCheckResult noServer = blank.CheckAsync().GetAwaiter().GetResult();
                Check("没配服务器地址时给出明确错误", !noServer.Succeeded && noServer.Error.Contains("更新服务器地址"));
            }
            using (UpdateManager none = Manager(root, "1.0.0", null))
            {
                UpdateCheckResult noSource = none.CheckAsync().GetAwaiter().GetResult();
                Check("没配更新源时给出明确错误", !noSource.Succeeded && noSource.Error.Contains("更新源"));
            }
            using (UpdateManager bad = Manager(root, "1.0.0", new GinUpdateAdminSource { ServerUrl = "localhost:8080" }))
            {
                UpdateCheckResult invalid = bad.CheckAsync().GetAwaiter().GetResult();
                Check("服务器地址不是 http(s) 时判为地址无效", !invalid.Succeeded && invalid.Error.Contains("地址无效"));
            }
        }

        // ---------------- 2. 下载校验与补丁判定 ----------------

        private static void TestDownloadAndPatchCheck(FakeUpdateServer server, string root)
        {
            Console.WriteLine("== 2. 下载校验与补丁判定 ==");
            string goodZip = Path.Combine(root, "dl-good.zip");
            WriteZip(goodZip, new UpdateManifestData
            {
                Format = 1,
                Kind = UpdateManifest.KindPatch,
                Version = "1.0.1",
                From = new[] { "1.0.0" },
                Files = MakeEntries(Pairs("a.txt", "hi"))
            }, Pairs("a.txt", "hi"));
            byte[] zipBytes = File.ReadAllBytes(goodZip);
            string goodHash = UpdatePackage.Sha256File(goodZip);

            server.Handler = request => new FakeUpdateServer.Response { ContentType = "application/octet-stream", Body = zipBytes };
            var source = new GinUpdateAdminSource { ServerUrl = server.BaseUrl };
            using (UpdateManager manager = Manager(root, "1.0.0", source))
            using (UpdateManager wrongVersion = Manager(root, "0.9.0", source, "work-other"))
            {
                var info = new UpdateInfo { TargetVersion = "1.0.1", Decision = "patch", DownloadUrl = server.BaseUrl + "/files/patch.zip", Filename = "patch.zip", Hash = goodHash, Size = zipBytes.Length };
                int progressCount = 0;
                string downloaded = manager.DownloadAsync(info, new Progress<DownloadProgress>(_ => Interlocked.Increment(ref progressCount)), CancellationToken.None).GetAwaiter().GetResult();
                string expectedDownload = Path.Combine(manager.DownloadDirectory, "patch.zip");
                Check("下载并通过 SHA256 校验", downloaded == expectedDownload && UpdatePackage.Sha256File(downloaded) == goodHash);
                Check("下载过程有进度回报", progressCount > 0);
                Check("下载后不留 .part 文件", Directory.GetFiles(manager.DownloadDirectory, "*.part").Length == 0);

                Check("IsUsablePatch 认可匹配的补丁", manager.IsUsablePatch(downloaded));
                Check("IsUsablePatch 拒绝版本不符的补丁", !wrongVersion.IsUsablePatch(downloaded));

                string notZip = Path.Combine(root, "plain.bin");
                File.WriteAllText(notZip, "not a zip");
                Check("IsUsablePatch 拒绝非 zip 包", !manager.IsUsablePatch(notZip));

                var badInfo = new UpdateInfo { TargetVersion = "1.0.1", Decision = "patch", DownloadUrl = server.BaseUrl + "/files/bad.zip", Filename = "bad.zip", Hash = new string('0', 64), Size = zipBytes.Length };
                bool hashThrew = false;
                try
                {
                    manager.DownloadAsync(badInfo, null, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (InvalidOperationException)
                {
                    hashThrew = true;
                }
                Check("哈希不匹配抛异常且不留残包", hashThrew && !Exists(manager.DownloadDirectory, "bad.zip") && Directory.GetFiles(manager.DownloadDirectory, "*.part").Length == 0);

                bool missingThrew = false;
                server.Handler = request => FakeUpdateServer.Response.Error(404, "not_found", "no such package");
                try
                {
                    manager.DownloadAsync(new UpdateInfo { TargetVersion = "9.9.9", Decision = "full", DownloadUrl = server.BaseUrl + "/missing.zip" }, null, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (InvalidOperationException ex)
                {
                    missingThrew = ex.Message.Contains("404");
                }
                Check("服务器 404 时报出状态码", missingThrew);

                // 检查更新给的下载地址就是后台的 /download/releases/{id}；版本被撤回后后台返回 410
                bool yankedThrew = false;
                server.Handler = request => FakeUpdateServer.Response.Error(410, "release_yanked", "release yanked");
                try
                {
                    manager.DownloadAsync(new UpdateInfo { TargetVersion = "9.9.8", Decision = "full", DownloadUrl = server.BaseUrl + "/download/releases/18" }, null, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (InvalidOperationException ex)
                {
                    yankedThrew = ex.Message.Contains("撤回") && ex.Message.Contains("410");
                }
                Check("更新包被撤回（410）时说明原因且不留残包", yankedThrew && Directory.GetFiles(manager.DownloadDirectory, "*.part").Length == 0);
            }
        }

        // ---------------- 3. 打包 + 完整更新 + 补丁更新 + 保护 ----------------

        private static void TestPackAndApply(string root, out string v111Zip, out string installDir)
        {
            Console.WriteLine("== 3. 打包 + 完整更新 + 补丁更新 + 数据 / 模板保护 ==");
            string v100Dir = Path.Combine(root, "src-1.0.0");
            string v110Dir = Path.Combine(root, "src-1.1.0");
            string v111Dir = Path.Combine(root, "src-1.1.1");
            installDir = Path.Combine(root, "install");
            Directory.CreateDirectory(installDir);
            string workDir = Path.Combine(root, "apply-work");
            string rulesFile = WriteRulesFile(root);

            WriteTree(v100Dir, Pairs(
                "MyApp.exe", "exe-1.0.0", "Core.dll", "core-1.0.0", "OldPlugin.dll", "old-1.0.0",
                "plugins/Alpha/templates/Default.frx", "frx-1.0.0", "plugins/Beta/templates/Default.lab", "lab-1.0.0"));
            string v100Zip = Path.Combine(root, "pkg-1.0.0.zip");
            Check("pack 1.0.0 完整包", RunTool("pack", v100Dir, v100Zip, "--version", "1.0.0", "--rules", rulesFile) == 0 && File.Exists(v100Zip));
            UpdateManifestData fullManifest = UpdateManifest.ReadFromZip(v100Zip);
            Check("完整包清单：full、带规则、文件按相对路径列出",
                fullManifest != null && fullManifest.Kind == UpdateManifest.KindFull && fullManifest.Rules != null && fullManifest.Rules.ProtectedPaths.Length == 3
                && fullManifest.Files.Length == 5 && fullManifest.Files[0].Path == "Core.dll", fullManifest == null ? "清单读不出来" : fullManifest.Files.Length + " 个文件");

            ApplyResult r100 = UpdateApplyEngine.Apply(new ApplyOptions
            {
                InstallDirectory = installDir,
                PackagePath = v100Zip,
                ExpectedSha256 = UpdatePackage.Sha256File(v100Zip),
                TargetVersion = "1.0.0",
                WorkDirectory = workDir,
                Rules = SampleRules()
            }, null);
            Check("初始化安装 1.0.0（5 个文件 + 清单）", r100.Success && ReadText(installDir, "MyApp.exe") == "exe-1.0.0" && r100.Added == 6 && r100.BackupDirectory != null,
                r100.Error + " / 新增 " + r100.Added);
            WriteTree(installDir, Pairs(
                "Data/app.db", "user-db", "config/settings.json", "user-settings", "log/app.log", "user-log",
                "交付清单.xlsx", "user-excel",
                "plugins/Beta/templates/Default.lab", "lab-user-edited", "plugins/Alpha/templates/MyCustom.frx", "frx-user-custom"));
            // 用户自己的空目录：更新不该碰
            Directory.CreateDirectory(Path.Combine(installDir, "Data", "Empty"));
            Directory.CreateDirectory(Path.Combine(installDir, "Notes"));

            // 1.1.0：换 exe、加 NewHelper.dll、删 OldPlugin.dll、改两个默认模板
            WriteTree(v110Dir, Pairs(
                "MyApp.exe", "exe-1.1.0", "Core.dll", "core-1.0.0", "NewHelper.dll", "helper-1.1.0", "Legacy/old.dll", "legacy-1.1.0",
                "plugins/Alpha/templates/Default.frx", "frx-1.1.0", "plugins/Beta/templates/Default.lab", "lab-1.1.0"));
            // 不该进包的东西：数据目录、pdb
            WriteTree(v110Dir, Pairs("Data/should-not-pack.db", "x", "Core.pdb", "symbols", "debug.log", "junk"));
            string v110Zip = Path.Combine(root, "pkg-1.1.0.zip");
            Check("pack 1.1.0 完整包", RunTool("pack", v110Dir, v110Zip, "--version", "1.1.0", "--rules", rulesFile, "--exclude-file", "debug.log") == 0);
            UpdateManifestData v110Manifest = UpdateManifest.ReadFromZip(v110Zip);
            Check("打包排除数据目录、pdb 和指定的文件", v110Manifest.Files.Length == 6 && Array.FindIndex(v110Manifest.Files, f => f.Path.StartsWith("Data/")) < 0);

            ApplyResult r110 = UpdateApplyEngine.Apply(new ApplyOptions
            {
                InstallDirectory = installDir,
                PackagePath = v110Zip,
                ExpectedSha256 = UpdatePackage.Sha256File(v110Zip),
                CurrentVersion = "1.0.0",
                TargetVersion = "1.1.0",
                WorkDirectory = workDir,
                Rules = SampleRules()
            }, null);
            Check("完整更新到 1.1.0 成功", r110.Success && r110.TargetVersion == "1.1.0" && r110.Kind == UpdateManifest.KindFull);
            Check("主程序已替换、新库已加入、旧库已清理",
                ReadText(installDir, "MyApp.exe") == "exe-1.1.0"
                && ReadText(installDir, "NewHelper.dll") == "helper-1.1.0"
                && !Exists(installDir, "OldPlugin.dll"));
            Check("内容没变的文件不重写", r110.Replaced == 3 && r110.Added == 2 && r110.Deleted == 1);
            Check("未改动的默认模板已更新", ReadText(installDir, "plugins/Alpha/templates/Default.frx") == "frx-1.1.0");
            Check("用户改过的模板和自建模板均保留",
                ReadText(installDir, "plugins/Beta/templates/Default.lab") == "lab-user-edited"
                && ReadText(installDir, "plugins/Alpha/templates/MyCustom.frx") == "frx-user-custom"
                && r110.Kept == 1);
            Check("Data / config / log 与用户文件毫发无损",
                ReadText(installDir, "Data/app.db") == "user-db"
                && ReadText(installDir, "config/settings.json") == "user-settings"
                && ReadText(installDir, "log/app.log") == "user-log"
                && ReadText(installDir, "交付清单.xlsx") == "user-excel");
            Check("用户自己的空目录没有被清理", Directory.Exists(Path.Combine(installDir, "Data", "Empty")) && Directory.Exists(Path.Combine(installDir, "Notes")));
            Check("已生成备份目录与回滚记录", !string.IsNullOrEmpty(r110.BackupDirectory) && File.Exists(Path.Combine(r110.BackupDirectory, UpdateApplyEngine.BackupRecordFileName)));
            ApplyRecord record = UpdateManifest.ReadRecord(Path.Combine(r110.BackupDirectory, UpdateApplyEngine.BackupRecordFileName));
            Check("备份记录写明版本和替换 / 删除的文件", record.FromVersion == "1.0.0" && record.ToVersion == "1.1.0" && Array.IndexOf(record.Replaced, "MyApp.exe") >= 0 && Array.IndexOf(record.Deleted, "OldPlugin.dll") >= 0);

            // 1.1.1 补丁包：只改 exe、删 NewHelper.dll 和 Legacy/old.dll
            WriteTree(v111Dir, Pairs(
                "MyApp.exe", "exe-1.1.1", "Core.dll", "core-1.0.0",
                "plugins/Alpha/templates/Default.frx", "frx-1.1.0", "plugins/Beta/templates/Default.lab", "lab-1.1.0"));
            v111Zip = Path.Combine(root, "pkg-1.1.1-patch.zip");
            Check("pack 1.1.1 补丁包", RunTool("pack", v111Dir, v111Zip, "--base", v110Dir, "--version", "1.1.1", "--from-version", "1.1.0", "--rules", rulesFile, "--exclude-file", "debug.log") == 0);
            UpdateManifestData patchManifest = UpdateManifest.ReadFromZip(v111Zip);
            Check("补丁包只含变动文件并列出删除项",
                patchManifest != null && patchManifest.Kind == UpdateManifest.KindPatch && patchManifest.From[0] == "1.1.0"
                && patchManifest.Files.Length == 1 && patchManifest.Files[0].Path == "MyApp.exe"
                && patchManifest.Delete != null && patchManifest.Delete.Length == 2);
            Check("两次打包用同样的排除项：debug.log 不算差异", Array.IndexOf(patchManifest.Delete, "debug.log") < 0);
            Check("和旧版本没有差异时不出包（退出码 3）", RunTool("pack", v110Dir, Path.Combine(root, "pkg-nodiff.zip"), "--base", v110Dir, "--from-version", "1.1.0", "--version", "1.1.0", "--rules", rulesFile, "--exclude-file", "debug.log") == 3
                && !File.Exists(Path.Combine(root, "pkg-nodiff.zip")));
            Check("打补丁包但不知道旧版本号时提示用 --from-version 指定", RunTool("pack", v111Dir, Path.Combine(root, "pkg-nofrom.zip"), "--base", v110Dir, "--version", "1.1.1") == 1
                && _toolOutput.Contains("--from-version") && !File.Exists(Path.Combine(root, "pkg-nofrom.zip")));

            ApplyResult r111 = UpdateApplyEngine.Apply(new ApplyOptions
            {
                InstallDirectory = installDir,
                PackagePath = v111Zip,
                ExpectedSha256 = UpdatePackage.Sha256File(v111Zip),
                CurrentVersion = "1.1.0",
                TargetVersion = "1.1.1",
                WorkDirectory = workDir,
                Rules = SampleRules()
            }, null);
            Check("补丁更新到 1.1.1 成功", r111.Success && ReadText(installDir, "MyApp.exe") == "exe-1.1.1" && !Exists(installDir, "NewHelper.dll") && !Exists(installDir, "Legacy/old.dll"));
            Check("删空的旧目录被清掉，用户目录还在", !Directory.Exists(Path.Combine(installDir, "Legacy")) && Directory.Exists(Path.Combine(installDir, "Notes")));
            UpdateManifestData mergedInstalled = UpdateManifest.Read(Path.Combine(installDir, UpdateManifest.FileName));
            Check("补丁后安装清单已合并，保留未改动模板的基线",
                mergedInstalled.Version == "1.1.1" && mergedInstalled.Kind == UpdateManifest.KindFull
                && Array.Exists(mergedInstalled.Files, f => f.Path == "plugins/Alpha/templates/Default.frx")
                && !Array.Exists(mergedInstalled.Files, f => f.Path == "NewHelper.dll"));

            // 不适用的补丁、版本不符的包
            ApplyResult wrongFrom = UpdateApplyEngine.Apply(new ApplyOptions
            {
                InstallDirectory = installDir, PackagePath = v111Zip, CurrentVersion = "1.0.9", WorkDirectory = workDir, Rules = SampleRules()
            }, null);
            Check("补丁包不适用于当前版本时拒绝安装", !wrongFrom.Success && wrongFrom.Error.Contains("不适用于当前版本") && ReadText(installDir, "MyApp.exe") == "exe-1.1.1");
            ApplyResult wrongTarget = UpdateApplyEngine.Apply(new ApplyOptions
            {
                InstallDirectory = installDir, PackagePath = v111Zip, CurrentVersion = "1.1.0", TargetVersion = "9.9.9", WorkDirectory = workDir, Rules = SampleRules()
            }, null);
            Check("包版本和更新源说的不一致时拒绝安装", !wrongTarget.Success && wrongTarget.Error.Contains("版本不符"));
            ApplyResult noCurrent = UpdateApplyEngine.Apply(new ApplyOptions
            {
                InstallDirectory = installDir, PackagePath = v111Zip, WorkDirectory = workDir, Rules = SampleRules()
            }, null);
            Check("装补丁包必须提供当前版本", !noCurrent.Success && noCurrent.Error.Contains("当前版本号"));
        }

        // ---------------- 4. 校验失败与占用回滚 ----------------

        private static void TestHashMismatchAndRollback(string root, string installDir)
        {
            Console.WriteLine("== 4. 校验失败与占用回滚 ==");
            string workDir = Path.Combine(root, "rollback-work");
            string badPatchZip = Path.Combine(root, "pkg-1.1.2-lock.zip");
            WriteZip(badPatchZip, new UpdateManifestData
            {
                Format = 1,
                Kind = UpdateManifest.KindPatch,
                Version = "1.1.2",
                From = new[] { "1.1.1" },
                Files = MakeEntries(Pairs("Core.dll", "core-1.1.2", "MyApp.exe", "exe-1.1.2"))
            }, Pairs("Core.dll", "core-1.1.2", "MyApp.exe", "exe-1.1.2"));

            ApplyOptions Apply(string sha)
            {
                return new ApplyOptions
                {
                    InstallDirectory = installDir, PackagePath = badPatchZip, ExpectedSha256 = sha, CurrentVersion = "1.1.1", TargetVersion = "1.1.2", WorkDirectory = workDir, Rules = SampleRules()
                };
            }

            ApplyResult badHash = UpdateApplyEngine.Apply(Apply(new string('f', 64)), null);
            Check("包 SHA256 不符直接拒绝且不改动文件", !badHash.Success && badHash.Stage == "校验更新包" && ReadText(installDir, "Core.dll") == "core-1.0.0");
            Check("校验阶段失败不留备份目录", !Directory.Exists(workDir) || Directory.GetDirectories(workDir, "backup-*").Length == 0);

            // 模拟「文件正被运行中的程序占用」：句柄只读、允许别人读，但不允许写和删（dll 被 Another 进程加载着就是这样）。
            // 这样备份能读到它，替换时先写完 Core.dll，再在 MyApp.exe 处失败，回滚把 Core.dll 恢复回去。
            // 不能用 FileShare.None 或带写权限的句柄：那样备份都读不了，更新在备份阶段就失败，走不到替换和回滚，检查就成了空过。
            ApplyResult locked;
            using (new FileStream(Path.Combine(installDir, "MyApp.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                locked = UpdateApplyEngine.Apply(Apply(UpdatePackage.Sha256File(badPatchZip)), null);
            }
            Check("目标被占用时更新失败并自动回滚", !locked.Success && ReadText(installDir, "Core.dll") == "core-1.0.0" && ReadText(installDir, "MyApp.exe") == "exe-1.1.1",
                locked.Error);
            Check("回滚确实发生过：说明已恢复、给出备份位置、没有恢复失败的文件",
                locked.BackupDirectory != null && locked.Warnings.Any(w => w.Contains("已恢复为更新前的文件")) && !locked.Warnings.Any(w => w.Contains("没能恢复")),
                string.Join(" | ", locked.Warnings.ToArray()) + " / 备份 " + locked.BackupDirectory);
            ApplyRecord rollbackRecord = locked.BackupDirectory != null ? UpdateManifest.ReadRecord(Path.Combine(locked.BackupDirectory, UpdateApplyEngine.BackupRecordFileName)) : null;
            Check("备份目录里有被覆盖文件的旧版本和备份记录",
                rollbackRecord != null && rollbackRecord.Replaced.Length == 3 && Exists(locked.BackupDirectory, "Core.dll") && ReadText(locked.BackupDirectory, "Core.dll") == "core-1.0.0"
                && Exists(locked.BackupDirectory, "MyApp.exe"), rollbackRecord == null ? "没有备份记录" : "记录里 " + rollbackRecord.Replaced.Length + " 个被覆盖文件");

            // 乱改包里的一个文件：逐文件校验要能发现
            string tamperedDir = Path.Combine(root, "tampered");
            string tamperedZip = Path.Combine(root, "pkg-tampered.zip");
            Directory.CreateDirectory(tamperedDir);
            UpdatePackage.Extract(badPatchZip, tamperedDir);
            File.WriteAllText(Path.Combine(tamperedDir, "Core.dll"), "core-EVIL");
            File.Move(Path.Combine(tamperedDir, UpdateManifest.FileName), Path.Combine(root, "manifest-side.json"));
            UpdatePackage.Create(tamperedZip, new[]
            {
                PackageEntry.FromBytes("Core.dll", Encoding.UTF8.GetBytes("core-EVIL")),
                PackageEntry.FromBytes("MyApp.exe", Encoding.UTF8.GetBytes("exe-1.1.2")),
                PackageEntry.FromFile(UpdateManifest.FileName, Path.Combine(root, "manifest-side.json"))
            });
            ApplyResult tampered = UpdateApplyEngine.Apply(new ApplyOptions
            {
                InstallDirectory = installDir, PackagePath = tamperedZip, CurrentVersion = "1.1.1", TargetVersion = "1.1.2", WorkDirectory = workDir, Rules = SampleRules()
            }, null);
            Check("包里文件被改过时逐文件校验拒绝", !tampered.Success && tampered.Error.Contains("校验失败") && ReadText(installDir, "Core.dll") == "core-1.0.0" && ReadText(installDir, "MyApp.exe") == "exe-1.1.1");

            // 没有清单的 zip 按完整包处理，并补一份清单
            string plainDir = Path.Combine(root, "plain");
            WriteTree(plainDir, Pairs("MyApp.exe", "exe-2.0.0", "Extra.txt", "extra"));
            string plainZip = Path.Combine(root, "plain-2.0.0.zip");
            UpdatePackage.Create(plainZip, new[] { PackageEntry.FromFile("MyApp.exe", Path.Combine(plainDir, "MyApp.exe")), PackageEntry.FromFile("Extra.txt", Path.Combine(plainDir, "Extra.txt")) });
            string plainInstall = Path.Combine(root, "plain-install");
            Directory.CreateDirectory(plainInstall);
            ApplyResult plain = UpdateApplyEngine.Apply(new ApplyOptions { InstallDirectory = plainInstall, PackagePath = plainZip, TargetVersion = "2.0.0", WorkDirectory = workDir }, null);
            Check("没有清单的 zip 当完整包安装并补清单", plain.Success && ReadText(plainInstall, "MyApp.exe") == "exe-2.0.0" && File.Exists(Path.Combine(plainInstall, UpdateManifest.FileName))
                && UpdateManifest.Read(Path.Combine(plainInstall, UpdateManifest.FileName)).Version == "2.0.0");
        }

        // ---------------- 5. 真更新器进程 ----------------

        private static void TestRealUpdaterExe(string root, string installDir)
        {
            Console.WriteLine("== 5. 真更新器进程（等主进程退出 + 替换 + 重启） ==");
            if (_updaterExe == null || !File.Exists(_updaterExe))
            {
                Check("找到 NetUpdater.exe", false);
                return;
            }
            // 把自检程序自己当作「重启目标 exe」放进模拟安装目录：它收到 --updated 会把版本号写进当前目录
            File.Copy(typeof(SelfTest).Assembly.Location, Path.Combine(installDir, "FakeApp.exe"), true);
            string v120Zip = Path.Combine(root, "pkg-1.2.0.zip");
            WriteZip(v120Zip, new UpdateManifestData
            {
                Format = 1, Kind = UpdateManifest.KindPatch, Version = "1.2.0", From = new[] { "1.1.1" },
                Files = MakeEntries(Pairs("MyApp.exe", "exe-1.2.0"))
            }, Pairs("MyApp.exe", "exe-1.2.0"));

            string workDir = Path.Combine(root, "real-updater-work");
            Directory.CreateDirectory(workDir);
            string resultFile = Path.Combine(workDir, "result.txt");
            string marker = Path.Combine(installDir, "update-restarted.txt");
            if (File.Exists(marker)) File.Delete(marker);

            // 起一个短暂存活的占位进程模拟主程序退出过程
            using (Process dummy = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 2 127.0.0.1 >nul") { CreateNoWindow = true, UseShellExecute = false }))
            {
                string jobFile = Path.Combine(workDir, UpdateJob.FileName);
                new UpdateJob
                {
                    AppName = "示例程序",
                    InstallDirectory = installDir,
                    PackagePath = v120Zip,
                    WorkDirectory = workDir,
                    ExpectedSha256 = UpdatePackage.Sha256File(v120Zip),
                    CurrentVersion = "1.1.1",
                    TargetVersion = "1.2.0",
                    Rules = SampleRules(),
                    RestartFileName = "FakeApp.exe",
                    RestartArguments = "--updated {version}",
                    WaitProcessId = dummy.Id
                }.Save(jobFile);
                UpdateJob loaded = UpdateJob.Load(jobFile);
                Check("任务文件保存后能原样读回（含规则和默认值）",
                    loaded.Format == 1 && loaded.InstallDirectory == installDir && loaded.TargetVersion == "1.2.0" && loaded.AppName == "示例程序"
                    && loaded.Rules != null && loaded.Rules.KeepBackups == 3 && loaded.Rules.KeepIfModifiedPatterns[0] == "plugins/*/templates/**"
                    && loaded.RestartFileName == "FakeApp.exe" && loaded.WaitProcessId == dummy.Id && !loaded.DryRun);

                int code = RunUpdater("apply --job " + Quote(jobFile) + " --headless --result " + Quote(resultFile));
                Check("更新器进程正常退出且退出码 0", code == 0);
                string resultText = File.Exists(resultFile) ? File.ReadAllText(resultFile) : string.Empty;
                Check("结果文件：ok=1、版本 1.2.0、补丁包、替换 MyApp.exe 和清单 2 个",
                    resultText.Contains("ok=1") && resultText.Contains("version=1.2.0") && resultText.Contains("kind=patch") && resultText.Contains("replaced=2"), resultText);
                for (int i = 0; i < 50 && !File.Exists(marker); i++) Thread.Sleep(100);
                Check("已替换文件并带 --updated 1.2.0 重新启动", ReadText(installDir, "MyApp.exe") == "exe-1.2.0" && File.Exists(marker) && File.ReadAllText(marker).Trim() == "1.2.0");
                Check("任务文件读完即删", !File.Exists(jobFile));
            }

            // 用命令行选项（没有任务文件）+ JSON 结果
            string v121Zip = Path.Combine(root, "pkg-1.2.1.zip");
            WriteZip(v121Zip, new UpdateManifestData
            {
                Format = 1, Kind = UpdateManifest.KindPatch, Version = "1.2.1", From = new[] { "1.2.0" }, Files = MakeEntries(Pairs("MyApp.exe", "exe-1.2.1"))
            }, Pairs("MyApp.exe", "exe-1.2.1"));
            string jsonResult = Path.Combine(workDir, "result.json");
            int cliCode = RunUpdater("apply --install " + Quote(installDir) + " --package " + Quote(v121Zip) + " --work " + Quote(Path.Combine(workDir, "cli"))
                + " --rules " + Quote(WriteRulesFile(root)) + " --current 1.2.0 --version 1.2.1 --headless --result " + Quote(jsonResult));
            string jsonText = File.Exists(jsonResult) ? File.ReadAllText(jsonResult) : string.Empty;
            JsonNode json = jsonText.Length > 0 ? JsonNode.Parse(jsonText) : null;
            Check("命令行选项方式安装成功，结果可写成 JSON",
                cliCode == 0 && json != null && json.GetBoolean("ok") && json.GetString("version") == "1.2.1" && json.GetInt("replaced") == 2 && ReadText(installDir, "MyApp.exe") == "exe-1.2.1",
                "退出码 " + cliCode + " / " + jsonText);

            string usageResult = Path.Combine(workDir, "usage.txt");
            int usageCode = RunUpdater("apply --install " + Quote(installDir) + " --headless --result " + Quote(usageResult));
            Check("参数不完整时退出码 2 并写出失败结果", usageCode == 2 && File.Exists(usageResult) && File.ReadAllText(usageResult).Contains("ok=0"));

            // 重启目标不存在：文件已经换好，但整体报告失败（不会回滚成旧版本）
            string v122Zip = Path.Combine(root, "pkg-1.2.2.zip");
            WriteZip(v122Zip, new UpdateManifestData
            {
                Format = 1, Kind = UpdateManifest.KindPatch, Version = "1.2.2", From = new[] { "1.2.1" }, Files = MakeEntries(Pairs("MyApp.exe", "exe-1.2.2"))
            }, Pairs("MyApp.exe", "exe-1.2.2"));
            string noRestartText = Path.Combine(workDir, "norestart.txt");
            int noRestartCode = RunUpdater("apply --install " + Quote(installDir) + " --package " + Quote(v122Zip) + " --work " + Quote(Path.Combine(workDir, "norestart"))
                + " --current 1.2.1 --restart MissingApp.exe --headless --result " + Quote(noRestartText));
            string noRestartResult = File.ReadAllText(noRestartText);
            Check("重启目标不存在时报告失败及原因", noRestartCode == 1 && noRestartResult.Contains("ok=0") && noRestartResult.Contains("找不到程序") && ReadText(installDir, "MyApp.exe") == "exe-1.2.2");

            // 试运行：只给计划，不改文件
            string v123Zip = Path.Combine(root, "pkg-1.2.3.zip");
            WriteZip(v123Zip, new UpdateManifestData
            {
                Format = 1, Kind = UpdateManifest.KindPatch, Version = "1.2.3", From = new[] { "1.2.2" }, Files = MakeEntries(Pairs("MyApp.exe", "exe-1.2.3"))
            }, Pairs("MyApp.exe", "exe-1.2.3"));
            string dryResult = Path.Combine(workDir, "dry.json");
            int dryCode = RunUpdater("apply --install " + Quote(installDir) + " --package " + Quote(v123Zip) + " --work " + Quote(Path.Combine(workDir, "dry"))
                + " --current 1.2.2 --version 1.2.3 --dry-run --headless --result " + Quote(dryResult));
            string dryText = File.Exists(dryResult) ? File.ReadAllText(dryResult) : string.Empty;
            JsonNode dry = dryText.Length > 0 ? JsonNode.Parse(dryText) : null;
            List<JsonNode> dryWrites = dry != null ? dry.GetArray("planWrites") : new List<JsonNode>();
            Check("试运行：ok=1、列出将写入的文件（程序 + 清单）、安装目录没有变化",
                dryCode == 0 && dry != null && dry.GetBoolean("ok") && dry.GetBoolean("dryRun") && dry.GetString("version") == "1.2.3"
                && dryWrites.Count == 2 && dryWrites[0].SelfValue == "MyApp.exe" && dryWrites[1].SelfValue == "update-manifest.json"
                && ReadText(installDir, "MyApp.exe") == "exe-1.2.2"
                && Directory.GetDirectories(Path.Combine(workDir, "dry"), "backup-*").Length == 0,
                "退出码 " + dryCode + " / " + dryText);
        }

        // ---------------- 6. 发布命令 ----------------

        private static void TestPublish(FakeUpdateServer server, string patchZip)
        {
            Console.WriteLine("== 6. 发布命令（管理员接口 + 推送账号自动回退） ==");
            string uploadBody = null, uploadTarget = null, uploadAuthorization = null;
            server.Handler = request =>
            {
                if (request.Target == "/api/v1/auth/login") return FakeUpdateServer.Response.Json("{\"token\":\"tok-admin\",\"username\":\"u\",\"role\":\"admin\"}");
                if (request.Target == "/api/v1/app/upload")
                {
                    uploadTarget = request.Target;
                    uploadBody = request.Body;
                    uploadAuthorization = request.Authorization;
                    return FakeUpdateServer.Response.Json("{\"id\":1}");
                }
                return FakeUpdateServer.Response.Error(404, "not_found", "unknown");
            };
            int code1 = RunTool("publish", patchZip, "--server", server.BaseUrl, "--app-id", "app-demo",
                "--user", "admin", "--password", "secret", "--changelog", "补丁说明", "--force");
            Check("管理员发布成功并带齐表单字段",
                code1 == 0 && uploadTarget == "/api/v1/app/upload" && uploadAuthorization == "Bearer tok-admin" && uploadBody != null
                && uploadBody.Contains("app-demo") && uploadBody.Contains("1.1.1") && uploadBody.Contains("patch") && uploadBody.Contains("1.1.0") && uploadBody.Contains("true")
                && uploadBody.Contains("补丁说明"));
            Check("发布输出报告了版本和接口", _toolOutput.Contains("1.1.1") && _toolOutput.Contains("/api/v1/app/upload"));

            // 模拟推送账号：/api/v1/app/upload 返回 403，自动改走 /api/v1/agent/releases
            string agentTarget = null, agentAuthorization = null;
            server.Handler = request =>
            {
                if (request.Target == "/api/v1/app/upload") return FakeUpdateServer.Response.Error(403, "forbidden", "admin only");
                if (request.Target == "/api/v1/agent/releases")
                {
                    agentTarget = request.Target;
                    agentAuthorization = request.Authorization;
                    return FakeUpdateServer.Response.Json("{\"id\":2}");
                }
                return FakeUpdateServer.Response.Error(404, "not_found", "unknown");
            };
            int code2 = RunTool("publish", patchZip, "--server", server.BaseUrl, "--app-id", "app-demo", "--token", "tok-agent");
            Check("推送账号 403 时自动回退到 /api/v1/agent/releases", code2 == 0 && agentTarget == "/api/v1/agent/releases" && agentAuthorization == "Bearer tok-agent");

            // 其它错误不换接口
            string rejectTarget = null;
            server.Handler = request => { rejectTarget = request.Target; return FakeUpdateServer.Response.Error(400, "bad", "nope"); };
            int code3 = RunTool("publish", patchZip, "--server", server.BaseUrl, "--app-id", "app-demo", "--token", "t");
            Check("服务器返回 400 时直接报失败，不换接口", code3 == 1 && rejectTarget == "/api/v1/app/upload" && _toolOutput.Contains("400"));

            // 密码从环境变量读；token 包在 data 里
            string loginBody = null;
            server.Handler = request =>
            {
                if (request.Target == "/api/v1/auth/login")
                {
                    loginBody = request.Body;
                    return FakeUpdateServer.Response.Json("{\"data\":{\"token\":\"tok-env\"}}");
                }
                return FakeUpdateServer.Response.Json("{\"id\":3}");
            };
            Environment.SetEnvironmentVariable("NETUPDATER_PASSWORD", "环境变量里的密码", EnvironmentVariableTarget.Process);
            try
            {
                int code4 = RunTool("publish", patchZip, "--server", server.BaseUrl, "--app-id", "app-demo", "--user", "agent", "--password-env", "NETUPDATER_PASSWORD");
                Check("密码从环境变量读，登录返回包在 data 里也能取到 token", code4 == 0 && loginBody != null && loginBody.Contains("\"username\":\"agent\"") && loginBody.Contains("环境变量里的密码"));
            }
            finally
            {
                Environment.SetEnvironmentVariable("NETUPDATER_PASSWORD", null, EnvironmentVariableTarget.Process);
            }

            Check("publish 缺 --server 时提示用法（退出码 2）", RunTool("publish", patchZip, "--app-id", "x") == 2);
            Check("publish 缺 --app-id 时提示用法", RunTool("publish", patchZip, "--server", server.BaseUrl) == 2);
            Check("publish 没有账号也没有 token 时提示用法", RunTool("publish", patchZip, "--server", server.BaseUrl, "--app-id", "x") == 2);
            Check("publish 没有密码时提示用法", RunTool("publish", patchZip, "--server", server.BaseUrl, "--app-id", "x", "--user", "u") == 2);
            Check("publish 找不到包文件时提示用法", RunTool("publish", Path.Combine(Path.GetTempPath(), "no-such-package.zip"), "--server", server.BaseUrl, "--app-id", "x", "--token", "t") == 2);

            server.Handler = request => request.Target == "/api/v1/auth/login"
                ? FakeUpdateServer.Response.Error(401, "bad_password", "wrong password")
                : FakeUpdateServer.Response.Error(404, "not_found", "unknown");
            int code5 = RunTool("publish", patchZip, "--server", server.BaseUrl, "--app-id", "app-demo", "--user", "admin", "--password", "wrong");
            Check("登录失败时报出服务器返回的错误", code5 == 1 && _toolOutput.Contains("wrong password"));
        }
    }
}
