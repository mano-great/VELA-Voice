using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using VelaVoice.Riva;

namespace VelaVoice;

internal sealed record Caption(string Text, long Start, long End, bool Final, string? Language = null);

internal interface ICloudSpeech
{
    Task Listen(string key, bool wide, IAsyncEnumerable<byte[]> frames, Action<Caption> caption, CancellationToken token);
}

internal sealed class CloudSpeech(GrpcChannel? endpoint = null) : ICloudSpeech
{
    private const string LiveFunction = "71203149-d3b7-4460-8231-1be2543a1fca";
    private const string WideFunction = "b702f636-f60c-4a3d-a6f4-f3568c13bd7d";
    private static readonly GrpcChannel Hosted = GrpcChannel.ForAddress("https://grpc.nvcf.nvidia.com",
        new GrpcChannelOptions { HttpHandler = new SocketsHttpHandler { EnableMultipleHttp2Connections = true, AllowAutoRedirect = false } });
    private readonly RivaSpeechRecognition.RivaSpeechRecognitionClient riva = new(endpoint ?? Hosted);
    private const int BytesPerSecond = 32000;

    public async Task Listen(string key, bool wide, IAsyncEnumerable<byte[]> frames, Action<Caption> caption, CancellationToken token)
    {
        try
        {
            if (wide) await RecognizeWindows(key, frames, caption, token);
            else await RecognizeLive(key, frames, caption, token);
        }
        catch (RpcException) when (token.IsCancellationRequested) { token.ThrowIfCancellationRequested(); throw; }
        catch (RpcException ex)
        {
            throw new ProviderException(ex.StatusCode switch
            {
                StatusCode.Unauthenticated or StatusCode.PermissionDenied => "NVIDIA rejected speech access. Check that your key has access to NVIDIA speech models.",
                StatusCode.ResourceExhausted => "NVIDIA’s speech limit was reached. Retry the saved audio later.",
                StatusCode.DeadlineExceeded => "NVIDIA’s speech connection timed out. You can retry the saved audio.",
                _ => $"NVIDIA speech disconnected ({ex.StatusCode}). You can retry the saved audio."
            }, ex.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied);
        }
    }

    private async Task RecognizeLive(string key, IAsyncEnumerable<byte[]> frames, Action<Caption> caption, CancellationToken token)
    {
        using var input = CancellationTokenSource.CreateLinkedTokenSource(token);
        await using var reader = frames.GetAsyncEnumerator(input.Token);
        long offsetBytes = 0;
        while (await reader.MoveNextAsync())
        {
            using var callToken = CancellationTokenSource.CreateLinkedTokenSource(input.Token);
            using var call = riva.StreamingRecognize(Headers(key, LiveFunction),
                deadline: DateTime.UtcNow.AddMinutes(2), cancellationToken: callToken.Token);
            long sentBytes = 0;
            bool exhausted = false;
            bool requestsFinished = false;
            var receive = Read();
            var send = Send();
            try
            {
                var first = await Task.WhenAny(send, receive);
                await first;
                if (first == receive && !requestsFinished)
                    throw new IOException("NVIDIA closed the speech stream early. Retry the saved audio.");
                await send;
                await receive.WaitAsync(TimeSpan.FromSeconds(14), token);
            }
            catch
            {
                input.Cancel();
                callToken.Cancel();
                try { await Task.WhenAll(send, receive); } catch { }
                throw;
            }
            offsetBytes += sentBytes;
            if (exhausted) break;

            async Task Send()
            {
                await call.RequestStream.WriteAsync(new StreamingRecognizeRequest
                {
                    StreamingConfig = new() { Config = Config("multi", words: true), InterimResults = true }
                }, callToken.Token);
                do
                {
                    var frame = reader.Current;
                    await call.RequestStream.WriteAsync(new StreamingRecognizeRequest { AudioContent = ByteString.CopyFrom(frame) }, callToken.Token);
                    sentBytes += frame.Length;
                    // Reopen hosted streams regularly and cut at quiet audio when possible.
                    if (sentBytes >= BytesPerSecond * 55 && (Quiet(frame) || sentBytes >= BytesPerSecond * 65)) break;
                    if (!await reader.MoveNextAsync()) { exhausted = true; break; }
                } while (true);
                requestsFinished = true;
                await call.RequestStream.CompleteAsync();
            }

            async Task Read()
            {
                long previousEnd = 0;
                while (await call.ResponseStream.MoveNext(callToken.Token))
                foreach (var item in call.ResponseStream.Current.Results)
                {
                    if (item.Alternatives.FirstOrDefault() is not { } result) continue;
                    var next = Map(result, ToMs(offsetBytes), previousEnd,
                        item.AudioProcessed > 0 ? (long)(item.AudioProcessed * 1000) : ToMs(sentBytes), item.IsFinal);
                    if (next.Final) previousEnd = next.End - ToMs(offsetBytes);
                    caption(next);
                }
            }
        }
    }

