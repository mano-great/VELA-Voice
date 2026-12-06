using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace VelaVoice;

internal sealed partial class MainWindow
{
    private FrameworkElement EmptyWorkspace()
    {
        var mark = new SignalMeter { Width = 94, Height = 44 };
        var icon = Badge(mark, "AccentTint", 12);
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        var isConversation = page == "Conversation";
        var card = Card(Vertical(12, icon, Text(isConversation ? "Start your first conversation" : $"No {page.ToLowerInvariant()} yet", 23, weight: FontWeights.SemiBold),
            Text(isConversation
                ? "Start a recording or import audio. See timestamped captions while NVIDIA processes the audio."
                : "Select a saved conversation. Vela prepares the notes and summary automatically when an NVIDIA key is connected.", 14, "Quiet"),
            isConversation ? Badge(Text("Get everyone’s permission before recording. Audio and transcripts are sent to NVIDIA to transcribe and analyze the conversation.", 12, "Quiet"),
                "Page", 12) : Button("Open Conversation", () => OpenPage("Conversation"))), 24);
        card.Background = new LinearGradientBrush(Colors.White, Color.FromRgb(246, 240, 253), 48);
        return card;
    }

    private FrameworkElement TranscriptView(Conversation entry)
    {
        var dateLabel = entry.TextOnly ? "Opened" : entry.Imported ? "Imported" : "Recorded";
        var metadata = $"{dateLabel} {entry.Started.ToLocalTime():MMM d, yyyy · h:mm tt}";
        if (entry.Duration > 0) metadata += $"  ·  {Elapsed(entry.Duration)}";
        var heading = Card(Vertical(6, Text(entry.Title, 22, weight: FontWeights.SemiBold), Text(metadata, 12, "Quiet")));
        var content = Vertical(13, heading);
        var live = service.ActiveRecording == entry.Id || service.ProcessingAudio == entry.Id;
        if (service.ActiveRecording == entry.Id)
        {
            recordingTime = Text("00:00", 27, "Danger", FontWeights.SemiBold);
            recordingMeter = new SignalMeter { Height = 37, Recording = true };
            content.Children.Add(Card(Vertical(8,
                Inline(Badge(Text("●  Streaming to NVIDIA", 13, "Danger", FontWeights.SemiBold), "DangerTint"), recordingTime),
                recordingMeter,
                Text(entry.WideAudio ? "Captions refresh in short sections. Notes and summary update during the conversation."
                    : "Captions appear as you speak. Notes and summary update during the conversation.", 13, "Quiet"))));
        }
        else if (entry.Stage == Stage.Issue)
        {
            var problem = Vertical(9, Text("Speech connection needs attention", 18, weight: FontWeights.SemiBold),
                Text(entry.CaptureError ?? "No transcript was created.", 14, "Quiet"));
            if (service.CanRetryAudio(entry)) problem.Children.Add(Button("Retry transcription", () => service.RetryAudio(entry.Id)));
            content.Children.Add(Card(problem));
        }
        else if (entry.Stage != Stage.Ready && entry.Lines.Length == 0)
        {
            var label = !service.HasKey ? "Waiting for an NVIDIA key" : entry.Stage == Stage.Preparing ? "Preparing audio" : "Receiving captions from NVIDIA";
            content.Children.Add(Card(Vertical(9, Text(label, 18, weight: FontWeights.SemiBold), Progress())));
        }

        if (entry.Lines.Length > 0)
        {
            var copy = Button("Copy transcript", () => Copy(string.Join("\n", entry.Lines.Select(l => $"[{l.Timestamp}] {l.Text}"))));
            var controls = new DockPanel();
            DockPanel.SetDock(copy, Dock.Right);
            controls.Children.Add(copy);
            controls.Children.Add(Text("Timestamp from the start of the recording", 12, "Quiet"));
            content.Children.Add(controls);
        }
        foreach (var line in entry.Lines)
        {
            var time = Badge(Text(line.Timestamp, 12, "Accent", FontWeights.SemiBold), "AccentTint", 6);
            time.VerticalAlignment = VerticalAlignment.Top;
            time.Margin = new Thickness(0, 0, 11, 0);
            var row = new DockPanel();
            DockPanel.SetDock(time, Dock.Left);
            row.Children.Add(time);
            row.Children.Add(string.IsNullOrWhiteSpace(line.Language) ? Text(line.Text, 14) :
                Vertical(3, Text(line.Text, 14), Text(line.Language, 11, "Quiet")));
            var highlight = sourceLine == line.Id;
            var surface = Card(row, 9, highlight ? "AccentTint" : "Paper");
            if (highlight) surface.BorderBrush = Theme("Accent");
            sourceRows[line.Id] = surface;
            surface.Margin = new Thickness(0, 7, 0, 0);
            content.Children.Add(surface);
        }
        if (live)
        {
            interim = Text(service.InterimText, 14, "Quiet");
            interim.FontStyle = FontStyles.Italic;
            interim.Margin = new Thickness(10, 8, 10, 5);
            content.Children.Add(interim);
        }
        foreach (FrameworkElement child in content.Children)
            if (child != heading && child.Margin.Top == 0) child.Margin = new Thickness(0, 10, 0, 0);
        return content;
    }

