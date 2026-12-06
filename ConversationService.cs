using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace VelaVoice;

// State transitions run on the WPF dispatcher. Audio capture publishes PCM through a bounded channel.
internal sealed class ConversationService(ConversationStore store, ICloudSpeech speech, IAnalyzer analyzer)
{
    private static readonly TimeSpan LiveRefreshDelay = TimeSpan.FromSeconds(18);
    private readonly Microphone microphone = new();
    private readonly Queue<Guid> recoverable = new();
    private readonly Dictionary<Guid, DateTimeOffset> nextLiveAnalysis = [];
    private readonly Dictionary<Guid, Task> chatJobs = [];
    private readonly Dictionary<Guid, string> chatPreviews = [];
    private readonly Dictionary<Guid, string> chatErrors = [];
    private readonly Stopwatch elapsed = new();
    private readonly CancellationTokenSource lifetime = new();
    private Task? analysisTask, audioTask, liveSpeech;
    private CancellationTokenSource? speechLifetime;
    private bool closing, keyRejected, replaying;
    private int keyRevision;
    public event Action? Changed;
    public IReadOnlyList<Conversation> Meetings => store.Meetings;
    public Guid? ActiveRecording { get; private set; }
    public Guid? ProcessingAudio { get; private set; }
    public Guid? ProcessingAnalysis { get; private set; }
    public bool AudioBusy => ActiveRecording != null || ProcessingAudio != null;
    public bool HasKey { get; private set; }
    public bool KeyNeedsAttention => keyRejected;
    public string? KeyMessage { get; private set; }
    public string? Alert { get; private set; } = store.LoadMessage;
    public string InterimText { get; private set; } = "";
    public double Level => ActiveRecording == null ? 0 : microphone.Level;
    public double RecordingSeconds => elapsed.Elapsed.TotalSeconds;

    public void Initialize()
    {
        ReadKey();
        foreach (var entry in Meetings.OrderBy(x => x.Started).ToArray())
        {
            if (entry.Stage == Stage.Ready) { DeleteClip(entry.Id); continue; }
            if (entry.Stage is Stage.Capturing or Stage.Preparing or Stage.Transcribing)
            {
                if (File.Exists(store.AudioFile(entry.Id)) && entry.CloudAudio) recoverable.Enqueue(entry.Id);
                else if (File.Exists(store.AudioFile(entry.Id)))
                    Update(entry with { Stage = Stage.Issue, CaptureError = "Audio saved by the previous offline version. Retry to send it to NVIDIA for transcription." });
                else Update(entry with { Stage = Stage.Issue, CaptureError = "Recording ended before usable audio was saved." });
            }
        }
        AdvanceAudioQueue();
        Pulse();
    }

    public Conversation? Find(Guid id) => store.Find(id);

