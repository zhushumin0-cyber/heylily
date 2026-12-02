using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Heylily
{
    internal static class OfflineVoice
    {
        static readonly string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VoiceModels");
        static readonly string whisper = Path.Combine(root, "whisper", "whisper-cli.exe");
        static readonly string llama = Path.Combine(root, "llama", "llama-cli.exe");
        static readonly string speech = Path.Combine(root, "ggml-small-q5_1.bin");
        static readonly string chat = Path.Combine(root, "qwen2.5-1.5b-instruct-q4_k_m.gguf");
        static readonly string largerChat = Path.Combine(root, "Qwen3.5-4B-Q4_K_M.gguf");
        static readonly string chatServer = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VisionModels", "llama", "llama-server.exe");
        static readonly SemaphoreSlim chatGate = new SemaphoreSlim(1, 1);
        static readonly Timer chatIdle = new Timer(delegate
        {
            if (!chatGate.Wait(0)) return;
            try { StopChatWorker(); }
            finally { chatGate.Release(); }
        });
        static LocalModelWorker chatWorker;
        static DateTime retryLargerChat;
        static int chatClosed;
        internal static bool CanHear { get { return File.Exists(whisper) && File.Exists(speech); } }
        static bool CanUseFallback { get { return File.Exists(llama) && File.Exists(chat); } }
        internal static bool HasLargerChat { get { return File.Exists(chatServer) && LocalModelWorker.HasSize(largerChat, 3032091584L); } }
        internal static bool CanChat { get { return HasLargerChat || CanUseFallback; } }
        internal static string LastChatModel { get; private set; }
        internal static int Threads { get { return Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2)); } }

        internal static async Task<string> Hear(byte[] bytes, CancellationToken token)
        {
            if (!CanHear) throw new InvalidOperationException("本地听写组件不完整。");
            string stem = Path.Combine(Path.GetTempPath(), "heylily-voice-" + Guid.NewGuid().ToString("N"));
            string wav = stem + ".wav", transcript = stem + ".txt";
            try
            {
                File.WriteAllBytes(wav, bytes);
                await Run(whisper, "-m " + Quote(speech) + " -f " + Quote(wav) + " -l zh -t " + Threads + " -bs 8 -ng -nt -otxt -of " + Quote(stem), token).ConfigureAwait(false);
                return File.Exists(transcript) ? ChineseText.Simplified(File.ReadAllText(transcript, Encoding.UTF8).Trim()) : "";
            }
            finally { Remove(wav); Remove(transcript); }
        }

        internal static async Task<string> Chat(IEnumerable<Dictionary<string, string>> messages, CancellationToken token, int maxTokens = 144)
        {
            var turns = messages.ToArray();
            if (HasLargerChat)
            {
                string reply = await TryLargerChat(turns, maxTokens, token).ConfigureAwait(false);
                if (reply != null)
                {
                    LastChatModel = "Qwen3.5-4B";
                    return reply;
                }
            }
            if (!CanUseFallback) throw new InvalidOperationException("本地对话组件不完整或暂时不可用。");
            string fallback = await ChatWithFallback(turns, maxTokens, token).ConfigureAwait(false);
            LastChatModel = "Qwen2.5-1.5B";
            return fallback;
        }

        static async Task<string> TryLargerChat(Dictionary<string, string>[] messages, int maxTokens, CancellationToken token)
        {
            await chatGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref chatClosed) != 0) throw new OperationCanceledException();
                if (DateTime.UtcNow < retryLargerChat) return null;
                chatIdle.Change(Timeout.Infinite, Timeout.Infinite);
                if (chatWorker == null) chatWorker = new LocalModelWorker(chatServer, largerChat);
                if (Volatile.Read(ref chatClosed) != 0) { StopChatWorker(); throw new OperationCanceledException(); }
                return await chatWorker.Chat(Qwen35Messages(messages).ToArray(), maxTokens, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { StopChatWorker(); throw; }
            catch (Exception error)
            {
                if (!(error is HttpRequestException || error is SocketException || error is System.ComponentModel.Win32Exception
                    || error is InvalidOperationException || error is IOException || error is InvalidDataException || error is ArgumentException)) throw;
                StopChatWorker();
                token.ThrowIfCancellationRequested();
                retryLargerChat = DateTime.UtcNow.AddMinutes(1);
                return null;
            }
            finally
            {
                if (Volatile.Read(ref chatClosed) == 0 && chatWorker != null)
                    try { chatIdle.Change(TimeSpan.FromSeconds(75), Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
                chatGate.Release();
            }
        }

        static IEnumerable<Dictionary<string, string>> Qwen35Messages(IEnumerable<Dictionary<string, string>> messages)
        {
            // The Qwen3.5 template expects one system message at the beginning.
            string instructions = String.Join("\n\n", messages.Where(message => message["role"] == "system").Select(message => Clean(message["content"])));
            if (instructions.Length != 0)
                yield return new Dictionary<string, string> { { "role", "system" }, { "content", instructions } };
            foreach (var message in messages.Where(message => message["role"] != "system"))
                yield return new Dictionary<string, string> { { "role", message["role"] }, { "content", Clean(message["content"]) } };
        }

        static void StopChatWorker()
        {
            var worker = Interlocked.Exchange(ref chatWorker, null);
            if (worker != null) worker.Dispose();
        }

        internal static void Shutdown()
        {
            if (Interlocked.Exchange(ref chatClosed, 1) != 0) return;
            chatIdle.Dispose();
            StopChatWorker();
        }

        static async Task<string> ChatWithFallback(IEnumerable<Dictionary<string, string>> messages, int maxTokens, CancellationToken token)
        {
            string file = Path.Combine(Path.GetTempPath(), "heylily-prompt-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                File.WriteAllText(file, Prompt(messages), new UTF8Encoding(false));
                string reply = await Run(llama, "-m " + Quote(chat) + " -f " + Quote(file) + " -t " + Threads + " -c 4096 -n " + maxTokens + " --temp 0.45 -no-cnv --simple-io --no-display-prompt", token).ConfigureAwait(false);
                reply = Regex.Replace(reply, "\x1b\\[[0-9;]*[A-Za-z]", "").Trim();
                foreach (string marker in new[] { "<|im_end|>", "[end of text]" })
                {
                    int ending = reply.IndexOf(marker, StringComparison.Ordinal);
                    if (ending >= 0) reply = reply.Substring(0, ending);
                }
                return reply.Trim();
            }
            finally { Remove(file); }
        }

        internal static string Prompt(IEnumerable<Dictionary<string, string>> messages)
        {
            return String.Concat(messages.Select(message => "<|im_start|>" + message["role"] + "\n" + Clean(message["content"]) + "<|im_end|>\n")) + "<|im_start|>assistant\n";
        }

        static string Clean(string text) { return text.Replace("<|", "〈|").Replace("|>", "|〉"); }
        internal static string Quote(string path) { return "\"" + path + "\""; }
        internal static void Remove(string file) { try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

        internal static async Task<string> Run(string exe, string options, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (var process = new Process { StartInfo = new ProcessStartInfo(exe, options)
            {
                WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            } })
            {
                process.Start();
                using (token.Register(delegate { try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }))
                {
                    var output = process.StandardOutput.ReadToEndAsync();
                    var errors = process.StandardError.ReadToEndAsync();
                    await Task.WhenAll(output, errors).ConfigureAwait(false);
                    process.WaitForExit();
                    token.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0) throw new InvalidOperationException("本地语音或模型进程退出，错误码 " + process.ExitCode.ToString("X8") + "。");
                    return output.Result;
                }
            }
        }
    }

    internal sealed class OfflineMicrophone : IDisposable
    {
        static readonly WaveFormat format = new WaveFormat(16000, 16, 1);
        readonly WasapiCapture input;
        readonly MMDevice endpoint;
        readonly object gate = new object();
        readonly MemoryStream storage = new MemoryStream();
        readonly bool streaming;
        int voiced, quiet, level;
        bool ready, blocked, disposed;
        internal string Failure { get; private set; }
        internal int Level { get { return Volatile.Read(ref level); } }

        internal OfflineMicrophone(bool continuous, string deviceId)
        {
            streaming = continuous;
            endpoint = AudioSettings.Open(DataFlow.Capture, deviceId);
            try { input = new WasapiCapture(endpoint); input.WaveFormat = format; }
            catch { if (input != null) input.Dispose(); endpoint.Dispose(); storage.Dispose(); throw; }
            input.DataAvailable += Capture;
            input.RecordingStopped += delegate(object sender, StoppedEventArgs args) { if (args.Exception != null) Failure = "无法读取默认麦克风，请检查 Windows 麦克风权限和输入设备。"; };
        }

        internal void Start() { input.StartRecording(); }

        void Capture(object sender, WaveInEventArgs data)
        {
            lock (gate)
            {
                if (disposed || blocked || ready || data.BytesRecorded <= 0) return;
                int milliseconds = data.BytesRecorded * 1000 / format.AverageBytesPerSecond;
                int peak = Peak(data.Buffer, data.BytesRecorded);
                Volatile.Write(ref level, peak);
                if (peak >= 520) { voiced += milliseconds; quiet = 0; }
                else quiet += milliseconds;
                if (streaming && voiced == 0 && storage.Length > 8000)
                {
                    var bytes = storage.GetBuffer();
                    Buffer.BlockCopy(bytes, (int)storage.Length - 8000, bytes, 0, 8000);
                    storage.SetLength(8000);
                }
                if (storage.Length + data.BytesRecorded <= 640000) storage.Write(data.Buffer, 0, data.BytesRecorded);
                if (streaming && ((voiced >= 160 && quiet >= 720) || storage.Length >= 600000)) ready = true;
            }
        }

        static int Peak(byte[] data, int count)
        {
            int peak = 0;
            for (int i = 0; i + 1 < count; i += 2) peak = Math.Max(peak, Math.Abs((int)(short)(data[i] | data[i + 1] << 8)));
            return peak;
        }

        internal byte[] Take(bool force)
        {
            lock (gate)
            {
                if (disposed || !force && !ready) return null;
                var samples = voiced >= 120 ? storage.ToArray() : null;
                Reset();
                return samples == null ? null : Wav(samples);
            }
        }

        internal void Block(bool value)
        {
            lock (gate)
            {
                if (blocked == value || disposed) return;
                blocked = value; Reset();
            }
        }

        void Reset() { storage.SetLength(0); voiced = quiet = 0; ready = false; }

        internal static byte[] Wav(byte[] pcm)
        {
            using (var output = new MemoryStream())
            {
                using (var writer = new WaveFileWriter(output, format)) writer.Write(pcm, 0, pcm.Length);
                return output.ToArray();
            }
        }

        public void Dispose()
        {
            lock (gate) { if (disposed) return; disposed = true; storage.Dispose(); }
            input.DataAvailable -= Capture;
            try { input.Dispose(); } finally { endpoint.Dispose(); }
        }
    }
}
