using System;
using System.Collections.Generic;
using System.IO;

namespace NetUpdater
{
    /// <summary>
    /// 更新的核心流程：校验 → 解压 → 核对清单 → 算出要写 / 要删的文件 → 备份 → 替换；中途失败自动回滚。
    /// 纯文件操作，不带界面。安装规则见 ApplyRules。
    /// </summary>
    public static partial class UpdateApplyEngine
    {
        public const string StagingDirectoryName = "staging";
        public const string BackupRecordFileName = "backup-manifest.json";

        /// <summary>执行更新。progress(百分比, 步骤名) 在调用线程上同步回调。失败时不抛异常，结果在 ApplyResult 里。</summary>
        public static ApplyResult Apply(ApplyOptions options, Action<int, string> progress)
        {
            if (options == null) throw new ArgumentNullException("options");
            var result = new ApplyResult { DryRun = options.DryRun };
            var session = new ApplySession(options, result, progress ?? delegate { });
            try
            {
                session.Run();
            }
            catch (ApplyException ex)
            {
                result.Error = ex.Message;
            }
            catch (Exception ex)
            {
                result.Error = "更新出错：" + ex.Message;
            }
            // 已经动过安装目录却失败：把旧文件放回去
            if (!result.Success && session.Mutating) session.Rollback();
            return result;
        }

        public static string InstallPath(string installDirectory, string relativePath)
        {
            return Path.Combine(installDirectory, (relativePath ?? string.Empty).Replace('/', Path.DirectorySeparatorChar));
        }

        /// <summary>fullPath 相对 root 的路径（/ 分隔）。</summary>
        public static string RelativePath(string root, string fullPath)
        {
            string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(fullPath);
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException(fullPath + " 不在 " + root + " 之下");
            return full.Substring(prefix.Length).Replace(Path.DirectorySeparatorChar, '/');
        }

        /// <summary>路径是否在规则的保护范围内（其下的文件永远不写不删）。</summary>
        public static bool IsProtected(string relativePath, ApplyRules rules)
        {
            if (rules == null || rules.ProtectedPaths == null) return false;
            string rel = NormalizeRelativePath(relativePath);
            if (rel.Length == 0) return false;
            foreach (string raw in rules.ProtectedPaths)
            {
                string prefix = NormalizeRelativePath(raw);
                // 空条目等于「保护全部」，按没写处理
                if (prefix.Length == 0) continue;
                if (rel.Equals(prefix, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>文件是否属于「用户可能改过」的那一类。</summary>
        public static bool IsKept(string relativePath, ApplyRules rules)
        {
            return rules != null && PathMatcher.IsMatchAny(rules.KeepIfModifiedPatterns, NormalizeRelativePath(relativePath));
        }

        /// <summary>目录能不能写：实际建一个临时文件再删掉。</summary>
        public static bool HasWriteAccess(string directory)
        {
            string probe = Path.Combine(directory, ".write-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static string NormalizeRelativePath(string path)
        {
            return (path ?? string.Empty).Trim().Replace('\\', '/').Trim('/');
        }

        /// <summary>去掉目录路径末尾的分隔符（盘符根目录除外）。</summary>
        public static string NormalizeDirectory(string path)
        {
            string full = Path.GetFullPath(path);
            return full.Length > 3 ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
        }

        /// <summary>安装目录里的程序文件：跳过受保护的路径和不该动的文件。</summary>
        private static List<string> EnumerateProgramFiles(string installDirectory, ApplyRules rules)
        {
            var found = new List<string>();
            var pending = new Stack<string>();
            pending.Push(installDirectory);
            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    if (IsProtected(RelativePath(installDirectory, sub), rules)) continue;
                    pending.Push(sub);
                }
                foreach (string file in Directory.GetFiles(dir))
                {
                    string rel = RelativePath(installDirectory, file);
                    if (IsProtected(rel, rules) || IsKept(rel, rules)) continue;
                    found.Add(rel);
                }
            }
            return found;
        }

        private static void CopyFile(string source, string target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(source, target, true);
        }

        /// <summary>别的进程（杀毒软件、索引）可能短暂占着文件，共享冲突时等一下再试。</summary>
        private static void CopyWithRetry(string source, string target)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    CopyFile(source, target);
                    return;
                }
                catch (IOException) when (attempt < 20)
                {
                    System.Threading.Thread.Sleep(300);
                }
            }
        }

        private static void DeleteWithRetry(string path)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    return;
                }
                catch (IOException) when (attempt < 20)
                {
                    System.Threading.Thread.Sleep(300);
                }
            }
        }

        /// <summary>
        /// 删掉这次更新删过文件的空目录：从被删文件所在的目录往上，只要目录里既没有文件也没有子目录就删。
        /// 只动这些目录，用户自己建的空目录（哪怕也是空的）不受影响。
        /// </summary>
        private static void CleanupEmptyDirs(string installDirectory, IEnumerable<string> deletedFiles, ApplyRules rules)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string rel in deletedFiles)
            {
                string dir = Path.GetDirectoryName(InstallPath(installDirectory, rel));
                while (dir != null && dir.Length > installDirectory.Length && seen.Add(dir))
                {
                    if (IsProtected(RelativePath(installDirectory, dir), rules)) break;
                    try
                    {
                        if (Directory.GetFiles(dir).Length > 0 || Directory.GetDirectories(dir).Length > 0) break;
                        Directory.Delete(dir);
                    }
                    catch
                    {
                        break;
                    }
                    dir = Path.GetDirectoryName(dir);
                }
            }
        }

        private static void TryDeleteDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch
            {
            }
        }

        private static void PruneBackups(string workDirectory, int keep)
        {
            if (keep <= 0) return;
            try
            {
                var backups = new List<string>(Directory.GetDirectories(workDirectory, "backup-*"));
                backups.Sort(StringComparer.Ordinal);
                for (int i = 0; i < backups.Count - keep; i++) TryDeleteDir(backups[i]);
            }
            catch
            {
            }
        }
    }
}
