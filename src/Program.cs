using System;
using System.IO;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args != null && args.Length > 0 &&
                String.Equals(args[0], "--bridge", StringComparison.OrdinalIgnoreCase))
            {
                return ChatCompletionsBridge.RunCompanionProcess(args);
            }

            AppUpdater.CleanupOldBinary();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender,
                System.Threading.ThreadExceptionEventArgs e)
            {
                ReportCrash(e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender,
                UnhandledExceptionEventArgs e)
            {
                ReportCrash(e.ExceptionObject as Exception);
            };
            Application.Run(new MainForm());
            return 0;
        }

        private static void ReportCrash(Exception ex)
        {
            ErrorLog.Append(ex);
            try
            {
                MessageBox.Show(
                    "发生未处理的错误，程序将尝试继续运行。\r\n\r\n" + (ex == null ? "(null)" : ex.Message) +
                    "\r\n\r\n详情已写入：" + Path.Combine(PortablePaths.DataDirectory, "error.log"),
                    "Codex CLI 模型配置器", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch
            {
            }
        }
    }
}
