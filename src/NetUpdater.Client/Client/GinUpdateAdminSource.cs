using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace NetUpdater
{
    /// <summary>
    /// 更新后台（开发时对接的是 Gin Update Admin 这类后台）的更新源：GET /api/v1/app/check?app_id=&amp;current_version=，匿名访问。
    /// 后台只负责存包和发包；包的格式和安装规则都在 NetUpdater 这边。
    /// </summary>
    public sealed class GinUpdateAdminSource : IUpdateSource
    {
        public string ServerUrl { get; set; }

        /// <summary>应用 ID；为空时用 UpdateOptions.AppId。</summary>
        public string AppId { get; set; }

        public async Task<UpdateCheckResult> CheckAsync(UpdateCheckContext context)
        {
            var result = new UpdateCheckResult();
            string server = (ServerUrl ?? string.Empty).Trim().TrimEnd('/');
            string appId = string.IsNullOrWhiteSpace(AppId) ? context.AppId : AppId.Trim();
            if (server.Length == 0)
            {
                result.Error = "还没有配置更新服务器地址";
                return result;
            }
            if (appId.Length == 0)
            {
                result.Error = "还没有配置应用 ID";
                return result;
            }
            string query = "api/v1/app/check?app_id=" + Uri.EscapeDataString(appId)
                + (context.IncludeCurrentVersion ? "&current_version=" + Uri.EscapeDataString(context.CurrentVersion) : string.Empty);
            Uri uri;
            if (!TryWebUri(server + "/" + query, out uri))
            {
                result.Error = "更新服务器地址无效：" + server;
                return result;
            }
            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri))
                using (HttpResponseMessage response = await HttpErrors.SendAsync(context.Options, context.Http, request, context.Options.CheckTimeout, context.CancellationToken).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        result.AppNotRegistered = response.StatusCode == HttpStatusCode.NotFound && IsAppNotRegistered(body);
                        if (result.AppNotRegistered)
                            result.Error = "更新服务器上没有登记本应用（应用 ID：" + appId + "）";
                        else if (response.StatusCode == HttpStatusCode.NotFound && IsNoRelease(body))
                            result.Error = "更新服务器上还没有发布本应用的更新包";
                        else
                            result.Error = HttpErrors.StatusText(response.StatusCode, body, "更新服务器上没有登记本应用，或者还没有发布更新包（应用 ID：" + appId + "）");
                    }
                    else
                    {
                        result.Info = ParseResponse(body);
                        if (!string.IsNullOrEmpty(result.Info.DownloadUrl))
                        {
                            result.Info.DownloadUrl = ResolveDownloadUrl(server, result.Info.DownloadUrl);
                        }
                        result.Succeeded = true;
                    }
                }
            }
            catch (Exception ex)
            {
                result.Error = HttpErrors.Describe(ex);
            }
            return result;
        }

        internal static bool TryWebUri(string text, out Uri uri)
        {
            if (Uri.TryCreate((text ?? string.Empty).Trim(), UriKind.Absolute, out uri)
                && (uri.Scheme == "http" || uri.Scheme == "https"))
            {
                return true;
            }
            uri = null;
            return false;
        }

        internal static bool IsAppNotRegistered(string body)
        {
            return body != null && (body.Contains("app_not_found") || body.Contains("app not registered") || body.Contains("app_not_registered"));
        }

        /// <summary>应用登记了，但后台还没给它发布过完整包：也是 404，code 是 no_release。</summary>
        internal static bool IsNoRelease(string body)
        {
            return body != null && (body.Contains("no_release") || body.Contains("no full versions"));
        }

        /// <summary>后台给的下载地址可能是绝对地址，也可能是相对服务器的路径。</summary>
        internal static string ResolveDownloadUrl(string server, string downloadUrl)
        {
            string url = (downloadUrl ?? string.Empty).Trim();
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return url;
            Uri baseUri;
            if (!TryWebUri(server + "/", out baseUri)) return url;
            return new Uri(baseUri, url.StartsWith("/", StringComparison.Ordinal) ? url : "/" + url).AbsoluteUri;
        }

        /// <summary>后台的答复可能是对象本身，也可能包在 data 里；两种都认。</summary>
        internal static UpdateInfo ParseResponse(string json)
        {
            JsonNode root = JsonNode.Parse(json);
            JsonNode o = root;
            if (root.Get("decision") == null && root.GetObject("data") != null) o = root.GetObject("data");
            var info = new UpdateInfo
            {
                Decision = o.GetString("decision"),
                Reason = o.GetString("reason"),
                TargetVersion = o.GetString("target_version"),
                DownloadUrl = o.GetString("download_url"),
                Hash = o.GetString("hash"),
                Filename = o.GetString("filename"),
                ForceUpdate = o.GetBoolean("force_update"),
                VersionsBehind = o.GetInt("versions_behind"),
                Size = o.GetLong("size")
            };
            string notesType = o.TypeOfMember("notes");
            if (notesType == "array")
            {
                foreach (JsonNode item in o.GetArray("notes"))
                {
                    if (item.SelfType == "object")
                    {
                        info.Notes.Add(new UpdateNote { Version = item.GetString("version"), Notes = item.GetString("notes") });
                    }
                    else
                    {
                        info.Notes.Add(new UpdateNote { Version = info.TargetVersion, Notes = item.SelfValue });
                    }
                }
            }
            else if (notesType != null && notesType != "null")
            {
                info.Notes.Add(new UpdateNote { Version = info.TargetVersion, Notes = o.Get("notes") ?? o.Describe("notes") });
            }
            string changelog = o.GetString("changelog");
            if (info.Notes.Count == 0 && !string.IsNullOrEmpty(changelog))
            {
                info.Notes.Add(new UpdateNote { Version = info.TargetVersion, Notes = changelog });
            }
            return info;
        }
    }
}
