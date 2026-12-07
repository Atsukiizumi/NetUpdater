using System;
using System.Collections.Generic;

namespace NetUpdater
{
    public sealed class UpdateNote
    {
        public string Version { get; set; }
        public string Notes { get; set; }
    }

    /// <summary>更新源对一次检查的答复：有没有新版本、包在哪。</summary>
    public sealed class UpdateInfo
    {
        /// <summary>patch / full / up_to_date / paused / unsupported。</summary>
        public string Decision { get; set; }

        /// <summary>patch_matched / no_patch / version_unspecified / ahead / current / below_min_supported / app_paused。</summary>
        public string Reason { get; set; }

        public string TargetVersion { get; set; }

        /// <summary>更新包的下载地址：http(s) 地址，或本地 / 共享目录的绝对路径。</summary>
        public string DownloadUrl { get; set; }

        public string Hash { get; set; }

        public string Filename { get; set; }

        public long Size { get; set; }

        public bool ForceUpdate { get; set; }

        public int VersionsBehind { get; set; }

        public List<UpdateNote> Notes { get; } = new List<UpdateNote>();

        /// <summary>更新源给了包：可以更新。</summary>
        public bool IsAvailable
        {
            get { return !string.IsNullOrEmpty(DownloadUrl) && (Decision == UpdateManifest.KindFull || Decision == UpdateManifest.KindPatch); }
        }

        public bool IsPatch
        {
            get { return Decision == UpdateManifest.KindPatch; }
        }

        public string PackageKindText
        {
            get { return IsPatch ? "补丁包" : "完整包"; }
        }

        /// <summary>没有新版本时给用户看的一句话。</summary>
        public string ReasonText
        {
            get
            {
                switch (Reason)
                {
                    case "ahead": return "当前版本比更新服务器上的还新";
                    case "below_min_supported": return "当前版本过低，更新服务器不再为它提供自动更新，请联系管理员获取安装包";
                    case "app_paused": return "更新服务器暂停了本应用的更新分发";
                    default: return "已是最新版本";
                }
            }
        }
    }

    public sealed class UpdateCheckResult
    {
        public bool Succeeded { get; set; }
        public string Error { get; set; }

        /// <summary>更新源那边没有登记这个应用 ID。</summary>
        public bool AppNotRegistered { get; set; }

        public UpdateInfo Info { get; set; }
    }

    public sealed class DownloadProgress
    {
        public long Received { get; set; }
        public long Total { get; set; }

        public int Percent
        {
            get { return Total > 0 ? (int)Math.Min(100, Received * 100 / Total) : 0; }
        }

        public string Text
        {
            get { return UpdateManager.FormatSize(Received) + (Total > 0 ? " / " + UpdateManager.FormatSize(Total) : string.Empty); }
        }
    }
}
