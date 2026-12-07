using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace NetUpdater.Tools
{
    /// <summary>manifest：维护静态清单文件（配合静态清单更新源使用）。</summary>
    internal static class ManifestCommand
    {
        private const string Usage =
            "用法: manifest add <清单.json> --package <包.zip> [--url 下载地址] [--version x.y.z] [--kind full|patch]\n" +
            "                  [--from-version x.y.z[,x.y.z]] [--notes 文字 | --notes-file 文件] [--force] [--no-latest]\n" +
            "      manifest show <清单.json>";

        public static int Run(string[] args)
        {
            CommandLine commandLine = CommandLine.Parse(args);
            string command = (commandLine.Argument(0) ?? string.Empty).ToLowerInvariant();
            if (command == "add") return Add(commandLine);
            if (command == "show") return Show(commandLine);
            return ToolHelpers.Usage(Usage);
        }

        /// <summary>把一个更新包登记进清单：版本、类型、起始版本默认读包里的清单，哈希和大小现算。</summary>
        private static int Add(CommandLine commandLine)
        {
            try
            {
                string manifestPath = commandLine.Argument(1);
                string package = commandLine.Option("package");
                if (string.IsNullOrEmpty(manifestPath) || string.IsNullOrEmpty(package)) return ToolHelpers.Usage(Usage);
                manifestPath = Path.GetFullPath(manifestPath);
                package = Path.GetFullPath(package);
                if (!File.Exists(package)) return ToolHelpers.Usage("找不到更新包：" + package);

                // 清单已经存在就往里加；读不出来时报错，不覆盖原来的文件
                ReleaseManifest manifest = File.Exists(manifestPath)
                    ? Json.FromJson<ReleaseManifest>(File.ReadAllText(manifestPath))
                    : new ReleaseManifest();
                if (manifest.Releases == null) manifest.Releases = new List<ReleaseEntry>();

                UpdateManifestData packageManifest = UpdateManifest.ReadFromZip(package);
                string version = (commandLine.Option("version") ?? (packageManifest != null ? packageManifest.Version : null) ?? string.Empty).Trim();
                string kind = (commandLine.Option("kind") ?? (packageManifest != null && packageManifest.Kind != null ? packageManifest.Kind : UpdateManifest.KindFull)).Trim().ToLowerInvariant();
                string[] from = UpdatePackager.SplitVersions(commandLine.Option("from-version"));
                if (from.Length == 0 && packageManifest != null && packageManifest.From != null) from = packageManifest.From;
                string notesFile = commandLine.Option("notes-file");
                string notes = notesFile != null ? ToolHelpers.ReadTextFile(notesFile) : commandLine.Option("notes") ?? string.Empty;
                string url = commandLine.Option("url") ?? Path.GetFileName(package);
                if (version.Length == 0) return ToolHelpers.Usage("不知道版本号：请给 --version，或用 pack 打包（包里带清单）");
                if (kind != UpdateManifest.KindFull && kind != UpdateManifest.KindPatch) return ToolHelpers.Usage("--kind 只能是 full 或 patch");
                if (kind == UpdateManifest.KindPatch && from.Length == 0) return ToolHelpers.Usage("补丁包需要 --from-version（补丁适用的起始版本）");
                if (string.IsNullOrWhiteSpace(url)) return ToolHelpers.Usage("不知道下载地址：请给 --url");

                var entry = new ReleaseEntry
                {
                    Version = version,
                    Kind = kind,
                    From = kind == UpdateManifest.KindPatch ? from : null,
                    Url = url.Trim(),
                    Sha256 = UpdatePackage.Sha256File(package),
                    Size = new FileInfo(package).Length,
                    Notes = notes.Trim(),
                    Force = commandLine.Has("force"),
                    PublishedAt = DateTime.Now.ToString("yyyy-MM-dd")
                };

                // 同一个版本、同一种类型、同样的起始版本只保留最新登记的这一条
                manifest.Releases.RemoveAll(r => SameKey(r, entry));
                manifest.Releases.Add(entry);
                manifest.Releases.Sort(CompareEntries);
                // latest 默认指向最大的版本；--no-latest 只在它已经指向别的版本时才保留
                if (!commandLine.Has("no-latest") || string.IsNullOrWhiteSpace(manifest.Latest))
                {
                    manifest.Latest = manifest.Releases[manifest.Releases.Count - 1].Version;
                }
                File.WriteAllText(manifestPath, Json.Prettify(Json.ToJson(manifest)), new UTF8Encoding(false));

                Console.WriteLine("已登记到 " + manifestPath);
                Console.WriteLine("  " + version + "（" + (kind == UpdateManifest.KindPatch ? "补丁包，自 " + string.Join(", ", from) : "完整包") + "）"
                    + (entry.Force ? "，必须更新" : string.Empty) + "，" + UpdateManager.FormatSize(entry.Size));
                Console.WriteLine("  下载地址 " + entry.Url + "，SHA256 " + entry.Sha256);
                Console.WriteLine("  最新版本 " + manifest.Latest + "，共 " + manifest.Releases.Count + " 条");
                if (!commandLine.Has("url") && !string.Equals(Path.GetDirectoryName(manifestPath), Path.GetDirectoryName(package), StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("  注意：清单和包不在同一个目录。客户端按 --url 找包（相对清单所在的位置），请确认地址正确。");
                }
                return 0;
            }
            catch (Exception ex)
            {
                return ToolHelpers.Fail("写入清单失败：" + ex.Message);
            }
        }

        private static bool SameKey(ReleaseEntry a, ReleaseEntry b)
        {
            return string.Equals((a.Version ?? string.Empty).Trim(), b.Version.Trim(), StringComparison.OrdinalIgnoreCase)
                && string.Equals((a.Kind ?? UpdateManifest.KindFull).Trim(), b.Kind, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Join(a.From), Join(b.From), StringComparison.OrdinalIgnoreCase);
        }

        private static string Join(string[] versions)
        {
            var list = new List<string>(versions ?? new string[0]);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return string.Join(",", list.ToArray());
        }

        private static int CompareEntries(ReleaseEntry a, ReleaseEntry b)
        {
            int c = VersionMath.Compare(a.Version ?? string.Empty, b.Version ?? string.Empty);
            if (c != 0) return c;
            // 同一个版本先列完整包再列补丁包
            return string.Compare(a.Kind ?? UpdateManifest.KindFull, b.Kind ?? UpdateManifest.KindFull, StringComparison.OrdinalIgnoreCase);
        }

        private static int Show(CommandLine commandLine)
        {
            string path = commandLine.Argument(1);
            if (string.IsNullOrEmpty(path)) return ToolHelpers.Usage(Usage);
            try
            {
                path = Path.GetFullPath(path);
                ReleaseManifest manifest = Json.FromJson<ReleaseManifest>(File.ReadAllText(path));
                Console.WriteLine("清单 " + path);
                Console.WriteLine("  最新版本 " + (string.IsNullOrEmpty(manifest.Latest) ? "(没有指定，取最大的版本)" : manifest.Latest));
                if (!string.IsNullOrEmpty(manifest.Notes)) Console.WriteLine("  说明 " + manifest.Notes);
                if (manifest.Releases != null)
                {
                    foreach (ReleaseEntry r in manifest.Releases)
                    {
                        string kind = r.Kind ?? UpdateManifest.KindFull;
                        Console.WriteLine("  " + (r.Version ?? string.Empty).PadRight(10) + kind.PadRight(6) + UpdateManager.FormatSize(r.Size).PadLeft(9)
                            + (r.Force ? "  必须更新" : "          ") + "  " + r.Url
                            + (r.From != null && r.From.Length > 0 ? "  自 " + string.Join(",", r.From) : string.Empty));
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                return ToolHelpers.Fail("读取清单失败：" + ex.Message);
            }
        }
    }
}
