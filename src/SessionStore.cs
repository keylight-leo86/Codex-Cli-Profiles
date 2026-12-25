using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace CodexCliProfileManager
{
    /// <summary>ImportCliSessions 的结果统计。</summary>
    internal sealed class SessionImportResult
    {
        public int Imported;
        public int AlreadyPresent;
        public int Failed;
    }

    /// <summary>
    /// 会话列举与少量文件级操作。只读取 rollout 文件首行的 session_meta，
    /// 不解析 sqlite；归档/删除等存储变更一律交给 codex 原生命令（见 CodexLauncher）。
    /// </summary>
    internal static class SessionStore
    {
        /// <summary>隔离版 CLI（TUI）会话的 originator；桌面端为 Codex Desktop 等其他值。</summary>
        public const string CliOriginator = "codex-tui";

        private const string IndexFileName = "session_index.jsonl";
        private const string SessionsDirName = "sessions";

        private static readonly Regex RolloutIdRegex = new Regex(
            @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\.jsonl$",
            RegexOptions.Compiled);

        private sealed class CachedSessionEntry
        {
            public DateTime LastWriteUtc;
            public long FileLength;
            public SessionSummary Summary;
            public string Originator;
        }

        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, CachedSessionEntry> SessionMetaCache =
            new Dictionary<string, CachedSessionEntry>(StringComparer.OrdinalIgnoreCase);

        private static SessionSummary CloneSummary(SessionSummary src, string overrideName)
        {
            return new SessionSummary
            {
                Id = src.Id,
                Name = overrideName ?? "",
                TimestampUtc = src.TimestampUtc,
                Cwd = src.Cwd,
                Provider = src.Provider,
                FilePath = src.FilePath
            };
        }

        /// <summary>
        /// 列出 home 下的会话，按时间倒序。利用 (FilePath, LastWriteTimeUtc, Length) 内存增量缓存，
        /// 避免上千条会话文件在切换标签页时重复打开磁盘文件造成 UI 卡顿。
        /// </summary>
        public static List<SessionSummary> ListSessions(string home, bool filterCliOnly)
        {
            var result = new List<SessionSummary>();
            if (String.IsNullOrWhiteSpace(home)) return result;
            string sessionsDir = Path.Combine(home, SessionsDirName);
            if (!Directory.Exists(sessionsDir)) return result;

            Dictionary<string, string> names = ReadIndexNames(home);
            FileInfo[] fileInfos;
            try
            {
                var dirInfo = new DirectoryInfo(sessionsDir);
                fileInfos = dirInfo.GetFiles("*.jsonl", SearchOption.AllDirectories);
            }
            catch
            {
                return result;
            }

            foreach (FileInfo fi in fileInfos)
            {
                string fullPath = fi.FullName;
                DateTime lastWrite = fi.LastWriteTimeUtc;
                long length = fi.Length;

                SessionSummary baseSummary = null;
                string originator = null;
                bool hit = false;

                lock (CacheLock)
                {
                    CachedSessionEntry cached;
                    if (SessionMetaCache.TryGetValue(fullPath, out cached) &&
                        cached.LastWriteUtc == lastWrite && cached.FileLength == length)
                    {
                        baseSummary = cached.Summary;
                        originator = cached.Originator;
                        hit = true;
                    }
                }

                if (!hit)
                {
                    if (!TryReadSession(fullPath, out baseSummary, out originator))
                        baseSummary = null;

                    lock (CacheLock)
                    {
                        // 防止极端长期运行无限膨胀，超过 8000 条时温和重置缓存
                        if (SessionMetaCache.Count > 8000) SessionMetaCache.Clear();
                        SessionMetaCache[fullPath] = new CachedSessionEntry
                        {
                            LastWriteUtc = lastWrite,
                            FileLength = length,
                            Summary = baseSummary,
                            Originator = originator
                        };
                    }
                }

                if (baseSummary == null) continue;
                if (filterCliOnly &&
                    !String.Equals(originator, CliOriginator, StringComparison.Ordinal))
                    continue;

                string name;
                names.TryGetValue(baseSummary.Id, out name);
                result.Add(CloneSummary(baseSummary, name));
            }

            result.Sort(delegate(SessionSummary left, SessionSummary right)
            {
                int byTime = right.TimestampUtc.CompareTo(left.TimestampUtc);
                return byTime != 0
                    ? byTime
                    : String.CompareOrdinal(right.FilePath, left.FilePath);
            });
            return result;
        }

        /// <summary>只读取文件首行并解析；失败返回 false。</summary>
        public static bool TryReadSession(string filePath, out SessionSummary summary,
            out string originator)
        {
            summary = null;
            originator = null;
            try
            {
                string firstLine;
                // FileShare.ReadWrite：codex 运行中会持续追加该文件。
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    firstLine = reader.ReadLine();
                }
                if (!TryParseSessionMeta(firstLine, out summary, out originator)) return false;

                if (String.IsNullOrEmpty(summary.Id))
                {
                    Match match = RolloutIdRegex.Match(Path.GetFileName(filePath));
                    if (!match.Success) return false;
                    summary.Id = match.Groups[1].Value;
                }
                if (summary.TimestampUtc == DateTime.MinValue)
                    summary.TimestampUtc = File.GetLastWriteTimeUtc(filePath);
                summary.FilePath = filePath;
                return true;
            }
            catch
            {
                summary = null;
                return false;
            }
        }

        /// <summary>
        /// 解析 rollout 首行的 session_meta。目标字段（id/timestamp/cwd/originator/
        /// model_provider）都位于 payload 内、base_instructions 之前，因此只在这段区间内
        /// 取首个匹配，避免误中大段指令文本里的同名词。
        /// </summary>
        public static bool TryParseSessionMeta(string line, out SessionSummary summary,
            out string originator)
        {
            summary = null;
            originator = null;
            if (String.IsNullOrWhiteSpace(line)) return false;
            string trimmed = line.TrimStart('\uFEFF', ' ', '\t');
            if (trimmed.Length == 0 || trimmed[0] != '{') return false;
            if (trimmed.IndexOf("\"session_meta\"", StringComparison.Ordinal) < 0) return false;

            int payloadIndex = trimmed.IndexOf("\"payload\"", StringComparison.Ordinal);
            if (payloadIndex < 0) return false;
            int end = trimmed.IndexOf("\"base_instructions\"", payloadIndex,
                StringComparison.Ordinal);
            string payload = end < 0
                ? trimmed.Substring(payloadIndex)
                : trimmed.Substring(payloadIndex, end - payloadIndex);

            var parsed = new SessionSummary();
            parsed.Id = ProviderStore.ExtractJsonString(payload, "\"id\"") ?? "";
            parsed.Cwd = ProviderStore.ExtractJsonString(payload, "\"cwd\"") ?? "";
            parsed.Provider = ProviderStore.ExtractJsonString(payload, "\"model_provider\"") ?? "";
            originator = ProviderStore.ExtractJsonString(payload, "\"originator\"") ?? "";

            // payload 内的 timestamp 是会话创建时间；缺失时退回行首的外层 timestamp。
            string timestamp = ProviderStore.ExtractJsonString(payload, "\"timestamp\"") ??
                ProviderStore.ExtractJsonString(trimmed.Substring(0, payloadIndex), "\"timestamp\"");
            parsed.TimestampUtc = ParseTimestamp(timestamp);

            summary = parsed;
            return true;
        }

        private static DateTime ParseTimestamp(string text)
        {
            DateTime value;
            if (!String.IsNullOrWhiteSpace(text) &&
                DateTime.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value))
                return value;
            return DateTime.MinValue;
        }

        // ---------- session_index.jsonl ----------

        public static string GetIndexPath(string home)
        {
            return Path.Combine(home, IndexFileName);
        }

        /// <summary>
        /// 读取 id → thread_name。索引为追加式日志，同一 id 可出现多次，以最后一条为准。
        /// </summary>
        public static Dictionary<string, string> ReadIndexNames(string home)
        {
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string path = GetIndexPath(home);
            if (!File.Exists(path)) return names;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.IndexOf("\"thread_name\"", StringComparison.Ordinal) < 0) continue;
                        string id = ProviderStore.ExtractJsonString(line, "\"id\"");
                        string name = ProviderStore.ExtractJsonString(line, "\"thread_name\"");
                        if (String.IsNullOrEmpty(id) || name == null) continue;
                        names[id] = name;
                    }
                }
            }
            catch
            {
                // 索引读不到时只是没有名称，不影响列表。
            }
            return names;
        }

        public static string BuildIndexLine(string id, string name, DateTime updatedUtc)
        {
            return "{\"id\":" + TomlGenerator.JsonString(id) +
                ",\"thread_name\":" + TomlGenerator.JsonString(name) +
                ",\"updated_at\":" + TomlGenerator.JsonString(
                    updatedUtc.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",
                        CultureInfo.InvariantCulture)) + "}";
        }

        /// <summary>
        /// 重命名会话。codex 0.167 没有 rename 子命令，这里按 codex 自身的写法向
        /// session_index.jsonl 追加一条新记录（同 id 以最后一条为准），不改动已有行。
        /// </summary>
        public static void Rename(string home, string id, string newName)
        {
            if (String.IsNullOrWhiteSpace(id))
                throw new InvalidOperationException("会话 ID 为空，无法重命名。");
            string name = (newName ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (name.Length == 0)
                throw new InvalidOperationException("会话名称不能为空。");
            AppendIndexLines(home, new[] { BuildIndexLine(id, name, DateTime.UtcNow) });
        }

        private static void AppendIndexLines(string home, IEnumerable<string> lines)
        {
            Directory.CreateDirectory(home);
            string path = GetIndexPath(home);
            var sb = new StringBuilder();
            if (File.Exists(path) && !EndsWithNewline(path)) sb.Append('\n');
            foreach (string line in lines) sb.Append(line).Append('\n');
            if (sb.Length == 0) return;
            byte[] bytes = new UTF8Encoding(false).GetBytes(sb.ToString());
            // 一次 Write 追加，尽量与 codex 自身的追加互不撕裂。
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
                FileShare.ReadWrite))
            {
                stream.Write(bytes, 0, bytes.Length);
            }
        }

        private static bool EndsWithNewline(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length == 0) return true;
                stream.Seek(-1, SeekOrigin.End);
                return stream.ReadByte() == '\n';
            }
        }

        // ---------- 导入 ----------

        /// <summary>
        /// 把共享库中 originator == codex-tui 的会话复制到隔离目录（保持 sessions 下的
        /// 相对路径），并为带名称的会话追加索引行。只复制，不改动、不删除原文件；
        /// 目标已存在同名文件或同 id 会话时跳过。
        /// </summary>
        public static SessionImportResult ImportCliSessions(string sharedHome, string isolatedHome)
        {
            var result = new SessionImportResult();
            if (CodexHomes.SamePath(sharedHome, isolatedHome))
                throw new InvalidOperationException("来源与目标是同一个目录，无需导入。");

            string sourceRoot = Path.Combine(sharedHome, SessionsDirName);
            string targetRoot = Path.Combine(isolatedHome, SessionsDirName);
            List<SessionSummary> source = ListSessions(sharedHome, true);

            var existingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SessionSummary existing in ListSessions(isolatedHome, false))
                existingIds.Add(existing.Id);
            Dictionary<string, string> targetNames = ReadIndexNames(isolatedHome);

            var indexLines = new List<string>();
            foreach (SessionSummary session in source)
            {
                try
                {
                    string relative = GetRelativePath(sourceRoot, session.FilePath);
                    string target = Path.Combine(targetRoot, relative);
                    if (existingIds.Contains(session.Id) || File.Exists(target))
                    {
                        result.AlreadyPresent++;
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(session.FilePath, target, false);
                    existingIds.Add(session.Id);
                    result.Imported++;
                    if (!String.IsNullOrEmpty(session.Name) && !targetNames.ContainsKey(session.Id))
                    {
                        indexLines.Add(BuildIndexLine(session.Id, session.Name, DateTime.UtcNow));
                        targetNames[session.Id] = session.Name;
                    }
                }
                catch
                {
                    result.Failed++;
                }
            }

            if (indexLines.Count > 0) AppendIndexLines(isolatedHome, indexLines);
            return result;
        }

        private static string GetRelativePath(string root, string fullPath)
        {
            string normalizedRoot = Path.GetFullPath(root).TrimEnd('\\', '/') + "\\";
            string normalized = Path.GetFullPath(fullPath);
            if (normalized.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                return normalized.Substring(normalizedRoot.Length);
            return Path.GetFileName(fullPath);
        }

        /// <summary>会话 ID 的短显示形式（前 8 位）。</summary>
        public static string ShortId(string id)
        {
            if (String.IsNullOrEmpty(id)) return "";
            return id.Length <= 8 ? id : id.Substring(0, 8);
        }
    }
}
