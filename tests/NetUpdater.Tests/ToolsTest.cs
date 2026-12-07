using System;
using System.IO;
using System.Text;

namespace NetUpdater.Tests
{
    public static partial class SelfTest
    {
        // ---------------- 9. 命令行工具：pack / verify / apply ----------------

        private static void TestTools(string root)
        {
            Console.WriteLine("== 9. 命令行工具：pack / verify / apply ==");
            string dir = Path.Combine(root, "tools");
            string src = Path.Combine(dir, "src");
            WriteTree(src, Pairs("MyApp.exe", "exe-1.0.0", "Core.dll", "core", "plugins/Alpha/templates/默认 模板.frx", "tpl", "Core.pdb", "symbols", "log/app.log", "log line"));
            string zip = Path.Combine(dir, "pkg.zip");
            Check("pack：读不到版本号时失败并提示用 --version 指定", RunTool("pack", src, zip) == 1 && _toolOutput.Contains("--version") && !File.Exists(zip));
            Check("pack：参数不足时提示用法", RunTool("pack", src) == 2);
            Check("pack：成功；默认排除 pdb", RunTool("pack", src, zip, "--version", "1.0.0", "--exclude-dir", "log") == 0 && File.Exists(zip) && _toolOutput.Contains("SHA256") && _toolOutput.Contains("文件 3 个"));
            Check("pack：输出路径不写 .zip 时自动补上", RunTool("pack", src, Path.Combine(dir, "noext"), "--version", "1.0.0") == 0 && File.Exists(Path.Combine(dir, "noext.zip")));

            Check("verify：正常的包通过", RunTool("verify", zip) == 0 && _toolOutput.Contains("校验通过") && _toolOutput.Contains("3 个文件") && _toolOutput.Contains("完整包 1.0.0"));
            Check("verify：不带参数时提示用法", RunTool("verify") == 2);
            Check("verify：找不到文件时提示用法", RunTool("verify", Path.Combine(dir, "nope.zip")) == 2);

            // 坏包：一个文件的哈希对不上，清单里还列了一个包里没有的文件
            string badZip = Path.Combine(dir, "bad.zip");
            UpdatePackage.Create(badZip, new[]
            {
                PackageEntry.FromBytes("MyApp.exe", Encoding.UTF8.GetBytes("changed")),
                PackageEntry.FromBytes(UpdateManifest.FileName, Encoding.UTF8.GetBytes(UpdateManifest.ToJson(new UpdateManifestData
                {
                    Format = 1, Kind = UpdateManifest.KindFull, Version = "1.0.0",
                    Files = new[]
                    {
                        new UpdateManifestFile { Path = "MyApp.exe", Size = 7, Sha256 = new string('0', 64) },
                        new UpdateManifestFile { Path = "Missing.dll", Size = 1, Sha256 = new string('0', 64) }
                    }
                })))
            });
            Check("verify：哈希不一致、文件缺失都报出来", RunTool("verify", badZip) == 1 && _toolOutput.Contains("哈希不一致：MyApp.exe") && _toolOutput.Contains("清单里有、包里没有：Missing.dll"));

            string sizeZip = Path.Combine(dir, "size.zip");
            UpdatePackage.Create(sizeZip, new[]
            {
                PackageEntry.FromBytes("MyApp.exe", Encoding.UTF8.GetBytes("changed")),
                PackageEntry.FromBytes(UpdateManifest.FileName, Encoding.UTF8.GetBytes(UpdateManifest.ToJson(new UpdateManifestData
                {
                    Format = 1, Kind = UpdateManifest.KindFull, Version = "1.0.0",
                    Files = new[] { new UpdateManifestFile { Path = "MyApp.exe", Size = 999, Sha256 = UpdatePackage.HashBytes(Encoding.UTF8.GetBytes("changed")) } }
                })))
            });
            Check("verify：大小不一致也报出来", RunTool("verify", sizeZip) == 1 && _toolOutput.Contains("大小不一致：MyApp.exe"));

            string formatZip = Path.Combine(dir, "format.zip");
            UpdatePackage.Create(formatZip, new[]
            {
                PackageEntry.FromBytes("MyApp.exe", Encoding.UTF8.GetBytes("changed")),
                PackageEntry.FromBytes(UpdateManifest.FileName, Encoding.UTF8.GetBytes("{\"format\":99,\"version\":\"1.0.0\",\"files\":[]}"))
            });
            Check("verify：清单格式不认识、没有文件时报问题", RunTool("verify", formatZip) == 1 && _toolOutput.Contains("清单格式版本不认识") && _toolOutput.Contains("清单里没有文件"));

            string evilZip = Path.Combine(dir, "evil.zip");
            WriteRawZip(evilZip, "../evil.txt");
            Check("verify：危险路径报问题", RunTool("verify", evilZip) == 1 && _toolOutput.Contains("条目有问题"));

            string plainZip = Path.Combine(dir, "plain.zip");
            UpdatePackage.Create(plainZip, new[] { PackageEntry.FromBytes("a.txt", Encoding.UTF8.GetBytes("a")) });
            Check("verify：没有清单的包给出说明", RunTool("verify", plainZip) == 0 && _toolOutput.Contains("没有清单"));

            string extraZip = Path.Combine(dir, "extra.zip");
            UpdatePackage.Create(extraZip, new[]
            {
                PackageEntry.FromBytes("a.txt", Encoding.UTF8.GetBytes("a")),
                PackageEntry.FromBytes("extra.txt", Encoding.UTF8.GetBytes("e")),
                PackageEntry.FromBytes(UpdateManifest.FileName, Encoding.UTF8.GetBytes(UpdateManifest.ToJson(new UpdateManifestData
                {
                    Format = 1, Kind = UpdateManifest.KindFull, Version = "1.0.0", Files = new[] { MakeFileEntry("a.txt", "a") }
                })))
            });
            Check("verify：包里多出来、清单里没有的文件给出提示", RunTool("verify", extraZip) == 0 && _toolOutput.Contains("包里有、清单里没有（更新器不会安装它）：extra.txt"));

            // apply：在当前进程里安装
            string install = Path.Combine(dir, "install");
            Directory.CreateDirectory(install);
            string work = Path.Combine(dir, "work");
            Check("apply：试运行只列计划", RunTool("apply", zip, "--install", install, "--work", work, "--version", "1.0.0", "--dry-run") == 0
                && _toolOutput.Contains("将要写入") && _toolOutput.Contains("将要删除：无") && Directory.GetFiles(install).Length == 0);
            Check("apply：安装成功", RunTool("apply", zip, "--install", install, "--work", work, "--version", "1.0.0") == 0
                && Exists(install, "MyApp.exe") && Exists(install, "plugins/Alpha/templates/默认 模板.frx") && Exists(install, "update-manifest.json")
                && _toolOutput.Contains("已更新到 1.0.0") && _toolOutput.Contains("备份"));
            Check("apply：包的哈希不符时失败", RunTool("apply", zip, "--install", install, "--work", work, "--sha256", new string('f', 64)) == 1 && _toolOutput.Contains("校验失败"));
            Check("apply：缺 --install 时提示用法", RunTool("apply", zip) == 2);
            Check("apply：不能装到工具自己所在的目录", RunTool("apply", zip, "--install", Path.GetDirectoryName(typeof(SelfTest).Assembly.Location)) == 1 && _toolOutput.Contains("自己所在"));
            Check("不认识的命令时提示用法并退出 1", RunTool("bogus") == 1 && _toolOutput.Contains("用法"));
            Check("不带参数时打印用法并退出 1", RunTool() == 1 && _toolOutput.Contains("publish"));
            Check("version 命令报告版本号", RunTool("--version") == 0 && _toolOutput.StartsWith("NetUpdater.Tools ", StringComparison.Ordinal));
        }

