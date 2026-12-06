using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace VelaVoice;

internal sealed partial class MainWindow
{
    private readonly TextBox question = new() { MaxLength = 1800 };
    private readonly StackPanel chatMessages = new();
    private readonly ScrollViewer chatScroll = new() { MaxHeight = 149, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock chatResponse = Text("", 13, "Accent");
    private readonly TextBlock chatStatus = Text("", 12, "Quiet");
    private readonly Dictionary<Guid, string> questionDrafts = [];
    private Button? chatSend;
    private Guid? chatContext;
    private ChatTurn[]? lastChat;
    private bool switchingChat;

    private FrameworkElement BuildChat()
    {
        AutomationProperties.SetName(question, "Question for Nemotron");
        question.TextChanged += (_, _) =>
        {
            if (!switchingChat && chatContext is Guid id) questionDrafts[id] = question.Text;
            UpdateChatButton();
        };
        question.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            Send();
            args.Handled = true;
        };
        chatSend = Button("Ask", Send, primary: true, enabled: false);
        var input = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(chatSend, Dock.Right);
        chatSend.Margin = new Thickness(7, 0, 0, 0);
        input.Children.Add(chatSend);
        input.Children.Add(Placeholder(question, "Type a question…"));
        chatScroll.Content = Vertical(6, chatMessages, chatResponse);
        chatScroll.Visibility = Visibility.Collapsed;
        var panel = Card(Vertical(8, Text("Ask Nemotron 3 Ultra", 16, weight: FontWeights.SemiBold), chatScroll, input, chatStatus), 12);
        panel.Margin = new Thickness(0, 12, 2, 0);
        return panel;
    }

    private void Send()
    {
        if (chatSend?.IsEnabled != true) return;
        var text = question.Text.Trim();
        var id = chatContext ?? service.StartChat();
        if (id == null) return;
        if (chatContext != id) Select(id.Value);
        question.Clear();
        service.Ask(id.Value, text);
    }

    private void RefreshChat(Conversation? conversation)
    {
        var id = conversation?.Id;
        if (chatContext != id)
        {
            chatContext = id;
            lastChat = null;
            chatMessages.Children.Clear();
            chatResponse.Text = "";
            switchingChat = true;
            question.Text = id is Guid draft ? questionDrafts.GetValueOrDefault(draft, "") : "";
            switchingChat = false;
        }
        if (conversation?.Chat is { } replies && !ReferenceEquals(lastChat, replies))
        {
            lastChat = replies;
            chatMessages.Children.Clear();
            foreach (var turn in replies.TakeLast(12))
            {
                var bubble = Badge(Vertical(4, Text(turn.Question, 13, "Ink", FontWeights.SemiBold), Text(turn.Answer, 13)), "Page", 8);
                bubble.Margin = new Thickness(0, 0, 0, 6);
                chatMessages.Children.Add(bubble);
            }
            chatScroll.ScrollToBottom();
        }
        var busy = id is Guid current && service.ChatBusy(current);
        var error = id is Guid contact ? service.ChatError(contact) : null;
        chatStatus.Text = error ?? (!service.HasKey ? "Add your NVIDIA key in Settings." :
            id == null || conversation?.TextOnly == true ? "Ask Nemotron directly, or record a conversation for meeting context." :
            busy ? "Nemotron is replying…" : "Answers use the transcript available when you ask.");
        chatStatus.Foreground = Theme(error != null ? "Danger" : "Quiet");
        question.IsEnabled = service.HasKey;
        if (id is Guid selectedConversation) RefreshChatStream(selectedConversation);
        else chatScroll.Visibility = Visibility.Collapsed;
        UpdateChatButton();
    }

    private void UpdateChatButton()
    {
        if (chatSend != null) chatSend.IsEnabled = service.HasKey &&
            (chatContext is not Guid id || !service.ChatBusy(id)) && !string.IsNullOrWhiteSpace(question.Text);
    }

    private void RefreshChatStream(Guid id)
    {
        if (chatContext != id) return;
        var text = service.ChatPreview(id);
        if (chatResponse.Text != text)
        {
            chatResponse.Text = text;
            chatScroll.ScrollToBottom();
        }
        chatResponse.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        chatScroll.Visibility = text.Length > 0 || chatMessages.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
