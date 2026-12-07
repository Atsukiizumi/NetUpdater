using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace NetUpdater
{
    /// <summary>
    /// 更新任务：主程序交给更新器的全部输入。主程序把它写成 JSON 文件，用 NetUpdater.exe apply --job 启动更新器；
    /// 任何语言写的程序都可以直接生成这个文件，不需要引用 NetUpdater 的库。
    /// 路径都写绝对路径。
    /// </summary>
    [DataContract]
    public sealed class UpdateJob
    {
        public const string FileName = "update-job.json";
        /// <summary>当前的任务文件格式版本。</summary>
        public const int CurrentFormat = 1;

        [DataMember(Name = "format")]
        public int Format { get; set; } = CurrentFormat;

        /// <summary>程序名称，只用在更新器窗口的标题上。</summary>
        [DataMember(Name = "app", EmitDefaultValue = false)]
        public string AppName { get; set; }

        [DataMember(Name = "install")]
        public string InstallDirectory { get; set; }

        [DataMember(Name = "package")]
        public string PackagePath { get; set; }

        /// <summary>暂存和备份的根目录。</summary>
        [DataMember(Name = "work")]
        public string WorkDirectory { get; set; }

        /// <summary>更新源给的 SHA256；为空则不校验整个包。</summary>
        [DataMember(Name = "sha256", EmitDefaultValue = false)]
        public string ExpectedSha256 { get; set; }

        [DataMember(Name = "currentVersion", EmitDefaultValue = false)]
        public string CurrentVersion { get; set; }

        [DataMember(Name = "version", EmitDefaultValue = false)]
        public string TargetVersion { get; set; }

        /// <summary>安装规则；为 null 时用更新包清单里的规则。</summary>
        [DataMember(Name = "rules", EmitDefaultValue = false)]
        public ApplyRules Rules { get; set; }

        /// <summary>更新完成后重新启动的程序：相对安装目录的文件名或绝对路径；为空则不重启。</summary>
        [DataMember(Name = "restart", EmitDefaultValue = false)]
        public string RestartFileName { get; set; }

        /// <summary>重启参数，{version} 会换成新版本号。</summary>
        [DataMember(Name = "restartArgs", EmitDefaultValue = false)]
        public string RestartArguments { get; set; }

        /// <summary>更新器开始替换前要等待退出的进程号（主程序自己的 pid）。</summary>
        [DataMember(Name = "waitPid", EmitDefaultValue = false)]
        public int WaitProcessId { get; set; }

        [DataMember(Name = "dryRun")]
        public bool DryRun { get; set; }

        public ApplyOptions ToApplyOptions()
        {
            return new ApplyOptions
            {
                InstallDirectory = InstallDirectory,
                PackagePath = PackagePath,
                WorkDirectory = WorkDirectory,
                ExpectedSha256 = ExpectedSha256,
                CurrentVersion = CurrentVersion,
                TargetVersion = TargetVersion,
                Rules = Rules,
                DryRun = DryRun
            };
        }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            // 手写的任务文件可以不写 format，按当前格式处理
            Format = CurrentFormat;
        }

        public void Save(string path)
        {
            Json.WriteFile(path, this);
        }

        public static UpdateJob Load(string path)
        {
            try
            {
                return Json.ReadFile<UpdateJob>(path);
            }
            catch (Exception ex)
            {
                throw new System.IO.InvalidDataException("更新任务文件无法解析：" + path + "（" + ex.Message + "）", ex);
            }
        }
    }
}
