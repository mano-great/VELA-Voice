using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace VelaVoice;

internal sealed partial class MainWindow : Window
{
    private readonly ConversationService service;
    private readonly Dictionary<string, Button> navigation = [];
    private readonly StackPanel libraryItems = new();
    private readonly TextBox search = new();
    private readonly CheckBox wideChoice = new() { Content = "Wider language coverage" };
    private readonly TextBlock pageTitle = Text("", 34, weight: FontWeights.SemiBold);
    private readonly TextBlock pageSubtitle = Text("", 14, "Quiet");
    private readonly ContentControl screen = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ScrollViewer detail = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ContentControl headerActions = new() { HorizontalContentAlignment = HorizontalAlignment.Right };
    private readonly TextBlock indicator = Text("", 12, "RailMuted");
    private readonly TextBlock footer = Text("", 12, "Quiet");
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Grid workspace = new();
    private FrameworkElement? chatPanel;
    private readonly Dictionary<int, FrameworkElement> sourceRows = [];
    private readonly TextBlock keyMessage = Text("", 13, "Quiet");
    private FrameworkElement? settings;
    private TextBlock? recordingTime;
    private TextBlock? interim;
    private SignalMeter? recordingMeter;
    private Guid? selected;
    private int? sourceLine;
    private string page = "Conversation";
    private bool shuttingDown;
    private string? feedback;

    public MainWindow(ConversationService service)
    {
        this.service = service;
        Title = "Vela Voice";
        Width = 1200;
        Height = 805;
        MinWidth = 830;
        MinHeight = 610;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 14;
        Background = Theme("Page");
        Content = BuildShell();
        service.Changed += Refresh;
        clock.Tick += (_, _) => Tick();
        clock.Start();
        Closing += CloseRequested;
        OpenPage("Conversation", false);
    }

