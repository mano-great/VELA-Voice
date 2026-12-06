using System;
using System.Threading;
using System.Windows;

namespace VelaVoice;

public partial class App : Application
{
    private readonly bool launch;
    private Mutex? mutex;
    public App() : this(true) { }
    internal App(bool launch) => this.launch = launch;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!launch) return;
        mutex = new Mutex(true, @"Local\VelaVoice.Conversations", out var open);
        if (!open)
        {
            MessageBox.Show("The conversation workspace is already open.", "Vela Voice");
            Shutdown();
            return;
        }
        try
        {
            var service = new ConversationService(new ConversationStore(), new CloudSpeech(), new Nemotron());
            var window = new MainWindow(service);
            MainWindow = window;
            window.Show();
            service.Initialize();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Vela Voice could not start");
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        mutex?.Dispose();
        base.OnExit(e);
    }
}
