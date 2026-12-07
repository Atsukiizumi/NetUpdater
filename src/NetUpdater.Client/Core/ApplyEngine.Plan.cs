using System;
using System.Collections.Generic;
using System.IO;

namespace NetUpdater
{
    public static partial class UpdateApplyEngine
    {
        private sealed partial class ApplySession
        {
            /// <summary>读包里的清单并核对版本；没有清单返回 null。包不适用时抛 ApplyException。</summary>
            private UpdateManifestData ReadManifest()
            {
                string path = InstallPath(_staging, UpdateManifest.FileName);
                if (!File.Exists(path)) return null;
                UpdateManifestData manifest;
                try
                {
                    manifest = UpdateManifest.Read(path);
                }
                catch (Exception ex)
                {
                    throw new ApplyException("更新包清单无法解析：" + ex.Message);
                }
                if (manifest == null || manifest.Format != UpdateManifest.CurrentFormat) throw new ApplyException("不认识的更新包清单格式");
                _kind = manifest.Kind ?? UpdateManifest.KindFull;
                if (_kind != UpdateManifest.KindFull && _kind != UpdateManifest.KindPatch)
                {
                    throw new ApplyException("不认识的更新包类型：" + _kind);
                }
                if (string.IsNullOrEmpty(manifest.Version)) throw new ApplyException("更新包清单没有版本号");
                if (!string.IsNullOrEmpty(_version) && !string.Equals(_version, manifest.Version, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ApplyException("更新包版本不符：更新源给的是 " + _version + "，包里是 " + manifest.Version);
                }
                _version = manifest.Version;
                if (_kind == UpdateManifest.KindPatch)
                {
                    if (string.IsNullOrEmpty(_options.CurrentVersion)) throw new ApplyException("应用补丁包需要提供当前版本号");
                    if (manifest.From != null && manifest.From.Length > 0 && Array.IndexOf(manifest.From, _options.CurrentVersion) < 0)
                    {
                        throw new ApplyException("这个补丁包不适用于当前版本 " + _options.CurrentVersion);
                    }
                }
                // 任务里没有带规则时才用包里的：主程序最清楚自己的目录里什么不能动，不能被更新包改掉
                if (_options.Rules == null && manifest.Rules != null) _rules = manifest.Rules;
                return manifest;
            }

            /// <summary>包里要安装的文件（相对路径）。没有清单的包按完整包处理，并补写一份清单。</summary>
            private List<string> CollectPackageFiles(UpdateManifestData manifest)
            {
                var files = new List<string>();
                if (manifest != null)
                {
                    int fileCount = manifest.Files != null ? manifest.Files.Length : 0;
                    int deleteCount = manifest.Delete != null ? manifest.Delete.Length : 0;
                    if (fileCount == 0 && (_kind != UpdateManifest.KindPatch || deleteCount == 0))
                    {
                        throw new ApplyException("更新包清单里没有文件");
                    }
                    int index = 0;
                    if (manifest.Files != null)
                    {
                        foreach (UpdateManifestFile file in manifest.Files)
                        {
                            string rel = UpdatePackage.NormalizeEntryName(file.Path);
                            string staged = InstallPath(_staging, rel);
                            if (!File.Exists(staged)) throw new ApplyException("更新包缺少文件：" + rel);
                            if (!string.IsNullOrEmpty(file.Sha256)
                                && !string.Equals(UpdatePackage.Sha256File(staged), file.Sha256, StringComparison.OrdinalIgnoreCase))
                            {
                                throw new ApplyException("更新包里的文件校验失败：" + rel);
                            }
                            files.Add(rel);
                            index++;
                            if (index % 20 == 0) Say(35 + 20 * index / fileCount, "核对文件清单");
                        }
                    }
                }
                else
                {
                    foreach (string file in Directory.GetFiles(_staging, "*", SearchOption.AllDirectories))
                    {
                        files.Add(RelativePath(_staging, file));
                    }
                    files.Sort(StringComparer.OrdinalIgnoreCase);
                    var synthesized = new UpdateManifestData { Format = UpdateManifest.CurrentFormat, Kind = UpdateManifest.KindFull, Version = _version ?? string.Empty, Files = new UpdateManifestFile[files.Count] };
                    for (int i = 0; i < files.Count; i++)
                    {
                        synthesized.Files[i] = new UpdateManifestFile
                        {
                            Path = files[i],
                            Size = new FileInfo(InstallPath(_staging, files[i])).Length,
                            Sha256 = UpdatePackage.Sha256File(InstallPath(_staging, files[i]))
                        };
                    }
                    UpdateManifest.Write(InstallPath(_staging, UpdateManifest.FileName), synthesized);
                }
                // 清单本身也装进去，作为「上次安装了哪些文件、当时是什么内容」的记录
                files.Add(UpdateManifest.FileName);
                return files;
            }

            /// <summary>上一版装了哪些文件（安装目录里的清单）；没有或读不出来返回 null。</summary>
            private Dictionary<string, string> ReadInstalledManifest()
            {
                string path = Target(UpdateManifest.FileName);
                if (!File.Exists(path)) return null;
                try
                {
                    UpdateManifestData installed = UpdateManifest.Read(path);
                    if (installed == null || installed.Files == null) return null;
                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (UpdateManifestFile file in installed.Files)
                    {
                        map[UpdatePackage.NormalizeEntryName(file.Path)] = file.Sha256 ?? string.Empty;
                    }
                    return map;
                }
                catch (Exception)
                {
                    _result.Warnings.Add("上一版的安装清单读不出来，已有的用户可改文件一律保留");
                    return null;
                }
            }

            private bool IsProtected(string rel)
            {
                return UpdateApplyEngine.IsProtected(rel, _rules);
            }

            private bool IsKept(string rel)
            {
                return UpdateApplyEngine.IsKept(rel, _rules);
            }

            /// <summary>
            /// 算出要写的文件和要删的文件。
            /// 用户可改的文件（keepIfModified）只在用户没改过时才覆盖：本地文件的哈希仍等于上一版清单里的哈希才算没改过。
            /// </summary>
            private void Plan(List<string> packageFiles, UpdateManifestData manifest, out List<KeyValuePair<string, string>> writes, out List<string> deletes)
            {
                writes = new List<KeyValuePair<string, string>>();
                deletes = new List<string>();
                Dictionary<string, string> installed = ReadInstalledManifest();
                // 包里每个文件的哈希：内容和本地一样的就不重写，只动真正变化的文件
                var packageHash = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (manifest != null && manifest.Files != null)
                {
                    foreach (UpdateManifestFile file in manifest.Files) packageHash[UpdatePackage.NormalizeEntryName(file.Path)] = file.Sha256 ?? string.Empty;
                }
                var packageSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string rel in packageFiles)
                {
                    if (IsProtected(rel))
                    {
                        _result.Warnings.Add("更新包里带了受保护路径下的文件，已跳过：" + rel);
                        continue;
                    }
                    if (!packageSet.Add(rel)) continue;
                    if (!File.Exists(Target(rel)))
                    {
                        writes.Add(new KeyValuePair<string, string>(rel, InstallPath(_staging, rel)));
                        continue;
                    }
                    if (IsKept(rel) && !Unmodified(rel, installed))
                    {
                        _result.Kept++;
                        continue;
                    }
                    if (Unmodified(rel, packageHash)) continue;
                    writes.Add(new KeyValuePair<string, string>(rel, InstallPath(_staging, rel)));
                }

                if (_kind != UpdateManifest.KindFull)
                {
                    if (manifest != null && manifest.Delete != null)
                    {
                        foreach (string raw in manifest.Delete)
                        {
                            string rel = UpdatePackage.NormalizeEntryName(raw);
                            if (IsProtected(rel) || IsKept(rel))
                            {
                                _result.Warnings.Add("补丁包要删除受保护的文件，已跳过：" + rel);
                                continue;
                            }
                            if (File.Exists(Target(rel))) deletes.Add(rel);
                        }
                    }
                    // 补丁包只列出了变动文件；落盘到安装目录的清单要和旧清单合并，免得下次更新丢掉未变动文件的基线哈希
                    WriteMergedPatchManifest(installed, manifest, deletes);
                    return;
                }

                // 完整包：清掉旧版本遗留的程序文件。候选来自上一版安装清单 + 按扩展名；用户自己的文件不在其中
                var candidates = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                if (installed != null)
                {
                    foreach (string rel in installed.Keys) candidates.Add(rel);
                }
                string[] staleExtensions = _rules.StaleExtensions;
                if (staleExtensions != null && staleExtensions.Length > 0)
                {
                    foreach (string rel in EnumerateProgramFiles(_install, _rules))
                    {
                        if (Array.Exists(staleExtensions, ext => rel.EndsWith(ext, StringComparison.OrdinalIgnoreCase))) candidates.Add(rel);
                    }
                }
                foreach (string rel in candidates)
                {
                    if (packageSet.Contains(rel) || IsProtected(rel) || IsKept(rel)) continue;
                    if (File.Exists(Target(rel))) deletes.Add(rel);
                }
            }

