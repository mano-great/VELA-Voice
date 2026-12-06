using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VelaVoice;

internal enum Stage { Capturing, Preparing, Transcribing, Ready, Issue }
internal sealed record SpeechLine(int Id, long FromMs, long ToMs, string Text, string? Language = null)
{
    public string Timestamp => TimeSpan.FromMilliseconds(FromMs).ToString(FromMs >= 3600000 ? @"h\:mm\:ss" : @"mm\:ss");
}
internal sealed record Finding(string Text, int? Line, string? Owner = null, string? Due = null);
internal sealed record Insights(string? Title, string Overview, Finding[] Highlights, Finding[] Notes, Finding[] Decisions, Finding[] Actions);
internal sealed record ChatTurn(string Question, string Answer);
internal sealed record Conversation(Guid Id, DateTimeOffset Started, string Title, bool Imported, Stage Stage,
    double Duration, SpeechLine[] Lines, Insights? Analysis = null, string? CaptureError = null, string? AnalysisError = null,
    bool WideAudio = false, int AnalyzedThrough = 0, ChatTurn[]? Chat = null, bool AnalysisFinal = false, bool CloudAudio = false,
    bool TextOnly = false);

internal sealed class ConversationStore
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VelaVoice");
    private readonly string root;
    private readonly string library;
    private readonly List<Conversation> meetings = [];
    public IReadOnlyList<Conversation> Meetings => meetings;
    public string? LoadMessage { get; }

    public ConversationStore(string? path = null)
    {
        root = path ?? DefaultRoot;
        library = Path.Combine(root, "Conversations");
        Directory.CreateDirectory(library);
        foreach (var folder in Directory.EnumerateDirectories(library))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out var id)) continue;
            try
            {
                var entry = JsonSerializer.Deserialize<Conversation>(File.ReadAllText(Path.Combine(folder, "conversation.json")), Json);
                if (entry is null || entry.Id != id || entry.Lines is null) throw new InvalidDataException();
                meetings.Add(entry);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                LoadMessage = "Some conversations could not be opened. Their files remain on this PC.";
            }
        }
    }

    public string Folder(Guid id) => Path.Combine(library, id.ToString("N"));
    public string AudioFile(Guid id) => Path.Combine(Folder(id), "capture.wav");
    public Conversation? Find(Guid id) => meetings.FirstOrDefault(x => x.Id == id);

    public void Save(Conversation entry)
    {
        var folder = Folder(entry.Id);
        Directory.CreateDirectory(folder);
        AtomicWrite(Path.Combine(folder, "conversation.json"), JsonSerializer.Serialize(entry, Json));
        var index = meetings.FindIndex(x => x.Id == entry.Id);
        if (index < 0) meetings.Add(entry);
        else meetings[index] = entry;
    }

    public string ReadKey()
    {
        var keyFile = Path.Combine(root, "nvidia.key");
        return File.Exists(keyFile)
            ? Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(File.ReadAllText(keyFile)), null, DataProtectionScope.CurrentUser))
            : Environment.GetEnvironmentVariable("NVIDIA_API_KEY")?.Trim() ?? "";
    }

    public void SaveKey(string input)
    {
        var key = input.Trim();
        if (key.Length < 10 || key.Length > 512 || key.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new ArgumentException("Paste a complete NVIDIA API key.");
        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser);
        AtomicWrite(Path.Combine(root, "nvidia.key"), Convert.ToBase64String(encrypted));
    }

    private static void AtomicWrite(string destination, string data)
    {
        var staging = destination + ".next";
        using (var file = new FileStream(staging, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(Encoding.UTF8.GetBytes(data));
            file.Flush(flushToDisk: true);
        }
        File.Move(staging, destination, overwrite: true);
    }
}
