using System;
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
