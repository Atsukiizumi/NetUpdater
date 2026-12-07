using System;
using System.IO;

namespace NetUpdater.Tools
{
    /// <summary>pack：把程序目录打成更新包（zip + 清单）。</summary>
    internal static class PackCommand
    {
        private const string Usage =
            "用法: pack <程序目录> <输出.zip> [--version x.y.z] [--main-exe 程序.exe]\n" +
            "           [--base <旧版本程序目录>] [--from-version x.y.z[,x.y.z]] [--rules <规则.json>]\n" +
            "           [--exclude-dir 目录名]... [--exclude-ext .扩展名]... [--exclude-file 文件名]...";

        public static int Run(string[] args)
        {
            CommandLine commandLine = CommandLine.Parse(args);
            if (commandLine.Count < 2 || commandLine.Has("help")) return ToolHelpers.Usage(Usage);
            var options = new PackOptions
            {
                SourceDirectory = commandLine.Argument(0),
                OutputPath = commandLine.Argument(1),
                Version = commandLine.Option("version"),
                MainExeFileName = commandLine.Option("main-exe"),
                BaseDirectory = commandLine.Option("base"),
                FromVersion = commandLine.Option("from-version"),
                ExcludedDirectories = ToolHelpers.OrNull(commandLine.Options("exclude-dir")),
                ExcludedExtensions = ToolHelpers.OrNull(commandLine.Options("exclude-ext")),
                ExcludedFileNames = ToolHelpers.OrNull(commandLine.Options("exclude-file"))
            };
            string rulesFile = commandLine.Option("rules");
            try
            {
                if (!string.IsNullOrEmpty(rulesFile)) options.Rules = ToolHelpers.ReadRules(rulesFile);
                PackResult result = UpdatePackager.Pack(options);
                if (result.NoChanges)
                {
                    Console.WriteLine("和旧版本没有差异，不需要打补丁包。");
                    return 3;
                }
                bool patch = result.Kind == UpdateManifest.KindPatch;
                Console.WriteLine((patch ? "补丁包" : "完整包") + " " + Path.GetFileName(result.OutputPath));
                Console.WriteLine("  版本 " + result.Version + (patch ? "，适用起始版本 " + string.Join(", ", result.FromVersions) : string.Empty));
                Console.WriteLine("  文件 " + result.FileCount + " 个" + (result.DeleteCount > 0 ? "，删除 " + result.DeleteCount + " 个" : string.Empty)
                    + "，解压后 " + UpdateManager.FormatSize(result.UncompressedSize) + "，包大小 " + UpdateManager.FormatSize(result.PackageSize));
                Console.WriteLine("  SHA256 " + result.Sha256);
                return 0;
            }
            catch (Exception ex)
            {
                return ToolHelpers.Fail("打包失败：" + ex.Message);
            }
        }
    }
}