    public Guid? StartRecording(bool wide)
    {
        if (AudioBusy || closing || !HasKey) return null;
        var entry = NewConversation(false, Stage.Capturing, wide);
        if (!Update(entry)) return null;
        var frames = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1200)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait
        });
        try
        {
            var key = store.ReadKey();
            microphone.Start(store.AudioFile(entry.Id), frames.Writer);
            elapsed.Restart();
            ActiveRecording = entry.Id;
            speechLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            liveSpeech = speech.Listen(key, wide, frames.Reader.ReadAllAsync(speechLifetime.Token),
                caption => AddCaption(entry.Id, caption), speechLifetime.Token);
            Changed?.Invoke();
            _ = WatchRecording(entry.Id, microphone.Completion, liveSpeech);
        }
        catch (Exception ex)
        {
            ActiveRecording = null;
            elapsed.Stop();
            try { _ = microphone.Stop(); } catch { }
            frames.Writer.TryComplete();
            speechLifetime?.Dispose();
            speechLifetime = null;
            Update(entry with { Stage = Stage.Issue, CaptureError = ex is ProviderException ? ex.Message :
                "Could not start the Windows microphone. Check your device and microphone access." });
        }
        return entry.Id;
    }

    private async Task WatchRecording(Guid id, Task device, Task recognition)
    {
        await Task.WhenAny(device, recognition);
        if (ActiveRecording == id) await StopRecording();
    }

    private static Conversation NewConversation(bool imported, Stage stage, bool wide)
    {
        var now = DateTimeOffset.Now;
        return new(Guid.NewGuid(), now, $"{(imported ? "Imported recording" : "Conversation")} · {now:MMM d, h:mm tt}",
            imported, stage, 0, [], WideAudio: wide, CloudAudio: true);
    }

    public Task StopRecording()
    {
        if (ActiveRecording is not Guid id) return Task.CompletedTask;
        ActiveRecording = null;
        elapsed.Stop();
        ProcessingAudio = id;
        Changed?.Invoke();
        return audioTask = FinishRecording(id);
    }

    private async Task FinishRecording(Guid id)
    {
        using var finalize = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        finalize.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            Exception? deviceError = null;
            try { await microphone.Stop().WaitAsync(TimeSpan.FromSeconds(8)); }
            catch (Exception ex) { deviceError = ex; }
            if (closing)
            {
                if (Find(id) is { } entry) Update(entry with { Stage = Stage.Transcribing });
                if (liveSpeech != null) try { await liveSpeech; } catch { }
                return;
            }
            if (liveSpeech != null) await liveSpeech.WaitAsync(finalize.Token);
            if (deviceError != null) throw new IOException("The microphone disconnected. Retry the saved audio.");
            var duration = await Task.Run(() => Audio.RepairAndMeasure(store.AudioFile(id)), finalize.Token);
            FinishAudio(id, duration);
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception ex)
        {
            speechLifetime?.Cancel();
            if (liveSpeech != null) try { await liveSpeech; } catch { }
            AudioProblem(id, ex);
        }
        finally { AudioFinished(); }
    }

    public Guid? Import(string path, bool wide)
    {
        if (AudioBusy || closing || !HasKey) return null;
        var entry = NewConversation(true, Stage.Preparing, wide);
        var title = Path.GetFileNameWithoutExtension(path);
        if (!string.IsNullOrWhiteSpace(title)) entry = entry with { Title = title[..Math.Min(title.Length, 95)] };
        if (!Update(entry)) return null;
        RunAudio(entry.Id, path);
        return entry.Id;
    }

    public bool CanRetryAudio(Conversation? entry) => entry?.Stage == Stage.Issue && HasKey && !AudioBusy && File.Exists(store.AudioFile(entry.Id));
    public void RetryAudio(Guid id)
    {
        if (Find(id) is { } entry && CanRetryAudio(entry) && Update(entry with { CloudAudio = true })) RunAudio(id, null);
    }

    private void RunAudio(Guid id, string? source)
    {
        ProcessingAudio = id;
        replaying = Find(id)?.Lines.Length > 0;
        Changed?.Invoke();
        audioTask = Run();
        async Task Run()
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            deadline.CancelAfter(TimeSpan.FromMinutes(40));
            try
            {
                var entry = Find(id)!;
                var file = store.AudioFile(id);
                if (source != null) await Task.Run(() => Audio.Import(source, file, deadline.Token), deadline.Token);
                var duration = await Task.Run(() => Audio.RepairAndMeasure(file), deadline.Token);
                if (!Update(entry with { Duration = duration, Stage = Stage.Transcribing, CaptureError = null })) return;
                await speech.Listen(store.ReadKey(), entry.WideAudio, CloudSpeech.FileFrames(file, deadline.Token),
                    caption => AddCaption(id, caption), deadline.Token);
                if (replaying) throw new InvalidOperationException("NVIDIA did not return a new transcript.");
                FinishAudio(id, duration);
            }
            catch (OperationCanceledException) when (closing) { }
            catch (Exception ex) { AudioProblem(id, ex); }
            finally { AudioFinished(); }
        }
    }

    private void AddCaption(Guid id, Caption caption)
    {
        if (closing || (id != ActiveRecording && id != ProcessingAudio) || Find(id) is not { } entry) return;
        if (!caption.Final) { InterimText = caption.Text; return; }
        InterimText = "";
        if (string.IsNullOrWhiteSpace(caption.Text)) return;
        if (replaying)
        {
            entry = entry with { Lines = [], Analysis = null, AnalyzedThrough = 0, AnalysisFinal = false, AnalysisError = null };
            replaying = false;
            nextLiveAnalysis.Remove(id);
        }
        var lineId = entry.Lines.Length == 0 ? 1 : entry.Lines[^1].Id + 1;
        var growing = entry.Lines.Append(new SpeechLine(lineId, caption.Start, caption.End, caption.Text, caption.Language)).ToArray();
        if (Update(entry with { Lines = growing, Duration = Math.Max(entry.Duration, caption.End / 1000d) })) Pulse();
    }

    private void FinishAudio(Guid id, double duration)
    {
        if (Find(id) is not { } entry) return;
        if (entry.Lines.Length == 0) throw new InvalidOperationException("NVIDIA did not return any speech. Try the wider language mode for a new recording.");
        if (Update(entry with { Stage = Stage.Ready, Duration = duration, CaptureError = null }))
        {
            DeleteClip(id);
            Pulse();
        }
    }

    private void AudioProblem(Guid id, Exception error)
    {
        if (Find(id) is { } entry)
            Update(entry with { Stage = Stage.Issue, CaptureError = error is OperationCanceledException or TimeoutException
                ? "The speech connection took too long. Retry the saved audio." : error.Message });
    }

    private void AudioFinished()
    {
        ProcessingAudio = null;
        liveSpeech = null;
        speechLifetime?.Dispose();
        speechLifetime = null;
        replaying = false;
        InterimText = "";
        Changed?.Invoke();
        AdvanceAudioQueue();
        Pulse();
    }

    private void AdvanceAudioQueue()
    {
        if (!closing && HasKey && !AudioBusy && recoverable.TryDequeue(out var id)) RunAudio(id, null);
    }

    public bool ConfigureKey(string input)
    {
        try
        {
            store.SaveKey(input);
            keyRevision++;
            keyRejected = false;
            HasKey = true;
            KeyMessage = "Key saved. It will be used for speech, live analysis and chat.";
            foreach (var entry in Meetings.Where(x => x.AnalysisError != null).ToArray())
                Update(entry with { AnalysisError = null });
            Changed?.Invoke();
            AdvanceAudioQueue();
            Pulse();
            return true;
        }
        catch (Exception ex)
        {
            KeyMessage = ex is ArgumentException ? ex.Message : "Windows could not save the key. Try again.";
            Changed?.Invoke();
            return false;
        }
    }

    public void RetryAnalysis(Guid id)
    {
        if (Find(id) is { } entry && !keyRejected && Update(entry with { AnalysisError = null }))
        {
            nextLiveAnalysis.Remove(id);
            Pulse();
        }
    }

    private void ReadKey()
    {
        try { HasKey = !string.IsNullOrWhiteSpace(store.ReadKey()); }
        catch (Exception) { KeyMessage = "The saved key could not be read. Paste it again."; }
    }

    private bool Eligible(Conversation entry)
    {
        if (entry.Lines.Length == 0 || entry.AnalysisError != null) return false;
        if (entry.Stage == Stage.Ready)
            return entry.Analysis == null || (!entry.AnalysisFinal && entry.AnalyzedThrough > 0);
        return (entry.Id == ActiveRecording || entry.Id == ProcessingAudio) && entry.Lines.Length > entry.AnalyzedThrough &&
            DateTimeOffset.UtcNow >= nextLiveAnalysis.GetValueOrDefault(entry.Id);
    }

    public void Pulse()
    {
        if (closing || !HasKey || keyRejected || analysisTask is { IsCompleted: false }) return;
        var next = Meetings.Where(Eligible).OrderBy(x => x.Stage != Stage.Ready).ThenBy(x => x.Started).FirstOrDefault();
        if (next != null) analysisTask = Analyze(next);
    }

    private async Task Analyze(Conversation snapshot)
    {
        await Task.Yield();
        if (closing) return;
        var revision = keyRevision;
        ProcessingAnalysis = snapshot.Id;
        Changed?.Invoke();
        try
        {
            var analysis = await analyzer.Analyze(store.ReadKey(), snapshot, lifetime.Token);
            if (closing || Find(snapshot.Id) is not { } current ||
                !current.Lines.Take(snapshot.Lines.Length).SequenceEqual(snapshot.Lines)) return;
            bool final = snapshot.Stage == Stage.Ready;
            if (Update(current with { Title = final ? analysis.Title ?? current.Title : current.Title, Analysis = analysis,
                AnalysisError = null, AnalyzedThrough = snapshot.Lines.Length, AnalysisFinal = final }) && revision == keyRevision)
                KeyMessage = "Nemotron 3 Ultra is connected.";
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception ex)
        {
            if (revision != keyRevision || Find(snapshot.Id) is not { } current) return;
            var message = ex is ProviderException ? ex.Message : "Analysis failed. The transcript is saved. Try again.";
            if (ex is ProviderException { KeyRejected: true }) { keyRejected = true; KeyMessage = message; }
            Update(current with { AnalysisError = message });
        }
        finally
        {
            nextLiveAnalysis[snapshot.Id] = DateTimeOffset.UtcNow + LiveRefreshDelay;
            ProcessingAnalysis = null;
            Changed?.Invoke();
        }
    }

    public bool ChatBusy(Guid id) => chatJobs.ContainsKey(id);
    public string ChatPreview(Guid id) => chatPreviews.GetValueOrDefault(id, "");
    public string? ChatError(Guid id) => chatErrors.GetValueOrDefault(id);

    public Guid? StartChat()
    {
        if (closing || !HasKey) return null;
        var entry = NewConversation(false, Stage.Ready, false);
        return Update(entry with { Title = $"Nemotron chat · {entry.Started:h:mm tt}", TextOnly = true }) ? entry.Id : null;
    }

    public void Ask(Guid id, string question)
    {
        if (closing || !HasKey || chatJobs.ContainsKey(id) || Find(id) is not { } snapshot) return;
        question = question.Trim();
        if (question.Length == 0 || question.Length > 1800) return;
        chatErrors.Remove(id);
        chatPreviews[id] = "Waiting for Nemotron…";
        chatJobs[id] = Run();
        Changed?.Invoke();
        async Task Run()
        {
            await Task.Yield();
            try
            {
                var answer = await analyzer.Ask(store.ReadKey(), snapshot, question, text => chatPreviews[id] = text, lifetime.Token);
                if (!closing && Find(id) is { } current)
                    Update(current with { Chat = (current.Chat ?? []).Append(new ChatTurn(question, answer)).ToArray() });
            }
            catch (OperationCanceledException) when (closing) { }
            catch (Exception ex)
            {
                chatErrors[id] = ex is ProviderException ? ex.Message : "The reply failed. Try again.";
            }
            finally
            {
                chatJobs.Remove(id);
                chatPreviews.Remove(id);
                Changed?.Invoke();
            }
        }
    }

    private bool Update(Conversation entry)
    {
        try { store.Save(entry); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Alert = "Could not save the conversation. Check free disk space and folder access.";
            Changed?.Invoke();
            return false;
        }
        Changed?.Invoke();
        return true;
    }

    private void DeleteClip(Guid id)
    {
        try { File.Delete(store.AudioFile(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Alert = "A temporary audio copy could not be removed. The transcript is saved.";
        }
    }

    public async Task Close()
    {
        if (closing) return;
        closing = true;
        lifetime.Cancel();
        if (ActiveRecording != null) await StopRecording();
        if (audioTask != null) await audioTask;
        if (analysisTask != null) await analysisTask;
        await Task.WhenAll(chatJobs.Values.ToArray());
        lifetime.Dispose();
    }
}