            /// <summary>把旧安装清单和本补丁的增删改合并成一份完整清单，写到暂存区，后面会一并落到安装目录。</summary>
            private void WriteMergedPatchManifest(Dictionary<string, string> installed, UpdateManifestData patch, List<string> deletes)
            {
                var merged = new SortedDictionary<string, UpdateManifestFile>(StringComparer.OrdinalIgnoreCase);
                if (installed != null)
                {
                    foreach (KeyValuePair<string, string> kv in installed)
                    {
                        merged[kv.Key] = new UpdateManifestFile { Path = kv.Key, Sha256 = kv.Value };
                    }
                }
                if (patch != null && patch.Files != null)
                {
                    foreach (UpdateManifestFile file in patch.Files)
                    {
                        string rel = UpdatePackage.NormalizeEntryName(file.Path);
                        merged[rel] = new UpdateManifestFile { Path = rel, Sha256 = file.Sha256, Size = file.Size };
                    }
                }
                foreach (string rel in deletes) merged.Remove(rel);
                var list = new List<UpdateManifestFile>(merged.Values);
                UpdateManifest.Write(InstallPath(_staging, UpdateManifest.FileName), new UpdateManifestData
                {
                    Format = UpdateManifest.CurrentFormat,
                    Kind = UpdateManifest.KindFull,
                    Version = _version ?? string.Empty,
                    Files = list.ToArray(),
                    Rules = patch != null ? patch.Rules : null
                });
            }

            /// <summary>本地文件的哈希仍等于哈希表里记的值。表里没有这个文件视为「改过」。</summary>
            private bool Unmodified(string rel, Dictionary<string, string> hashes)
            {
                string recorded;
                if (hashes == null || !hashes.TryGetValue(rel, out recorded) || string.IsNullOrEmpty(recorded)) return false;
                return string.Equals(recorded, UpdatePackage.Sha256File(Target(rel)), StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