    private FrameworkElement BuildShell()
    {
        var root = new Grid { Background = Theme("Page") };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(201) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        var rail = new DockPanel { Background = Theme("Rail"), Margin = new Thickness(0), LastChildFill = true };
        var brand = Inline(Badge(new SignalMeter { Width = 24, Height = 21, Brand = true }, "RailActive", 9),
            Text("Vela Voice", 21, "OnRail", FontWeights.SemiBold));
        brand.Margin = new Thickness(17, 24, 10, 30);
        DockPanel.SetDock(brand, Dock.Top);
        rail.Children.Add(brand);
        var bottom = Badge(indicator, "RailActive", 11);
        bottom.Margin = new Thickness(13, 12, 13, 16);
        DockPanel.SetDock(bottom, Dock.Bottom);
        rail.Children.Add(bottom);
        var menu = new StackPanel { Margin = new Thickness(12, 0, 12, 0) };
        foreach (var (name, glyph) in new (string, string)[] { ("Conversation", "\uE90A"), ("Notes", "\uE70B"), ("Summary", "\uE9D9"), ("Settings", "\uE713") })
        {
            var item = Button(Inline(Glyph(glyph, 16, "RailMuted"), Text(name, 14, "OnRail")), () => OpenPage(name), name: name);
            item.HorizontalContentAlignment = HorizontalAlignment.Left;
            item.MinHeight = 44;
            item.Margin = new Thickness(0, 0, 0, 7);
            navigation.Add(name, item);
            menu.Children.Add(item);
        }
        rail.Children.Add(menu);
        root.Children.Add(rail);

        var main = new DockPanel { LastChildFill = true };
        var header = new DockPanel { Margin = new Thickness(25, 20, 25, 17) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(headerActions, Dock.Right);
        headerActions.VerticalAlignment = VerticalAlignment.Center;
        headerActions.Margin = new Thickness(10, 0, 0, 0);
        header.Children.Add(headerActions);
        var title = Vertical(4, pageTitle, pageSubtitle);
        header.Children.Add(title);
        main.Children.Add(header);
        var foot = new Border { Padding = new Thickness(25, 8, 21, 10), Child = footer };
        DockPanel.SetDock(foot, Dock.Bottom);
        main.Children.Add(foot);

        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(245) });
        workspace.ColumnDefinitions.Add(new ColumnDefinition());
        search.Margin = new Thickness(0, 0, 0, 10);
        AutomationProperties.SetName(search, "Search conversations");
        search.TextChanged += (_, _) => RefreshLibrary();
        var library = new DockPanel { LastChildFill = true };
        wideChoice.ToolTip = "Uses hosted Whisper Large v3 and refreshes in short sections. Leave unchecked for streaming NVIDIA Parakeet captions.";
        var libraryHeader = Vertical(9, Text("Your conversations", 16, weight: FontWeights.SemiBold), Placeholder(search, "Search conversations"), wideChoice);
        libraryHeader.Margin = new Thickness(0, 0, 0, 10);
        DockPanel.SetDock(libraryHeader, Dock.Top);
        library.Children.Add(libraryHeader);
        library.Children.Add(new ScrollViewer { Content = libraryItems, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var libraryCard = Card(library, 13);
        libraryCard.Margin = new Thickness(0, 0, 13, 0);
        workspace.Children.Add(libraryCard);
        detail.Padding = new Thickness(0, 0, 2, 0);
        var right = new DockPanel();
        chatPanel = BuildChat();
        DockPanel.SetDock(chatPanel, Dock.Bottom);
        right.Children.Add(chatPanel);
        right.Children.Add(detail);
        Grid.SetColumn(right, 1);
        workspace.Children.Add(right);
        screen.Margin = new Thickness(25, 0, 23, 4);
        main.Children.Add(screen);
        Grid.SetColumn(main, 1);
        root.Children.Add(main);
        return root;
    }

    private void OpenPage(string name, bool animate = true)
    {
        page = name;
        foreach (var (label, item) in navigation)
        {
            bool active = label == page;
            item.Background = Theme(active ? "RailActive" : "Rail");
            item.BorderBrush = Theme(active ? "RailActive" : "Rail");
            AutomationProperties.SetHelpText(item, active ? "Current page" : "");
        }
        pageTitle.Text = name;
        pageSubtitle.Text = name switch
        {
            "Conversation" => "Live captions and answers from NVIDIA.",
            "Notes" => "Decisions, next steps, and important details.",
            "Summary" => "A short recap of what happened.",
            _ => "Connect the AI that writes your notes and summaries."
        };
        screen.Content = name == "Settings" ? settings ??= BuildSettings() : workspace;
        if (animate && SystemParameters.ClientAreaAnimation)
            screen.BeginAnimation(OpacityProperty, new DoubleAnimation(.73, 1, TimeSpan.FromMilliseconds(155)) { FillBehavior = FillBehavior.Stop });
        Refresh();
        if (name != "Settings") detail.ScrollToTop();
    }

    private void Select(Guid id)
    {
        selected = id;
        sourceLine = null;
        feedback = null;
        Refresh();
        detail.ScrollToTop();
    }

    private void Refresh()
    {
        if (shuttingDown) return;
        if (selected == null) selected = service.Meetings.MaxBy(x => x.Started)?.Id;
        indicator.Text = service.ActiveRecording != null ? "●  Streaming microphone"
            : service.ProcessingAudio != null ? "◌  NVIDIA speech"
            : service.ProcessingAnalysis != null ? "◌  Creating notes and summary"
            : service.HasKey ? "●  NVIDIA key saved" : "○  NVIDIA key needed";
        indicator.Foreground = Theme(service.ActiveRecording != null ? "OnRail" : "RailMuted");
        keyMessage.Text = service.KeyMessage ?? (service.HasKey ? "An NVIDIA key is saved." : "Add a key to enable speech, notes, summaries, and chat.");
        footer.Text = service.Alert ?? feedback ?? (service.ProcessingAnalysis != null ? "Nemotron is preparing notes and summary…"
            : "Saved on this PC");
        RefreshHeader();
        if (page == "Settings") return;
        if (chatPanel != null) chatPanel.Visibility = page == "Conversation" ? Visibility.Visible : Visibility.Collapsed;
        wideChoice.Visibility = page == "Conversation" ? Visibility.Visible : Visibility.Collapsed;
        wideChoice.IsEnabled = !service.AudioBusy;
        RefreshLibrary();
        var entry = selected is Guid id ? service.Find(id) : null;
        var previousOffset = detail.VerticalOffset;
        var follow = detail.ScrollableHeight - previousOffset < 28;
        recordingMeter = null;
        recordingTime = null;
        interim = null;
        sourceRows.Clear();
        detail.Content = entry == null ? EmptyWorkspace() : page == "Conversation" ? TranscriptView(entry) : AnalysisView(entry, page == "Summary");
        if (follow && sourceLine == null && (entry?.Id == service.ActiveRecording || entry?.Id == service.ProcessingAudio) && entry != null)
            detail.ScrollToBottom();
        else detail.ScrollToVerticalOffset(previousOffset);
        RefreshChat(entry);
        Tick();
    }

    private void RefreshHeader()
    {
        if (service.ActiveRecording != null)
        {
            headerActions.Content = Button("Stop recording", StopRecording, danger: true);
            return;
        }
        if (page != "Conversation") { headerActions.Content = null; return; }
        var record = Button(service.HasKey ? "Start recording" : "Add NVIDIA key", StartRecording, primary: true, enabled: !service.AudioBusy);
        record.ToolTip = "Get everyone’s permission first. Audio is sent to NVIDIA while recording.";
        headerActions.Content = Inline(Button("Import audio", Import, enabled: !service.AudioBusy), record);
    }

    private void RefreshLibrary()
    {
        libraryItems.Children.Clear();
        var query = search.Text.Trim();
        var list = service.Meetings.Where(m => m.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || m.Started.ToLocalTime().ToString("g").Contains(query, StringComparison.OrdinalIgnoreCase)
            || m.Lines.Any(line => line.Text.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(m => m.Started);
        foreach (var entry in list)
        {
            var headline = Text(entry.Title, 13, "Ink", FontWeights.SemiBold);
            headline.TextWrapping = TextWrapping.NoWrap;
            headline.TextTrimming = TextTrimming.CharacterEllipsis;
            var row = Button(Vertical(4, headline, Text($"{entry.Started.ToLocalTime():MMM d · h:mm tt}   {EntryState(entry)}", 11, "Quiet")),
                () => Select(entry.Id), name: entry.Title);
            row.Background = Theme(entry.Id == selected ? "AccentTint" : "Paper");
            row.BorderBrush = Theme(entry.Id == selected ? "AccentTint" : "Line");
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.Padding = new Thickness(10, 8, 10, 8);
            row.Margin = new Thickness(0, 0, 0, 7);
            libraryItems.Children.Add(row);
        }
        if (libraryItems.Children.Count == 0)
            libraryItems.Children.Add(Text(query.Length == 0 ? "Recordings will appear here." : "No matching conversations.", 13, "Quiet"));
    }

    private string EntryState(Conversation entry) => entry.Stage switch
    {
        Stage.Capturing when service.ActiveRecording == entry.Id => "· Recording",
        Stage.Capturing or Stage.Preparing or Stage.Transcribing => "· Processing",
        Stage.Issue => "· Review",
        _ when entry.AnalysisError != null => "· Notes pending",
        _ when entry.Analysis != null => "· Ready",
        _ => ""
    };

    private void StartRecording()
    {
        if (!service.HasKey) { OpenPage("Settings"); return; }
        if (service.StartRecording(wideChoice.IsChecked == true) is not Guid id) return;
        selected = id;
        sourceLine = null;
        feedback = null;
        OpenPage("Conversation");
    }

    private async void StopRecording() => await service.StopRecording();

    private void Import()
    {
        if (service.AudioBusy) return;
        if (!service.HasKey) { OpenPage("Settings"); return; }
        var picker = new OpenFileDialog { Filter = "Audio recordings|*.wav;*.mp3;*.m4a;*.aac;*.flac", CheckFileExists = true };
        if (picker.ShowDialog(this) != true || service.Import(picker.FileName, wideChoice.IsChecked == true) is not Guid id) return;
        Select(id);
    }

    private void Tick()
    {
        service.Pulse();
        if (interim != null) interim.Text = service.InterimText;
        if (selected is Guid conversationId) RefreshChatStream(conversationId);
        if (service.ActiveRecording == null) return;
        var seconds = service.RecordingSeconds;
        if (recordingTime != null) recordingTime.Text = Elapsed(seconds);
        recordingMeter?.Update(service.Level);
        if (seconds >= Audio.LimitMinutes * 60) StopRecording();
    }

    private async void CloseRequested(object? sender, CancelEventArgs args)
    {
        if (shuttingDown) return;
        args.Cancel = true;
        shuttingDown = true;
        clock.Stop();
        footer.Text = "Saving and closing…";
        try { await service.Close(); }
        finally
        {
            service.Changed -= Refresh;
            Application.Current.Shutdown();
        }
    }

    private void Copy(string value)
    {
        try { Clipboard.SetText(value); feedback = "Copied to clipboard."; }
        catch (System.Runtime.InteropServices.ExternalException) { feedback = "Clipboard is busy. Try again."; }
        footer.Text = feedback;
    }

    private static string Elapsed(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"mm\:ss");
    private static Brush Theme(string name) => (Brush)Application.Current.Resources[name];
    private static TextBlock Text(string text, double size = 14, string color = "Ink", FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = Theme(color), TextWrapping = TextWrapping.Wrap,
        FontWeight = weight ?? FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center
    };
    private static TextBlock Glyph(string key, double size, string color)
    {
        var glyph = Text(key, size, color);
        glyph.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        return glyph;
    }
    private static StackPanel Inline(params FrameworkElement[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < controls.Length; i++)
        {
            if (i > 0) controls[i].Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(controls[i]);
        }
        return row;
    }
    private static StackPanel Vertical(double gap, params FrameworkElement[] controls)
    {
        var stack = new StackPanel();
        for (int i = 0; i < controls.Length; i++)
        {
            if (i > 0) controls[i].Margin = new Thickness(0, gap, 0, 0);
            stack.Children.Add(controls[i]);
        }
        return stack;
    }
    private static Border Badge(FrameworkElement child, string fill, double padding = 7) => new()
    {
        Child = child, CornerRadius = new CornerRadius(9), Background = Theme(fill), Padding = new Thickness(padding)
    };
    private static Border Card(FrameworkElement child, double padding = 19, string fill = "Paper") => new()
    {
        Child = child, Background = Theme(fill), Padding = new Thickness(padding),
        BorderBrush = Theme("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14)
    };
    private static Button Button(object label, Action run, string? name = null, bool primary = false, bool enabled = true, bool danger = false)
    {
        var button = new Button { Content = label, IsEnabled = enabled };
        if (primary || danger)
        {
            button.Background = Theme(danger ? "Danger" : "Accent");
            button.BorderBrush = button.Background;
            button.Foreground = Theme("Paper");
            button.FontWeight = FontWeights.SemiBold;
        }
        if (name != null) AutomationProperties.SetName(button, name);
        button.Click += (_, _) => run();
        return button;
    }
    private static Grid Placeholder(TextBox field, string message)
    {
        var hint = Text(message, 13, "Quiet");
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(12, 0, 0, 0);
        field.TextChanged += (_, _) => hint.Visibility = field.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        return new Grid { Children = { field, hint } };
    }
}
