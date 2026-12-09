using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NetUpdater
{
    internal static class HttpErrors
    {
        /// <summary>把网络异常变成给用户看的一句话：取最里层的异常，取消或超时统一说超时。</summary>
        public static string Describe(Exception exception, string prefix, string timeoutMessage)
        {
            Exception real = exception;
            while (real.InnerException != null) real = real.InnerException;
            if (real is TimeoutException || real is TaskCanceledException || real is OperationCanceledException) return timeoutMessage;
            return prefix + real.Message;
        }

        public static string Describe(Exception exception)
        {
            return Describe(exception, "连不上更新服务器：", UpdateManager.CheckTimeoutError);
        }

        /// <summary>
        /// 服务器返回非 2xx 时给用户看的一句话：常见的状态码说成人话，括号里带上服务器给的 code 和说明，方便排查。
        /// 404 的含义取决于请求的是什么（检查更新还是下载更新包），由调用方给 notFoundText。
        /// </summary>
        public static string StatusText(HttpStatusCode status, string body, string notFoundText)
        {
            string reason;
            switch ((int)status)
            {
                case 400: reason = "更新服务器认为请求的参数不对（版本号要是 x.y.z 这样的三段式）"; break;
                case 401: reason = "更新服务器要求身份验证，本程序没有访问权限"; break;
                case 403: reason = "更新服务器拒绝了这个请求，本应用的更新可能已经停用"; break;
                case 404: reason = notFoundText; break;
                case 410: reason = "这个更新包已经被撤回，请重新检查更新"; break;
                case 429: reason = "检查得太频繁，更新服务器暂时拒绝了请求，稍等几秒再试"; break;
                default:
                    if ((int)status >= 500)
                    {
                        reason = "更新服务器出了故障";
                        break;
                    }
                    return "更新服务器返回 " + Detail((int)status, body);
            }
            return reason + "（服务器返回 " + Detail((int)status, body) + "）";
        }

        /// <summary>状态码 + 服务器给的说明： ErrorResponse 是「code：error」，不是 JSON 时用正文，都没有就只有状态码。</summary>
        private static string Detail(int status, string body)
        {
            string detail = null;
            try
            {
                JsonNode json = JsonNode.Parse(body);
                string error = json.Get("error") ?? json.Get("message");
                string code = json.Get("code");
                detail = !string.IsNullOrEmpty(code) && !string.IsNullOrEmpty(error) && !string.Equals(code, error, StringComparison.OrdinalIgnoreCase)
                    ? code + "：" + error
                    : error;
            }
            catch
            {
                detail = null;
            }
            if (string.IsNullOrEmpty(detail)) detail = body ?? string.Empty;
            detail = detail.Trim();
            if (detail.Length == 0) return status.ToString();
            if (detail.Length > 200) detail = detail.Substring(0, 200) + "…";
            return status + "：" + detail;
        }

        /// <summary>发请求：套上超时和定制请求头。超时抛 TimeoutException。</summary>
        public static async Task<HttpResponseMessage> SendAsync(UpdateOptions options, HttpClient http, HttpRequestMessage request, TimeSpan timeout, CancellationToken token)
        {
            if (options.ConfigureRequest != null) options.ConfigureRequest(request);
            using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                cancellation.CancelAfter(timeout);
                try
                {
                    return await http.SendAsync(request, cancellation.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex)
                {
                    // 调用方自己取消的原样抛出，超时的换成 TimeoutException
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException(timeout.TotalSeconds + " 秒内没有响应", ex);
                }
            }
        }
    }
}
