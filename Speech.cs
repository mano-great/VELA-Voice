using NAudio.Wave;
using System;
using System.Threading.Channels;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace VelaVoice;

internal static class Audio
{
    public const int LimitMinutes = 90;
    public static readonly WaveFormat Format = new(16000, 16, 1);

    public static void Import(string source, string destination, CancellationToken token)
    {
        using var reader = new MediaFoundationReader(source);
        if (reader.TotalTime.TotalMinutes > LimitMinutes)
            throw new InvalidOperationException($"Choose an audio file of {LimitMinutes} minutes or less.");
        using var resampler = new MediaFoundationResampler(reader, Format) { ResamplerQuality = 60 };
        var pending = destination + ".partial";
        try
        {
            using (var writer = new WaveFileWriter(pending, Format))
            {
                var buffer = new byte[32000];
                int count;
                while ((count = resampler.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (writer.Length + count > LimitMinutes * 60L * Format.AverageBytesPerSecond)
                        throw new InvalidOperationException($"Choose an audio file of {LimitMinutes} minutes or less.");
                    writer.Write(buffer, 0, count);
                }
                if (writer.Length < 6400) throw new InvalidOperationException("This recording is too short to transcribe.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(pending, destination, true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    // Repair only app-owned recordings when Windows interrupted the writer before it could finalize the WAV header.
    public static double RepairAndMeasure(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var read = new BinaryReader(file);
        using var write = new BinaryWriter(file);
        if (file.Length < 46 || file.Length > LimitMinutes * 60L * Format.AverageBytesPerSecond + 64000 ||
            new string(read.ReadChars(4)) != "RIFF")
            throw new InvalidDataException("The saved recording is incomplete.");
        read.ReadUInt32();
        if (new string(read.ReadChars(4)) != "WAVE") throw new InvalidDataException("The saved recording is unreadable.");
        while (file.Position + 8 <= file.Length && file.Position < 4096)
        {
            var name = new string(read.ReadChars(4));
            var length = read.ReadUInt32();
            if (name == "data")
            {
                var data = file.Position;
                var size = (file.Length - data) & ~1L;
                if (size < 6400) throw new InvalidDataException("This recording is too short to transcribe.");
                file.Position = data - 4;
                write.Write((uint)size);
                file.Position = 4;
                write.Write((uint)(data + size - 8));
                return size / (double)Format.AverageBytesPerSecond;
            }
            file.Position += length + (length % 2);
        }
        throw new InvalidDataException("No audio was saved in the recording.");
    }
}

internal sealed class Microphone
{
    private WaveInEvent? input;
    private WaveFileWriter? writer;
    private TaskCompletionSource? completion;
    private int peak;
    private long lastFlush;
    private ChannelWriter<byte[]>? stream;
    public double Level => Volatile.Read(ref peak) / 32768.0;
    public Task Completion => completion?.Task ?? Task.CompletedTask;

    public void Start(string file, ChannelWriter<byte[]> frames)
    {
        if (input != null) throw new InvalidOperationException("The microphone is already recording.");
        peak = 0;
        lastFlush = 0;
        stream = frames;
        var recorder = new WaveInEvent { DeviceNumber = -1, WaveFormat = Audio.Format, BufferMilliseconds = 50, NumberOfBuffers = 4 };
        input = recorder;
        completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            writer = new WaveFileWriter(file, recorder.WaveFormat);
            recorder.DataAvailable += Data;
            recorder.RecordingStopped += Stopped;
            recorder.StartRecording();
        }
        catch
        {
            writer?.Dispose();
            writer = null;
            recorder.Dispose();
            input = null;
            completion = null;
            stream = null;
            throw;
        }
    }

    private void Data(object? sender, WaveInEventArgs args)
    {
        if (writer == null) return;
        writer.Write(args.Buffer, 0, args.BytesRecorded);
        if (stream is { } live && args.BytesRecorded > 0 && !live.TryWrite(args.Buffer.AsSpan(0, args.BytesRecorded).ToArray()))
            live.TryComplete(new IOException("The speech connection fell behind. Retry the saved audio when the connection improves."));
        if (writer.Length - lastFlush >= Audio.Format.AverageBytesPerSecond * 4)
        {
            writer.Flush();
            lastFlush = writer.Length;
        }
        var level = 0;
        for (var index = 0; index + 1 < args.BytesRecorded; index += 2)
            level = Math.Max(level, Math.Abs((int)BitConverter.ToInt16(args.Buffer, index)));
        Volatile.Write(ref peak, level);
    }

    private void Stopped(object? sender, StoppedEventArgs args)
    {
        Exception? error = args.Exception;
        try { writer?.Dispose(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error ??= ex; }
        writer = null;
        input?.Dispose();
        input = null;
        stream?.TryComplete(error);
        stream = null;
        if (error == null) completion?.TrySetResult();
        else completion?.TrySetException(error);
    }

    public Task Stop()
    {
        input?.StopRecording();
        return Completion;
    }
}
