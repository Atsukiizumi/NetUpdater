using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.Serialization;

namespace NetUpdater
{
    /// <summary>更新包（zip 根目录）里的清单文件。完整包和补丁包都带。</summary>
    public static class UpdateManifest
    {
        public const string FileName = "update-manifest.json";
        public const string KindFull = "full";
        public const string KindPatch = "patch";
        public const int CurrentFormat = 1;

        public static UpdateManifestData Read(string path)
        {
            return Json.ReadFile<UpdateManifestData>(path);
        }

        /// <summary>从 zip 里读清单；没有清单（比如手工压的包）返回 null。</summary>
        public static UpdateManifestData ReadFromZip(string zipPath)
        {
            using (ZipArchive zip = ZipFile.OpenRead(zipPath))
            {
                ZipArchiveEntry entry = zip.GetEntry(FileName);
                if (entry == null) return null;
                using (var stream = entry.Open())
                {
                    return Json.Read<UpdateManifestData>(stream);
                }
            }
        }

        public static void Write(string path, UpdateManifestData manifest)
        {
            Json.WriteFile(path, manifest);
        }

        public static string ToJson(UpdateManifestData manifest)
        {
            return Json.ToJson(manifest);
        }

        public static ApplyRecord ReadRecord(string path)
        {
            return Json.ReadFile<ApplyRecord>(path);
        }

        public static void WriteRecord(string path, ApplyRecord record)
        {
            Json.WriteFile(path, record);
        }
    }

    [DataContract]
    public sealed class UpdateManifestData
    {
        /// <summary>清单格式版本，目前是 1。</summary>
        [DataMember(Name = "format")]
        public int Format { get; set; }

        /// <summary>full = 完整包；patch = 补丁包（只含变化的文件）。</summary>
        [DataMember(Name = "kind")]
        public string Kind { get; set; }

        [DataMember(Name = "version")]
        public string Version { get; set; }

        /// <summary>补丁包适用的起始版本。</summary>
        [DataMember(Name = "from", EmitDefaultValue = false)]
        public string[] From { get; set; }

        /// <summary>补丁包要删除的文件（相对安装目录，用 / 分隔）。</summary>
        [DataMember(Name = "delete", EmitDefaultValue = false)]
        public string[] Delete { get; set; }

        [DataMember(Name = "files")]
        public UpdateManifestFile[] Files { get; set; }

        /// <summary>打包时写入的安装规则；更新任务里没有带规则时，更新器用它。</summary>
        [DataMember(Name = "rules", EmitDefaultValue = false)]
        public ApplyRules Rules { get; set; }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            // 手写的清单可以不写 format，按当前格式处理
            Format = UpdateManifest.CurrentFormat;
        }
    }

    [DataContract]
    public sealed class UpdateManifestFile
    {
        [DataMember(Name = "path")]
        public string Path { get; set; }

        [DataMember(Name = "sha256", EmitDefaultValue = false)]
        public string Sha256 { get; set; }

        [DataMember(Name = "size")]
        public long Size { get; set; }
    }

    /// <summary>一次更新的备份记录：回滚和排查时用。</summary>
    [DataContract]
    public sealed class ApplyRecord
    {
        [DataMember(Name = "fromVersion", EmitDefaultValue = false)]
        public string FromVersion { get; set; }

        [DataMember(Name = "toVersion", EmitDefaultValue = false)]
        public string ToVersion { get; set; }

        [DataMember(Name = "time")]
        public string Time { get; set; }

        /// <summary>被覆盖的旧文件（已备份）。</summary>
        [DataMember(Name = "replaced", EmitDefaultValue = false)]
        public string[] Replaced { get; set; }

        /// <summary>被删除的旧文件（已备份）。</summary>
        [DataMember(Name = "deleted", EmitDefaultValue = false)]
        public string[] Deleted { get; set; }

        /// <summary>本次新写入、之前不存在的文件。</summary>
        [DataMember(Name = "added", EmitDefaultValue = false)]
        public string[] Added { get; set; }
    }
}
