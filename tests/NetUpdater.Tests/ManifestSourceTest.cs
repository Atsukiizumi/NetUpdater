using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace NetUpdater.Tests
{
    public static partial class SelfTest
    {
        // ---------------- 7. 静态清单更新源 ----------------

        private static void TestManifestSource(FakeUpdateServer server, string root)
        {
            Console.WriteLine("== 7. 静态清单更新源 ==");
            string dir = Path.Combine(root, "manifest");
            string v110 = Path.Combine(dir, "src-1.1.0"), v120 = Path.Combine(dir, "src-1.2.0"), v121 = Path.Combine(dir, "src-1.2.1");
            WriteTree(v110, Pairs("MyApp.exe", "exe-1.1.0", "Core.dll", "core-1.1.0"));
            WriteTree(v120, Pairs("MyApp.exe", "exe-1.2.0", "Core.dll", "core-1.2.0", "Lib/Extra.dll", "extra-1.2.0"));
            WriteTree(v121, Pairs("MyApp.exe", "exe-1.2.1", "Core.dll", "core-1.2.0", "Lib/Extra.dll", "extra-1.2.0"));
            string packages = Path.Combine(dir, "packages");
            Directory.CreateDirectory(packages);
            string full110 = Path.Combine(packages, "MyApp-1.1.0.zip");
            string full120 = Path.Combine(packages, "MyApp-1.2.0.zip");
            string full121 = Path.Combine(packages, "MyApp-1.2.1.zip");
            string patch120 = Path.Combine(packages, "MyApp-1.2.0-from-1.1.0.zip");
            Check("pack 1.1.0 / 1.2.0 / 1.2.1 完整包", RunTool("pack", v110, full110, "--version", "1.1.0") == 0
                && RunTool("pack", v120, full120, "--version", "1.2.0") == 0 && RunTool("pack", v121, full121, "--version", "1.2.1") == 0);
            Check("pack 1.2.0 补丁包", RunTool("pack", v120, patch120, "--base", v110, "--version", "1.2.0", "--from-version", "1.1.0") == 0);

            string manifestPath = Path.Combine(dir, "releases.json");
            Check("manifest add 1.1.0", RunTool("manifest", "add", manifestPath, "--package", full110, "--url", "packages/MyApp-1.1.0.zip", "--notes", "第一版") == 0);
            Check("manifest add 1.2.0 完整包", RunTool("manifest", "add", manifestPath, "--package", full120, "--url", "packages/MyApp-1.2.0.zip", "--notes", "新功能 A") == 0);
            Check("manifest add 1.2.0 补丁包", RunTool("manifest", "add", manifestPath, "--package", patch120, "--url", "packages/MyApp-1.2.0-from-1.1.0.zip") == 0);

            ReleaseManifest manifest = Json.FromJson<ReleaseManifest>(File.ReadAllText(manifestPath));
            ReleaseEntry full120Entry = manifest.Releases.SingleOrDefault(r => r.Kind == UpdateManifest.KindFull && r.Version == "1.2.0");
            ReleaseEntry patchEntry = manifest.Releases.SingleOrDefault(r => r.Kind == UpdateManifest.KindPatch);
            Check("清单：3 条记录、latest = 1.2.0", manifest.Latest == "1.2.0" && manifest.Releases.Count == 3 && manifest.Format == 1);
            Check("清单：哈希、大小、类型、起始版本从包里读出来",
                full120Entry != null && full120Entry.Sha256 == UpdatePackage.Sha256File(full120) && full120Entry.Size == new FileInfo(full120).Length
                && patchEntry != null && patchEntry.From.Length == 1 && patchEntry.From[0] == "1.1.0");
            Check("清单：中文说明原样保存", manifest.Releases.Any(r => r.Notes == "第一版") && manifest.Releases.Any(r => r.Notes == "新功能 A"));
            string manifestText = File.ReadAllText(manifestPath);
            Check("清单文件是带缩进的多行文本，便于手工查看", manifestText.Contains("\n") && manifestText.Contains("  \"version\""));
            Check("manifest show 能读回来", RunTool("manifest", "show", manifestPath) == 0 && _toolOutput.Contains("最新版本 1.2.0") && _toolOutput.Contains("packages/MyApp-1.2.0.zip"));

            // 重复登记同一条：替换而不是追加
            Check("重复登记同一个包会替换原来的记录", RunTool("manifest", "add", manifestPath, "--package", full120, "--url", "packages/MyApp-1.2.0.zip", "--notes", "新功能 A，修复 B") == 0
                && Json.FromJson<ReleaseManifest>(File.ReadAllText(manifestPath)).Releases.Count == 3);

            // HTTP：清单和包放在同一个目录结构下，随便一个静态文件服务器就能用
            server.Handler = request => request.Target.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? ServeFile(request, dir, "/releases/", "application/json; charset=utf-8")
                : ServeFile(request, dir, "/releases/", "application/octet-stream");
            string webManifest = server.BaseUrl + "/releases/releases.json";
            using (UpdateManager manager = Manager(dir, "1.1.0", new ManifestUpdateSource { Location = webManifest }))
            {
                UpdateCheckResult r = manager.CheckAsync().GetAwaiter().GetResult();
                Check("HTTP 清单：当前 1.1.0 → 补丁包，地址相对清单解析，哈希和大小正确",
                    r.Succeeded && r.Info.IsAvailable && r.Info.IsPatch && r.Info.Reason == "patch_matched" && r.Info.TargetVersion == "1.2.0"
                    && r.Info.DownloadUrl == server.BaseUrl + "/releases/packages/MyApp-1.2.0-from-1.1.0.zip"
                    && r.Info.Hash == UpdatePackage.Sha256File(patch120) && r.Info.Filename == "MyApp-1.2.0-from-1.1.0.zip"
                    && r.Info.Size == new FileInfo(patch120).Length && !r.Info.ForceUpdate);
                Check("HTTP 清单：说明只列比当前版本新的版本", r.Info.Notes.Count == 1 && r.Info.Notes[0].Version == "1.2.0" && r.Info.Notes[0].Notes.Contains("新功能 A"));
                string zip = manager.DownloadAsync(r.Info, null, CancellationToken.None).GetAwaiter().GetResult();
                Check("HTTP 清单：下载补丁包并通过校验", File.Exists(zip) && UpdatePackage.Sha256File(zip) == r.Info.Hash && manager.IsUsablePatch(zip));
            }
            using (UpdateManager old = Manager(dir, "1.0.5", new ManifestUpdateSource { Location = webManifest }, "work-old"))
            {
                UpdateCheckResult f = old.CheckAsync().GetAwaiter().GetResult();
                Check("HTTP 清单：没有适用的补丁 → 完整包，说明按版本从旧到新",
                    f.Succeeded && f.Info.IsAvailable && !f.Info.IsPatch && f.Info.Reason == "no_patch" && f.Info.PackageKindText == "完整包"
                    && f.Info.DownloadUrl == server.BaseUrl + "/releases/packages/MyApp-1.2.0.zip" && f.Info.VersionsBehind == 2
                    && f.Info.Notes.Count == 2 && f.Info.Notes[0].Version == "1.1.0" && f.Info.Notes[1].Version == "1.2.0");
            }
            using (UpdateManager current = Manager(dir, "1.2.0", new ManifestUpdateSource { Location = webManifest }, "work-current"))
            {
                UpdateCheckResult c = current.CheckAsync().GetAwaiter().GetResult();
                Check("HTTP 清单：已是最新版", c.Succeeded && !c.Info.IsAvailable && c.Info.Decision == "up_to_date" && c.Info.Reason == "current");
            }
            using (UpdateManager newer = Manager(dir, "1.10.0", new ManifestUpdateSource { Location = webManifest }, "work-newer"))
            {
                UpdateCheckResult c = newer.CheckAsync().GetAwaiter().GetResult();
                Check("HTTP 清单：当前版本更新（版本号按数值比，1.10.0 > 1.2.0）", c.Succeeded && !c.Info.IsAvailable && c.Info.Reason == "ahead");
            }

            // 强制更新：登记 1.2.1 完整包并标 --force；再登记一个旧版本但不改 latest
            Check("manifest add --force", RunTool("manifest", "add", manifestPath, "--package", full121, "--url", "packages/MyApp-1.2.1.zip", "--force") == 0);
            using (UpdateManager forced = Manager(dir, "1.2.0", new ManifestUpdateSource { Location = webManifest }, "work-forced"))
            {
                UpdateCheckResult c = forced.CheckAsync().GetAwaiter().GetResult();
                Check("HTTP 清单：标记为必须更新的版本带 ForceUpdate", c.Succeeded && c.Info.IsAvailable && c.Info.ForceUpdate && c.Info.TargetVersion == "1.2.1");
            }
            Check("manifest add --no-latest 不改动 latest", RunTool("manifest", "add", manifestPath, "--package", full110, "--url", "packages/MyApp-1.1.0.zip", "--notes", "第一版", "--no-latest") == 0
                && Json.FromJson<ReleaseManifest>(File.ReadAllText(manifestPath)).Latest == "1.2.1");

            // 本地 / 共享目录上的清单：url 相对清单所在目录，大小从文件读
            string sub = Path.Combine(dir, "sub");
            Directory.CreateDirectory(sub);
            File.Copy(patch120, Path.Combine(sub, "patch.zip"));
            string localManifest = Path.Combine(dir, "releases-local.json");
            Json.WriteFile(localManifest, new ReleaseManifest
            {
                Latest = "1.2.0",
                Releases = new List<ReleaseEntry>
                {
                    new ReleaseEntry { Version = "1.2.0", Url = "packages/MyApp-1.2.0.zip", Sha256 = UpdatePackage.Sha256File(full120) },
                    new ReleaseEntry
                    {
                        Version = "1.2.0", Kind = UpdateManifest.KindPatch, From = new[] { "1.1.0" }, Url = "sub\\patch.zip",
                        Sha256 = UpdatePackage.Sha256File(patch120), Force = true, Notes = "必须更新的一版"
                    }
                }
            });
            using (UpdateManager local = Manager(dir, "1.1.0", new ManifestUpdateSource { Location = localManifest }, "work-local"))
            {
                UpdateCheckResult r = local.CheckAsync().GetAwaiter().GetResult();
                Check("本地清单：相对地址按清单所在目录解析，没写 size 时从文件读出",
                    r.Succeeded && r.Info.IsPatch && r.Info.DownloadUrl == Path.Combine(dir, "sub", "patch.zip")
                    && r.Info.Size == new FileInfo(patch120).Length && r.Info.ForceUpdate);
                string zip = local.DownloadAsync(r.Info, null, CancellationToken.None).GetAwaiter().GetResult();
                Check("本地清单：从本地路径复制更新包并校验", File.Exists(zip) && UpdatePackage.Sha256File(zip) == UpdatePackage.Sha256File(patch120));
            }
            using (UpdateManager localOld = Manager(dir, "1.0.0", new ManifestUpdateSource { Location = localManifest }, "work-local-old"))
            {
                UpdateCheckResult r = localOld.CheckAsync().GetAwaiter().GetResult();
                Check("本地清单：没有适用的补丁 → 完整包的本地路径",
                    r.Succeeded && r.Info.IsAvailable && !r.Info.IsPatch && r.Info.DownloadUrl == Path.Combine(dir, "packages", "MyApp-1.2.0.zip"));
            }

            // 各种有问题的清单
            Func<string, string, UpdateCheckResult> check = (json, current) =>
            {
                string path = Path.Combine(dir, "probe.json");
                File.WriteAllText(path, json, new UTF8Encoding(false));
                using (UpdateManager probe = Manager(dir, current, new ManifestUpdateSource { Location = path }, "work-probe"))
                {
                    return probe.CheckAsync().GetAwaiter().GetResult();
                }
            };
            UpdateCheckResult e1 = check("{ this is not json", "1.0.0");
            Check("清单不是 JSON 时报“更新清单有问题”", !e1.Succeeded && e1.Error.StartsWith("更新清单有问题", StringComparison.Ordinal));
            UpdateCheckResult e2 = check("{\"latest\":\"2.0.0\",\"releases\":[{\"version\":\"1.0.0\",\"url\":\"a.zip\"}]}", "1.0.0");
            Check("latest 在 releases 里找不到时报错", !e2.Succeeded && e2.Error.Contains("2.0.0"));
            UpdateCheckResult e3 = check("{\"latest\":\"2.0.0\",\"releases\":[{\"version\":\"2.0.0\",\"kind\":\"patch\",\"from\":[\"1.9.0\"],\"url\":\"a.zip\"}]}", "1.1.0");
            Check("最新版只有不适用的补丁包时报错并提示补完整包", !e3.Succeeded && e3.Error.Contains("完整包"));
            UpdateCheckResult e4 = check("{\"latest\":\"2.0.0\",\"releases\":[{\"version\":\"2.0.0\",\"url\":\"a.zip\"}]}", "1.1.0");
            Check("省略 kind 视为完整包", e4.Succeeded && e4.Info.IsAvailable && !e4.Info.IsPatch);
            UpdateCheckResult e5 = check("{\"releases\":[{\"version\":\"1.5.0\",\"url\":\"a.zip\"},{\"version\":\"1.10.0\",\"url\":\"b.zip\"}]}", "1.2.0");
            Check("没有 latest 时取最大的版本（按数值比，1.10.0 > 1.5.0）", e5.Succeeded && e5.Info.TargetVersion == "1.10.0" && e5.Info.DownloadUrl.EndsWith("b.zip", StringComparison.OrdinalIgnoreCase));
            UpdateCheckResult e6 = check("{\"latest\":\"1.2.0\",\"notes\":\"整体说明\",\"releases\":[{\"version\":\"1.2.0\",\"url\":\"a.zip\"}]}", "1.0.0");
            Check("版本没写说明时退回清单的总说明", e6.Succeeded && e6.Info.Notes.Count == 1 && e6.Info.Notes[0].Notes == "整体说明");
            UpdateCheckResult e7 = check("\uFEFF{\"releases\":[{\"version\":\"1.2.0\",\"url\":\"a.zip\"}]}", "1.0.0");
            Check("记事本保存的带 BOM 的清单也能读", e7.Succeeded && e7.Info.IsAvailable && e7.Info.TargetVersion == "1.2.0");
            UpdateCheckResult e8 = check("{\"latest\":\"2.0.0\",\"releases\":[{\"version\":\"2.0.0\",\"kind\":\"diff\",\"url\":\"a.zip\"}]}", "1.0.0");
            Check("不认识的包类型时报错", !e8.Succeeded && e8.Error.Contains("diff"));
            UpdateCheckResult e9 = check("{\"latest\":\"1.0.0\",\"releases\":[{\"version\":\"1.0.0\",\"url\":\"a.zip\"}]}", "1.0.0");
            Check("当前版本等于 latest 时没有更新", e9.Succeeded && !e9.Info.IsAvailable && e9.Info.ReasonText == "已是最新版本");
            UpdateCheckResult e10 = check("{\"latest\":\"1.2.0\",\"releases\":[{\"version\":\"1.2.0\",\"url\":\"a.zip\"}]}", "");
            Check("当前版本为空时视为有更新", e10.Succeeded && e10.Info.IsAvailable && e10.Info.TargetVersion == "1.2.0");
            UpdateCheckResult e11 = check("{}", "1.0.0");
            Check("空清单时报“没有任何版本”", !e11.Succeeded && e11.Error.Contains("没有任何版本"));

            using (UpdateManager missing = Manager(dir, "1.0.0", new ManifestUpdateSource { Location = Path.Combine(dir, "no-such-manifest.json") }, "work-missing"))
            {
                UpdateCheckResult r = missing.CheckAsync().GetAwaiter().GetResult();
                Check("清单文件不存在时报明确错误", !r.Succeeded && r.Error.Contains("找不到更新清单"));
            }
            using (UpdateManager blank = Manager(dir, "1.0.0", new ManifestUpdateSource(), "work-blank"))
            {
                UpdateCheckResult r = blank.CheckAsync().GetAwaiter().GetResult();
                Check("没有配置清单地址时报明确错误", !r.Succeeded && r.Error.Contains("更新清单地址"));
            }
            server.Handler = request => FakeUpdateServer.Response.Error(500, "boom", "server sad");
            using (UpdateManager broken = Manager(dir, "1.0.0", new ManifestUpdateSource { Location = webManifest }, "work-broken"))
            {
                UpdateCheckResult r = broken.CheckAsync().GetAwaiter().GetResult();
                Check("清单地址返回 500 时报出状态码", !r.Succeeded && r.Error.Contains("500"));
            }
            server.Handler = request =>
            {
                Thread.Sleep(1500);
                return FakeUpdateServer.Response.Error(500, "slow", "slow");
            };
            using (UpdateManager slowManager = new UpdateManager(new UpdateOptions { AppId = "app-demo", CurrentVersion = "1.0.0", InstallDirectory = dir, WorkDirectory = Path.Combine(dir, "work-slow"), Source = new ManifestUpdateSource { Location = webManifest }, CheckTimeout = TimeSpan.FromMilliseconds(400) }))
            {
                UpdateCheckResult r = slowManager.CheckAsync().GetAwaiter().GetResult();
                Check("读清单超时报“读取更新清单超时”", !r.Succeeded && r.Error == "读取更新清单超时");
            }
            Check("manifest add 找不到包文件时提示用法", RunTool("manifest", "add", manifestPath, "--package", Path.Combine(dir, "no-such.zip")) == 2);
            Check("manifest 子命令不认识时提示用法", RunTool("manifest", "bogus", manifestPath) == 2);
            Check("manifest add 不给包时提示用法", RunTool("manifest", "add", manifestPath) == 2);
        }
    }
}
