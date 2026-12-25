using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
        NetworkError,
        VerificationFailed
    }

    internal enum UpdateAssetKind
    {
        ZipArchive,
        Executable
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

    internal sealed class UpdateDownloadProgress
    {
        public string Stage = "";
        public long ReceivedBytes;
        public long TotalBytes;
        public double SpeedMegabytesPerSec;
    }

    internal sealed class ReleaseInfo
    {
        public string TagName = "";
        public Version Version;
        public string ReleaseNotes = "";
        public string PublishedDate = "";
        public string HtmlUrl = AppUpdater.ReleasesPageUrl;
        public string AssetName = "";
        public string AssetDownloadUrl = "";
        public long AssetSize;
        public UpdateAssetKind AssetKind = UpdateAssetKind.ZipArchive;
        public string AssetDigestSha256 = "";
        public string ChecksumDownloadUrl = "";
        public string FallbackChecksumDownloadUrl = "";
        public Uri EffectiveProxyUri;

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
    /// 基于 GitHub Releases 的零依赖双通道防超时检查更新与强制校验自替换：
    /// 1) 网页 /releases/latest 302 Location 零配额版本预检（已是最新时不消耗 api.github.com 配额）
    /// 2) REST API 403/429 限流时自动回退固定发布资产直连校验通道
    /// 3) Windows ProxyEnable=0 未开全局代理导致直连超时时，自动回退注册表已登记的本机代理端口
    /// 4) 单块空闲超时保护 + 64 MB 流式提取上限 + 强制 SHA-256 完整性校验 -> NTFS 原地重命名替换 -> 自动重启
    /// </summary>
    internal static class AppUpdater
    {
        public const string ReleasesPageUrl = "https://github.com/keylight-leo86/Codex-Cli-Profiles/releases";
        public const string LatestReleaseWebUrl = "https://github.com/keylight-leo86/Codex-Cli-Profiles/releases/latest";
        public const string LatestReleaseApiUrl = "https://api.github.com/repos/keylight-leo86/Codex-Cli-Profiles/releases/latest";
        public const string DirectDownloadBaseUrl = "https://github.com/keylight-leo86/Codex-Cli-Profiles/releases/download";
        public const string ExecutableFileName = "CodexCliProfileManager.exe";
        public const string ChecksumsAssetName = "SHA256SUMS.txt";
        public const long MaxExtractedExecutableBytes = 64L * 1024L * 1024L;
        public const int ChunkIdleTimeoutMs = 20000;

        private static readonly Regex Sha256Regex = new Regex("([0-9a-fA-F]{64})", RegexOptions.Compiled);
        private static bool tlsConfigured;

        public static UpdateCheckResult CheckForUpdate(int timeoutMs, CancellationToken cancellationToken)
        {
            Version current = GetCurrentVersion();
            List<Uri> channels = BuildProxyChannels();
            Exception lastError = null;

            for (int i = 0; i < channels.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Uri proxyUri = channels[i];
                bool hasNextChannel = i < channels.Count - 1;
                int channelTimeout = (proxyUri == null && hasNextChannel)
                    ? Math.Min(timeoutMs, 2600)
                    : timeoutMs;

                try
                {
                    UpdateCheckResult result = CheckOnChannel(current, proxyUri, channelTimeout, cancellationToken);
                    if (result != null && result.LatestRelease != null)
                        result.LatestRelease.EffectiveProxyUri = proxyUri;
                    return result;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    var netEx = ex as UpdateNetworkException;
                    if (!hasNextChannel) break;
                    // 若直连明确返回 404（尚无 Release），无需换代理重试；超时/网络错误/限流则继续尝试本机代理通道。
                    if (netEx != null && netEx.Kind == UpdateErrorKind.Other)
                        break;
                }
            }

            if (lastError != null) throw lastError;
            throw new UpdateNetworkException(UpdateErrorKind.NetworkError, "无法连接到 GitHub 检查更新。");
        }

        private static List<Uri> BuildProxyChannels()
        {
            var channels = new List<Uri>();
            channels.Add(null); // 默认通道（遵循系统默认代理或直连）

            bool systemProxyEnabled;
            Uri localProxy = WinTheme.DetectConfiguredWindowsProxy(out systemProxyEnabled);
            if (!systemProxyEnabled && localProxy != null)
            {
                channels.Add(localProxy);
            }
            return channels;
        }

        private static UpdateCheckResult CheckOnChannel(Version current, Uri proxyUri, int timeoutMs,
            CancellationToken cancellationToken)
        {
            // 第一步：网页端 /releases/latest 302 Location 零配额快速探测
            string webTag = TryProbeLatestTagViaWebRedirect(proxyUri, timeoutMs, cancellationToken);
            Version webVersion = null;
            if (!String.IsNullOrEmpty(webTag) && TryParseReleaseVersion(webTag, out webVersion))
            {
                if (!IsNewerVersion(webVersion, current))
                {
                    // 已是最新版本：全程不请求 api.github.com，零消耗匿名 API 配额！
                    return new UpdateCheckResult
                    {
                        CurrentVersion = current,
                        LatestRelease = new ReleaseInfo
                        {
                            TagName = webTag,
                            Version = webVersion,
                            HtmlUrl = ReleasesPageUrl + "/tag/" + webTag,
                            EffectiveProxyUri = proxyUri
                        },
                        HasUpdate = false
                    };
                }
            }

            // 第二步：仅在发现新版本（或网页 302 未拿到 tag）时请求 REST API 获取完整说明与资产摘要
            try
            {
                string json = DownloadString(LatestReleaseApiUrl, timeoutMs, true, proxyUri, cancellationToken);
                ReleaseInfo latest = ParseLatestReleaseJson(json);
                if (latest == null || latest.Version == null)
                    throw new InvalidOperationException("GitHub Releases 未返回有效的版本信息。");
                latest.EffectiveProxyUri = proxyUri;
                return new UpdateCheckResult
                {
                    CurrentVersion = current,
                    LatestRelease = latest,
                    HasUpdate = IsNewerVersion(latest.Version, current)
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 若 API 遭遇 403/429 匿名限流（或短暂不可用），但第一步网页 302 已明确探测到更新 tag，直接启用固定资产直连兜底！
                if (!String.IsNullOrEmpty(webTag) && webVersion != null && IsNewerVersion(webVersion, current))
                {
                    ReleaseInfo fallback = BuildFallbackReleaseFromTag(webTag, webVersion, proxyUri);
                    return new UpdateCheckResult
                    {
                        CurrentVersion = current,
                        LatestRelease = fallback,
                        HasUpdate = true
                    };
                }
                throw ex;
            }
        }

        internal static string TryProbeLatestTagViaWebRedirect(Uri proxyUri, int timeoutMs,
            CancellationToken cancellationToken)
        {
            EnsureTls();
            var request = CreateRequest(LatestReleaseWebUrl, timeoutMs, false, proxyUri);
            request.AllowAutoRedirect = false;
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
                    {
                        int code = (int)response.StatusCode;
                        if (code >= 300 && code < 400)
                        {
                            string loc = response.Headers["Location"];
                            return ExtractTagFromRedirectLocation(loc);
                        }
                        return null;
                    }
                }
                catch (WebException ex)
                {
                    if (cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException(cancellationToken);
                    var resp = ex.Response as HttpWebResponse;
                    if (resp != null && (int)resp.StatusCode >= 300 && (int)resp.StatusCode < 400)
                    {
                        string loc = resp.Headers["Location"];
                        return ExtractTagFromRedirectLocation(loc);
                    }
                    // 若在直连通道超时/无法连接，向上抛出以便外层立即切换本机代理通道！
                    if (ex.Status == WebExceptionStatus.Timeout ||
                        ex.Status == WebExceptionStatus.ConnectFailure ||
                        ex.Status == WebExceptionStatus.NameResolutionFailure ||
                        ex.Status == WebExceptionStatus.SecureChannelFailure)
                    {
                        throw TranslateWebException(ex);
                    }
                    return null;
                }
            }
        }

        internal static string ExtractTagFromRedirectLocation(string location)
        {
            if (String.IsNullOrWhiteSpace(location)) return null;
            const string marker = "/releases/tag/";
            int idx = location.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            string tail = location.Substring(idx + marker.Length).Trim();
            int q = tail.IndexOfAny(new[] { '?', '#', '/' });
            if (q >= 0) tail = tail.Substring(0, q);
            tail = Uri.UnescapeDataString(tail).Trim();
            return tail.Length == 0 ? null : tail;
        }

        internal static ReleaseInfo BuildFallbackReleaseFromTag(string tag, Version version, Uri proxyUri)
        {
            string cleanTag = tag.Trim();
            string zipName = "Codex-Cli-Profiles-" + cleanTag + "-windows.zip";
            string baseDownload = DirectDownloadBaseUrl + "/" + Uri.EscapeDataString(cleanTag);
            return new ReleaseInfo
            {
                TagName = cleanTag,
                Version = version,
                HtmlUrl = ReleasesPageUrl + "/tag/" + Uri.EscapeDataString(cleanTag),
                ReleaseNotes = "（当前网络下 GitHub API 匿名配额受限，已通过零配额快速通道定位最新版本；下载时仍将执行强制 SHA-256 完整性校验，完整更新说明可点击「打开发布页」查看。）",
                AssetName = zipName,
                AssetDownloadUrl = baseDownload + "/" + zipName,
                AssetKind = UpdateAssetKind.ZipArchive,
                ChecksumDownloadUrl = baseDownload + "/" + ChecksumsAssetName,
                FallbackChecksumDownloadUrl = baseDownload + "/" + zipName + ".sha256",
                EffectiveProxyUri = proxyUri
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

        /// <summary>解析 GitHub /releases/latest 返回的 JSON，提取版本、日期、体积、digest 与资源链接。</summary>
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

            string draftText = ReadElementText(root, "draft");
            string preText = ReadElementText(root, "prerelease");
            if (String.Equals(draftText, "true", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(preText, "true", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string tag = ReadElementText(root, "tag_name");
            Version version;
            if (!TryParseReleaseVersion(tag, out version)) return null;

            var info = new ReleaseInfo();
            info.TagName = tag.Trim();
            info.Version = version;
            info.ReleaseNotes = (ReadElementText(root, "body") ?? "").Trim();
            string htmlUrl = ReadElementText(root, "html_url");
            if (!String.IsNullOrWhiteSpace(htmlUrl)) info.HtmlUrl = htmlUrl.Trim();

            string publishedAt = (ReadElementText(root, "published_at") ?? "").Trim();
            int tPos = publishedAt.IndexOf('T');
            if (tPos == 10) info.PublishedDate = publishedAt.Substring(0, 10);

            string exeName = "";
            string exeUrl = "";
            long exeSize = 0;
            string exeDigest = "";

            string winZipName = "";
            string winZipUrl = "";
            long winZipSize = 0;
            string winZipDigest = "";

            string fallbackZipName = "";
            string fallbackZipUrl = "";
            long fallbackZipSize = 0;
            string fallbackZipDigest = "";

            string shaSumsUrl = "";
            string winShaUrl = "";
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

                    long size = 0;
                    Int64.TryParse((ReadElementText(asset, "size") ?? "").Trim(),
                        NumberStyles.Integer, CultureInfo.InvariantCulture, out size);
                    string digest = ParseDigestField(ReadElementText(asset, "digest"));

                    if (String.Equals(name, ExecutableFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        exeName = name;
                        exeUrl = url;
                        exeSize = size;
                        exeDigest = digest;
                    }
                    else if (String.Equals(name, ChecksumsAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        shaSumsUrl = url;
                    }
                    else if (name.EndsWith("-windows.zip", StringComparison.OrdinalIgnoreCase))
                    {
                        winZipName = name;
                        winZipUrl = url;
                        winZipSize = size;
                        winZipDigest = digest;
                    }
                    else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && fallbackZipUrl.Length == 0)
                    {
                        fallbackZipName = name;
                        fallbackZipUrl = url;
                        fallbackZipSize = size;
                        fallbackZipDigest = digest;
                    }
                    else if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                    {
                        if (name.IndexOf("windows", StringComparison.OrdinalIgnoreCase) >= 0)
                            winShaUrl = url;
                        else if (fallbackShaUrl.Length == 0)
                            fallbackShaUrl = url;
                    }
                }
            }

            // 兼容优先：若有 -windows.zip 优先保持与现有校验测试兼容；若仅有独立 EXE（或两者皆有且 SHA256SUMS.txt 齐全时），支持双形态
            if (winZipUrl.Length > 0)
            {
                info.AssetName = winZipName;
                info.AssetDownloadUrl = winZipUrl;
                info.AssetSize = winZipSize;
                info.AssetKind = UpdateAssetKind.ZipArchive;
                info.AssetDigestSha256 = winZipDigest;
            }
            else if (exeUrl.Length > 0)
            {
                info.AssetName = exeName;
                info.AssetDownloadUrl = exeUrl;
                info.AssetSize = exeSize;
                info.AssetKind = UpdateAssetKind.Executable;
                info.AssetDigestSha256 = exeDigest;
            }
            else if (fallbackZipUrl.Length > 0)
            {
                info.AssetName = fallbackZipName;
                info.AssetDownloadUrl = fallbackZipUrl;
                info.AssetSize = fallbackZipSize;
                info.AssetKind = UpdateAssetKind.ZipArchive;
                info.AssetDigestSha256 = fallbackZipDigest;
            }

            if (winShaUrl.Length > 0)
            {
                info.ChecksumDownloadUrl = winShaUrl;
                info.FallbackChecksumDownloadUrl = shaSumsUrl;
            }
            else if (shaSumsUrl.Length > 0)
            {
                info.ChecksumDownloadUrl = shaSumsUrl;
                info.FallbackChecksumDownloadUrl = fallbackShaUrl;
            }
            else if (fallbackShaUrl.Length > 0)
            {
                info.ChecksumDownloadUrl = fallbackShaUrl;
            }

            return info;
        }

        internal static string ParseDigestField(string rawDigest)
        {
            if (String.IsNullOrWhiteSpace(rawDigest)) return "";
            string trimmed = rawDigest.Trim();
            if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed.Substring("sha256:".Length).Trim();
            return trimmed.Length == 64 && Sha256Regex.IsMatch(trimmed)
                ? trimmed.ToLowerInvariant()
                : "";
        }

        /// <summary>保持旧签名兼容的更新下载准备入口。</summary>
        public static string DownloadAndPrepareExecutable(ReleaseInfo release, int timeoutMs,
            CancellationToken cancellationToken, Action<string> reportProgress)
        {
            return DownloadAndPrepareExecutable(release, timeoutMs, cancellationToken,
                delegate(UpdateDownloadProgress p)
                {
                    if (reportProgress != null && p != null)
                        reportProgress(p.Stage);
                });
        }

        /// <summary>下载发布包、强制校验 SHA-256 并安全提取新版 exe 到临时目录，返回新版 exe 完整路径。</summary>
        public static string DownloadAndPrepareExecutable(ReleaseInfo release, int timeoutMs,
            CancellationToken cancellationToken, Action<UpdateDownloadProgress> reportDetailedProgress)
        {
            if (release == null || String.IsNullOrWhiteSpace(release.AssetDownloadUrl))
                throw new InvalidOperationException("该 Release 未附带可下载的 Windows 安装包，请前往发布页手动下载。");

            string stagingDir = Path.Combine(Path.GetTempPath(),
                "ccpm-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDir);
            string assetFileName = String.IsNullOrWhiteSpace(release.AssetName)
                ? (release.AssetKind == UpdateAssetKind.Executable ? ExecutableFileName : "update.zip")
                : Path.GetFileName(release.AssetName);
            string downloadedPath = Path.Combine(stagingDir, assetFileName);
            string extractDir = Path.Combine(stagingDir, "extracted");

            try
            {
                EmitProgress(reportDetailedProgress, "正在连接并下载 " + release.DisplayTag + "…", 0, release.AssetSize, 0);

                Stopwatch speedClock = Stopwatch.StartNew();
                long lastSampleTicks = 0;
                long lastSampleBytes = 0;
                double smoothedSpeed = 0;

                DownloadFile(release.AssetDownloadUrl, downloadedPath, timeoutMs, release.EffectiveProxyUri, cancellationToken,
                    delegate(long received, long total)
                    {
                        long effectiveTotal = total > 0 ? total : release.AssetSize;
                        long nowMs = speedClock.ElapsedMilliseconds;
                        if (nowMs - lastSampleTicks >= 180)
                        {
                            double dtSec = (nowMs - lastSampleTicks) / 1000.0;
                            if (dtSec > 0.05)
                            {
                                double inst = ((received - lastSampleBytes) / (1024.0 * 1024.0)) / dtSec;
                                smoothedSpeed = smoothedSpeed <= 0.001 ? inst : (smoothedSpeed * 0.45 + inst * 0.55);
                            }
                            lastSampleTicks = nowMs;
                            lastSampleBytes = received;
                        }

                        string stage;
                        if (effectiveTotal > 0)
                        {
                            int percent = (int)Math.Min(100, (received * 100) / effectiveTotal);
                            stage = "正在下载 " + release.DisplayTag + "（" + percent + "%）…";
                        }
                        else
                        {
                            long kb = received / 1024;
                            stage = "正在下载 " + release.DisplayTag + "（" + kb + " KB）…";
                        }
                        EmitProgress(reportDetailedProgress, stage, received, effectiveTotal, smoothedSpeed);
                    });

                cancellationToken.ThrowIfCancellationRequested();

                EmitProgress(reportDetailedProgress, "正在强制校验 SHA-256 完整性…", release.AssetSize, release.AssetSize, 0);
                string expectedSha256 = ResolveExpectedSha256(release, assetFileName, timeoutMs, cancellationToken);
                if (String.IsNullOrEmpty(expectedSha256))
                {
                    throw new UpdateNetworkException(UpdateErrorKind.VerificationFailed,
                        "未找到该版本的 SHA-256 校验摘要（SHA256SUMS.txt / .sha256），已中止自动替换以保障安全。");
                }

                string actualSha256 = ComputeFileSha256(downloadedPath);
                if (!String.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new UpdateNetworkException(UpdateErrorKind.VerificationFailed,
                        "下载包 SHA-256 校验不一致（预期 " + expectedSha256.Substring(0, 12) + "…，实际 " +
                        actualSha256.Substring(0, 12) + "…），已中止更新以保障安全。");
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (release.AssetKind == UpdateAssetKind.Executable ||
                    downloadedPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    ValidatePeExecutable(downloadedPath);
                    return downloadedPath;
                }

                EmitProgress(reportDetailedProgress, "正在安全解压更新包…", release.AssetSize, release.AssetSize, 0);
                return ExtractExecutableFromZip(downloadedPath, extractDir);
            }
            catch
            {
                TryDeleteDirectorySilently(stagingDir);
                throw;
            }
        }

        private static string ResolveExpectedSha256(ReleaseInfo release, string assetFileName,
            int timeoutMs, CancellationToken cancellationToken)
        {
            string[] urls = new[] { release.ChecksumDownloadUrl, release.FallbackChecksumDownloadUrl };
            foreach (string url in urls)
            {
                if (String.IsNullOrWhiteSpace(url)) continue;
                try
                {
                    string shaText = DownloadString(url, timeoutMs, false, release.EffectiveProxyUri, cancellationToken);
                    string matched = ParseSha256ForAsset(shaText, assetFileName);
                    if (!String.IsNullOrEmpty(matched)) return matched;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // 当前校验源获取失败时继续尝试备用校验源或 GitHub API 原生 digest。
                }
            }

            if (!String.IsNullOrWhiteSpace(release.AssetDigestSha256))
                return ParseDigestField(release.AssetDigestSha256);

            return null;
        }

        private static void EmitProgress(Action<UpdateDownloadProgress> callback, string stage,
            long received, long total, double speedMbps)
        {
            if (callback == null) return;
            callback(new UpdateDownloadProgress
            {
                Stage = stage,
                ReceivedBytes = received,
                TotalBytes = total,
                SpeedMegabytesPerSec = speedMbps
            });
        }

        /// <summary>
        /// 从 ZIP 中仅流式提取主程序 CodexCliProfileManager.exe，施加 64 MB 严格解压上限防止解压炸弹，并校验 PE 头。
        /// </summary>
        internal static string ExtractExecutableFromZip(string zipPath, string extractDir)
        {
            Directory.CreateDirectory(extractDir);
            string targetExe = Path.Combine(extractDir, ExecutableFileName);

            using (FileStream fs = File.OpenRead(zipPath))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                ZipArchiveEntry matchedEntry = null;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string entryFileName = Path.GetFileName(entry.FullName.Replace('\\', '/'));
                    if (String.Equals(entryFileName, ExecutableFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedEntry = entry;
                        if (String.Equals(entry.FullName, ExecutableFileName, StringComparison.OrdinalIgnoreCase))
                            break;
                    }
                }

                if (matchedEntry == null)
                    throw new InvalidOperationException("更新压缩包中未找到 " + ExecutableFileName + "。");

                if (matchedEntry.Length > MaxExtractedExecutableBytes)
                    throw new InvalidOperationException("更新包内可执行文件声明体积超过 64 MB 安全上限，已中止解压。");

                long totalWritten = 0;
                byte[] buffer = new byte[32768];
                using (Stream entryStream = matchedEntry.Open())
                using (FileStream outStream = File.Create(targetExe))
                {
                    int read;
                    while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        totalWritten += read;
                        if (totalWritten > MaxExtractedExecutableBytes)
                            throw new InvalidOperationException("更新包解压数据超过 64 MB 安全上限，已中止更新。");
                        outStream.Write(buffer, 0, read);
                    }
                }
            }

            ValidatePeExecutable(targetExe);
            return targetExe;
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

        /// <summary>
        /// 从 SHA256SUMS.txt（多行 "hash  filename"）或单文件 .sha256 中解析指定资产名的 SHA-256。
        /// </summary>
        internal static string ParseSha256ForAsset(string text, string assetFileName)
        {
            if (String.IsNullOrWhiteSpace(text)) return null;
            string cleaned = text.TrimStart('\uFEFF');
            string[] lines = cleaned.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            if (!String.IsNullOrWhiteSpace(assetFileName))
            {
                foreach (string rawLine in lines)
                {
                    string line = rawLine.Trim().TrimStart('\uFEFF');
                    if (line.Length < 64) continue;
                    Match m = Sha256Regex.Match(line);
                    if (!m.Success || m.Index > 0) continue;
                    string remainder = line.Substring(m.Length).Trim().TrimStart('*').Trim();
                    if (remainder.Length == 0) continue;
                    string listedName = Path.GetFileName(remainder.Replace('\\', '/'));
                    if (String.Equals(listedName, assetFileName, StringComparison.OrdinalIgnoreCase))
                        return m.Groups[1].Value.ToLowerInvariant();
                }
            }

            // 单行无文件名（或仅单资产 .sha256 文件）时回退首条 64 位十六进制摘要
            if (lines.Length == 1)
                return ParseSha256Text(lines[0]);

            return null;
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
            if (!info.Exists || info.Length < 1024 || info.Length > MaxExtractedExecutableBytes)
                throw new InvalidOperationException("解压出的可执行文件大小异常，已中止替换。");
            using (var stream = File.OpenRead(filePath))
            {
                int b0 = stream.ReadByte();
                int b1 = stream.ReadByte();
                if (b0 != 0x4D || b1 != 0x5A) // "MZ"
                    throw new InvalidOperationException("解压出的文件不是有效的 Windows 可执行文件。");
            }
        }

        private static string DownloadString(string url, int timeoutMs, bool githubApi, Uri proxyUri,
            CancellationToken cancellationToken)
        {
            EnsureTls();
            var request = CreateRequest(url, timeoutMs, githubApi, proxyUri);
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

        private static void DownloadFile(string url, string destinationPath, int timeoutMs, Uri proxyUri,
            CancellationToken cancellationToken, Action<long, long> onProgress)
        {
            EnsureTls();
            var request = CreateRequest(url, timeoutMs, false, proxyUri);
            request.ReadWriteTimeout = Math.Min(Math.Max(timeoutMs, ChunkIdleTimeoutMs), 30000);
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
                        if (input.CanTimeout)
                            input.ReadTimeout = ChunkIdleTimeoutMs;
                        long total = response.ContentLength;
                        if (total > MaxExtractedExecutableBytes)
                            throw new InvalidOperationException("更新包大小超过 64 MB 安全限制，已中止下载。");
                        long received = 0;
                        byte[] buffer = new byte[16384];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            received += read;
                            if (received > MaxExtractedExecutableBytes)
                                throw new InvalidOperationException("更新包已下载字节超过 64 MB 安全限制，已中止下载。");
                            output.Write(buffer, 0, read);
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
                catch (IOException ex)
                {
                    if (cancellationToken.IsCancellationRequested)
                        throw new OperationCanceledException(cancellationToken);
                    throw new UpdateNetworkException(UpdateErrorKind.Timeout,
                        "下载更新包时连接中断或单块超过 20 秒无数据响应：" + ex.Message, ex);
                }
            }
        }

        private static HttpWebRequest CreateRequest(string url, int timeoutMs, bool githubApi, Uri proxyUri)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Timeout = timeoutMs;
            request.ReadWriteTimeout = Math.Min(Math.Max(timeoutMs, ChunkIdleTimeoutMs), 30000);
            request.AllowAutoRedirect = true;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.UserAgent = "CodexCliProfileManager/" + AppVersion.Semantic;
            if (proxyUri != null)
                request.Proxy = new WebProxy(proxyUri);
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
                    return new UpdateNetworkException(UpdateErrorKind.RateLimited,
                        "GitHub API 匿名访问频率受限（HTTP " + status + "），暂时无法获取版本详情。", ex);
                }
                if (status == 404)
                    return new UpdateNetworkException(UpdateErrorKind.Other,
                        "尚未找到已发布的 GitHub Release（HTTP 404）。", ex);
            }

            if (ex.Status == WebExceptionStatus.Timeout)
                return new UpdateNetworkException(UpdateErrorKind.Timeout,
                    "直连 GitHub 超时，可能是当前网络较慢或代理未开启。", ex);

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
                if (ServicePointManager.DefaultConnectionLimit < 32)
                    ServicePointManager.DefaultConnectionLimit = 32;
                ServicePointManager.Expect100Continue = false;
            }
            catch
            {
            }
            tlsConfigured = true;
        }
    }
}
