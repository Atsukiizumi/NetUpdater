using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace NetUpdater.Tools
{
    /// <summary>verify：发布前或上传后校验一个更新包。</summary>
    internal static class VerifyCommand
    {
        public static int Run(string[] args)
        {
            CommandLine commandLine = CommandLine.Parse(args);
            string path = commandLine.Argument(0);
            if (string.IsNullOrEmpty(path) || commandLine.Has("help")) return ToolHelpers.Usage("用法: verify <包.zip>");
            path = Path.GetFullPath(path);
            if (!File.Exists(path)) return ToolHelpers.Usage("找不到更新包：" + path);

            var problems = new List<string>();
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (ZipArchive zip = ZipFile.OpenRead(path))
                {
                    foreach (ZipArchiveEntry entry in zip.Entries)
                    {
                        string rel;
                        try
                        {
                            rel = UpdatePackage.NormalizeEntryName(entry.FullName);
                        }
                        catch (InvalidDataException ex)
                        {
                            problems.Add("条目有问题：" + ex.Message);
                            continue;
                        }
                        if (rel.EndsWith("/")) continue;
                        if (entries.ContainsKey(rel)) problems.Add("条目重复：" + rel);
                        else entries[rel] = entry;
                    }
                    Console.WriteLine("更新包 " + Path.GetFileName(path) + "：" + entries.Count + " 个文件，"
                        + UpdateManager.FormatSize(new FileInfo(path).Length) + "，SHA256 " + UpdatePackage.Sha256File(path));

                    UpdateManifestData manifest = UpdateManifest.ReadFromZip(path);
                    if (manifest == null)
                    {
                        Console.WriteLine("  包里没有清单：可以安装，更新器会按完整包处理并补一份清单。");
                    }
                    else
                    {
                        if (manifest.Format != UpdateManifest.CurrentFormat) problems.Add("清单格式版本不认识：" + manifest.Format);
                        string kind = manifest.Kind ?? UpdateManifest.KindFull;
                        if (kind != UpdateManifest.KindFull && kind != UpdateManifest.KindPatch) problems.Add("包类型不认识：" + kind);
                        if (string.IsNullOrEmpty(manifest.Version)) problems.Add("清单没有版本号");
                        Console.WriteLine("  清单 " + (kind == UpdateManifest.KindPatch ? "补丁包" : "完整包") + " " + (manifest.Version ?? "(没有版本号)")
                            + (manifest.From != null && manifest.From.Length > 0 ? "，适用起始版本 " + string.Join(", ", manifest.From) : string.Empty)
                            + (manifest.Delete != null && manifest.Delete.Length > 0 ? "，删除 " + manifest.Delete.Length + " 个文件" : string.Empty)
                            + (manifest.Files != null ? "，" + manifest.Files.Length + " 个文件" : string.Empty)
                            + (manifest.Rules != null ? "，带安装规则" : string.Empty));
                        if (kind == UpdateManifest.KindPatch && string.IsNullOrEmpty(manifest.Version) == false
                            && (manifest.From == null || manifest.From.Length == 0))
                        {
                            Console.WriteLine("  注意：补丁包没有写适用版本（from），任何版本都能打。");
                        }

                        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (manifest.Files == null || manifest.Files.Length == 0)
                        {
                            problems.Add("清单里没有文件");
                        }
                        if (manifest.Files != null)
                        {
                            foreach (UpdateManifestFile file in manifest.Files)
                            {
                                string rel;
                                try
                                {
                                    rel = UpdatePackage.NormalizeEntryName(file.Path);
                                }
                                catch (InvalidDataException ex)
                                {
                                    problems.Add("清单里的路径有问题：" + file.Path + "（" + ex.Message + "）");
                                    continue;
                                }
                                listed.Add(rel);
                                ZipArchiveEntry entry;
                                if (!entries.TryGetValue(rel, out entry))
                                {
                                    problems.Add("清单里有、包里没有：" + rel);
                                    continue;
                                }
                                if (string.IsNullOrEmpty(file.Sha256))
                                {
                                    Console.WriteLine("  清单没给哈希（安装时不校验这个文件）：" + rel);
                                }
                                else if (!string.Equals(HashOf(entry), file.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                                {
                                    problems.Add("哈希不一致：" + rel);
                                }
                                if (file.Size != entry.Length)
                                {
                                    problems.Add("大小不一致：" + rel + "（清单 " + file.Size + "，包里 " + entry.Length + "）");
                                }
                            }
                        }
                        // 包里有、清单里没有的文件：更新器不会安装它们
                        foreach (string rel in entries.Keys)
                        {
                            if (rel != UpdateManifest.FileName && !listed.Contains(rel)) Console.WriteLine("  包里有、清单里没有（更新器不会安装它）：" + rel);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("包有问题：" + ex.Message);
                return 1;
            }
            foreach (string problem in problems) Console.WriteLine("  [问题] " + problem);
            Console.WriteLine(problems.Count == 0 ? "  校验通过" : "  发现 " + problems.Count + " 处问题");
            return problems.Count == 0 ? 0 : 1;
        }

        private static string HashOf(ZipArchiveEntry entry)
        {
            using (var sha = SHA256.Create())
            using (Stream stream = entry.Open())
            {
                return UpdatePackage.ToHex(sha.ComputeHash(stream));
            }
        }
    }
}
