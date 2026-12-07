using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NetUpdater
{
    /// <summary>发布更新包到更新后台的输入。</summary>
    public sealed class PublishOptions
    {
        /// <summary>更新后台地址，如 http://服务器:端口。</summary>
        public string ServerUrl { get; set; }

        public string AppId { get; set; }

        public string PackagePath { get; set; }

        /// <summary>为空时读包里清单的版本号。</summary>
        public string Version { get; set; }

        /// <summary>full 或 patch；为空时读包里清单。</summary>
        public string Type { get; set; }

        /// <summary>仅补丁包：适用的起始版本；为空时读包里清单。</summary>
        public string[] FromVersions { get; set; }

        public string Changelog { get; set; }

        public bool Force { get; set; }

        /// <summary>现成的 token；给了就不用账号密码登录。</summary>
        public string Token { get; set; }

        public string Username { get; set; }

        public string Password { get; set; }

        public bool UseProxy { get; set; }

        public Action<HttpRequestMessage> ConfigureRequest { get; set; }
    }

    public sealed class PublishResult
    {
        public bool Succeeded { get; set; }
        public string Error { get; set; }

        /// <summary>实际发布的版本号、包类型和起始版本（没给就从包里清单读出来的结果）。</summary>
        public string Version { get; set; }
        public string Type { get; set; }
        public string[] FromVersions { get; set; }

        /// <summary>最终上传成功的接口：/api/v1/app/upload（管理员）或 /api/v1/agent/releases（推送账号）。</summary>
        public string Endpoint { get; set; }

        public string Response { get; set; }
    }

    /// <summary>
    /// 把更新包发布到更新后台（Gin Update Admin）：登录拿 token（或直接给 token），再 POST /api/v1/app/upload；
    /// 账号是推送账号（agent）时没有权限，自动改走 /api/v1/agent/releases。
    /// </summary>
    public static class UpdatePublisher
    {
        private sealed class PublishException : Exception
        {
            public PublishException(string message) : base(message) { }
        }

        public static async Task<PublishResult> PublishAsync(PublishOptions options, CancellationToken token = default(CancellationToken))
        {
            if (options == null) throw new ArgumentNullException("options");
            var result = new PublishResult();
            string server = (options.ServerUrl ?? string.Empty).Trim().TrimEnd('/');
            string appId = (options.AppId ?? string.Empty).Trim();
            string zip = (options.PackagePath ?? string.Empty).Trim();
            if (server.Length == 0)
            {
                result.Error = "没有给更新后台地址";
                return result;
            }
            if (appId.Length == 0)
            {
                result.Error = "没有给应用 ID";
                return result;
            }
            if (!File.Exists(zip))
            {
                result.Error = "找不到更新包：" + zip;
                return result;
            }

            // 没写的项从包里的清单取
            UpdateManifestData manifest = null;
            try { manifest = UpdateManifest.ReadFromZip(zip); }
            catch { manifest = null; }
            string version = (options.Version ?? (manifest != null ? manifest.Version : null) ?? string.Empty).Trim();
            string type = (options.Type ?? (manifest != null && manifest.Kind != null ? manifest.Kind : UpdateManifest.KindFull)).Trim().ToLowerInvariant();
            string[] from = options.FromVersions ?? (manifest != null && manifest.From != null ? manifest.From : new string[0]);
            result.Version = version;
            result.Type = type;
            result.FromVersions = from;
            if (version.Length == 0)
            {
                result.Error = "不知道版本号：请给出 Version，或用 pack 打包（包里带清单）";
                return result;
            }
            if (type != UpdateManifest.KindFull && type != UpdateManifest.KindPatch)
            {
                result.Error = "包类型只能是 full 或 patch：" + type;
                return result;
            }
            if (type == UpdateManifest.KindPatch && from.Length == 0)
            {
                result.Error = "补丁包需要给出适用的起始版本（FromVersions）";
                return result;
            }

            using (var handler = new HttpClientHandler { UseProxy = options.UseProxy })
            using (var client = new HttpClient(handler, true) { Timeout = TimeSpan.FromMinutes(10) })
            {
                string accessToken = (options.Token ?? string.Empty).Trim();
                if (accessToken.Length == 0)
                {
                    if (string.IsNullOrWhiteSpace(options.Username))
                    {
                        result.Error = "需要登录：给出账号和密码，或给出 Token";
                        return result;
                    }
                    if (string.IsNullOrEmpty(options.Password))
                    {
                        result.Error = "没有给密码";
                        return result;
                    }
                    try
                    {
                        accessToken = await LoginAsync(options, client, server, token).ConfigureAwait(false);
                    }
                    catch (PublishException ex)
                    {
                        result.Error = ex.Message;
                        return result;
                    }
                    catch (Exception ex)
                    {
                        result.Error = "登录失败：" + ex.Message;
                        return result;
                    }
                }

                // 每次尝试都要新建表单（发过的内容不能重发）；只有「没权限」才值得换接口再试
                string[] endpoints = { "/api/v1/app/upload", "/api/v1/agent/releases" };
                string lastError = null;
                foreach (string endpoint in endpoints)
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Post, server + endpoint))
                    {
                        request.Content = BuildForm(appId, version, type, options.Changelog, options.Force, type == UpdateManifest.KindPatch ? from[0] : null, zip);
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                        if (options.ConfigureRequest != null) options.ConfigureRequest(request);
                        try
                        {
                            using (HttpResponseMessage response = await client.SendAsync(request, token).ConfigureAwait(false))
                            {
                                string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                                if (response.IsSuccessStatusCode)
                                {
                                    result.Succeeded = true;
                                    result.Endpoint = endpoint;
                                    result.Response = text;
                                    return result;
                                }
                                lastError = (int)response.StatusCode + " " + ErrorMessage(text);
                                // 管理员接口返回 401 / 403 说明是推送账号：换它自己的接口
                                if (response.StatusCode != HttpStatusCode.Unauthorized && response.StatusCode != HttpStatusCode.Forbidden) break;
                            }
                        }
                        catch (Exception ex)
                        {
                            result.Error = "上传失败：" + ex.Message;
                            return result;
                        }
                    }
                }
                result.Error = "上传失败：" + lastError;
                return result;
            }
        }

        private static async Task<string> LoginAsync(PublishOptions options, HttpClient client, string server, CancellationToken token)
        {
            string body = "{\"username\":" + JsonString(options.Username) + ",\"password\":" + JsonString(options.Password) + "}";
            using (var request = new HttpRequestMessage(HttpMethod.Post, server + "/api/v1/auth/login"))
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                if (options.ConfigureRequest != null) options.ConfigureRequest(request);
                using (HttpResponseMessage response = await client.SendAsync(request, token).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        throw new PublishException("登录失败：" + (int)response.StatusCode + " " + ErrorMessage(text));
                    }
                    JsonNode json;
                    try { json = JsonNode.Parse(text); }
                    catch { json = null; }
                    string tokenValue = json != null ? json.Get("token") : null;
                    JsonNode data = json != null ? json.GetObject("data") : null;
                    if (tokenValue == null && data != null) tokenValue = data.Get("token");
                    if (string.IsNullOrEmpty(tokenValue)) throw new PublishException("登录返回里没有 token：" + text);
                    return tokenValue;
                }
            }
        }

        private static MultipartFormDataContent BuildForm(string appId, string version, string type, string changelog, bool force, string fromVersion, string zip)
        {
            var content = new MultipartFormDataContent();
            AddField(content, "app_id", appId);
            AddField(content, "version", version);
            AddField(content, "type", type);
            AddField(content, "changelog", changelog);
            AddField(content, "force_update", force ? "true" : "false");
            if (!string.IsNullOrEmpty(fromVersion)) AddField(content, "from_version", fromVersion);
            var fileContent = new StreamContent(new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read));
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            fileContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"file\"", FileName = "\"" + Path.GetFileName(zip) + "\"" };
            content.Add(fileContent);
            return content;
        }

        private static void AddField(MultipartFormDataContent content, string name, string value)
        {
            var part = new StringContent(value ?? string.Empty, Encoding.UTF8);
            part.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"" + name + "\"" };
            content.Add(part);
        }

        private static string ErrorMessage(string body)
        {
            try
            {
                JsonNode json = JsonNode.Parse(body);
                return json.Get("error") ?? json.Get("message") ?? body;
            }
            catch
            {
                return body;
            }
        }

        private static string JsonString(string value)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in value ?? string.Empty)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }
}
