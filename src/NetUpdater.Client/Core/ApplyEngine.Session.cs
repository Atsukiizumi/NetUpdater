using System;
using System.Collections.Generic;
using System.IO;

namespace NetUpdater
{
    public static partial class UpdateApplyEngine
    {
        /// <summary>一次更新的执行状态：校验 → 解压 → 核对清单 → 算变更 → 备份 → 替换。</summary>
        private sealed partial class ApplySession
        {
            private readonly ApplyOptions _options;
            private readonly ApplyResult _result;
            private readonly Action<int, string> _report;
            private readonly string _install;
            private readonly string _work;
            private readonly string _staging;
            private readonly string _backup;
            private readonly List<string> _replaced = new List<string>();
            private readonly List<string> _deleted = new List<string>();
            private readonly List<string> _added = new List<string>();
            /// <summary>已经真正被覆盖或删除的旧文件：回滚时只有它们需要从备份恢复（没写成的文件原样没动）。</summary>
            private readonly List<string> _changed = new List<string>();
            private ApplyRules _rules;
            private string _kind = UpdateManifest.KindFull;
            private string _version;

            /// <summary>已经开始改安装目录。失败时要回滚的都是这一步之后的操作。</summary>
            public bool Mutating { get; private set; }

            public ApplySession(ApplyOptions options, ApplyResult result, Action<int, string> report)
            {
                _options = options;
                _result = result;
                _report = report;
                _rules = options.Rules ?? ApplyRules.CreateDefault();
                _install = NormalizeDirectory(options.InstallDirectory);
                _work = Path.GetFullPath(options.WorkDirectory);
                _staging = Path.Combine(_work, StagingDirectoryName);
                _backup = UniqueBackupDir(_work);
                _version = options.TargetVersion ?? string.Empty;
            }

            private static string UniqueBackupDir(string work)
            {
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                string path = Path.Combine(work, "backup-" + stamp);
                for (int i = 1; Directory.Exists(path); i++) path = Path.Combine(work, "backup-" + stamp + "-" + i);
                return path;
            }

            private void Say(int percent, string stage)
            {
                _result.Stage = stage;
                _report(percent, stage);
            }

            private string Target(string rel)
            {
                return InstallPath(_install, rel);
            }

