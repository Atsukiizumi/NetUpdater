using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Threading.Tasks;

namespace NetUpdater
{
    /// <summary>
    /// 静态清单更新源：清单是一个放在 HTTP 服务器或共享目录上的 JSON 文件，列出每个版本的更新包。
    /// 不需要任何服务端程序；有没有新版本由客户端比较版本号得出。
    /// </summary>
    public sealed class ManifestUpdateSource : IUpdateSource
    {
        /// <summary>清单地址：http(s)://… 的地址，或本地 / 共享目录上的文件路径。包的 url 相对清单所在的位置。</summary>
        public string Location { get; set; }

        public async Task<UpdateCheckResult> CheckAsync(UpdateCheckContext context)
        {
            var result = new UpdateCheckResult();
            string location = (Location ?? string.Empty).Trim();
            if (location.Length == 0)
            {
                result.Error = "还没有配置更新清单地址";
                return result;
            }
            Uri web;
            bool isWeb = GinUpdateAdminSource.TryWebUri(location, out web);
            string text;
            try
            {
                if (isWeb)
                {
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, web))
                    {
                        request.Headers.Accept.ParseAdd("application/json");
                        using (HttpResponseMessage response = await HttpErrors.SendAsync(context.Options, context.Http, request, context.Options.CheckTimeout, context.CancellationToken).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode)
                            {
                                result.Error = "读取更新清单失败，服务器返回 " + (int)response.StatusCode;
                                return result;
                            }
                            text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        }
                    }
                }
                else
                {
                    if (!File.Exists(location))
                    {
                        result.Error = "找不到更新清单：" + location;
                        return result;
                    }
                    text = File.ReadAllText(location);
                }
            }
            catch (Exception ex)
            {
                result.Error = HttpErrors.Describe(ex, "读取更新清单失败：", "读取更新清单超时");
                return result;
            }

            try
            {
                ReleaseManifest manifest = Json.FromJson<ReleaseManifest>(text);
                if (manifest == null) throw new InvalidDataException("清单是空的");
                UpdateInfo info = Pick(manifest, context.CurrentVersion);
                // 没有新版本时没有下载地址
                if (!string.IsNullOrEmpty(info.DownloadUrl))
                {
                    info.DownloadUrl = ResolveUrl(location, isWeb ? web : null, info.DownloadUrl);
                    // 本地清单可以顺手读出包的真实大小；包暂时不在（比如还没拷过来）不算错，下载时会报
                    if (!isWeb && info.Size <= 0 && IsFileUrl(info.DownloadUrl))
                    {
                        try
                        {
                            string packagePath = FilePathOf(info.DownloadUrl);
                            if (File.Exists(packagePath)) info.Size = new FileInfo(packagePath).Length;
                        }
                        catch
                        {
                        }
                    }
                }
                result.Info = info;
                result.Succeeded = true;
            }
            catch (Exception ex)
            {
                result.Error = "更新清单有问题：" + ex.Message;
            }
            return result;
        }

        /// <summary>
        /// 从清单里挑出给当前版本用的包：latest 比当前版本新才有更新；有适用的补丁包用补丁，否则用完整包。
        /// 抛 InvalidDataException 表示清单本身有问题。
        /// </summary>
        public static UpdateInfo Pick(ReleaseManifest manifest, string currentVersion)
        {
            if (manifest == null) throw new InvalidDataException("清单是空的");
            if (manifest.Format != 0 && manifest.Format != ReleaseManifest.CurrentFormat) throw new InvalidDataException("不认识的清单格式 " + manifest.Format);
            List<ReleaseEntry> releases = new List<ReleaseEntry>(manifest.Releases ?? new List<ReleaseEntry>());
            releases.RemoveAll(r => r == null || string.IsNullOrWhiteSpace(r.Version));
            if (releases.Count == 0) throw new InvalidDataException("清单里没有任何版本");
            string current = (currentVersion ?? string.Empty).Trim();
            foreach (ReleaseEntry release in releases) NormalizeKind(release);

            string latest;
            if (!string.IsNullOrWhiteSpace(manifest.Latest))
            {
                latest = manifest.Latest.Trim();
            }
            else
            {
                latest = releases[0].Version.Trim();
                foreach (ReleaseEntry release in releases)
                {
                    if (VersionMath.Compare(release.Version.Trim(), latest) > 0) latest = release.Version.Trim();
                }
            }
            if (VersionMath.Compare(latest, current) <= 0)
            {
                return new UpdateInfo
                {
                    Decision = "up_to_date",
                    Reason = VersionMath.Compare(latest, current) == 0 ? "current" : "ahead",
                    TargetVersion = current.Length == 0 ? latest : current
                };
            }

            ReleaseEntry patch = null, full = null;
            int patchCount = 0;
            foreach (ReleaseEntry release in releases)
            {
                if (!string.Equals(release.Version.Trim(), latest, StringComparison.OrdinalIgnoreCase)) continue;
                if (release.Kind == UpdateManifest.KindPatch)
                {
                    patchCount++;
                    if (patch == null && AppliesTo(release, current)) patch = release;
                }
                else if (full == null)
                {
                    full = release;
                }
            }
            ReleaseEntry chosen;
            string reason;
            if (patch != null)
            {
                chosen = patch;
                reason = "patch_matched";
            }
            else if (full != null)
            {
                chosen = full;
                reason = "no_patch";
            }
            else
            {
                throw new InvalidDataException("最新版 " + latest + " 只有补丁包，而且都不适用于当前版本 " + current + "；请在清单里给它补一个完整包");
            }
            var info = new UpdateInfo
            {
                Decision = chosen.Kind,
                Reason = reason,
                TargetVersion = latest,
                DownloadUrl = chosen.Url,
                Hash = chosen.Sha256,
                Filename = FileNameOf(chosen.Url),
                Size = chosen.Size,
                ForceUpdate = chosen.Force,
                VersionsBehind = CountBehind(releases, current, latest)
            };
            BuildNotes(info, releases, current, chosen, manifest.Notes);
            return info;
        }

        private static void NormalizeKind(ReleaseEntry release)
        {
            string kind = (release.Kind ?? UpdateManifest.KindFull).Trim().ToLowerInvariant();
            if (kind.Length == 0) kind = UpdateManifest.KindFull;
            if (kind != UpdateManifest.KindFull && kind != UpdateManifest.KindPatch) throw new InvalidDataException("版本 " + release.Version + " 的包类型不认识：" + release.Kind);
            release.Kind = kind;
        }

        private static bool AppliesTo(ReleaseEntry release, string current)
        {
            // 没写 from 的补丁包视为适用于任何版本（和安装引擎的规则一致）
            if (release.From == null || release.From.Length == 0 || current.Length == 0) return true;
            foreach (string from in release.From)
            {
                if (string.Equals((from ?? string.Empty).Trim(), current, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static int CountBehind(List<ReleaseEntry> releases, string current, string latest)
        {
            var versions = new SortedSet<string>(Comparer<string>.Create(VersionMath.Compare));
            foreach (ReleaseEntry release in releases)
            {
                string version = release.Version.Trim();
                if (VersionMath.Compare(version, current) > 0 && VersionMath.Compare(version, latest) <= 0) versions.Add(version);
            }
            return versions.Count;
        }

        /// <summary>把当前版本之后每个版本的更新说明按版本从旧到新列出来；一个都没有时退回选中那个包自己的说明。</summary>
        private static void BuildNotes(UpdateInfo info, List<ReleaseEntry> releases, string current, ReleaseEntry chosen, string manifestNotes)
        {
            var versions = new SortedSet<string>(Comparer<string>.Create(VersionMath.Compare));
            foreach (ReleaseEntry release in releases)
            {
                if (VersionMath.Compare(release.Version.Trim(), current) > 0) versions.Add(release.Version.Trim());
            }
            foreach (string version in versions)
            {
                var lines = new List<string>();
                foreach (ReleaseEntry release in releases)
                {
                    string notes = (release.Notes ?? string.Empty).Trim();
                    if (string.Equals(release.Version.Trim(), version, StringComparison.OrdinalIgnoreCase) && notes.Length > 0 && !lines.Contains(notes)) lines.Add(notes);
                }
                if (lines.Count > 0) info.Notes.Add(new UpdateNote { Version = version, Notes = string.Join("\n", lines.ToArray()) });
            }
            if (info.Notes.Count == 0)
            {
                string notes = (chosen.Notes ?? string.Empty).Trim();
                if (notes.Length == 0) notes = (manifestNotes ?? string.Empty).Trim();
                if (notes.Length > 0) info.Notes.Add(new UpdateNote { Version = info.TargetVersion, Notes = notes });
            }
        }

        private static string FileNameOf(string url)
        {
            string name = (url ?? string.Empty).Trim();
            int query = name.IndexOfAny(new[] { '?', '#' });
            if (query >= 0) name = name.Substring(0, query);
            return name.Length == 0 ? string.Empty : Path.GetFileName(name.Replace('\\', '/'));
        }

        /// <summary>把清单里的 url 变成客户端能直接用的地址：相对清单所在的位置，也可以写绝对地址。</summary>
        internal static string ResolveUrl(string location, Uri webBase, string url)
        {
            url = (url ?? string.Empty).Trim();
            if (url.Length == 0) throw new InvalidDataException("清单里的下载地址是空的");
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return url;
            if (webBase != null)
            {
                Uri resolved = new Uri(webBase, url.StartsWith("/", StringComparison.Ordinal) ? url : url.Replace('\\', '/'));
                // AbsoluteUri 是转义过的形式（空格、中文都会变成 %xx），可以直接拿去下载
                return resolved.AbsoluteUri;
            }
            string baseDirectory = Path.GetDirectoryName(Path.GetFullPath(location));
            if (url.StartsWith(@"\\", StringComparison.Ordinal)) return url;
            return Path.IsPathRooted(url) ? url : Path.GetFullPath(Path.Combine(baseDirectory, url.Replace('/', Path.DirectorySeparatorChar)));
        }

        internal static bool IsFileUrl(string url)
        {
            return (url ?? string.Empty).Trim().Length > 0 && !url.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        internal static string FilePathOf(string url)
        {
            string path = url.Trim();
            if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) path = new Uri(path).LocalPath;
            return path;
        }
    }

    /// <summary>静态清单文件的内容。</summary>
    [DataContract]
    public sealed class ReleaseManifest
    {
        public const int CurrentFormat = 1;

        [DataMember(Name = "format", EmitDefaultValue = false)]
        public int Format { get; set; } = CurrentFormat;

        /// <summary>最新版本号。不写则取 releases 里最大的版本。</summary>
        [DataMember(Name = "latest", EmitDefaultValue = false)]
        public string Latest { get; set; }

        [DataMember(Name = "releases")]
        public List<ReleaseEntry> Releases { get; set; } = new List<ReleaseEntry>();

        /// <summary>整个应用的说明；某个版本自己没写 notes 时用它。</summary>
        [DataMember(Name = "notes", EmitDefaultValue = false)]
        public string Notes { get; set; }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            Format = CurrentFormat;
            Releases = new List<ReleaseEntry>();
        }
    }

    /// <summary>清单里的一个更新包。</summary>
    [DataContract]
    public sealed class ReleaseEntry
    {
        [DataMember(Name = "version")]
        public string Version { get; set; }

        /// <summary>full（默认）或 patch。</summary>
        [DataMember(Name = "kind", EmitDefaultValue = false)]
        public string Kind { get; set; } = UpdateManifest.KindFull;

        /// <summary>仅补丁包：适用的起始版本。</summary>
        [DataMember(Name = "from", EmitDefaultValue = false)]
        public string[] From { get; set; }

        /// <summary>包的地址：相对清单所在的位置，或绝对地址。</summary>
        [DataMember(Name = "url")]
        public string Url { get; set; }

        [DataMember(Name = "sha256", EmitDefaultValue = false)]
        public string Sha256 { get; set; }

        [DataMember(Name = "size")]
        public long Size { get; set; }

        [DataMember(Name = "notes", EmitDefaultValue = false)]
        public string Notes { get; set; }

        [DataMember(Name = "force")]
        public bool Force { get; set; }

        [DataMember(Name = "publishedAt", EmitDefaultValue = false)]
        public string PublishedAt { get; set; }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            Kind = UpdateManifest.KindFull;
        }
    }
}
