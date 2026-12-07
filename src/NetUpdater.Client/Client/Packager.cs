using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace NetUpdater
{
    /// <summary>打包的输入。</summary>
    public sealed class PackOptions
    {
        /// <summary>程序目录：里面有什么就打什么（减去排除项）。</summary>
        public string SourceDirectory { get; set; }

        public string OutputPath { get; set; }

        /// <summary>版本号；为空时读主程序 exe 的文件版本。</summary>
        public string Version { get; set; }

        /// <summary>读版本号用哪个 exe；为空时取程序目录里唯一的 exe（NetUpdater.exe 不算）。</summary>
        public string MainExeFileName { get; set; }

        /// <summary>旧版本的程序目录。给了就打补丁包：只含相对旧版本变化 / 新增的文件，并列出要删除的文件。</summary>
        public string BaseDirectory { get; set; }

        /// <summary>补丁包适用的起始版本，多个用逗号分隔；为空时读旧版本目录的版本。</summary>
        public string FromVersion { get; set; }

        /// <summary>不进包的目录名（任意层级）。默认取规则里 protect 的顶层目录名。</summary>
        public string[] ExcludedDirectories { get; set; }

        /// <summary>不进包的扩展名。默认排除 .pdb。</summary>
        public string[] ExcludedExtensions { get; set; }

        /// <summary>不进包的文件名。</summary>
        public string[] ExcludedFileNames { get; set; }

        /// <summary>写进包清单的安装规则（更新任务里没带规则时更新器用它）。它的 protect 顶层目录同时成为默认的排除目录。</summary>
        public ApplyRules Rules { get; set; }
    }

    public sealed class PackResult
    {
        /// <summary>打补丁包时和旧版本没有差异：没有生成文件。</summary>
        public bool NoChanges { get; set; }

        public string OutputPath { get; set; }
        public string Version { get; set; }
        public string Kind { get; set; }
        public string[] FromVersions { get; set; }
        public int FileCount { get; set; }
        public int DeleteCount { get; set; }
        public long UncompressedSize { get; set; }
        public long PackageSize { get; set; }
        public string Sha256 { get; set; }
    }

    /// <summary>
    /// 把程序目录打成更新包（zip + 清单）。完整包包含全部程序文件；补丁包只含相对旧版本变化 / 新增的文件，并列出要删除的文件。
    /// </summary>
    public static class UpdatePackager
    {
        public static PackResult Pack(PackOptions options)
        {
            if (options == null) throw new ArgumentNullException("options");
            if (string.IsNullOrWhiteSpace(options.SourceDirectory)) throw new ArgumentException("没有指定程序目录", "options");
            string source = UpdateApplyEngine.NormalizeDirectory(options.SourceDirectory);
            if (!Directory.Exists(source)) throw new DirectoryNotFoundException("找不到程序目录：" + source);
            if (string.IsNullOrWhiteSpace(options.OutputPath)) throw new ArgumentException("没有指定输出文件", "options");
            string output = Path.GetFullPath(options.OutputPath);
            if (string.Equals(Path.GetExtension(output), ".zip", StringComparison.OrdinalIgnoreCase) == false) output += ".zip";

            string[] excludedDirectories = Merge(options.ExcludedDirectories, TopLevelProtectedNames(options.Rules));
            string[] excludedExtensions = options.ExcludedExtensions ?? new[] { ".pdb" };
            string[] excludedFiles = Merge(options.ExcludedFileNames, new[] { UpdateManifest.FileName });
            string version = (options.Version ?? ReadVersion(source, options.MainExeFileName)).Trim();

            Dictionary<string, PackFileInfo> files = Collect(source, excludedDirectories, excludedExtensions, excludedFiles);
            List<string> delete = new List<string>();
            string kind = UpdateManifest.KindFull;
            string[] from = new string[0];
            if (!string.IsNullOrWhiteSpace(options.BaseDirectory))
            {
                kind = UpdateManifest.KindPatch;
                string baseDirectory = UpdateApplyEngine.NormalizeDirectory(options.BaseDirectory);
                from = SplitVersions(options.FromVersion);
                if (from.Length == 0)
                {
                    try
                    {
                        from = new[] { ReadVersion(baseDirectory, options.MainExeFileName) };
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException("读不到旧版本目录的版本号，请用 FromVersion（--from-version）指定补丁适用的起始版本：" + ex.Message);
                    }
                }
                Dictionary<string, PackFileInfo> old = Collect(baseDirectory, excludedDirectories, excludedExtensions, excludedFiles);
                var changed = new Dictionary<string, PackFileInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, PackFileInfo> file in files)
                {
                    PackFileInfo previous;
                    if (old.TryGetValue(file.Key, out previous) && previous.Sha256 == file.Value.Sha256) continue;
                    changed[file.Key] = file.Value;
                }
                foreach (KeyValuePair<string, PackFileInfo> file in old)
                {
                    if (!files.ContainsKey(file.Key)) delete.Add(file.Key);
                }
                files = changed;
                if (files.Count == 0 && delete.Count == 0)
                {
                    return new PackResult { NoChanges = true, Kind = kind, Version = version, FromVersions = from };
                }
            }

            var manifest = new UpdateManifestData
            {
                Format = UpdateManifest.CurrentFormat,
                Kind = kind,
                Version = version,
                Rules = options.Rules,
                Files = new UpdateManifestFile[files.Count]
            };
            if (kind == UpdateManifest.KindPatch)
            {
                manifest.From = from;
                if (delete.Count > 0) manifest.Delete = delete.ToArray();
            }

            // 清单要包含每个文件的哈希：先把文件排好序，清单最后写
            var paths = new List<string>(files.Keys);
            paths.Sort(StringComparer.Ordinal);
            var entries = new List<PackageEntry>(paths.Count + 1);
            long total = 0;
            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i];
                string fullPath = UpdateApplyEngine.InstallPath(source, path);
                entries.Add(PackageEntry.FromFile(path, fullPath));
                manifest.Files[i] = new UpdateManifestFile { Path = path, Sha256 = files[path].Sha256, Size = files[path].Size };
                total += files[path].Size;
            }
            entries.Add(PackageEntry.FromBytes(UpdateManifest.FileName, Encoding.UTF8.GetBytes(UpdateManifest.ToJson(manifest))));
            UpdatePackage.Create(output, entries);
            return new PackResult
            {
                OutputPath = output,
                Version = version,
                Kind = kind,
                FromVersions = from,
                FileCount = paths.Count,
                DeleteCount = delete.Count,
                UncompressedSize = total,
                PackageSize = new FileInfo(output).Length,
                Sha256 = UpdatePackage.Sha256File(output)
            };
        }

        /// <summary>读 exe 的文件版本（主版本.次版本.内部版本）。</summary>
        public static string ReadVersion(string directory, string mainExeFileName = null)
        {
            string exe = (mainExeFileName ?? string.Empty).Trim();
            if (exe.Length == 0)
            {
                var candidates = new List<string>();
                foreach (string file in Directory.GetFiles(directory, "*.exe"))
                {
                    if (!string.Equals(Path.GetFileName(file), UpdateManager.DefaultUpdaterFileName, StringComparison.OrdinalIgnoreCase)) candidates.Add(Path.GetFileName(file));
                }
                if (candidates.Count != 1)
                {
                    throw new InvalidOperationException(candidates.Count == 0
                        ? "目录里没有 exe，读不到版本号：" + directory + "（请用 --version 指定）"
                        : "目录里有多个 exe，不知道读哪个的版本号：" + directory + "（请用 --main-exe 指定，或用 --version 指定）");
                }
                exe = candidates[0];
            }
            string path = Path.Combine(directory, exe);
            if (!File.Exists(path)) throw new FileNotFoundException("找不到 " + exe + "：" + directory);
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
            if (info.FileMajorPart == 0 && info.FileMinorPart == 0 && info.FileBuildPart == 0 && string.IsNullOrEmpty(info.FileVersion))
            {
                throw new InvalidOperationException(exe + " 里没有版本信息（没有设置 AssemblyVersion），请用 --version 指定");
            }
            return info.FileMajorPart + "." + info.FileMinorPart + "." + info.FileBuildPart;
        }

        /// <summary>目录里要进包的文件：按相对路径（/ 分隔），带哈希。</summary>
        public static Dictionary<string, PackFileInfo> Collect(string directory, string[] excludedDirectories, string[] excludedExtensions, string[] excludedFileNames)
        {
            var files = new Dictionary<string, PackFileInfo>(StringComparer.OrdinalIgnoreCase);
            string root = UpdateApplyEngine.NormalizeDirectory(directory);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("找不到目录：" + root);
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string current = pending.Pop();
                foreach (string sub in Directory.GetDirectories(current))
                {
                    string name = Path.GetFileName(sub);
                    if (Contains(excludedDirectories, name)) continue;
                    pending.Push(sub);
                }
                foreach (string file in Directory.GetFiles(current))
                {
                    string name = Path.GetFileName(file);
                    string extension = Path.GetExtension(file);
                    if (Contains(excludedExtensions, extension) || Contains(excludedFileNames, name)) continue;
                    string rel = UpdateApplyEngine.RelativePath(root, file);
                    files[rel] = new PackFileInfo { Sha256 = UpdatePackage.Sha256File(file), Size = new FileInfo(file).Length };
                }
            }
            return files;
        }

        /// <summary>把逗号、分号或空格分隔的多个版本号拆开，去掉空项和重复项。</summary>
        public static string[] SplitVersions(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return new string[0];
            var versions = new List<string>();
            foreach (string part in text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string version = part.Trim();
                if (version.Length > 0 && !versions.Contains(version)) versions.Add(version);
            }
            return versions.ToArray();
        }

        private static bool Contains(string[] items, string value)
        {
            return items != null && Array.Exists(items, item => string.Equals((item ?? string.Empty).Trim(), value, StringComparison.OrdinalIgnoreCase));
        }

        private static string[] Merge(string[] extra, string[] defaults)
        {
            if (extra == null || extra.Length == 0) return defaults ?? new string[0];
            var merged = new List<string>(defaults ?? new string[0]);
            foreach (string item in extra)
            {
                if (!string.IsNullOrWhiteSpace(item) && !Contains(merged.ToArray(), item)) merged.Add(item.Trim());
            }
            return merged.ToArray();
        }

        /// <summary>规则里 protect 写成单个名字的（Data、log）是顶层目录，打包时默认不进包。</summary>
        private static string[] TopLevelProtectedNames(ApplyRules rules)
        {
            if (rules == null || rules.ProtectedPaths == null) return new string[0];
            var names = new List<string>();
            foreach (string path in rules.ProtectedPaths)
            {
                string normalized = UpdateApplyEngine.NormalizeRelativePath(path);
                if (normalized.Length > 0 && normalized.IndexOf('/') < 0) names.Add(normalized);
            }
            return names.ToArray();
        }
    }

    public sealed class PackFileInfo
    {
        public string Sha256 { get; set; }
        public long Size { get; set; }
    }
}
