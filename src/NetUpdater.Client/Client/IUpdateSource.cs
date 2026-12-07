using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NetUpdater
{
    /// <summary>更新源：告诉主程序有没有新版本、更新包在哪。自带 GinUpdateAdminSource（更新后台）和 ManifestUpdateSource（静态清单文件）。</summary>
    public interface IUpdateSource
    {
        Task<UpdateCheckResult> CheckAsync(UpdateCheckContext context);
    }

    /// <summary>一次检查的输入：主程序的配置和一个配好代理、超时、请求头的 HttpClient。</summary>
    public sealed class UpdateCheckContext
    {
        public UpdateCheckContext(UpdateOptions options, HttpClient http, bool includeCurrentVersion, CancellationToken cancellationToken)
        {
            Options = options;
            Http = http;
            IncludeCurrentVersion = includeCurrentVersion;
            CancellationToken = cancellationToken;
        }

        public UpdateOptions Options { get; }

        public HttpClient Http { get; }

        public string AppId
        {
            get { return (Options.AppId ?? string.Empty).Trim(); }
        }

        public string CurrentVersion
        {
            get { return (Options.CurrentVersion ?? string.Empty).Trim(); }
        }

        /// <summary>
        /// false 表示不告诉更新源当前版本、直接要完整包。后台给的是补丁包、但补丁不适用于当前版本时用它再问一次。
        /// </summary>
        public bool IncludeCurrentVersion { get; }

        public CancellationToken CancellationToken { get; }

        public bool IsNewerThanCurrent(string version)
        {
            return VersionMath.Compare((version ?? string.Empty).Trim(), CurrentVersion) > 0;
        }
    }
}
