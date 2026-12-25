using System;
using System.Diagnostics;
using System.Drawing;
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
                await Task.Delay(700);
                if (IsDisposed) return;

                UpdateCheckResult result = await Task.Run(delegate
                {
                    return AppUpdater.CheckForUpdate(8000, CancellationToken.None);
                });
                if (IsDisposed || result == null || !result.HasUpdate || result.LatestRelease == null)
                    return;

                // 若用户此前选择过「跳过此版本」，启动静默检查不再打扰（手动点「检查更新」仍会展示并解除跳过）
                if (!String.IsNullOrWhiteSpace(skippedUpdateVersion) &&
                    String.Equals(skippedUpdateVersion.Trim(), result.LatestRelease.DisplayTag,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                ShowAvailableUpdateBadge(result.LatestRelease);
            }
            catch
            {
                // 启动检查遇到无网、超时或限流一律静默忽略，不打扰用户。
            }
        }

        private async void CheckForUpdatesManuallyAsync()
        {
            if (busyOperation) return;
            upToDateBadgeUntilUtc = DateTime.MinValue;
            SyncHeaderUpdatePills();

            CancellationToken token = BeginBackgroundTask("正在检查 GitHub 最新正式版本…", pillCheckUpdates, "检查中…");
            if (pillCheckUpdates != null) pillCheckUpdates.FitContentWidth(12, 78);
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

                if (result != null && result.HasUpdate && result.LatestRelease != null)
                {
                    if (!String.IsNullOrWhiteSpace(skippedUpdateVersion) &&
                        String.Equals(skippedUpdateVersion.Trim(), result.LatestRelease.DisplayTag,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        skippedUpdateVersion = "";
                        SaveSettings();
                    }

                    ShowAvailableUpdateBadge(result.LatestRelease);
                    SyncHeaderUpdatePills();
                    lblStatus.Text = "发现新版本 " + result.LatestRelease.DisplayTag +
                        "（当前 v" + AppVersion.Semantic + "，耗时 " + FormatElapsed(elapsed) + "）。";
                    PromptAndInstallUpdate();
                }
                else
                {
                    availableUpdate = null;
                    if (btnUpdateAvailable != null) btnUpdateAvailable.Visible = false;
                    upToDateBadgeUntilUtc = DateTime.UtcNow.AddSeconds(4.0);
                    SyncHeaderUpdatePills();
                    lblStatus.Text = "当前已是最新版本（v" + AppVersion.Semantic + "，耗时 " + FormatElapsed(elapsed) + "）。";
                }
            }
            catch (OperationCanceledException)
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (!IsDisposed)
                {
                    SyncHeaderUpdatePills();
                    lblStatus.Text = "已取消检查更新。";
                }
            }
            catch (Exception ex)
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (IsDisposed) return;
                SyncHeaderUpdatePills();
                lblStatus.Text = "检查更新未完成：" + ex.Message;
                ShowSilentGitHubFallbackDialog("检查更新", ex, AppUpdater.ReleasesPageUrl);
            }
            finally
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (!IsDisposed) SyncHeaderUpdatePills();
            }
        }

        private void ShowAvailableUpdateBadge(ReleaseInfo release)
        {
            availableUpdate = release;
            if (btnUpdateAvailable == null || release == null) return;
            upToDateBadgeUntilUtc = DateTime.MinValue;
            btnUpdateAvailable.Text = "可更新 " + release.DisplayTag;
            btnUpdateAvailable.FitContentWidth(12, 92);
            btnUpdateAvailable.Visible = true;
            SyncHeaderUpdatePills();
        }

        private void SyncHeaderUpdatePills()
        {
            if (pillCheckUpdates == null || currentPalette == null) return;
            bool showLatestBadge = !busyOperation && availableUpdate == null &&
                DateTime.UtcNow < upToDateBadgeUntilUtc;
            if (showLatestBadge)
            {
                pillCheckUpdates.Text = "已是最新";
                pillCheckUpdates.Clickable = false;
                pillCheckUpdates.SetColors(currentPalette.SuccessSurface, currentPalette.SuccessInk, currentPalette.SuccessInk);
                pillCheckUpdates.FitContentWidth(12, 78);
            }
            else if (!busyOperation)
            {
                pillCheckUpdates.Text = "检查更新";
                pillCheckUpdates.Clickable = true;
                pillCheckUpdates.SetColors(currentPalette.NeutralSurface, currentPalette.Muted, currentPalette.Divider);
                pillCheckUpdates.FitContentWidth(12, 78);
            }

            if (btnUpdateAvailable != null && btnUpdateAvailable.Visible)
            {
                btnUpdateAvailable.SetColors(currentPalette.SuccessSurface, currentPalette.SuccessInk, currentPalette.SuccessInk);
                btnUpdateAvailable.FitContentWidth(12, 92);
            }
        }

        private void PromptAndInstallUpdate()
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
                extraNotice = "该 GitHub Release 未附带 Windows 安装包，无法自动下载替换。请点击「打开发布页」手动下载。";
            }
            else if (!canWrite)
            {
                extraNotice = "当前程序所在目录无写入权限（例如 Program Files），无法自动替换。请点击「打开发布页」手动下载更新。";
            }
            else if (isSourceDir)
            {
                extraNotice = "检测到当前位于源码开发目录（含 build.ps1 与 src）。建议通过 git pull + .\\build.ps1 构建；若仍点击「立即后台更新」，将会下载校验并替换当前 exe 后自动重启应用。";
            }

            using (UpdateConfirmDialog dialog = UpdateConfirmDialog.CreateDialog(
                release, "v" + AppVersion.Semantic, canAutoReplace, extraNotice, currentExe, currentPalette))
            {
                DialogResult dr = dialog.ShowDialog(this);
                if (dr == DialogResult.Abort && dialog.DownloadError != null)
                {
                    lblStatus.Text = "后台更新失败：" + dialog.DownloadError.Message;
                    ShowSilentGitHubFallbackDialog("后台更新", dialog.DownloadError, release.HtmlUrl);
                    return;
                }

                if (dialog.Choice == UpdatePromptChoice.OpenReleasePage)
                {
                    TryOpenReleasesPage(release.HtmlUrl);
                }
                else if (dialog.Choice == UpdatePromptChoice.SkipVersion)
                {
                    skippedUpdateVersion = release.DisplayTag;
                    availableUpdate = null;
                    if (btnUpdateAvailable != null) btnUpdateAvailable.Visible = false;
                    SaveSettings();
                    SyncHeaderUpdatePills();
                    lblStatus.Text = "已跳过版本 " + release.DisplayTag + "（手动点击顶栏「检查更新」仍可随时升级）。";
                }
                else if (dialog.Choice == UpdatePromptChoice.InstalledAndRestarting)
                {
                    SaveSettings();
                    TryCleanupStagingParent(dialog.PreparedExePath);
                    var restart = new ProcessStartInfo();
                    restart.FileName = currentExe;
                    restart.WorkingDirectory = Path.GetDirectoryName(currentExe);
                    restart.UseShellExecute = true;
                    using (Process.Start(restart))
                    {
                    }
                    Application.Exit();
                }
            }
        }

        private void ShowSilentGitHubFallbackDialog(string actionTitle, Exception ex, string fallbackUrl)
        {
            string headline;
            string detail;
            var netEx = ex as UpdateNetworkException;
            if (netEx != null && netEx.Kind == UpdateErrorKind.Timeout)
            {
                headline = "连接 GitHub 超时";
                detail = actionTitle + "时连接 GitHub 超时（已自动尝试系统与本机代理端口，当前网络可能较慢或未启动代理客户端）。\r\n\r\n" +
                    "您可以直接点击下方按钮在浏览器中打开 GitHub Releases 页面查看并下载最新版本。";
            }
            else if (netEx != null && netEx.Kind == UpdateErrorKind.RateLimited)
            {
                headline = "GitHub API 访问频率受限";
                detail = netEx.Message + "\r\n\r\n您可以稍后再试，或直接点击下方按钮在浏览器中打开 GitHub Releases 页面下载最新版。";
            }
            else if (netEx != null && netEx.Kind == UpdateErrorKind.VerificationFailed)
            {
                headline = "安全完整性校验未通过";
                detail = netEx.Message + "\r\n\r\n为保护系统安全，本次自动替换已中止；请前往官方 GitHub Releases 页面核对后手动下载。";
            }
            else
            {
                headline = "暂时无法从 GitHub 完成" + actionTitle;
                detail = (ex == null ? "发生未知错误。" : ex.Message) +
                    "\r\n\r\n您也可以直接点击下方按钮打开 GitHub Releases 页面手动下载。";
            }

            if (SilentUpdateFallbackDialog.ShowFallback(this, actionTitle + "提示", headline, detail, currentPalette))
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
                DirectoryInfo parentDir = Directory.GetParent(preparedExePath);
                if (parentDir == null) return;
                if (parentDir.Name.StartsWith("ccpm-update-", StringComparison.OrdinalIgnoreCase))
                {
                    parentDir.Delete(true);
                    return;
                }
                DirectoryInfo grandParent = parentDir.Parent;
                if (grandParent != null && grandParent.Exists &&
                    grandParent.Name.StartsWith("ccpm-update-", StringComparison.OrdinalIgnoreCase))
                {
                    grandParent.Delete(true);
                }
            }
            catch
            {
            }
        }
    }
}
