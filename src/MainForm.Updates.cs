using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    internal sealed partial class MainForm
    {
        // ---------- 启动静默检查、手动检查与后台安全更新 ----------

        private async void CheckForUpdatesOnStartupAsync()
        {
            if (startupUpdateCheckStarted) return;
            startupUpdateCheckStarted = true;
            try
            {
                // 延迟片刻待主窗口完全渲染，后台静默检查，不干扰启动与日常操作。
                await Task.Delay(700);
                if (IsDisposed) return;

                UpdateCheckResult result = await Task.Run(delegate
                {
                    return AppUpdater.CheckForUpdate(8000, CancellationToken.None);
                });
                if (IsDisposed || result == null || !result.HasUpdate) return;
                ShowAvailableUpdateBadge(result.LatestRelease);
            }
            catch
            {
                // 启动检查遇到无网、超时或限流一律完全静默忽略，不打扰用户。
            }
        }

        private async void CheckForUpdatesManuallyAsync()
        {
            if (busyOperation) return;
            CancellationToken token = BeginBackgroundTask("正在从 GitHub 检查最新版本…", btnCheckUpdates, "检查中…");
            bool taskStarted = true;
            try
            {
                UpdateCheckResult result = await Task.Run(delegate
                {
                    return AppUpdater.CheckForUpdate(10000, token);
                }, token);
                if (IsDisposed) return;

                TimeSpan elapsed = EndBackgroundTask();
                taskStarted = false;

                if (result != null && result.HasUpdate)
                {
                    ShowAvailableUpdateBadge(result.LatestRelease);
                    lblStatus.Text = "发现新版本 " + result.LatestRelease.DisplayTag +
                        "（当前 v" + AppVersion.Semantic + "，耗时 " + FormatElapsed(elapsed) + "）。";
                    PromptAndInstallUpdateAsync();
                }
                else
                {
                    availableUpdate = null;
                    if (btnUpdateAvailable != null) btnUpdateAvailable.Visible = false;
                    lblStatus.Text = "当前已是最新版本（v" + AppVersion.Semantic + "，耗时 " + FormatElapsed(elapsed) + "）。";
                }
            }
            catch (OperationCanceledException)
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (!IsDisposed) lblStatus.Text = "已取消检查更新。";
            }
            catch (Exception ex)
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (IsDisposed) return;
                lblStatus.Text = "检查更新未完成：" + ex.Message;
                ShowSilentGitHubFallbackDialog("检查更新", ex, AppUpdater.ReleasesPageUrl);
            }
            finally
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
            }
        }

        private void ShowAvailableUpdateBadge(ReleaseInfo release)
        {
            availableUpdate = release;
            if (btnUpdateAvailable == null || release == null) return;
            btnUpdateAvailable.Text = "可更新";
            btnUpdateAvailable.Visible = true;
            btnUpdateAvailable.Invalidate();
        }

        private void PromptAndInstallUpdateAsync()
        {
            if (busyOperation || availableUpdate == null) return;
            ReleaseInfo release = availableUpdate;
            string currentExe = Assembly.GetExecutingAssembly().Location;
            string appDir = String.IsNullOrWhiteSpace(currentExe) ? "" : Path.GetDirectoryName(currentExe);

            bool hasAsset = !String.IsNullOrWhiteSpace(release.AssetDownloadUrl);
            bool canWrite = AppUpdater.CanWriteToDirectory(appDir);
            bool isSourceDir = AppUpdater.IsSourceRepositoryDirectory(appDir);

            bool canAutoReplace = hasAsset && canWrite;
            string extraNotice = "";
            if (!hasAsset)
            {
                extraNotice = "该 GitHub Release 未附带 Windows 压缩包，无法自动下载替换。请点击「打开发布页」手动下载。";
            }
            else if (!canWrite)
            {
                extraNotice = "当前程序所在目录无写入权限（例如 Program Files），无法自动替换。请点击「打开发布页」手动下载更新。";
            }
            else if (isSourceDir)
            {
                extraNotice = "检测到当前位于源码开发目录（含 build.ps1 与 src）。建议通过 git pull + .\\build.ps1 构建；若仍点击「立即后台更新」，将会后台下载校验并替换当前 exe 后自动重启应用。";
            }

            UpdatePromptChoice choice = UpdateConfirmDialog.ShowPrompt(
                this, release, "v" + AppVersion.Semantic, canAutoReplace, extraNotice);
            if (choice == UpdatePromptChoice.OpenReleasePage)
            {
                TryOpenReleasesPage(release.HtmlUrl);
            }
            else if (choice == UpdatePromptChoice.DownloadAndRestart && canAutoReplace)
            {
                DownloadAndInstallUpdateAsync(release, currentExe);
            }
        }

        private async void DownloadAndInstallUpdateAsync(ReleaseInfo release, string currentExe)
        {
            if (busyOperation) return;
            CancellationToken token = BeginBackgroundTask(
                "正在准备下载 " + release.DisplayTag + "…", btnUpdateAvailable, "更新中…");
            bool taskStarted = true;
            string preparedExe = null;
            try
            {
                preparedExe = await Task.Run(delegate
                {
                    return AppUpdater.DownloadAndPrepareExecutable(release, 30000, token, UpdateBackgroundTaskMessage);
                }, token);
                if (IsDisposed) return;

                UpdateBackgroundTaskMessage("正在校验并安全替换可执行文件，即将重启…");
                AppUpdater.ReplaceExecutableInPlace(currentExe, preparedExe);

                EndBackgroundTask();
                taskStarted = false;
                TryCleanupStagingParent(preparedExe);

                var restart = new ProcessStartInfo();
                restart.FileName = currentExe;
                restart.WorkingDirectory = Path.GetDirectoryName(currentExe);
                restart.UseShellExecute = true;
                using (Process.Start(restart))
                {
                }
                Application.Exit();
            }
            catch (OperationCanceledException)
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (!IsDisposed) lblStatus.Text = "已取消后台更新。";
            }
            catch (Exception ex)
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (IsDisposed) return;
                lblStatus.Text = "后台更新失败：" + ex.Message;
                ShowSilentGitHubFallbackDialog("后台更新", ex, release.HtmlUrl);
            }
            finally
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
            }
        }

        private void ShowSilentGitHubFallbackDialog(string actionTitle, Exception ex, string fallbackUrl)
        {
            string headline;
            string detail;
            var netEx = ex as UpdateNetworkException;
            if (netEx != null && netEx.Kind == UpdateErrorKind.Timeout)
            {
                headline = "直连 GitHub 超时";
                detail = actionTitle + "时连接 GitHub 超时（当前网络可能较慢或需要代理）。\r\n\r\n" +
                    "您可以直接点击下方按钮在浏览器中打开 GitHub Releases 页面查看并下载最新版本。";
            }
            else if (netEx != null && netEx.Kind == UpdateErrorKind.RateLimited)
            {
                headline = "GitHub API 访问频率受限";
                detail = netEx.Message + "\r\n\r\n您可以稍后再试，或直接点击下方按钮在浏览器中打开 GitHub Releases 页面下载最新版。";
            }
            else
            {
                headline = "暂时无法从 GitHub 完成" + actionTitle;
                detail = (ex == null ? "发生未知错误。" : ex.Message) +
                    "\r\n\r\n您也可以直接点击下方按钮打开 GitHub Releases 页面手动下载。";
            }

            if (SilentUpdateFallbackDialog.ShowFallback(this, actionTitle + "提示", headline, detail))
                TryOpenReleasesPage(fallbackUrl);
        }

        private void TryOpenReleasesPage(string url)
        {
            try
            {
                AppUpdater.OpenReleasesPage(url);
                lblStatus.Text = "已在浏览器中打开 GitHub Releases 页面。";
            }
            catch (Exception ex)
            {
                lblStatus.Text = "无法打开浏览器：" + ex.Message;
            }
        }

        private static void TryCleanupStagingParent(string preparedExePath)
        {
            try
            {
                if (String.IsNullOrWhiteSpace(preparedExePath)) return;
                DirectoryInfo extractedDir = Directory.GetParent(preparedExePath);
                DirectoryInfo stagingDir = extractedDir == null ? null : extractedDir.Parent;
                if (stagingDir != null && stagingDir.Exists &&
                    stagingDir.Name.StartsWith("ccpm-update-", StringComparison.OrdinalIgnoreCase))
                {
                    stagingDir.Delete(true);
                }
            }
            catch
            {
            }
        }
    }
}
