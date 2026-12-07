using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace NetUpdater.Tools
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            return ToolApplication.Run(args);
        }
    }

    /// <summary>命令行工具的入口。公开成静态方法，宿主程序的开发工具可以直接调用（不用再启动一个进程）。</summary>
    public static class ToolApplication
    {
        public static string Version
        {
            get { return typeof(ToolApplication).Assembly.GetName().Version.ToString(3); }
        }

        public static int Run(string[] args)
        {
            args = args ?? new string[0];
            if (args.Length == 0)
            {
                PrintUsage();
                return 1;
            }
            string[] rest = new string[args.Length - 1];
            Array.Copy(args, 1, rest, 0, rest.Length);
            switch (args[0].ToLowerInvariant())
            {
                case "pack": return PackCommand.Run(rest);
                case "publish": return PublishCommand.Run(rest);
                case "manifest": return ManifestCommand.Run(rest);
                case "verify": return VerifyCommand.Run(rest);
                case "apply": return ApplyCommand.Run(rest);
                case "help":
                case "--help":
                case "-h":
                    PrintUsage();
                    return 0;
                case "--version":
                case "-v":
                case "version":
                    Console.WriteLine("NetUpdater.Tools " + Version);
                    return 0;
                default:
                    Console.WriteLine("不认识的命令：" + args[0]);
                    PrintUsage();
                    return 1;
            }
        }

        public static void PrintUsage()
        {
            Console.WriteLine("用法: NetUpdater.Tools <命令> [参数]");
            Console.WriteLine();
            Console.WriteLine("  pack <程序目录> <输出.zip> [--version x.y.z] [--main-exe 程序.exe]");
            Console.WriteLine("       [--base <旧版本目录>] [--from-version x.y.z[,x.y.z]] [--rules <规则.json>]");
            Console.WriteLine("       [--exclude-dir 目录名]... [--exclude-ext .扩展名]... [--exclude-file 文件名]...");
            Console.WriteLine("      把程序目录打成更新包。给了 --base 就打补丁包（只含相对旧版本变化的文件）。");
            Console.WriteLine();
            Console.WriteLine("  publish <包.zip> --server <后台地址> --app-id <应用ID> [--version x.y.z] [--type full|patch]");
            Console.WriteLine("       [--from-version x.y.z] [--changelog 文字 | --notes 文件] [--force]");
            Console.WriteLine("       [--user 用户名 (--password 密码 | --password-env 变量名)] | [--token 令牌]");
            Console.WriteLine("      把更新包发布到更新后台。密码可以用环境变量 NETUPDATER_PASSWORD。");
            Console.WriteLine();
            Console.WriteLine("  manifest add <清单.json> --package <包.zip> [--url 下载地址] [--version x.y.z] [--kind full|patch]");
            Console.WriteLine("       [--from-version x.y.z[,x.y.z]] [--notes 文字 | --notes-file 文件] [--force] [--no-latest]");
            Console.WriteLine("  manifest show <清单.json>");
            Console.WriteLine("      维护静态清单文件（配合静态清单更新源使用）。");
            Console.WriteLine();
            Console.WriteLine("  verify <包.zip>");
            Console.WriteLine("      校验更新包：清单能读、文件齐全、哈希一致、没有危险的路径。");
            Console.WriteLine();
            Console.WriteLine("  apply <包.zip> --install <目录> [--work <目录>] [--rules <规则.json>]");
            Console.WriteLine("       [--sha256 哈希] [--current x.y.z] [--version x.y.z] [--dry-run]");
            Console.WriteLine("      在当前进程里安装一个更新包（先退出目标程序）。--dry-run 只列出要写 / 要删的文件。");
        }
    }

    internal static class ToolHelpers
    {
        /// <summary>命令行上没给的数组选项保持 null，让打包逻辑用默认值。</summary>
        public static string[] OrNull(string[] values)
        {
            return values == null || values.Length == 0 ? null : values;
        }

        public static ApplyRules ReadRules(string path)
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) throw new FileNotFoundException("找不到规则文件：" + full);
            return Json.ReadFile<ApplyRules>(full) ?? ApplyRules.CreateDefault();
        }

        /// <summary>退出码约定：2 是用法错误，1 是执行失败。</summary>
        public static int Usage(string text)
        {
            Console.WriteLine(text);
            return 2;
        }

        public static int Fail(string message)
        {
            Console.WriteLine(message);
            return 1;
        }

        public static string ReadTextFile(string path)
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) throw new FileNotFoundException("找不到文件：" + full);
            return File.ReadAllText(full);
        }

        /// <summary>程序自己所在的目录；工具不能把更新装到这里（会把正在运行的自己替换掉）。</summary>
        public static string OwnDirectory()
        {
            try
            {
                return Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName);
            }
            catch
            {
                return null;
            }
        }
    }
}
