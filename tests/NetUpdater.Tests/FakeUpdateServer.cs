using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace NetUpdater.Tests
{
    /// <summary>
    /// 测试用的假更新后台：按 Gin Update Admin 的接口约定应答（GET /api/v1/app/check、下载、登录、上传），也能当静态文件服务器。
    /// 用原生 TcpListener 手写 HTTP/1.1，不需要管理员权限，也不依赖真实服务器。
    /// </summary>
    internal sealed class FakeUpdateServer : IDisposable
    {
        public sealed class Request
        {
            public string Method;
            public string Target;
            public string Body;
            public byte[] RawBody;
            /// <summary>Authorization 请求头的值；没有则为 null。</summary>
            public string Authorization;
        }

        public sealed class Response
        {
            public int Status = 200;
            public string ContentType = "application/json; charset=utf-8";
            public byte[] Body = new byte[0];
            public Dictionary<string, string> Headers = new Dictionary<string, string>();

            public static Response Json(string json)
            {
                return new Response { Body = Encoding.UTF8.GetBytes(json) };
            }

            public static Response Error(int status, string code, string message)
            {
                return new Response { Status = status, Body = Encoding.UTF8.GetBytes("{\"code\":\"" + code + "\",\"error\":\"" + message + "\"}") };
            }
        }

        private readonly TcpListener _listener;
        private readonly Thread _thread;
        private volatile bool _stopped;

        /// <summary>每次请求都会调用；按路径返回应答。记录调用情况由实现自己保存。</summary>
        public Func<Request, Response> Handler = delegate(Request request) { return Response.Error(404, "not_found", "no handler"); };

        public string BaseUrl { get; private set; }

        public FakeUpdateServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = "http://127.0.0.1:" + port;
            _thread = new Thread(AcceptLoop) { IsBackground = true, Name = "FakeUpdateServer" };
            _thread.Start();
        }

        private void AcceptLoop()
        {
            while (!_stopped)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch
                {
                    break;
                }
                var worker = new Thread(() => Serve(client)) { IsBackground = true };
                worker.Start();
            }
        }

        private void Serve(TcpClient client)
        {
            using (client)
            using (NetworkStream stream = client.GetStream())
            {
                try
                {
                    stream.ReadTimeout = 15000;
                    byte[] buffer = new byte[8192];
                    var received = new List<byte>();
                    int headerEnd = -1;
                    while (headerEnd < 0)
                    {
                        int read = stream.Read(buffer, 0, buffer.Length);
                        if (read <= 0) return;
                        received.AddRange(Copy(buffer, read));
                        headerEnd = FindHeaderEnd(received);
                    }
                    string head = Encoding.ASCII.GetString(received.ToArray(), 0, headerEnd);
                    string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    string[] requestLine = lines[0].Split(' ');
                    var request = new Request { Method = requestLine[0], Target = requestLine.Length > 1 ? requestLine[1] : "/" };
                    int contentLength = 0;
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon < 0) continue;
                        string name = lines[i].Substring(0, colon).Trim();
                        if (string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                        {
                            int.TryParse(lines[i].Substring(colon + 1).Trim(), out contentLength);
                        }
                        else if (string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase))
                        {
                            request.Authorization = lines[i].Substring(colon + 1).Trim();
                        }
                    }
                    var body = new List<byte>(received.GetRange(headerEnd + 4, received.Count - headerEnd - 4));
                    while (body.Count < contentLength)
                    {
                        int read = stream.Read(buffer, 0, buffer.Length);
                        if (read <= 0) break;
                        body.AddRange(Copy(buffer, read));
                    }
                    if (body.Count > contentLength) body.RemoveRange(contentLength, body.Count - contentLength);
                    request.RawBody = body.ToArray();
                    request.Body = Encoding.UTF8.GetString(request.RawBody);

                    Response response;
                    try
                    {
                        response = Handler(request);
                    }
                    catch (Exception ex)
                    {
                        response = Response.Error(500, "test_error", ex.Message);
                    }
                    var sb = new StringBuilder();
                    sb.Append("HTTP/1.1 ").Append(response.Status).Append(' ').Append(Reason(response.Status)).Append("\r\n");
                    sb.Append("Content-Type: ").Append(response.ContentType).Append("\r\n");
                    sb.Append("Content-Length: ").Append(response.Body.Length).Append("\r\n");
                    sb.Append("Connection: close\r\n");
                    foreach (KeyValuePair<string, string> header in response.Headers) sb.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
                    sb.Append("\r\n");
                    byte[] headBytes = Encoding.ASCII.GetBytes(sb.ToString());
                    stream.Write(headBytes, 0, headBytes.Length);
                    stream.Write(response.Body, 0, response.Body.Length);
                    stream.Flush();
                }
                catch
                {
                }
            }
        }

        private static byte[] Copy(byte[] buffer, int count)
        {
            var copy = new byte[count];
            Array.Copy(buffer, copy, count);
            return copy;
        }

        private static int FindHeaderEnd(List<byte> bytes)
        {
            for (int i = 0; i + 3 < bytes.Count; i++)
            {
                if (bytes[i] == '\r' && bytes[i + 1] == '\n' && bytes[i + 2] == '\r' && bytes[i + 3] == '\n') return i;
            }
            return -1;
        }

        private static string Reason(int status)
        {
            switch (status)
            {
                case 200: return "OK";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                default: return "Status";
            }
        }

        public void Dispose()
        {
            _stopped = true;
            try { _listener.Stop(); } catch { }
        }
    }
}
