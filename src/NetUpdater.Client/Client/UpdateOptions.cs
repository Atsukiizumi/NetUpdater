using System;
using System.Net.Http;

namespace NetUpdater
{
    /// <summary>主程序怎么检查和安装更新。</summary>
    public sealed class UpdateOptions
    {
        /// <summary>程序名称：决定工作目录的文件夹名，也显示在更新器窗口的标题上。为空时用主程序的文件名。</summary>
        public string AppName { get; set; }

        /// <summary>在更新源那边登记的应用 ID。</summary>
        public string AppId { get; set; }

        public string CurrentVersion { get; set; }

        /// <summary>程序所在目录。为空时取主程序所在目录。</summary>
        public string InstallDirectory { get; set; }

        /// <summary>更新器的暂存、下载和备份目录。为空时是 %LOCALAPPDATA%\&lt;程序名称&gt;\Update。</summary>
        public string WorkDirectory { get; set; }

        /// <summary>更新器的文件名，和主程序放在同一目录。默认 NetUpdater.exe。</summary>
        public string UpdaterFileName { get; set; } = UpdateManager.DefaultUpdaterFileName;

        /// <summary>更新完成后要不要重新启动主程序。</summary>
        public bool RestartAfterUpdate { get; set; } = true;

        /// <summary>重新启动哪个程序：相对安装目录的文件名或绝对路径。为空时用主程序自己的文件名（例如主程序是 32 位启动器时在这里指定它）。</summary>
        public string RestartFileName { get; set; }

        /// <summary>重启参数，{version} 会换成新版本号。</summary>
        public string RestartArguments { get; set; } = "--updated {version}";

        /// <summary>安装规则：哪些路径不能动、哪些文件用户改过就保留。为空时用更新包清单里的规则。</summary>
        public ApplyRules Rules { get; set; }

        /// <summary>更新源：更新后台、静态清单文件，或自己实现的 IUpdateSource。</summary>
        public IUpdateSource Source { get; set; }

        /// <summary>检查更新（请求头到齐）的超时。下载另算，见 DownloadTimeout。</summary>
        public TimeSpan CheckTimeout { get; set; } = TimeSpan.FromSeconds(8);

        /// <summary>下载更新包的总超时。</summary>
        public TimeSpan DownloadTimeout { get; set; } = TimeSpan.FromMinutes(30);

        /// <summary>HTTP 请求走不走系统代理。更新服务器一般在内网，默认不走。</summary>
        public bool UseProxy { get; set; }

        /// <summary>给每个 HTTP 请求加请求头之类的定制（例如带 token）。</summary>
        public Action<HttpRequestMessage> ConfigureRequest { get; set; }
    }
}