    private FrameworkElement AnalysisView(Conversation entry, bool summary)
    {
        var heading = Card(Vertical(6, Text(entry.Title, 22, weight: FontWeights.SemiBold),
            Text($"{entry.Started.ToLocalTime():ddd, MMM d, yyyy · h:mm tt}  ·  {Elapsed(entry.Duration)}", 12, "Quiet")));
        if (entry.TextOnly) return Vertical(13, heading, Card(Vertical(10,
            Text("Start a recording for meeting analysis", 18, weight: FontWeights.SemiBold),
            Button("Open Conversation", () => OpenPage("Conversation")))));
        if (entry.Stage != Stage.Ready && entry.Lines.Length == 0)
        {
            var waiting = entry.Stage == Stage.Issue ? "The transcript needs attention" : "Waiting for the first captions";
            return Vertical(13, heading, Card(Vertical(10, Text(waiting, 18, weight: FontWeights.SemiBold),
                Text(entry.Stage == Stage.Issue ? "Open Conversation to review the recording." : "Nemotron starts when the first confirmed words arrive.", 13, "Quiet"),
                Button("Open Conversation", () => OpenPage("Conversation")))));
        }
        if (entry.Analysis is not { } ai)
        {
            if (!service.HasKey || service.KeyNeedsAttention)
                return Vertical(13, heading, Card(Vertical(11, Text(service.KeyNeedsAttention ? "Update the NVIDIA key" : "Connect NVIDIA to continue", 19, weight: FontWeights.SemiBold),
                    Text(service.KeyNeedsAttention ? service.KeyMessage ?? "The saved key could not be used."
                        : "The transcript is saved. Adding a key automatically starts the notes and summary.", 14, "Quiet"),
                    Button("Open Settings", () => OpenPage("Settings"), primary: true))));
            if (entry.AnalysisError != null)
                return Vertical(13, heading, Card(Vertical(10, Text("Analysis needs attention", 19, weight: FontWeights.SemiBold),
                    Text(entry.AnalysisError, 14, "Quiet"),
                    Button("Try again", () => service.RetryAnalysis(entry.Id)))));
            return Vertical(13, heading, Card(Vertical(11,
                Text(service.ProcessingAnalysis == entry.Id ? "Preparing notes and summary" : "Queued for analysis", 19, weight: FontWeights.SemiBold),
                Progress(), Text("This page updates automatically.", 13, "Quiet"))));
        }
        var copy = Button(summary ? "Copy summary" : "Copy notes", () => Copy(CopyAnalysis(entry, summary)));
        var note = new DockPanel();
        DockPanel.SetDock(copy, Dock.Right);
        note.Children.Add(copy);
        note.Children.Add(Text(entry.Stage == Stage.Ready && (entry.AnalysisFinal || entry.AnalyzedThrough == 0)
            ? "Nemotron 3 Ultra" : $"Live draft · {entry.AnalyzedThrough} of {entry.Lines.Length} caption lines", 12, "Quiet"));
        if (summary)
            return Vertical(13, heading, note,
                Card(Vertical(10, Text("Overview", 18, weight: FontWeights.SemiBold), Text(ai.Overview))),
                FindingGroup(entry, "Key takeaways", ai.Highlights, "No separate takeaways were identified."));
        return Vertical(13, heading, note,
            FindingGroup(entry, "Action items", ai.Actions, "No explicit action items were identified."),
            FindingGroup(entry, "Decisions", ai.Decisions, "No explicit decisions were identified."),
            FindingGroup(entry, "Important notes", ai.Notes, "No additional notes were identified."));
    }

    private FrameworkElement FindingGroup(Conversation entry, string title, Finding[] findings, string empty)
    {
        var body = Vertical(10, Text(title, 18, weight: FontWeights.SemiBold));
        if (findings.Length == 0) body.Children.Add(Text(empty, 13, "Quiet"));
        var lines = entry.Lines.ToDictionary(x => x.Id);
        foreach (var item in findings)
        {
            var finding = Vertical(7, Text(item.Text));
            var chips = new WrapPanel();
            if (!string.IsNullOrWhiteSpace(item.Owner)) chips.Children.Add(Chip($"Owner · {item.Owner}"));
            if (!string.IsNullOrWhiteSpace(item.Due)) chips.Children.Add(Chip($"Due · {item.Due}"));
            if (item.Line is int id && lines.TryGetValue(id, out var line))
            {
                var source = Button(line.Timestamp + "  ↗", () => OpenSource(entry.Id, line.Id),
                    name: $"Open source at {line.Timestamp}");
                source.MinHeight = 28;
                source.FontSize = 12;
                source.Padding = new Thickness(7, 3, 7, 3);
                source.Foreground = Theme("Accent");
                source.Margin = new Thickness(0, 0, 6, 3);
                chips.Children.Add(source);
            }
            if (chips.Children.Count > 0)
            {
                chips.Margin = new Thickness(0, 7, 0, 0);
                finding.Children.Add(chips);
            }
            var block = Card(finding, 11, "Page");
            block.Margin = new Thickness(0, 7, 0, 0);
            body.Children.Add(block);
        }
        return Card(body);

        static Border Chip(string value)
        {
            var chip = Badge(Text(value, 12, "Quiet"), "Paper", 5);
            chip.Margin = new Thickness(0, 0, 6, 3);
            return chip;
        }
    }

