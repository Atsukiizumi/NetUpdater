using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace NetUpdater.Updater
{
    /// <summary>更新过程中的小窗口：显示步骤和进度，完成后自动关掉并重新启动主程序；失败时显示原因。</summary>
    internal sealed class UpdaterForm : Form
    {
        public static int ExitCode { get; private set; }

        private readonly UpdateJob _job;
        private readonly string _resultFile;
        private readonly Label _status = new Label();
        private readonly Label _detail = new Label();
        private readonly ProgressBar _bar = new ProgressBar();
        private readonly Button _ok = new Button();

        public UpdaterForm(UpdateJob job, string resultFile)
        {
            _job = job;
            _resultFile = resultFile;
            ExitCode = 1;

            string appName = string.IsNullOrEmpty(job.AppName) ? "程序" : job.AppName;
            Text = "更新 - " + appName;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ControlBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ClientSize = new Size(480, 176);
            Font = new Font("Microsoft YaHei UI", 9f);

            var title = new Label
            {
                Text = "正在更新 " + appName + " 到 " + (string.IsNullOrEmpty(job.TargetVersion) ? "新版本" : job.TargetVersion),
                Font = new Font(Font.FontFamily, 11f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(20, 18)
            };
            _status.SetBounds(20, 54, 440, 20);
            _status.Text = "准备中…";
            _bar.SetBounds(20, 80, 440, 22);
            _detail.SetBounds(20, 114, 440, 24);
            _detail.ForeColor = Color.DimGray;
            _ok.SetBounds(380, 138, 80, 28);
            _ok.Text = "确定";
            _ok.Visible = false;
            _ok.Click += delegate { Close(); };
            Controls.AddRange(new Control[] { title, _status, _bar, _detail, _ok });

            Shown += delegate
            {
                var worker = new Thread(RunWorker) { IsBackground = true, Name = "Update_Apply" };
                worker.Start();
            };
        }

        private void RunWorker()
        {
            ApplyResult result = UpdateApplyEngine.Apply(_job.ToApplyOptions(), Report);
            SafeInvoke(delegate { Finish(result); });
        }

        private void Report(int percent, string stage)
        {
            SafeInvoke(delegate
            {
                _bar.Value = Math.Max(0, Math.Min(100, percent));
                _status.Text = stage == "完成" ? "更新完成" : "正在" + stage + "…";
            });
        }

        private void SafeInvoke(Action action)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(action);
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void Finish(ApplyResult result)
        {
            if (result.Success)
            {
                string restartError = Program.Restart(_job, result);
                Program.WriteResult(_resultFile, result);
                if (restartError == null)
                {
                    ExitCode = 0;
                    _bar.Value = 100;
                    _status.Text = "已更新到 " + (result.TargetVersion ?? "") + "，正在重新启动程序…";
                    var timer = new System.Windows.Forms.Timer { Interval = 600 };
                    timer.Tick += delegate { timer.Stop(); timer.Dispose(); Close(); };
                    timer.Start();
                    return;
                }
                result.Success = false;
                result.Error = restartError;
            }
            ExitCode = 1;
            _status.Text = "更新失败：" + (result.Error ?? "未知原因");
            _status.ForeColor = Color.Firebrick;
            string detail = string.Join("\n", result.Warnings.ToArray());
            if ((result.Error ?? string.Empty).Contains("拒绝访问") || (result.Error ?? string.Empty).Contains("Unauthorized"))
            {
                detail = (detail.Length > 0 ? detail + "\n" : "") + "没有写入程序目录的权限：请右键程序选「以管理员身份运行」，再检查更新。";
            }
            _detail.Text = detail;
            _ok.Visible = true;
            _ok.Focus();
            TopMost = false;
            Program.WriteResult(_resultFile, result);
        }
    }
}
