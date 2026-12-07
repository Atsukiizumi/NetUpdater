using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace NetUpdater
{
    /// <summary>
    /// 安装规则：安装目录里哪些路径永远不动、哪些文件只在用户没改过时才覆盖、完整包要不要清理旧版本遗留的文件。
    /// 由主程序在更新任务（UpdateJob）里传给更新器；更新包的清单里也可以带一份，任务里没有规则时用它。
    /// </summary>
    [DataContract]
    public sealed class ApplyRules
    {
        public const int DefaultKeepBackups = 3;

        public ApplyRules()
        {
            KeepBackups = DefaultKeepBackups;
        }

        /// <summary>
        /// 受保护的路径（相对安装目录，/ 分隔，不区分大小写）：可以是顶层目录（Data）、嵌套目录（plugins/userdata）或单个文件（settings.json）。
        /// 其下的文件永远不会被覆盖或删除，更新包里带了也跳过。
        /// </summary>
        [DataMember(Name = "protect", EmitDefaultValue = false)]
        public string[] ProtectedPaths { get; set; }

        /// <summary>
        /// 用户可能改过的文件的通配符（如 plugins/*/templates/**）：* 匹配一级目录内的任意字符，** 跨目录。
        /// 安装目录里已有、且内容与上一版安装清单记录的不一致的，不覆盖也不删除；没改过的照常更新。
        /// </summary>
        [DataMember(Name = "keepIfModified", EmitDefaultValue = false)]
        public string[] KeepIfModifiedPatterns { get; set; }

        /// <summary>
        /// 安装完整包时，目录里已有、包里没有、扩展名在此列表中的文件视为旧版本遗留，会被清理（如 .dll、.exe、.pdb、.config）。
        /// 不填则不按扩展名清理，只清理上一版安装清单里有、新版没有的文件。
        /// </summary>
        [DataMember(Name = "staleExtensions", EmitDefaultValue = false)]
        public string[] StaleExtensions { get; set; }

        /// <summary>备份保留份数；0 表示全部保留。</summary>
        [DataMember(Name = "keepBackups")]
        public int KeepBackups { get; set; }

        public static ApplyRules CreateDefault()
        {
            return new ApplyRules();
        }

        public ApplyRules Clone()
        {
            return new ApplyRules
            {
                ProtectedPaths = Clone(ProtectedPaths),
                KeepIfModifiedPatterns = Clone(KeepIfModifiedPatterns),
                StaleExtensions = Clone(StaleExtensions),
                KeepBackups = KeepBackups
            };
        }

        private static string[] Clone(string[] items)
        {
            return items == null ? null : (string[])items.Clone();
        }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            // DataContractJsonSerializer 不调用构造函数，默认值要在这里补
            KeepBackups = DefaultKeepBackups;
        }
    }

    /// <summary>一次更新需要的全部输入。路径都用绝对路径（提权后环境变量可能不一样，不能靠相对路径）。</summary>
    public sealed class ApplyOptions
    {
        public string InstallDirectory { get; set; }
        public string PackagePath { get; set; }
        /// <summary>更新源给的 SHA256；为空则不校验。</summary>
        public string ExpectedSha256 { get; set; }
        public string CurrentVersion { get; set; }
        public string TargetVersion { get; set; }
        /// <summary>暂存和备份的根目录。放在用户目录下：程序目录可能只读，更新器也不能在要替换的目录里运行。</summary>
        public string WorkDirectory { get; set; }
        /// <summary>安装规则；为 null 时用更新包清单里的规则，清单里也没有就用默认规则。</summary>
        public ApplyRules Rules { get; set; }
        /// <summary>只算出要写 / 要删的文件，不动安装目录。</summary>
        public bool DryRun { get; set; }
    }

    public sealed class ApplyException : Exception
    {
        public ApplyException(string message) : base(message) { }
    }
}
