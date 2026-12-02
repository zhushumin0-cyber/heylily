using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Heylily
{
    internal sealed class MeetingAudio
    {
        readonly object sync = new object();
        readonly WasapiCapture capture;
        readonly WaveFileWriter original;
        readonly FileStream file;
        readonly TaskCompletionSource<Exception> done = new TaskCompletionSource<Exception>();
        readonly Stopwatch time = Stopwatch.StartNew();
        readonly WaveFormat format;
        readonly MemoryStream pending = new MemoryStream();
        readonly byte[] silence = new byte[32768];
        long totalBytes, chunkStart;
        long checkpoint;
        bool started, paused, stopped;
        Exception failure;

        internal MeetingAudio(string path, bool desktop)
        {
            capture = desktop ? (WasapiCapture)new WasapiLoopbackCapture() : new WasapiCapture();
            format = capture.WaveFormat;
            try { file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); original = new WaveFileWriter(file, format); }
            catch { if (file != null) file.Dispose(); capture.Dispose(); throw; }
            capture.DataAvailable += OnData;
            capture.RecordingStopped += OnStopped;
        }

        internal void Start()
        {
            time.Restart();
            capture.StartRecording();
            started = true;
        }

        internal void Pause(bool requested)
        {
            lock (sync)
            {
                if (paused == requested || stopped) return;
                if (requested) { FillUntilNow(0); Flush(); time.Stop(); }
                else time.Start();
                paused = requested;
            }
        }

        void OnData(object sender, WaveInEventArgs data)
        {
            lock (sync)
            {
                if (stopped || paused || failure != null) return;
                try
                {
                    FillUntilNow(data.BytesRecorded);
                    Write(data.Buffer, data.BytesRecorded);
                    if (totalBytes - checkpoint >= 5L * format.AverageBytesPerSecond) Flush();
                }
                catch (Exception error) { failure = error; capture.StopRecording(); }
            }
        }

        void Flush()
        {
            original.Flush(); file.Flush(); checkpoint = totalBytes;
        }

        void FillUntilNow(int upcoming)
        {
            long ideal = ((long)(time.Elapsed.TotalSeconds * format.SampleRate)) * format.BlockAlign;
            long missing = ideal - totalBytes - upcoming;
            if (upcoming > 0 && missing < format.AverageBytesPerSecond / 5) return;
            while (missing > 0)
            {
                int size = (int)Math.Min(missing, silence.Length / format.BlockAlign * format.BlockAlign);
                Write(silence, size); missing -= size;
            }
        }

        void Write(byte[] bytes, int count)
        {
            original.Write(bytes, 0, count);
            // Only keep recent audio in memory while the original continuously goes to disk.
            if (pending.Length + count > format.AverageBytesPerSecond * 30L)
            {
                pending.SetLength(0); chunkStart = totalBytes;
            }
            pending.Write(bytes, 0, count);
            totalBytes += count;
        }

        internal AudioChunk Pull()
        {
            lock (sync)
            {
                if (stopped || pending.Length < format.AverageBytesPerSecond * 2L) return null;
                var bytes = pending.ToArray();
                var start = TimeSpan.FromSeconds((double)chunkStart / format.AverageBytesPerSecond);
                pending.SetLength(0); chunkStart = totalBytes;
                using (var memory = new MemoryStream())
                {
                    var writer = new WaveFileWriter(memory, format);
                    writer.Write(bytes, 0, bytes.Length); writer.Dispose();
                    return new AudioChunk { Start = start, Wav = memory.ToArray() };
                }
            }
        }

        internal Task<Exception> Stop()
        {
            if (done.Task.IsCompleted) return done.Task;
            if (started) capture.StopRecording();
            else Finish(null);
            return done.Task;
        }

        void OnStopped(object sender, StoppedEventArgs e) { Finish(e.Exception); }

        void Finish(Exception error)
        {
            lock (sync)
            {
                if (stopped) return;
                stopped = true;
                try { if (!paused && started) FillUntilNow(0); }
                catch (Exception io) { if (error == null) error = io; }
                try { original.Dispose(); }
                catch (Exception io) { if (error == null) error = io; }
                pending.Dispose();
            }
            capture.DataAvailable -= OnData; capture.RecordingStopped -= OnStopped;
            try { capture.Dispose(); }
            catch (Exception device) { if (error == null) error = device; }
            done.TrySetResult(failure ?? error);
        }
    }

    internal sealed class AudioChunk { internal TimeSpan Start; internal byte[] Wav; }
}
