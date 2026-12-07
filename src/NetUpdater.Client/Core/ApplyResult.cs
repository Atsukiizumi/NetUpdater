using System.Collections.Generic;
using System.Runtime.Serialization;

namespace NetUpdater
{
    /// <summary>一次更新（或试运行）的结果。</summary>
    [DataContract]
    public sealed class ApplyResult
    {
        [DataMember(Name = "ok")]
        public bool Success { get; set; }

        [DataMember(Name = "error", EmitDefaultValue = false)]
        public string Error { get; set; }

        /// <summary>失败时停在哪一步。</summary>
        [DataMember(Name = "stage", EmitDefaultValue = false)]
        public string Stage { get; set; }

        [DataMember(Name = "version", EmitDefaultValue = false)]
        public string TargetVersion { get; set; }

        [DataMember(Name = "kind", EmitDefaultValue = false)]
        public string Kind { get; set; }

        /// <summary>被覆盖的旧文件数。</summary>
        [DataMember(Name = "replaced")]
        public int Replaced { get; set; }

        [DataMember(Name = "added")]
        public int Added { get; set; }

        [DataMember(Name = "deleted")]
        public int Deleted { get; set; }

        /// <summary>安装目录里已有、因为被用户改过而没有覆盖的文件数。</summary>
        [DataMember(Name = "kept")]
        public int Kept { get; set; }

        [DataMember(Name = "backup", EmitDefaultValue = false)]
        public string BackupDirectory { get; set; }

        [DataMember(Name = "warnings", EmitDefaultValue = false)]
        public List<string> Warnings { get; } = new List<string>();

        /// <summary>试运行时：将要写入的文件。</summary>
        [DataMember(Name = "planWrites", EmitDefaultValue = false)]
        public string[] PlanWrites { get; set; }

        /// <summary>试运行时：将要删除的文件。</summary>
        [DataMember(Name = "planDeletes", EmitDefaultValue = false)]
        public string[] PlanDeletes { get; set; }

        [DataMember(Name = "dryRun")]
        public bool DryRun { get; set; }
    }
}
