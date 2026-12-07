using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace NetUpdater.Tests
{
    public static partial class SelfTest
    {
        private static bool Rejects(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        // ---------------- 8. 安装规则与任务 ----------------

        private static void TestRulesAndJobs(string root)
        {
            Console.WriteLine("== 8. 安装规则与任务 ==");
            string dir = Path.Combine(root, "rules");
            string work = Path.Combine(dir, "work");
            IDictionary<string, string> filesA = Pairs("MyApp.exe", "exe-2.0.0", "Data/must-not-install.txt", "nope", "plugins/Alpha/templates/Default.frx", "tpl-2.0.0");

            // ---- 任务没带规则时用包里的规则 ----
            string zipA = Path.Combine(dir, "a.zip");
            WriteZip(zipA, new UpdateManifestData { Format = 1, Kind = UpdateManifest.KindFull, Version = "2.0.0", Files = MakeEntries(filesA), Rules = SampleRules() }, filesA);
            string installA = Path.Combine(dir, "install-a");
            WriteTree(installA, Pairs("plugins/Alpha/templates/Default.frx", "user-edited", "Data/keep.txt", "keep-me"));
            ApplyResult a = UpdateApplyEngine.Apply(new ApplyOptions { InstallDirectory = installA, PackagePath = zipA, TargetVersion = "2.0.0", WorkDirectory = work }, null);
            Check("任务没带规则时用包里的规则：受保护路径不装、用户改过的文件保留、并给出提示",
                a.Success && Exists(installA, "MyApp.exe") && !Exists(installA, "Data/must-not-install.txt") && ReadText(installA, "Data/keep.txt") == "keep-me"
                && ReadText(installA, "plugins/Alpha/templates/Default.frx") == "user-edited" && a.Kept == 1 && a.Warnings.Count == 1 && a.Warnings[0].Contains("Data/must-not-install.txt"));

            // ---- 任务里带的规则优先于包里的规则 ----
            string zipB = Path.Combine(dir, "b.zip");
            WriteZip(zipB, new UpdateManifestData { Format = 1, Kind = UpdateManifest.KindFull, Version = "2.1.0", Files = MakeEntries(filesA), Rules = ApplyRules.CreateDefault() }, filesA);
            string installB = Path.Combine(dir, "install-b");
            Directory.CreateDirectory(installB);
            ApplyResult b = UpdateApplyEngine.Apply(new ApplyOptions
            {
                InstallDirectory = installB, PackagePath = zipB, TargetVersion = "2.1.0", WorkDirectory = work,
                Rules = new ApplyRules { ProtectedPaths = new[] { "Data" } }
            }, null);
            Check("任务里的规则优先：包里的规则不保护 Data，任务里保护 → 跳过", b.Success && !Exists(installB, "Data/must-not-install.txt") && Exists(installB, "MyApp.exe") && b.Warnings.Count == 1);
            string installB2 = Path.Combine(dir, "install-b2");
            Directory.CreateDirectory(installB2);
            ApplyResult b2 = UpdateApplyEngine.Apply(new ApplyOptions
            {
                InstallDirectory = installB2, PackagePath = zipA, TargetVersion = "2.0.0", WorkDirectory = work, Rules = ApplyRules.CreateDefault()
            }, null);
            Check("任务里的规则优先：包里的规则保护 Data，任务里给了空规则 → 照常安装", b2.Success && Exists(installB2, "Data/must-not-install.txt") && Exists(installB2, "plugins/Alpha/templates/Default.frx") && b2.Warnings.Count == 0);

            // ---- 默认规则不按扩展名清理 ----
            string installC = Path.Combine(dir, "install-c");
            WriteTree(installC, Pairs("MyApp.exe", "exe-1.0.0", "Extra.dll", "user-added", "Extra.pdb", "user-symbols"));
            string zipC = Path.Combine(dir, "c.zip");
            WriteZip(zipC, new UpdateManifestData { Format = 1, Kind = UpdateManifest.KindFull, Version = "1.1.0", Files = MakeEntries(Pairs("MyApp.exe", "exe-1.1.0")) }, Pairs("MyApp.exe", "exe-1.1.0"));
            ApplyResult c = UpdateApplyEngine.Apply(new ApplyOptions { InstallDirectory = installC, PackagePath = zipC, TargetVersion = "1.1.0", WorkDirectory = work }, null);
            Check("默认规则不按扩展名清理：用户自己放的 dll / pdb 保留", c.Success && Exists(installC, "Extra.dll") && Exists(installC, "Extra.pdb") && ReadText(installC, "MyApp.exe") == "exe-1.1.0" && c.Deleted == 0);
            ApplyResult c2 = UpdateApplyEngine.Apply(new ApplyOptions
            {
                InstallDirectory = installC, PackagePath = zipC, TargetVersion = "1.1.0", WorkDirectory = work,
                Rules = new ApplyRules { StaleExtensions = new[] { ".dll" } }
            }, null);
            Check("规则里给了扩展名才按扩展名清理", c2.Success && !Exists(installC, "Extra.dll") && Exists(installC, "Extra.pdb") && c2.Deleted == 1);
            ApplyResult c3 = UpdateApplyEngine.Apply(new ApplyOptions { InstallDirectory = installC, PackagePath = zipC, TargetVersion = "1.1.0", WorkDirectory = work }, null);
            Check("只清理上一版安装清单里有、新版没有的文件：更新器自己装的清单文件不会被误删", c3.Success && Exists(installC, "update-manifest.json"));

            // ---- 保护嵌套目录和单个文件 ----
            IDictionary<string, string> filesD = Pairs("plugins/Gamma/userdata/cache.bin", "cache", "plugins/Gamma/app.dll", "app", "settings.json", "{}", "settings.defaults.json", "{}");
            string zipD = Path.Combine(dir, "d.zip");
            WriteZip(zipD, new UpdateManifestData
            {
                Format = 1, Kind = UpdateManifest.KindFull, Version = "1.0.0", Files = MakeEntries(filesD),
                Rules = new ApplyRules { ProtectedPaths = new[] { "plugins/Gamma/userdata", "settings.json" } }
            }, filesD);
            string installD = Path.Combine(dir, "install-d");
            Directory.CreateDirectory(installD);
            ApplyResult d = UpdateApplyEngine.Apply(new ApplyOptions { InstallDirectory = installD, PackagePath = zipD, TargetVersion = "1.0.0", WorkDirectory = work }, null);
            Check("保护嵌套目录和单个文件：两者都不装，同目录的其它文件照常",
                d.Success && !Exists(installD, "plugins/Gamma/userdata/cache.bin") && !Exists(installD, "settings.json")
                && Exists(installD, "plugins/Gamma/app.dll") && Exists(installD, "settings.defaults.json") && d.Warnings.Count == 2, d.Error);

            // ---- 试运行 ----
            string installE = Path.Combine(dir, "install-e");
            WriteTree(installE, Pairs("MyApp.exe", "exe-1.0.0", "Old.dll", "old", "Notes.txt", "keep"));
            string zipE = Path.Combine(dir, "e.zip");
            WriteZip(zipE, new UpdateManifestData
            {
                Format = 1, Kind = UpdateManifest.KindPatch, Version = "1.1.0", From = new[] { "1.0.0" },
                Files = MakeEntries(Pairs("MyApp.exe", "exe-1.1.0")), Delete = new[] { "Old.dll" }
            }, Pairs("MyApp.exe", "exe-1.1.0"));
            int backupsBefore = Directory.GetDirectories(work, "backup-*").Length;
            ApplyResult e = UpdateApplyEngine.Apply(new ApplyOptions
            {
                InstallDirectory = installE, PackagePath = zipE, CurrentVersion = "1.0.0", TargetVersion = "1.1.0", WorkDirectory = work, DryRun = true
            }, null);
            Check("试运行：列出将写入（程序 + 清单）/ 将删除的文件，安装目录没有变化，也不留备份",
                e.Success && e.DryRun && e.PlanWrites.Length == 2 && e.PlanWrites[0] == "MyApp.exe" && e.PlanWrites[1] == "update-manifest.json"
                && e.PlanDeletes.Length == 1 && e.PlanDeletes[0] == "Old.dll"
                && ReadText(installE, "MyApp.exe") == "exe-1.0.0" && Exists(installE, "Old.dll") && e.BackupDirectory == null
                && Directory.GetDirectories(work, "backup-*").Length == backupsBefore && !Directory.Exists(Path.Combine(work, "staging")),
                e.Error + " / 写入 " + string.Join(",", e.PlanWrites ?? new string[0]) + " / 删除 " + string.Join(",", e.PlanDeletes ?? new string[0]));

            // ---- 备份保留份数 ----
            string installF = Path.Combine(dir, "install-f");
            Directory.CreateDirectory(installF);
            string workF = Path.Combine(dir, "work-f");
            bool allOk = true;
            for (int i = 1; i <= 5; i++)
            {
                string zip = Path.Combine(dir, "f-" + i + ".zip");
                WriteZip(zip, new UpdateManifestData
                {
                    Format = 1, Kind = UpdateManifest.KindPatch, Version = "1.0." + i, From = new[] { "1.0." + (i - 1) }, Files = MakeEntries(Pairs("MyApp.exe", "exe-1.0." + i))
                }, Pairs("MyApp.exe", "exe-1.0." + i));
                ApplyResult r = UpdateApplyEngine.Apply(new ApplyOptions
                {
                    InstallDirectory = installF, PackagePath = zip, CurrentVersion = "1.0." + (i - 1), TargetVersion = "1.0." + i, WorkDirectory = workF,
                    Rules = new ApplyRules { KeepBackups = 2 }
                }, null);
                allOk &= r.Success;
            }
            Check("keepBackups = 2：连打 5 个补丁后只保留最近 2 份备份", allOk && ReadText(installF, "MyApp.exe") == "exe-1.0.5" && Directory.GetDirectories(workF, "backup-*").Length == 2);
            string workF0 = Path.Combine(dir, "work-f0");
            string installF0 = Path.Combine(dir, "install-f0");
            Directory.CreateDirectory(installF0);
            bool keepAllOk = true;
            for (int i = 1; i <= 4; i++)
            {
                ApplyResult r = UpdateApplyEngine.Apply(new ApplyOptions
                {
                    InstallDirectory = installF0, PackagePath = Path.Combine(dir, "f-" + i + ".zip"), CurrentVersion = "1.0." + (i - 1), TargetVersion = "1.0." + i,
                    WorkDirectory = workF0, Rules = new ApplyRules { KeepBackups = 0 }
                }, null);
                keepAllOk &= r.Success;
            }
            Check("keepBackups = 0：不清理备份", keepAllOk && Directory.GetDirectories(workF0, "backup-*").Length == 4);

            // ---- 危险的 zip ----
            string installG = Path.Combine(dir, "install-g");
            Directory.CreateDirectory(installG);
            string evilZip = Path.Combine(dir, "evil.zip");
            WriteRawZip(evilZip, "../evil.txt", "ok.txt");
            ApplyResult g = UpdateApplyEngine.Apply(new ApplyOptions { InstallDirectory = installG, PackagePath = evilZip, WorkDirectory = Path.Combine(dir, "work-g") }, null);
            Check("zip 里有 .. 路径时拒绝安装，也没有写出安装目录",
                !g.Success && g.Error.Contains("非法路径") && !Exists(installG, "ok.txt")
                && !File.Exists(Path.Combine(dir, "evil.txt")) && !File.Exists(Path.Combine(dir, "work-g", "evil.txt")));
            Check("zip 里的绝对路径、设备名、备用数据流都被拒绝",
                Rejects(() => UpdatePackage.NormalizeEntryName("/abs.txt")) && Rejects(() => UpdatePackage.NormalizeEntryName("a/CON.txt"))
                && Rejects(() => UpdatePackage.NormalizeEntryName("a/LPT9.dat")) && Rejects(() => UpdatePackage.NormalizeEntryName("a/b.txt:stream"))
                && Rejects(() => UpdatePackage.NormalizeEntryName("a\\..\\b")) && Rejects(() => UpdatePackage.NormalizeEntryName("a/b.")));
            string manifestZip = Path.Combine(dir, "manifest-evil.zip");
            WriteZip(manifestZip, new UpdateManifestData
            {
                Format = 1, Kind = UpdateManifest.KindFull, Version = "9.9.9",
                Files = new[] { new UpdateManifestFile { Path = "../x.txt", Size = 1, Sha256 = UpdatePackage.HashBytes(Encoding.UTF8.GetBytes("x")) } }
            }, Pairs("x.txt", "x"));
            ApplyResult manifestEvil = UpdateApplyEngine.Apply(new ApplyOptions { InstallDirectory = installG, PackagePath = manifestZip, WorkDirectory = Path.Combine(dir, "work-g") }, null);
            Check("清单里写 .. 路径时同样拒绝", !manifestEvil.Success && !Exists(installG, "x.txt"));

            // ---- JSON 往返 ----
            UpdateJob minimal = Json.FromJson<UpdateJob>("{\"install\":\"C:/应用 程序\",\"package\":\"C:/包.zip\",\"work\":\"C:/工作目录\"}");
            ApplyOptions minimalOptions = minimal.ToApplyOptions();
            Check("任务 JSON：只写三个路径也能解析，中文和空格原样保留，其余取默认值",
                minimal.Format == 1 && minimal.InstallDirectory == "C:/应用 程序" && minimal.PackagePath == "C:/包.zip" && minimal.WorkDirectory == "C:/工作目录"
                && minimal.Rules == null && !minimal.DryRun && minimal.WaitProcessId == 0 && minimal.RestartFileName == null
                && minimalOptions.Rules == null && minimalOptions.InstallDirectory == "C:/应用 程序");
            Check("规则 JSON：没写 keepBackups 时默认 3", Json.FromJson<ApplyRules>("{}").KeepBackups == 3 && Json.FromJson<ApplyRules>("{\"keepBackups\":0}").KeepBackups == 0);
            ApplyRules sample = SampleRules();
            ApplyRules parsed = Json.FromJson<ApplyRules>(Json.ToJson(sample));
            Check("规则 JSON：往返后一致", parsed.KeepBackups == 3 && parsed.ProtectedPaths.SequenceEqual(sample.ProtectedPaths)
                && parsed.KeepIfModifiedPatterns.SequenceEqual(sample.KeepIfModifiedPatterns) && parsed.StaleExtensions.SequenceEqual(sample.StaleExtensions));
            ApplyRules clone = sample.Clone();
            clone.ProtectedPaths[0] = "Changed";
            Check("新规则的扩展名默认为空、备份默认 3 份；Clone 之后互不影响",
                ApplyRules.CreateDefault().StaleExtensions == null && ApplyRules.CreateDefault().KeepBackups == 3
                && sample.ProtectedPaths[0] == "Data" && clone.ProtectedPaths[0] == "Changed");
            Check("带 BOM 的 JSON 也能读", Json.FromJson<ApplyRules>("\uFEFF{\"keepBackups\":5}").KeepBackups == 5);
            string pretty = Json.Prettify(Json.ToJson(new ReleaseManifest
            {
                Latest = "1.0.0",
                Releases = new List<ReleaseEntry> { new ReleaseEntry { Version = "1.0.0", Url = "a,b\"c.zip", Notes = "含,逗号 {花括号} \"引号\" 和换行\n第二行" } }
            }));
            ReleaseManifest round = Json.FromJson<ReleaseManifest>(pretty);
            Check("排版后的 JSON 仍能解析（字符串里的逗号、括号、引号不受影响）",
                round.Latest == "1.0.0" && round.Releases[0].Url == "a,b\"c.zip" && round.Releases[0].Notes == "含,逗号 {花括号} \"引号\" 和换行\n第二行" && pretty.Contains("\n  \"latest\""));
            Check("规则 JSON 的类型写错时报错，不是悄悄忽略", Rejects(() => Json.FromJson<ApplyRules>("{\"protect\":\"Data\"}")) && Rejects(() => Json.FromJson<UpdateJob>("not json")));

            // ---- 规则函数 ----
            ApplyRules protect = new ApplyRules { ProtectedPaths = new[] { "Data", "plugins/gamma/UserData", "", "  ", "\\log\\", "settings.json" } };
            Check("保护路径：顶层目录、嵌套目录、单个文件，不区分大小写，反斜杠写法也认",
                UpdateApplyEngine.IsProtected("Data/app.db", protect) && UpdateApplyEngine.IsProtected("data/x/y", protect) && UpdateApplyEngine.IsProtected("DATA", protect)
                && UpdateApplyEngine.IsProtected("plugins/Gamma/userdata/cache.bin", protect) && UpdateApplyEngine.IsProtected("log/a.log", protect) && UpdateApplyEngine.IsProtected("settings.json", protect)
                && !UpdateApplyEngine.IsProtected("Database/x.db", protect) && !UpdateApplyEngine.IsProtected("plugins/Gamma/app.dll", protect)
                && !UpdateApplyEngine.IsProtected("x.log", protect) && !UpdateApplyEngine.IsProtected("sub/settings.json", protect));
            Check("保护路径：空条目不等于保护全部", !UpdateApplyEngine.IsProtected("MyApp.exe", new ApplyRules { ProtectedPaths = new[] { "", "/" } }));
            ApplyRules keep = new ApplyRules { KeepIfModifiedPatterns = new[] { "plugins/*/templates/**" } };
            Check("可改文件的通配符：* 只管一级，** 跨目录",
                UpdateApplyEngine.IsKept("plugins/Alpha/templates/Default.frx", keep) && UpdateApplyEngine.IsKept("plugins/Alpha/templates/sub/deep/x.frx", keep)
                && !UpdateApplyEngine.IsKept("plugins/Alpha/other/x.frx", keep) && !UpdateApplyEngine.IsKept("plugins/Alpha/templates.frx", keep)
                && !UpdateApplyEngine.IsKept("x/plugins/Alpha/templates/x.frx", keep));
            ApplyRules single = new ApplyRules { KeepIfModifiedPatterns = new[] { "plugins/*/templates/*" } };
            Check("可改文件的通配符：不带 ** 时不匹配下级目录", UpdateApplyEngine.IsKept("plugins/Alpha/templates/Default.frx", single) && !UpdateApplyEngine.IsKept("plugins/Alpha/templates/sub/x.frx", single));
            Check("可改文件的通配符：反斜杠和 ? 的写法",
                UpdateApplyEngine.IsKept("plugins/Alpha/templates/Default.frx", new ApplyRules { KeepIfModifiedPatterns = new[] { "plugins\\*\\templates\\*" } })
                && UpdateApplyEngine.IsKept("plugins/Alpha/templates/Default.frx", new ApplyRules { KeepIfModifiedPatterns = new[] { "plugins/?lpha/templates/???????.frx" } }));
            Check("没有规则时什么都不保护", !UpdateApplyEngine.IsProtected("Data/x", null) && !UpdateApplyEngine.IsKept("a/b", new ApplyRules()));

            // ---- 客户端的辅助方法 ----
            using (UpdateManager manager = new UpdateManager(new UpdateOptions { AppName = "示例 App", CurrentVersion = "1.0.0", InstallDirectory = dir }))
            {
                UpdateJob job = manager.CreateJob("pkg.zip", new UpdateInfo { TargetVersion = "1.2.0", Hash = "abc" });
                Check("生成任务：默认等当前进程退出、重启主程序并带 --updated",
                    job.InstallDirectory == UpdateApplyEngine.NormalizeDirectory(dir) && job.PackagePath == Path.GetFullPath("pkg.zip")
                    && job.WorkDirectory == manager.WorkDirectory && job.WaitProcessId == Process.GetCurrentProcess().Id
                    && job.RestartFileName == Path.GetFileName(Process.GetCurrentProcess().MainModule.FileName)
                    && job.RestartArguments == "--updated {version}" && job.ExpectedSha256 == "abc" && job.CurrentVersion == "1.0.0" && job.TargetVersion == "1.2.0" && job.Rules == null);
                Check("工作目录默认在 LocalAppData 下按程序名分开",
                    manager.WorkDirectory == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "示例 App", "Update"), manager.WorkDirectory);
                Check("目录可写时不需要管理员权限", !manager.NeedsElevation);
                Check("目录可写性探测", UpdateApplyEngine.HasWriteAccess(dir) && !UpdateApplyEngine.HasWriteAccess(Path.Combine(dir, "no-such-dir")));
            }
            using (UpdateManager custom = new UpdateManager(new UpdateOptions { CurrentVersion = "1.0.0", InstallDirectory = dir, RestartAfterUpdate = false, Rules = sample, WorkDirectory = Path.Combine(dir, "w") }))
            {
                UpdateJob job = custom.CreateJob("p.zip", new UpdateInfo { TargetVersion = "1.1.0" });
                Check("生成任务：可以不重启；规则原样带进任务", job.RestartFileName == null && ReferenceEquals(job.Rules, sample) && custom.WorkDirectory == Path.Combine(dir, "w"));
            }
            Check("格式化大小", UpdateManager.FormatSize(512) == "512 B" && UpdateManager.FormatSize(2048) == "2 KB" && UpdateManager.FormatSize(3 * 1024 * 1024) == "3.0 MB");
            Check("文件名里的非法字符换掉", UpdateManager.MakeSafeFileName("a/b:c*.zip", "x") == "a_b_c_.zip" && UpdateManager.MakeSafeFileName("", "x") == "x" && UpdateManager.MakeSafeFileName("  ", "x") == "x");
            string localPackage = Path.Combine(dir, "pkgs", "a b.zip");
            Directory.CreateDirectory(Path.GetDirectoryName(localPackage));
            File.Copy(zipC, localPackage, true);
            Uri webUri = UpdateManager.ResolveDownloadUri("https://example.com/a%20b.zip");
            Uri localUri = UpdateManager.ResolveDownloadUri(localPackage);
            Check("下载地址：http(s) 地址原样用；本地路径转成文件地址",
                !webUri.IsFile && webUri.AbsoluteUri == "https://example.com/a%20b.zip" && localUri.IsFile && localUri.LocalPath == localPackage,
                webUri.AbsoluteUri + " / " + localUri.LocalPath + " / 期望 " + localPackage);
            Check("下载地址：相对路径、空地址、不存在的文件都报错",
                Rejects(() => UpdateManager.ResolveDownloadUri("pkgs/a.zip")) && Rejects(() => UpdateManager.ResolveDownloadUri(""))
                && Rejects(() => UpdateManager.ResolveDownloadUri(@"C:\no\such\file.zip")) && Rejects(() => UpdateManager.ResolveDownloadUri("http://exa mple.com/a.zip")));
            Check("条目名规范化：反斜杠换成 /，目录条目保留结尾 /", UpdatePackage.NormalizeEntryName("a\\b/c.txt") == "a/b/c.txt" && UpdatePackage.NormalizeEntryName(" x/y/ ") == "x/y/");

            // ---- 打包时读版本号 ----
            string versioned = Path.Combine(dir, "versioned");
            Directory.CreateDirectory(versioned);
            File.Copy(typeof(SelfTest).Assembly.Location, Path.Combine(versioned, "NetUpdater.Tests.exe"), true);
            if (_updaterExe != null) File.Copy(_updaterExe, Path.Combine(versioned, "NetUpdater.exe"), true);
            Check("读版本号：取目录里唯一的 exe（NetUpdater.exe 不算）", UpdatePackager.ReadVersion(versioned) == "1.0.0");
            string twoExe = Path.Combine(dir, "two-exe");
            Directory.CreateDirectory(twoExe);
            File.Copy(typeof(SelfTest).Assembly.Location, Path.Combine(twoExe, "One.exe"), true);
            File.Copy(typeof(SelfTest).Assembly.Location, Path.Combine(twoExe, "Two.exe"), true);
            Check("读版本号：多个 exe 时要求指定，指定后能读", Rejects(() => UpdatePackager.ReadVersion(twoExe)) && UpdatePackager.ReadVersion(twoExe, "Two.exe") == "1.0.0");
            Check("读版本号：没有 exe 或 exe 没有版本信息时报错", Rejects(() => UpdatePackager.ReadVersion(Path.Combine(dir, "no-exe"))) && Rejects(() => UpdatePackager.ReadVersion(installA)));

            // ---- zip 往返 ----
            string roundZip = Path.Combine(dir, "round.zip");
            string roundSrc = Path.Combine(dir, "round-src");
            WriteTree(roundSrc, Pairs("程序 目录/主程序.exe", "x", "Lib/中文 库.dll", "yy"));
            UpdatePackage.Create(roundZip, new[]
            {
                PackageEntry.FromFile("程序 目录/主程序.exe", Path.Combine(roundSrc, "程序 目录", "主程序.exe")),
                PackageEntry.FromFile("Lib/中文 库.dll", Path.Combine(roundSrc, "Lib", "中文 库.dll")),
                PackageEntry.FromBytes("说明.txt", Encoding.UTF8.GetBytes("说明"))
            });
            string roundDest = Path.Combine(dir, "round-dest");
            int extracted = UpdatePackage.Extract(roundZip, roundDest);
            Check("zip 往返：中文和带空格的路径", extracted == 3 && Exists(roundDest, "程序 目录/主程序.exe") && Exists(roundDest, "Lib/中文 库.dll") && ReadText(roundDest, "说明.txt") == "说明");
        }
    }
}
