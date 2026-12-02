using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.SpeechSynthesis;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Heylily
{
    internal static class ChineseSpeech
    {
        internal static VoiceInformation[] Voices()
        {
            try { return SpeechSynthesizer.AllVoices.Where(voice => voice.Language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)).ToArray(); }
            catch (Exception) { return new VoiceInformation[0]; }
        }

        internal static async Task<byte[]> Synthesize(string text, string voiceName, int rate, CancellationToken cancellation)
        {
            var voices = Voices();
            var selected = voices.FirstOrDefault(item => item.DisplayName == voiceName)
                ?? voices.FirstOrDefault(item => item.Language == "zh-CN" && item.Gender == VoiceGender.Female)
                ?? voices.FirstOrDefault(item => item.Language == "zh-CN") ?? voices.FirstOrDefault();
            if (selected == null) throw new InvalidOperationException("未找到 Windows 中文播放音色。");
            using (var voice = new SpeechSynthesizer())
            {
                voice.Voice = selected;
                voice.Options.SpeakingRate = 1.0 + 0.12 * Math.Max(-2, Math.Min(2, rate));
                using (var generated = await AwaitStream(voice.SynthesizeTextToStreamAsync(text), cancellation).ConfigureAwait(false))
                using (var content = OpenStream(generated))
                using (var output = new MemoryStream())
                {
                    await content.CopyToAsync(output, 81920, cancellation).ConfigureAwait(false);
                    return output.ToArray();
                }
            }
        }

        // The .NET Framework compiler reads the split OS metadata. Its WinRT bridge
        // uses the runtime's unified type identity when it projects these operations.
        static Task<SpeechSynthesisStream> AwaitStream(object operation, CancellationToken token)
        {
            MethodInfo bridge = typeof(WindowsRuntimeSystemExtensions).GetMethods().Single(method => method.Name == "AsTask" && method.IsGenericMethodDefinition && method.GetGenericArguments().Length == 1 && method.GetParameters().Length == 2 && method.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1" && method.GetParameters()[1].ParameterType == typeof(CancellationToken));
            return (Task<SpeechSynthesisStream>)bridge.MakeGenericMethod(typeof(SpeechSynthesisStream)).Invoke(null, new[] { operation, (object)token });
        }

        static Stream OpenStream(object projected)
        {
            MethodInfo bridge = typeof(WindowsRuntimeStreamExtensions).GetMethods().Single(method => method.Name == "AsStreamForRead" && method.GetParameters().Length == 1);
            return (Stream)bridge.Invoke(null, new[] { projected });
        }
    }

    internal sealed class SpeechPlayback : IDisposable
    {
        readonly WasapiOut device;
        readonly MMDevice endpoint;
        readonly WaveFileReader waveform;

        internal SpeechPlayback(byte[] wav, EventHandler<StoppedEventArgs> stopped, string deviceId)
        {
            waveform = new WaveFileReader(new MemoryStream(wav));
            try
            {
                endpoint = AudioSettings.Open(DataFlow.Render, deviceId);
                device = new WasapiOut(endpoint, AudioClientShareMode.Shared, true, 100);
                device.Init(waveform); device.PlaybackStopped += stopped;
            }
            catch { if (device != null) device.Dispose(); if (endpoint != null) endpoint.Dispose(); waveform.Dispose(); throw; }
        }

        internal void Play() { device.Play(); }
        public void Dispose() { try { device.Dispose(); } finally { try { endpoint.Dispose(); } finally { waveform.Dispose(); } } }
    }
}
