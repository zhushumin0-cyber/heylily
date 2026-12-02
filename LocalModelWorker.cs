using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Heylily
{
    internal sealed class LocalModelWorker : IDisposable
    {
        readonly Process process;
        readonly HttpClient client;
        readonly Uri endpoint;
        readonly TimeSpan startupTimeout;

        internal LocalModelWorker(string executable, string model, string projector = null)
        {
            int port;
            var reservation = new TcpListener(IPAddress.Loopback, 0);
            try { reservation.Start(); port = ((IPEndPoint)reservation.LocalEndpoint).Port; }
            finally { reservation.Stop(); }
            string key = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            endpoint = new Uri("http://127.0.0.1:" + port + "/");
            startupTimeout = TimeSpan.FromSeconds(projector == null ? 20 : 8);
            client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(75) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            try
            {
                string mode = projector == null ? " --jinja --reasoning off --no-mmproj"
                    : " --mmproj " + OfflineVoice.Quote(projector) + " --no-mmproj-offload";
                var info = new ProcessStartInfo(executable, "-m " + OfflineVoice.Quote(model) + mode
                    + " --host 127.0.0.1 --port " + port + " --api-key " + key
                    + " -ngl 0 --no-warmup -c 4096 --parallel 1 -t " + OfflineVoice.Threads)
                {
                    WorkingDirectory = Path.GetDirectoryName(executable), UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                process = Process.Start(info);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            catch { Dispose(); throw; }
        }

        async Task AwaitReady(CancellationToken token)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(startupTimeout);
                try
                {
                    while (!process.HasExited)
                    {
                        try
                        {
                            using (var health = await client.GetAsync(new Uri(endpoint, "health"), deadline.Token).ConfigureAwait(false))
                                if (health.IsSuccessStatusCode && !process.HasExited) return;
                        }
                        catch (HttpRequestException error)
                        {
                            for (Exception cause = error; cause != null; cause = cause.InnerException)
                            {
                                var socket = cause as SocketException;
                                if (socket != null && socket.SocketErrorCode == SocketError.AccessDenied) throw;
                            }
                        }
                        await Task.Delay(160, deadline.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); }
                throw new InvalidOperationException("本机模型进程未就绪。");
            }
        }

        internal async Task<string> Ask(string prompt, byte[] image, CancellationToken token)
        {
            var body = new
            {
                model = "lily", temperature = 0.1, max_tokens = 256, cache_prompt = false,
                messages = new[] { new { role = "user", content = new object[] {
                    new { type = "text", text = prompt },
                    new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + Convert.ToBase64String(image) } }
                } } }
            };
            return await Complete(body, token).ConfigureAwait(false);
        }

        internal Task<string> Chat(IEnumerable<Dictionary<string, string>> messages, int maxTokens, CancellationToken token)
        {
            return Complete(new
            {
                model = "lily", temperature = 0.45, max_tokens = maxTokens, cache_prompt = true,
                messages, chat_template_kwargs = new { enable_thinking = false }
            }, token);
        }

        async Task<string> Complete(object body, CancellationToken token)
        {
            await AwaitReady(token).ConfigureAwait(false);
            var json = new JavaScriptSerializer { MaxJsonLength = 16000000 };
            using (var content = new StringContent(json.Serialize(body), Encoding.UTF8, "application/json"))
            using (var response = await client.PostAsync(new Uri(endpoint, "v1/chat/completions"), content, token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var data = json.DeserializeObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false)) as Dictionary<string, object>;
                object raw;
                var choices = data != null && data.TryGetValue("choices", out raw) ? raw as object[] : null;
                if (choices == null || choices.Length == 0) throw new InvalidDataException("本机模型进程没有返回内容。");
                var first = choices[0] as Dictionary<string, object>;
                var message = first != null && first.TryGetValue("message", out raw) ? raw as Dictionary<string, object> : null;
                var reply = message != null && message.TryGetValue("content", out raw) ? raw as string : null;
                if (String.IsNullOrWhiteSpace(reply)) throw new InvalidDataException("本机模型进程没有返回文字。");
                return reply;
            }
        }

        internal static bool HasSize(string path, long bytes)
        {
            var file = new FileInfo(path);
            try { return file.Exists && file.Length == bytes; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public void Dispose()
        {
            client.Dispose();
            if (process == null) return;
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { process.Dispose(); }
        }
    }
}
