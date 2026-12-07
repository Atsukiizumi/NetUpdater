using System;
using System.IO;
using System.Text;

namespace NetUpdater.Tests
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length >= 2 && args[0] == "--updated")
            {
                // 端到端检查用：充当「更新后重新启动的主程序」，把收到的版本号写进当前目录
                File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "update-restarted.txt"), args[1], Encoding.UTF8);
                return 0;
            }
            Console.OutputEncoding = Encoding.UTF8;
            return SelfTest.Run(args);
        }
    }
}