            public void Run()
            {
                Say(2, "校验更新包");
                if (!Directory.Exists(_install)) throw new ApplyException("找不到安装目录 " + _install);
                if (string.IsNullOrEmpty(_options.PackagePath) || !File.Exists(_options.PackagePath)) throw new ApplyException("找不到更新包 " + _options.PackagePath);
                if (!string.IsNullOrEmpty(_options.ExpectedSha256))
                {
                    string actual = UpdatePackage.Sha256File(_options.PackagePath);
                    if (!string.Equals(actual, _options.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ApplyException("更新包校验失败（SHA256 不一致），文件可能在下载时损坏。");
                    }
                }

                Say(6, "解压更新包");
                TryDeleteDir(_staging);
                Directory.CreateDirectory(_staging);
                UpdatePackage.Extract(_options.PackagePath, _staging);

                Say(35, "核对文件清单");
                UpdateManifestData manifest = ReadManifest();
                List<string> packageFiles = CollectPackageFiles(manifest);

                Say(60, "计算变更");
                List<KeyValuePair<string, string>> writes;
                List<string> deletes;
                Plan(packageFiles, manifest, out writes, out deletes);

                if (_options.DryRun)
                {
                    // 试运行：只报出将要写 / 将要删的文件，安装目录一个字节都不动
                    var planned = new List<string>();
                    foreach (KeyValuePair<string, string> write in writes) planned.Add(write.Key);
                    _result.Success = true;
                    _result.Kind = _kind;
                    _result.TargetVersion = _version ?? string.Empty;
                    _result.PlanWrites = planned.ToArray();
                    _result.PlanDeletes = deletes.ToArray();
                    TryDeleteDir(_staging);
                    Say(100, "完成");
                    return;
                }

                Say(66, "备份旧文件");
                foreach (string rel in deletes)
                {
                    CopyFile(Target(rel), InstallPath(_backup, rel));
                    _deleted.Add(rel);
                }
                foreach (KeyValuePair<string, string> write in writes)
                {
                    if (!File.Exists(Target(write.Key))) continue;
                    CopyFile(Target(write.Key), InstallPath(_backup, write.Key));
                    _replaced.Add(write.Key);
                }
                WriteRecord();

                Mutating = true;
                Say(72, "替换文件");
                int total = Math.Max(1, writes.Count + deletes.Count);
                int done = 0;
                foreach (string rel in deletes)
                {
                    DeleteWithRetry(Target(rel));
                    _changed.Add(rel);
                    Say(72 + 26 * (++done) / total, "替换文件");
                }
                foreach (KeyValuePair<string, string> write in writes)
                {
                    string target = Target(write.Key);
                    // 先记再写：新文件写了一半失败时回滚也要把它清掉
                    bool existed = File.Exists(target);
                    if (!existed) _added.Add(write.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    try
                    {
                        CopyWithRetry(write.Value, target);
                    }
                    catch
                    {
                        // 覆盖已有文件失败：多数情况是文件被占用、根本没打开，文件原样没动；只有确实被改过（比如写到一半磁盘满了）的才需要恢复
                        if (existed && WasModified(write.Key)) _changed.Add(write.Key);
                        throw;
                    }
                    if (existed) _changed.Add(write.Key);
                    Say(72 + 26 * (++done) / total, "替换文件");
                }
                WriteRecord();
                CleanupEmptyDirs(_install, deletes, _rules);
                TryDeleteDir(_staging);
                PruneBackups(_work, _rules.KeepBackups);

                _result.Success = true;
                _result.BackupDirectory = _backup;
                _result.Kind = _kind;
                _result.TargetVersion = _version ?? string.Empty;
                _result.Replaced = _replaced.Count;
                _result.Added = _added.Count;
                _result.Deleted = _deleted.Count;
                Say(100, "完成");
            }

            /// <summary>把备份记录写进备份目录，中途失败回滚时靠它。</summary>
            public void WriteRecord()
            {
                var record = new ApplyRecord
                {
                    FromVersion = _options.CurrentVersion,
                    ToVersion = _version,
                    Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Replaced = _replaced.ToArray(),
                    Deleted = _deleted.ToArray(),
                    Added = _added.ToArray()
                };
                try
                {
                    Directory.CreateDirectory(_backup);
                    UpdateManifest.WriteRecord(Path.Combine(_backup, BackupRecordFileName), record);
                }
                catch (Exception ex)
                {
                    _result.Warnings.Add("备份记录写入失败：" + ex.Message);
                }
            }

            /// <summary>写入失败后判断目标文件有没有真的被改动：和备份的哈希一致就是没动过。</summary>
            private bool WasModified(string rel)
            {
                try
                {
                    string backup = InstallPath(_backup, rel);
                    return !File.Exists(backup)
                        || !string.Equals(UpdatePackage.Sha256File(Target(rel)), UpdatePackage.Sha256File(backup), StringComparison.OrdinalIgnoreCase);
                }
                catch
                {
                    // 目标文件读不了就按改过处理：宁可多恢复一次
                    return true;
                }
            }

            /// <summary>把安装目录恢复成更新前的样子：删掉新写入的文件，把真正被改过的文件从备份放回去。</summary>
            public void Rollback()
            {
                var problems = new List<string>();
                // 逐个处理，一个失败不挡住后面的；最后统一告诉用户哪些没恢复
                foreach (string rel in _added)
                {
                    try { DeleteWithRetry(Target(rel)); }
                    catch (Exception ex) { problems.Add(rel + "：" + ex.Message); }
                }
                // 倒序恢复：后改的先放回去
                for (int i = _changed.Count - 1; i >= 0; i--)
                {
                    string rel = _changed[i];
                    try { CopyFile(InstallPath(_backup, rel), Target(rel)); }
                    catch (Exception ex) { problems.Add(rel + "：" + ex.Message); }
                }
                _result.BackupDirectory = _backup;
                if (problems.Count == 0)
                {
                    _result.Warnings.Add("已恢复为更新前的文件（备份：" + _backup + "）");
                }
                else
                {
                    _result.Warnings.Add("回滚时有文件没能恢复：" + string.Join("；", problems.ToArray()) + "。请手动从备份恢复：" + _backup);
                }
            }
        }
    }
}
