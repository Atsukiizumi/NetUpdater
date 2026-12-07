using System;
using System.IO;
using System.Threading;

namespace NetUpdater.Tools
{
    /// <summary>
    /// publish：把更新包发布到更新后台。
    /// 密码建议用 --password-env 或环境变量 NETUPDATER_PASSWORD，不要写在命令行里。
    /// </summary>
    internal static class PublishCommand
    {
        private const string PasswordEnvironment = "NETUPDATER_PASSWORD";
        private const string Usage =
            "用法: publish <包.zip> --server <后台地址> --app-id <应用ID> [--version x.y.z] [--type full|patch] [--from-version x.y.z]\n" +
            "           [--changelog 文字 | --notes 文件] [--force] [--user 用户名 (--password 密码 | --password-env 变量名)] | [--token 令牌]";

        public static int Run(string[] args)
        {
            CommandLine commandLine = CommandLine.Parse(args);
            if (commandLine.Count < 1 || commandLine.Has("help")) return ToolHelpers.Usage(Usage);
            string zip = Path.GetFullPath(commandLine.Argument(0));
            string server = (commandLine.Option("server") ?? string.Empty).TrimEnd('/');
            string appId = commandLine.Option("app-id");
            if (!File.Exists(zip)) return ToolHelpers.Usage("找不到更新包：" + zip);
            if (server.Length == 0) return ToolHelpers.Usage("缺少 --server（更新后台地址，如 http://服务器:端口）");
            if (string.IsNullOrEmpty(appId)) return ToolHelpers.Usage("缺少 --app-id（在更新后台「应用」页复制应用 ID）");

            var options = new PublishOptions
            {
                ServerUrl = server,
                AppId = appId,
                PackagePath = zip,
                Version = commandLine.Option("version"),
                Type = commandLine.Option("type"),
                FromVersions = ToolHelpers.OrNull(UpdatePackager.SplitVersions(commandLine.Option("from-version"))),
                Force = commandLine.Has("force"),
                Token = commandLine.Option("token")
            };
            try
            {
                string notesFile = commandLine.Option("notes");
                options.Changelog = notesFile != null ? ToolHelpers.ReadTextFile(notesFile) : commandLine.Option("changelog") ?? string.Empty;

                if (string.IsNullOrEmpty(options.Token))
                {
                    options.Username = commandLine.Option("user");
                    if (string.IsNullOrEmpty(options.Username)) return ToolHelpers.Usage("需要登录：给 --user 和密码（--password / --password-env），或给 --token");
                    string password = commandLine.Option("password");
                    string environmentName = commandLine.Option("password-env");
                    if (string.IsNullOrEmpty(password) && !string.IsNullOrEmpty(environmentName)) password = Environment.GetEnvironmentVariable(environmentName);
                    if (string.IsNullOrEmpty(password)) password = Environment.GetEnvironmentVariable(PasswordEnvironment);
                    if (string.IsNullOrEmpty(password))
                    {
                        return ToolHelpers.Usage("没有给密码：用 --password、--password-env 变量名，或设置环境变量 " + PasswordEnvironment);
                    }
                    options.Password = password;
                    Console.WriteLine("登录 " + server + " …");
                }

                PublishResult result = PublishAsync(options).GetAwaiter().GetResult();
                if (!result.Succeeded) return ToolHelpers.Fail("发布失败：" + result.Error);
                Console.WriteLine("已发布 " + result.Version + "（" + (result.Type == UpdateManifest.KindPatch ? "补丁包" : "完整包") + (options.Force ? "，必须更新" : string.Empty)
                    + "）→ " + server + result.Endpoint);
                Console.WriteLine("  " + result.Response);
                return 0;
            }
            catch (Exception ex)
            {
                return ToolHelpers.Fail("发布失败：" + ex.Message);
            }
        }

        private static System.Threading.Tasks.Task<PublishResult> PublishAsync(PublishOptions options)
        {
            return UpdatePublisher.PublishAsync(options, CancellationToken.None);
        }
    }
}