    private async Task RecognizeWindows(string key, IAsyncEnumerable<byte[]> frames, Action<Caption> caption, CancellationToken token)
    {
        long offsetBytes = 0;
        using var window = new MemoryStream();
        bool hasSpeech = false;
        await foreach (var frame in frames.WithCancellation(token))
        {
            window.Write(frame);
            var quiet = Quiet(frame);
            hasSpeech |= !quiet;
            if (window.Length >= BytesPerSecond * 7 && (quiet || window.Length >= BytesPerSecond * 11)) await Flush();
        }
        if (window.Length >= 6400) await Flush();

        async Task Flush()
        {
            var size = window.Length;
            if (hasSpeech)
            {
                using var call = riva.RecognizeAsync(new RecognizeRequest
                {
                    Config = Config("multi", words: false),
                    Audio = ByteString.CopyFrom(window.GetBuffer(), 0, (int)size)
                }, Headers(key, WideFunction), DateTime.UtcNow.AddSeconds(25), token);
                var reply = await call.ResponseAsync;
                var texts = reply.Results.Select(x => x.Alternatives.FirstOrDefault()).OfType<Alternative>()
                    .Where(a => !string.IsNullOrWhiteSpace(a.Transcript)).ToArray();
                if (texts.Length > 0)
                    caption(new(string.Join(" ", texts.Select(a => a.Transcript.Trim())), ToMs(offsetBytes), ToMs(offsetBytes + size),
                        true, texts.SelectMany(a => a.LanguageCode).FirstOrDefault()));
            }
            offsetBytes += size;
            window.SetLength(0);
            hasSpeech = false;
        }
    }

    internal static Caption Map(Alternative result, long origin, long previousEnd, long processed, bool final)
    {
        var first = result.Words.FirstOrDefault();
        var last = result.Words.LastOrDefault();
        bool timed = first != null && last!.EndTime > first.StartTime;
        long start = timed ? Math.Max(0, first!.StartTime) : previousEnd;
        long end = Math.Max(start, timed ? last!.EndTime : processed);
        var language = result.LanguageCode.FirstOrDefault() ?? (string.IsNullOrWhiteSpace(first?.LanguageCode) ? null : first.LanguageCode);
        return new(result.Transcript.Trim(), origin + start, origin + end, final, language);
    }

    private static long ToMs(long bytes) => bytes * 1000 / BytesPerSecond;
    private static RecognitionConfig Config(string language, bool words) => new()
    {
        Encoding = 1, SampleRateHertz = 16000, AudioChannelCount = 1, LanguageCode = language,
        MaxAlternatives = 1, EnableWordTimeOffsets = words, EnableAutomaticPunctuation = true
    };
    private static Metadata Headers(string key, string function) => new() { { "authorization", "Bearer " + key }, { "function-id", function } };
    private static bool Quiet(byte[] pcm)
    {
        int peak = 0;
        for (var i = 0; i + 1 < pcm.Length; i += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(pcm, i)));
        return peak < 200;
    }

    public static async IAsyncEnumerable<byte[]> FileFrames(string path, [EnumeratorCancellation] CancellationToken token)
    {
        using var wave = new WaveFileReader(path);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var bytes = new byte[6400];
            var count = await wave.ReadAsync(bytes.AsMemory(), token);
            if (count == 0) yield break;
            yield return count == bytes.Length ? bytes : bytes[..count];
        }
    }
}