    private void OpenSource(Guid meeting, int line)
    {
        selected = meeting;
        sourceLine = line;
        OpenPage("Conversation");
        detail.UpdateLayout();
        if (sourceRows.TryGetValue(line, out var row)) row.BringIntoView();
    }

    private static string CopyAnalysis(Conversation entry, bool summary)
    {
        var ai = entry.Analysis!;
        var text = new StringBuilder().AppendLine(entry.Title).AppendLine(entry.Started.ToLocalTime().ToString("f")).AppendLine();
        var sources = entry.Lines.ToDictionary(x => x.Id);
        if (summary)
        {
            text.AppendLine(ai.Overview).AppendLine();
            Add("Key takeaways", ai.Highlights);
        }
        else
        {
            Add("Action items", ai.Actions);
            Add("Decisions", ai.Decisions);
            Add("Important notes", ai.Notes);
        }
        return text.ToString().TrimEnd();

        void Add(string label, IEnumerable<Finding> findings)
        {
            text.AppendLine(label);
            foreach (var finding in findings)
            {
                text.Append("• ").Append(finding.Text);
                if (finding.Owner is { } owner) text.Append(" | Owner ").Append(owner);
                if (finding.Due is { } due) text.Append(" | Due ").Append(due);
                if (finding.Line is int id && sources.TryGetValue(id, out var source)) text.Append(" [").Append(source.Timestamp).Append(']');
                text.AppendLine();
            }
            text.AppendLine();
        }
    }

    private FrameworkElement BuildSettings()
    {
        var key = new PasswordBox();
        AutomationProperties.SetName(key, "NVIDIA API key");
        var save = Button("Save API key", Save, primary: true, enabled: false);
        save.HorizontalAlignment = HorizontalAlignment.Left;
        key.PasswordChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(key.Password);
        key.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || !save.IsEnabled) return;
            Save();
            e.Handled = true;
        };
        var panel = Card(Vertical(13,
            Text("NVIDIA Nemotron 3 Ultra", 22, weight: FontWeights.SemiBold),
            Text("Paste an NVIDIA API key with access to the speech and Nemotron 3 Ultra endpoints. One key powers captions, notes, summaries and chat.", 14, "Quiet"),
            Vertical(6, Text("NVIDIA API key", 13, weight: FontWeights.SemiBold), key),
            save, keyMessage,
            Badge(Text("Windows encrypts your key. Audio goes to NVIDIA for transcription. Transcript text and questions go to Nemotron for analysis and chat.", 12, "Quiet"), "Page", 11)), 23);
        panel.MaxWidth = 640;
        panel.HorizontalAlignment = HorizontalAlignment.Left;
        panel.VerticalAlignment = VerticalAlignment.Top;
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        void Save()
        {
            if (string.IsNullOrWhiteSpace(key.Password)) return;
            if (service.ConfigureKey(key.Password)) key.Clear();
        }
    }

    private static ProgressBar Progress() => new()
    {
        Height = 4, IsIndeterminate = true, Foreground = Theme("Accent"), Background = Theme("AccentTint"),
        BorderThickness = new Thickness(0)
    };
}

internal sealed class SignalMeter : FrameworkElement
{
    public bool Brand { get; init; }
    public bool Recording { get; init; }
    private double phase;
    private double level;

    public void Update(double magnitude)
    {
        level = level * .60 + magnitude * .40;
        phase = SystemParameters.ClientAreaAnimation ? (phase + .17) % (2 * Math.PI) : 0;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var barCount = Brand ? 5 : 25;
        var step = ActualWidth / barCount;
        var fill = (Brush)Application.Current.Resources[Brand ? "OnRail" : Recording ? "Danger" : "Accent"];
        for (var i = 0; i < barCount; i++)
        {
            var envelope = Math.Sin((i + 1) * Math.PI / (barCount + 1));
            var pulse = .2 + (.22 + Math.Clamp(level * 4, 0, .5)) * Math.Abs(Math.Sin(phase + i * .76));
            var height = Math.Max(2, ActualHeight * envelope * (Brand ? .92 : pulse));
            var bar = new Rect(i * step + step * .23, (ActualHeight - height) / 2, Math.Max(1, step * .54), height);
            dc.DrawRoundedRectangle(fill, null, bar, step / 3, step / 3);
        }
    }
}
