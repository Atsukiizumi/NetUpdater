using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace NetUpdater.Updater
{
    /// <summary>
    /// 独立更新器的入口。由主程序在退出前启动，等主程序退出后替换安装目录里的文件，再重新启动主程序。
    /// 用法：
    ///   NetUpdater.exe apply --job 任务.json [--headless] [--result 结果文件]
    ///   NetUpdater.exe apply --install 安装目录 --package 更新包.zip [--work 工作目录] [--rules 规则.json]
    ///       [--sha256 期望的哈希] [--current 当前版本] [--version 目标版本] [--pid 主程序进程号]
    ///       [--restart 要重新启动的程序] [--restart-args=参数] [--app 名称] [--dry-run] [--headless] [--result 结果文件]
    /// --headless 不显示窗口，只把结果写到 --result 指定的文件（自动化用）。
    /// 退出码：0 成功；1 失败；2 参数错误；3 主程序在 60 秒内没有退出。
    /// </summary>
    internal static class Program
    {
        private const int ExitOk = 0;
        private const int ExitFailed = 1;
        private const int ExitUsage = 2;
        private const int ExitHostNotExited = 3;
        private const int HostExitTimeoutMs = 60000;
        private const int AttachParentProcess = -1;

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int processId);

        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            CommandLine commandLine = CommandLine.Parse(args);
            bool headless = commandLine.Has("headless");
            // 从命令行启动时把输出接到它的控制台；由主程序启动时没有控制台，接不上就算了
            bool console = TryAttachConsole();
            string resultFile = commandLine.Option("result");
            string jobFile = commandLine.Option("job");

            if (args.Length == 1 && (args[0] == "--version" || args[0] == "-v"))
            {
                Say("NetUpdater 更新器 " + typeof(Program).Assembly.GetName().Version.ToString(3), console, false);
                return ExitOk;
            }

            UpdateJob job;
            try
            {
                job = BuildJob(commandLine, jobFile);
            }
            catch (Exception ex)
            {
                return Fail("参数有问题：" + ex.Message, resultFile, headless, console);
            }
            if (job == null)
            {
                return Fail("参数不完整。", resultFile, headless, console);
            }

            string problem = WaitForHost(job);
            if (problem != null)
            {
                if (!headless) MessageBox.Show(problem, "更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return Fail(problem, resultFile, true, console, ExitHostNotExited);
            }

            if (headless)
            {
                ApplyResult result = UpdateApplyEngine.Apply(job.ToApplyOptions(), null);
                if (result.Success)
                {
                    string restartError = Restart(job, result);
                    if (restartError != null)
                    {
                        result.Success = false;
                        result.Error = restartError;
                    }
                }
                WriteResult(resultFile, result);
                if (string.IsNullOrEmpty(resultFile) && console) Say(Describe(result), console, true);
                return result.Success ? ExitOk : ExitFailed;
            }

            Application.Run(new UpdaterForm(job, resultFile));
            return UpdaterForm.ExitCode;
        }

        /// <summary>--job 给了就读任务文件；否则从命令行选项拼一个任务。都缺必要参数时返回 null。</summary>
        private static UpdateJob BuildJob(CommandLine commandLine, string jobFile)
        {
            if (!string.Equals(commandLine.Argument(0), "apply", StringComparison.OrdinalIgnoreCase)) return null;
            if (!string.IsNullOrEmpty(jobFile))
            {
                UpdateJob job = UpdateJob.Load(Path.GetFullPath(jobFile));
                // 任务是一次性的：读完就删，工作目录里不留东西
                try { File.Delete(Path.GetFullPath(jobFile)); } catch { }
                if (string.IsNullOrWhiteSpace(job.InstallDirectory) || string.IsNullOrWhiteSpace(job.PackagePath) || string.IsNullOrWhiteSpace(job.WorkDirectory))
                {
                    throw new InvalidDataException("任务文件里缺少 install、package 或 work");
                }
                return job;
            }
            string install = commandLine.Option("install"), package = commandLine.Option("package");
            if (string.IsNullOrEmpty(install) || string.IsNullOrEmpty(package)) return null;
            var built = new UpdateJob
            {
                AppName = commandLine.Option("app"),
                InstallDirectory = Path.GetFullPath(install),
                PackagePath = Path.GetFullPath(package),
                WorkDirectory = string.IsNullOrEmpty(commandLine.Option("work"))
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetUpdater", "Manual")
                    : Path.GetFullPath(commandLine.Option("work")),
                ExpectedSha256 = commandLine.Option("sha256"),
                CurrentVersion = commandLine.Option("current"),
                TargetVersion = commandLine.Option("version"),
                RestartFileName = commandLine.Option("restart"),
                RestartArguments = commandLine.Option("restart-args"),
                DryRun = commandLine.Has("dry-run")
            };
            int pid;
            if (int.TryParse(commandLine.Option("pid"), out pid) && pid > 0) built.WaitProcessId = pid;
            string rulesFile = commandLine.Option("rules");
            if (!string.IsNullOrEmpty(rulesFile)) built.Rules = Json.ReadFile<ApplyRules>(Path.GetFullPath(rulesFile));
            return built;
        }

        /// <summary>等主程序退出：它还在运行时安装目录里的 exe / dll 被占用，替换不了。正常返回 null，等不到返回原因。</summary>
        private static string WaitForHost(UpdateJob job)
        {
            if (job.WaitProcessId <= 0) return null;
            try
            {
                using (Process host = Process.GetProcessById(job.WaitProcessId))
                {
                    if (!host.WaitForExit(HostExitTimeoutMs)) return "主程序在 " + HostExitTimeoutMs / 1000 + " 秒内没有退出，更新已取消。";
                }
            }
            catch (ArgumentException)
            {
                // 进程已经不存在了
            }
            catch (InvalidOperationException)
            {
                // 进程刚好退出了，拿不到句柄
            }
            return null;
        }

        /// <summary>重新启动主程序；出错返回说明，成功返回 null。</summary>
        internal static string Restart(UpdateJob job, ApplyResult result)
        {
            if (string.IsNullOrWhiteSpace(job.RestartFileName)) return null;
            try
            {
                string exe = Path.IsPathRooted(job.RestartFileName) ? job.RestartFileName : Path.Combine(job.InstallDirectory, job.RestartFileName);
                if (!File.Exists(exe)) return "更新后找不到程序 " + exe;
                string arguments = (job.RestartArguments ?? string.Empty).Replace("{version}", job.TargetVersion ?? string.Empty);
                using (Process.Start(new ProcessStartInfo(exe, arguments) { WorkingDirectory = job.InstallDirectory, UseShellExecute = true }))
                {
                    if (result != null) result.TargetVersion = job.TargetVersion;
                }
                return null;
            }
            catch (Exception ex)
            {
                return "启动程序失败：" + ex.Message;
            }
        }

        internal static void WriteResult(string path, ApplyResult result)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                string full = Path.GetFullPath(path);
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                // 文件名以 .json 结尾就写 JSON，其它写 key=value
                string text = full.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? Json.Prettify(Json.ToJson(result)) : Describe(result);
                File.WriteAllText(full, text, new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        internal static string Describe(ApplyResult result)
        {
            var sb = new StringBuilder();
            sb.Append("ok=").AppendLine(result.Success ? "1" : "0");
            sb.Append("error=").AppendLine(result.Error ?? string.Empty);
            sb.Append("stage=").AppendLine(result.Stage ?? string.Empty);
            sb.Append("version=").AppendLine(result.TargetVersion ?? string.Empty);
            sb.Append("kind=").AppendLine(result.Kind ?? string.Empty);
            sb.Append("replaced=").AppendLine(result.Replaced.ToString());
            sb.Append("added=").AppendLine(result.Added.ToString());
            sb.Append("deleted=").AppendLine(result.Deleted.ToString());
            sb.Append("kept=").AppendLine(result.Kept.ToString());
            sb.Append("backup=").AppendLine(result.BackupDirectory ?? string.Empty);
            sb.Append("warnings=").AppendLine(string.Join(" | ", result.Warnings.ToArray()));
            if (result.DryRun)
            {
                sb.Append("dryRun=1");
                sb.Append("planWrites=").AppendLine(string.Join(" | ", result.PlanWrites ?? new string[0]));
                sb.Append("planDeletes=").AppendLine(string.Join(" | ", result.PlanDeletes ?? new string[0]));
            }
            return sb.ToString();
        }

        private static int Fail(string message, string resultFile, bool headless, bool console, int exitCode = ExitUsage)
        {
            WriteResult(resultFile, new ApplyResult { Success = false, Error = message });
            if (console) Say("更新器：" + message + "\r\n\r\n" + Usage, console, true);
            else if (!headless) MessageBox.Show(message + "\r\n\r\n" + Usage, "更新器参数错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return exitCode;
        }

        private static void Say(string text, bool console, bool addTrailingNewLine)
        {
            if (!console) return;
            try
            {
                Console.WriteLine(text);
                // 控制台不是自己的，退出后提示符会接在输出后面，补一个换行
                if (addTrailingNewLine) Console.WriteLine();
            }
            catch
            {
            }
        }

        private static bool TryAttachConsole()
        {
            try
            {
                if (!AttachConsole(AttachParentProcess)) return false;
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
                Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private const string Usage =
            "用法：\r\n" +
            "  NetUpdater.exe apply --job 任务.json [--headless] [--result 结果文件]\r\n" +
            "  NetUpdater.exe apply --install 安装目录 --package 更新包.zip [--work 工作目录] [--rules 规则.json]\r\n" +
            "      [--sha256 哈希] [--current 当前版本] [--version 目标版本] [--pid 主程序进程号]\r\n" +
            "      [--restart 程序] [--restart-args=参数] [--app 名称] [--dry-run] [--headless] [--result 结果文件]";
    }
}
