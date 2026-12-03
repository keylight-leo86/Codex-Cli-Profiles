using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace CodexCliProfileManager
{
    internal enum UpdateErrorKind
    {
        Other,
        Timeout,
        RateLimited,
        NetworkError
    }

    internal sealed class UpdateNetworkException : Exception
    {
        public readonly UpdateErrorKind Kind;

        public UpdateNetworkException(UpdateErrorKind kind, string message, Exception inner = null)
            : base(message, inner)
        {
            Kind = kind;
        }
    }

    internal sealed class ReleaseInfo
    {
        public string TagName = "";
        public Version Version;
        public string ReleaseNotes = "";
        public string HtmlUrl = AppUpdater.ReleasesPageUrl;
        public string AssetName = "";
        public string AssetDownloadUrl = "";
        public string ChecksumDownloadUrl = "";

        public string DisplayTag
        {
            get
            {
                if (!String.IsNullOrWhiteSpace(TagName)) return TagName.Trim();
                return Version == null ? "" : "v" + Version.Major + "." + Version.Minor + "." + Math.Max(0, Version.Build);
            }
        }
    }

    internal sealed class UpdateCheckResult
    {
        public Version CurrentVersion;
        public ReleaseInfo LatestRelease;
        public bool HasUpdate;
    }

    /// <summary>
    /// 基于 GitHub Releases 的零依赖检查更新与无黑框原地自更新：
    /// 流式下载（可取消） -> 可选 SHA256 校验 -> 解压 -> NTFS 原地重命名替换（失败回滚）-> 重启清理。
    /// </summary>
    internal static class AppUpdater
    {
        public const string ReleasesPageUrl = "https://github.com/keylight-leo86/Codex-Cli-Profiles/releases";
        public const string LatestReleaseApiUrl = "https://api.github.com/repos/keylight-leo86/Codex-Cli-Profiles/releases/latest";
        public const string ExecutableFileName = "CodexCliProfileManager.exe";

        private static readonly Regex Sha256Regex = new Regex("([0-9a-fA-F]{64})", RegexOptions.Compiled);
        private static bool tlsConfigured;

        public static UpdateCheckResult CheckForUpdate(int timeoutMs, CancellationToken cancellationToken)
        {
            Version current = GetCurrentVersion();
            string json = DownloadString(LatestReleaseApiUrl, timeoutMs, true, cancellationToken);
            ReleaseInfo latest = ParseLatestReleaseJson(json);
            if (latest == null || latest.Version == null)
                throw new InvalidOperationException("GitHub Releases 未返回有效的版本信息。");
            return new UpdateCheckResult
            {
                CurrentVersion = current,
                LatestRelease = latest,
                HasUpdate = IsNewerVersion(latest.Version, current)
            };
        }

        public static Version GetCurrentVersion()
        {
            Version parsed;
            if (TryParseReleaseVersion(AppVersion.FourPart, out parsed)) return parsed;
            return new Version(0, 0, 0, 0);
        }

        public static bool IsNewerVersion(Version candidate, Version current)
        {
            if (candidate == null) return false;
            Version left = NormalizeVersion(candidate);
            Version right = NormalizeVersion(current ?? new Version(0, 0, 0, 0));
            return left > right;
        }

        public static bool TryParseReleaseVersion(string raw, out Version version)
        {
            version = null;
            if (String.IsNullOrWhiteSpace(raw)) return false;
            string cleaned = raw.Trim();
            if (cleaned.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned.Substring(1);
            int dash = cleaned.IndexOf('-');
            if (dash >= 0) cleaned = cleaned.Substring(0, dash);
            int plus = cleaned.IndexOf('+');
            if (plus >= 0) cleaned = cleaned.Substring(0, plus);
            Version parsed;
            if (!Version.TryParse(cleaned, out parsed)) return false;
            version = NormalizeVersion(parsed);
            return true;
        }

        private static Version NormalizeVersion(Version v)
        {
            return new Version(
                Math.Max(0, v.Major),
                Math.Max(0, v.Minor),
                Math.Max(0, v.Build),
                Math.Max(0, v.Revision));
        }

        /// <summary>解析 GitHub /releases/latest 返回的 JSON，提取版本、说明与 Windows 压缩包资源。</summary>
        internal static ReleaseInfo ParseLatestReleaseJson(string json)
        {
            if (String.IsNullOrWhiteSpace(json)) return null;
            XmlDocument document;
            try
            {
                document = new XmlDocument { XmlResolver = null };
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(
                    Encoding.UTF8.GetBytes(json), XmlDictionaryReaderQuotas.Max))
                {
                    document.Load(reader);
                }
            }
            catch (XmlException ex)
            {
                throw new InvalidOperationException("无法解析 GitHub Release 数据：" + ex.Message);
            }

            XmlElement root = document.DocumentElement;
            if (root == null) return null;

            string tag = ReadElementText(root, "tag_name");
            Version version;
            if (!TryParseReleaseVersion(tag, out version)) return null;

            var info = new ReleaseInfo();
            info.TagName = tag.Trim();
            info.Version = version;
            info.ReleaseNotes = (ReadElementText(root, "body") ?? "").Trim();
            string htmlUrl = ReadElementText(root, "html_url");
            if (!String.IsNullOrWhiteSpace(htmlUrl)) info.HtmlUrl = htmlUrl.Trim();

            string fallbackZipName = "";
            string fallbackZipUrl = "";
            string fallbackShaUrl = "";

            XmlNodeList assets = root.SelectNodes("assets/item");
            if (assets != null)
            {
                foreach (XmlNode node in assets)
                {
                    var asset = node as XmlElement;
                    if (asset == null) continue;
                    string name = (ReadElementText(asset, "name") ?? "").Trim();
                    string url = (ReadElementText(asset, "browser_download_url") ?? "").Trim();
                    if (name.Length == 0 || url.Length == 0) continue;

                    if (name.EndsWith("-windows.zip", StringComparison.OrdinalIgnoreCase))
                    {
                        info.AssetName = name;
                        info.AssetDownloadUrl = url;
                    }
                    else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && fallbackZipUrl.Length == 0)
                    {
                        fallbackZipName = name;
                        fallbackZipUrl = url;
                    }
                    else if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                    {
                        if (name.IndexOf("windows", StringComparison.OrdinalIgnoreCase) >= 0)
                            info.ChecksumDownloadUrl = url;
                        else if (fallbackShaUrl.Length == 0)
                            fallbackShaUrl = url;
                    }
                }
            }

            if (String.IsNullOrEmpty(info.AssetDownloadUrl) && fallbackZipUrl.Length > 0)
            {
                info.AssetName = fallbackZipName;
                info.AssetDownloadUrl = fallbackZipUrl;
            }
            if (String.IsNullOrEmpty(info.ChecksumDownloadUrl) && fallbackShaUrl.Length > 0)
                info.ChecksumDownloadUrl = fallbackShaUrl;

            return info;
        }

        /// <summary>下载发布包、校验 SHA256 并解压出新版 exe 到临时目录，返回新版 exe 完整路径。</summary>
        public static string DownloadAndPrepareExecutable(ReleaseInfo release, int timeoutMs,
            CancellationToken cancellationToken, Action<string> reportProgress)
        {
            if (release == null || String.IsNullOrWhiteSpace(release.AssetDownloadUrl))
                throw new InvalidOperationException("该 Release 未附带可下载的 Windows 压缩包，请前往发布页手动下载。");

            string stagingDir = Path.Combine(Path.GetTempPath(),
                "ccpm-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDir);
            string zipPath = Path.Combine(stagingDir,
                String.IsNullOrWhiteSpace(release.AssetName) ? "update.zip" : Path.GetFileName(release.AssetName));
            string extractDir = Path.Combine(stagingDir, "extracted");

            try
            {
                if (reportProgress != null)
                    reportProgress("正在下载 " + release.DisplayTag + "…");
                DownloadFile(release.AssetDownloadUrl, zipPath, timeoutMs, cancellationToken,
                    delegate(long received, long total)
                    {
                        if (reportProgress == null) return;
                        if (total > 0)
                        {
                            int percent = (int)Math.Min(100, (received * 100) / total);
                            reportProgress("正在下载 " + release.DisplayTag + "（" + percent + "%）…");
                        }
                        else
                        {
                            long kb = received / 1024;
                            reportProgress("正在下载 " + release.DisplayTag + "（" + kb + " KB）…");
                        }
                    });

                cancellationToken.ThrowIfCancellationRequested();

                if (!String.IsNullOrWhiteSpace(release.ChecksumDownloadUrl))
                {
                    if (reportProgress != null)
                        reportProgress("正在校验 SHA256 完整性…");
                    string shaText = DownloadString(release.ChecksumDownloadUrl, timeoutMs, false, cancellationToken);
                    string expected = ParseSha256Text(shaText);
                    if (String.IsNullOrEmpty(expected))
                        throw new InvalidOperationException("校验文件格式无效，无法验证下载包完整性。");
                    string actual = ComputeFileSha256(zipPath);
                    if (!String.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("下载包 SHA256 校验不一致，已中止更新以保障安全。");
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (reportProgress != null)
                    reportProgress("正在解压更新包…");

                return ExtractExecutableFromZip(zipPath, extractDir);
            }
            catch
            {
                TryDeleteDirectorySilently(stagingDir);
                throw;
            }
        }

        internal static string ExtractExecutableFromZip(string zipPath, string extractDir)
        {
            Directory.CreateDirectory(extractDir);
            ZipFile.ExtractToDirectory(zipPath, extractDir);

            string direct = Path.Combine(extractDir, ExecutableFileName);
            string found = File.Exists(direct) ? direct : null;
            if (found == null)
            {
                foreach (string candidate in Directory.GetFiles(extractDir, "*.exe", SearchOption.AllDirectories))
                {
                    if (String.Equals(Path.GetFileName(candidate), ExecutableFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        found = candidate;
                        break;
                    }
                }
            }
            if (found == null)
                throw new InvalidOperationException("更新压缩包中未找到 " + ExecutableFileName + "。");

            ValidatePeExecutable(found);
            return found;
        }

        /// <summary>
        /// Windows NTFS 无黑框安全替换：运行中的 exe 虽不可覆写但允许原地重命名。
        /// 先把当前 exe 改名为 .old，再把新 exe 移入原路径；若移动失败则自动把 .old 改回原名回滚。
        /// </summary>
        public static void ReplaceExecutableInPlace(string currentExePath, string newExePath)
        {
            if (String.IsNullOrWhiteSpace(currentExePath) || !File.Exists(currentExePath))
                throw new FileNotFoundException("当前可执行文件不存在。", currentExePath);
            if (String.IsNullOrWhiteSpace(newExePath) || !File.Exists(newExePath))
                throw new FileNotFoundException("新版本可执行文件不存在。", newExePath);

            string backupPath = currentExePath + ".old";
            AtomicFile.TryDeleteSilently(backupPath);

            File.Move(currentExePath, backupPath);
            try
            {
                File.Copy(newExePath, currentExePath, true);
            }
            catch
            {
                try
                {
                    AtomicFile.TryDeleteSilently(currentExePath);
                    if (File.Exists(backupPath)) File.Move(backupPath, currentExePath);
                }
                catch
                {
                }
                throw;
            }
        }

        /// <summary>启动时静默清理上一次自更新留下的 .old 备份文件。</summary>
        public static void CleanupOldBinary(string currentExePath = null)
        {
            try
            {
                string exePath = currentExePath;
                if (String.IsNullOrWhiteSpace(exePath))
                    exePath = Assembly.GetExecutingAssembly().Location;
                if (String.IsNullOrWhiteSpace(exePath)) return;
                string backupPath = exePath + ".old";
                if (!File.Exists(backupPath)) return;

                for (int attempt = 0; attempt < 4; attempt++)
                {
                    try
                    {
                        File.Delete(backupPath);
                        return;
                    }
                    catch
                    {
                        if (attempt < 3) Thread.Sleep(150);
                    }
                }
            }
            catch
            {
            }
        }

        public static bool IsSourceRepositoryDirectory(string directory)
        {
            if (String.IsNullOrWhiteSpace(directory)) return false;
            return File.Exists(Path.Combine(directory, "build.ps1")) &&
                Directory.Exists(Path.Combine(directory, "src"));
        }

        public static bool CanWriteToDirectory(string directory)
        {
            if (String.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return false;
            string probe = Path.Combine(directory, ".ccpm-write-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(probe, "ok", Encoding.ASCII);
                File.Delete(probe);
                return true;
            }
            catch
            {
                AtomicFile.TryDeleteSilently(probe);
                return false;
            }
        }

        public static void OpenReleasesPage(string url = null)
        {
            string target = String.IsNullOrWhiteSpace(url) ? ReleasesPageUrl : url.Trim();
            var psi = new ProcessStartInfo();
            psi.FileName = target;
            psi.UseShellExecute = true;
            using (Process.Start(psi))
            {
            }
        }

        internal static string ParseSha256Text(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) return null;
            Match match = Sha256Regex.Match(text);
            return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
        }

        internal static string ComputeFileSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(stream);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static void ValidatePeExecutable(string filePath)
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 1024)
                throw new InvalidOperationException("解压出的可执行文件大小异常，已中止替换。");
            using (var stream = File.OpenRead(filePath))
            {
                int b0 = stream.ReadByte();
                int b1 = stream.ReadByte();
                if (b0 != 0x4D || b1 != 0x5A) // "MZ"
                    throw new InvalidOperationException("解压出的文件不是有效的 Windows 可执行文件。");
            }
        }

        private static string DownloadString(string url, int timeoutMs, bool githubApi,
            CancellationToken cancellationToken)
        {
            EnsureTls();
            var request = CreateRequest(url, timeoutMs, githubApi);
            using (cancellationToken.Register(delegate
            {
                try { request.Abort(); }
                catch { }
            }))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var stream = response.GetResponseStream())
                    {
                        if (stream == null) return "";
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                            return reader.ReadToEnd();
                    }
                }
                catch (WebException ex)
                {
                    if (cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException(cancellationToken);
                    throw TranslateWebException(ex);
                }
            }
        }

        private static void DownloadFile(string url, string destinationPath, int timeoutMs,
            CancellationToken cancellationToken, Action<long, long> onProgress)
        {
            EnsureTls();
            var request = CreateRequest(url, timeoutMs, false);
            using (cancellationToken.Register(delegate
            {
                try { request.Abort(); }
                catch { }
            }))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var input = response.GetResponseStream())
                    using (var output = File.Create(destinationPath))
                    {
                        if (input == null)
                            throw new InvalidOperationException("下载响应为空。");
                        long total = response.ContentLength;
                        long received = 0;
                        byte[] buffer = new byte[16384];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, read);
                            received += read;
                            if (onProgress != null) onProgress(received, total);
                        }
                    }
                }
                catch (WebException ex)
                {
                    if (cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException(cancellationToken);
                    throw TranslateWebException(ex);
                }
            }
        }

        private static HttpWebRequest CreateRequest(string url, int timeoutMs, bool githubApi)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = timeoutMs;
            request.AllowAutoRedirect = true;
            request.UserAgent = "CodexCliProfileManager/" + AppVersion.Semantic;
            if (githubApi)
                request.Accept = "application/vnd.github+json";
            return request;
        }

        internal static UpdateNetworkException TranslateWebException(WebException ex)
        {
            if (ex == null)
                return new UpdateNetworkException(UpdateErrorKind.Other, "连接 GitHub 时发生未知错误。");

            var response = ex.Response as HttpWebResponse;
            if (response != null)
            {
                int status = (int)response.StatusCode;
                if (status == 403 || status == 429)
                {
                    string remaining = response.Headers["X-RateLimit-Remaining"];
                    if (status == 429 || remaining == "0" ||
                        (ex.Message != null && ex.Message.IndexOf("403", StringComparison.Ordinal) >= 0))
                        return new UpdateNetworkException(UpdateErrorKind.RateLimited,
                            "GitHub API 访问频率受限（HTTP " + status + "），暂时无法直连获取版本信息。", ex);
                }
                if (status == 404)
                    return new UpdateNetworkException(UpdateErrorKind.Other,
                        "尚未找到已发布的 GitHub Release（HTTP 404）。", ex);
            }

            if (ex.Status == WebExceptionStatus.Timeout)
                return new UpdateNetworkException(UpdateErrorKind.Timeout,
                    "直连 GitHub 超时，可能是当前网络较慢或需要代理。", ex);

            return new UpdateNetworkException(UpdateErrorKind.NetworkError,
                "无法连接到 GitHub：" + ex.Message, ex);
        }

        private static string ReadElementText(XmlElement parent, string childName)
        {
            XmlElement child = parent[childName];
            return child == null ? null : child.InnerText;
        }

        private static void TryDeleteDirectorySilently(string path)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            catch
            {
            }
        }

        private static void EnsureTls()
        {
            if (tlsConfigured) return;
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch
            {
            }
            tlsConfigured = true;
        }
    }
}
