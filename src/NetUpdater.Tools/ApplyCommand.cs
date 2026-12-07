using System;
using System.IO;

namespace NetUpdater.Tools
{
    /// <summary>apply：在当前进程里安装一个更新包，手工验证或脚本里用。正式的自动更新走 NetUpdater.exe。</summary>
    internal static class ApplyCommand
    {
        private const string Usage =
            "用法: apply <包.zip> --install <目录> [--work <目录>] [--rules <规则.json>]\n" +
            "                    [--sha256 哈希] [--current x.y.z] [--version x.y.z] [--dry-run]";

        public static int Run(string[] args)
        {
            CommandLine commandLine = CommandLine.Parse(args);
            if (commandLine.Count < 1 || commandLine.Has("help")) return ToolHelpers.Usage(Usage);
            string zip = Path.GetFullPath(commandLine.Argument(0));
            string install = commandLine.Option("install");
            if (!File.Exists(zip)) return ToolHelpers.Usage("找不到更新包：" + zip);
            if (string.IsNullOrEmpty(install)) return ToolHelpers.Usage("缺少 --install（要安装到的程序目录）");
            install = UpdateApplyEngine.NormalizeDirectory(install);
            string own = ToolHelpers.OwnDirectory();
            if (own != null && string.Equals(install, UpdateApplyEngine.NormalizeDirectory(own), StringComparison.OrdinalIgnoreCase))
            {
                return ToolHelpers.Fail("不能把更新装到工具自己所在的目录（会替换正在运行的程序）。请从别的目录运行。");
            }

            var options = new ApplyOptions
            {
                InstallDirectory = install,
                PackagePath = zip,
                ExpectedSha256 = commandLine.Option("sha256"),
                CurrentVersion = commandLine.Option("current"),
                TargetVersion = commandLine.Option("version"),
                WorkDirectory = commandLine.Option("work")
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetUpdater", "Manual"),
                DryRun = commandLine.Has("dry-run")
            };
            try
            {
                if (!string.IsNullOrEmpty(commandLine.Option("rules"))) options.Rules = ToolHelpers.ReadRules(commandLine.Option("rules"));
            }
            catch (Exception ex)
            {
                return ToolHelpers.Fail(ex.Message);
            }

            string lastStage = null;
            ApplyResult result = UpdateApplyEngine.Apply(options, (percent, stage) =>
            {
                if (string.Equals(stage, lastStage, StringComparison.Ordinal)) return;
                lastStage = stage;
                Console.WriteLine("  " + percent.ToString().PadLeft(3) + "%  " + stage);
            });
            if (result.DryRun)
            {
                Console.WriteLine("试运行（没有改动任何文件）：版本 " + result.TargetVersion + "，" + (result.Kind == UpdateManifest.KindPatch ? "补丁包" : "完整包"));
                PrintList("将要写入", result.PlanWrites);
                PrintList("将要删除", result.PlanDeletes);
                if (result.Kept > 0) Console.WriteLine("  被用户改过、保留不动：" + result.Kept + " 个");
            }
            else if (result.Success)
            {
                Console.WriteLine("已更新到 " + result.TargetVersion + "（" + (result.Kind == UpdateManifest.KindPatch ? "补丁包" : "完整包") + "）");
                Console.WriteLine("  替换 " + result.Replaced + "，新增 " + result.Added + "，删除 " + result.Deleted
                    + (result.Kept > 0 ? "，被用户改过而保留 " + result.Kept : string.Empty));
                if (!string.IsNullOrEmpty(result.BackupDirectory)) Console.WriteLine("  备份 " + result.BackupDirectory);
            }
            else
            {
                Console.WriteLine("更新失败（" + (result.Stage ?? "准备阶段") + "）：" + result.Error);
            }
            foreach (string warning in result.Warnings) Console.WriteLine("  注意：" + warning);
            return result.Success ? 0 : 1;
        }

        private static void PrintList(string title, string[] items)
        {
            if (items == null || items.Length == 0)
            {
                Console.WriteLine("  " + title + "：无");
                return;
            }
            Console.WriteLine("  " + title + "（" + items.Length + "）");
            foreach (string item in items) Console.WriteLine("    " + item);
        }
    }
}
