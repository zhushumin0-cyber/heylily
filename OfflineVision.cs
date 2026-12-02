using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Heylily
{
    internal static class OfflineVision
    {
        static readonly string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VisionModels");
        static readonly string runner = Path.Combine(root, "llama", "llama-mtmd-cli.exe");
        static readonly string server = Path.Combine(root, "llama", "llama-server.exe");
        static readonly string model = Path.Combine(root, "Qwen3VL-2B-Instruct-Q4_K_M.gguf");
        static readonly string projector = Path.Combine(root, "mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf");
        static readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        static readonly Timer idle = new Timer(delegate
        {
            if (!gate.Wait(0)) return;
            try { StopWorker(); }
            finally { gate.Release(); }
        });
        static LocalModelWorker worker;
        static bool workerUnavailable;
        static int closed;
        internal static bool UsingWorker { get { return Volatile.Read(ref worker) != null; } }

        internal static bool Available
        {
            get { return File.Exists(runner) && LocalModelWorker.HasSize(model, 1107409952) && LocalModelWorker.HasSize(projector, 445053216); }
        }

        internal static async Task<string> Ask(string instruction, string question, byte[] image, CancellationToken token)
        {
            if (!Available) throw new InvalidOperationException("本机视觉模型组件不完整。");
            token.ThrowIfCancellationRequested();
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref closed) != 0) throw new OperationCanceledException();
                string userText = question.Replace("<|", "〈|").Replace("<__media__", "〈__media__");
                string text = "用户的问题：" + userText + "\n\n" + instruction + "\n请现在根据图片直接给出 JSON 格式的答案：";
                if (!workerUnavailable && File.Exists(server))
                {
                    try
                    {
                        if (worker == null) worker = new LocalModelWorker(server, model, projector);
                        if (Volatile.Read(ref closed) != 0) { StopWorker(); throw new OperationCanceledException(); }
                        return await worker.Ask(text, image, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { StopWorker(); throw; }
                    catch (System.Net.Http.HttpRequestException) { DisableWorker(); }
                    catch (System.Net.Sockets.SocketException) { DisableWorker(); }
                    catch (System.ComponentModel.Win32Exception) { DisableWorker(); }
                    catch (InvalidOperationException) { DisableWorker(); }
                }
                return await AskOnce(text, image, token).ConfigureAwait(false);
            }
            finally
            {
                if (Volatile.Read(ref closed) == 0)
                    try { idle.Change(TimeSpan.FromSeconds(75), Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
                gate.Release();
            }
        }

        static async Task<string> AskOnce(string text, byte[] image, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string basename = Path.Combine(Path.GetTempPath(), "heylily-vision-" + Guid.NewGuid().ToString("N"));
            string photo = basename + ".jpg", prompt = basename + ".txt";
            try
            {
                using (var file = new FileStream(photo, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    file.Write(image, 0, image.Length);
                File.WriteAllText(prompt, text, new UTF8Encoding(false));
                string arguments = "-m " + OfflineVoice.Quote(model) + " --mmproj " + OfflineVoice.Quote(projector)
                    + " --image " + OfflineVoice.Quote(photo) + " -f " + OfflineVoice.Quote(prompt)
                    + " -t " + OfflineVoice.Threads + " -c 4096 -n 256 --temp 0.1";
                string output = await OfflineVoice.Run(runner, arguments + " -ngl 0 --no-mmproj-offload", token).ConfigureAwait(false);
                return Regex.Replace(output, "\x1b\\[[0-9;]*[A-Za-z]", "").Trim();
            }
            finally { OfflineVoice.Remove(photo); OfflineVoice.Remove(prompt); }
        }

        static void DisableWorker() { workerUnavailable = true; StopWorker(); }

        static void StopWorker()
        {
            var current = Interlocked.Exchange(ref worker, null);
            if (current != null) current.Dispose();
        }

        internal static void Shutdown()
        {
            Interlocked.Exchange(ref closed, 1);
            idle.Dispose();
            StopWorker();
        }

    }
}