        // ---------------- 10. 版本号比较 ----------------

        private static void TestVersionMath()
        {
            Console.WriteLine("== 10. 版本号比较 ==");
            Check("按数值逐段比较", VersionMath.Compare("1.2.0", "1.10.0") < 0 && VersionMath.Compare("1.0.10", "1.0.9") > 0 && VersionMath.Compare("2.0", "1.99.9") > 0);
            Check("段数不同时按补 0 处理", VersionMath.Compare("1.0.0", "1.0") == 0 && VersionMath.Compare("1.0.0.1", "1.0.0") > 0 && VersionMath.Compare("1", "1.0.0") == 0);
            Check("带后缀的预发布版本更低", VersionMath.Compare("1.0.0-beta", "1.0.0") < 0 && VersionMath.Compare("1.0.0-beta.2", "1.0.0-beta.11") < 0 && VersionMath.Compare("1.0a", "1.0") < 0);
            Check("空版本号最小", VersionMath.Compare("", "0.0.0") < 0 && VersionMath.Compare("", "") == 0 && VersionMath.Compare(null, "1.0") < 0);
            Check("忽略首尾空格，不区分大小写", VersionMath.Compare(" 1.0.0 ", "1.0.0") == 0 && VersionMath.Compare("1.0.0-Beta", "1.0.0-beta") == 0);
            Check("IsNewer", VersionMath.IsNewer("1.0.1", "1.0.0") && !VersionMath.IsNewer("1.0.0", "1.0.0") && !VersionMath.IsNewer("1.0.0", "1.0.1"));
        }
    }
}
