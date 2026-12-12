using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;

namespace MrController;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer refresh;
    private readonly DispatcherTimer save;
    private readonly Bridge bridge;
    private Settings settings;
    private bool stopped;
    private Reading? lastReading;
    private bool syncStartup;

    public MainWindow()
    {
        InitializeComponent();
        SyncStartupCheckBox();
        settings = Settings.Load();
        bridge = new Bridge(settings);
        LeftTriggerView = new TriggerView("LT", settings.LeftLimit, LimitChanged);
        RightTriggerView = new TriggerView("RT", settings.RightLimit, LimitChanged);
        DataContext = this;
        refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        refresh.Tick += (_, _) => Refresh();
        save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        save.Tick += (_, _) => SaveSettings();
        Refresh();
        refresh.Start();
    }

    public TriggerView LeftTriggerView { get; }
    public TriggerView RightTriggerView { get; }

    private void Toggle(object sender, RoutedEventArgs args)
    {
        settings = settings with { Enabled = !settings.Enabled };
        bridge.Update(settings, toggle: true);
        SaveSettings();
        lastReading = null;
        Refresh();
    }

    private void SyncStartupCheckBox()
    {
        syncStartup = true;
        try { StartupCheckBox.IsChecked = Startup.Enabled; }
        finally { syncStartup = false; }
    }

    private void StartupChanged(object sender, RoutedEventArgs args)
    {
        if (syncStartup)
            return;
        try
        {
            Startup.SetEnabled(StartupCheckBox.IsChecked == true);
            SaveError.Visibility = Visibility.Collapsed;
        }
        catch (Exception error)
        {
            SyncStartupCheckBox();
            SaveError.Text = $"Falha ao alterar a inicialização. {error.Message}";
            SaveError.Visibility = Visibility.Visible;
        }
    }

    private void LimitChanged()
    {
        settings = settings with { LeftLimit = LeftTriggerView.Limit, RightLimit = RightTriggerView.Limit };
        bridge.Update(settings);
        save.Stop();
        save.Start();
    }

    private void Refresh()
    {
        var state = bridge.Current;
        if (state == lastReading)
            return;
        lastReading = state;
        LeftTriggerView.Display(state.Connected, state.Original.LeftTrigger, state.Output.LeftTrigger);
        RightTriggerView.Display(state.Connected, state.Original.RightTrigger, state.Output.RightTrigger);
        ToggleButton.Content = settings.Enabled ? "Desativar correção" : "Ativar correção";
        if (state.Error is not null)
        {
            StatusTitle.Text = "Correção indisponível";
            StatusDetail.Text = state.Error;
        }
        else if (state.Active)
        {
            StatusTitle.Text = "Correção ativa";
            StatusDetail.Text = "Xbox 360 virtual conectado";
        }
        else if (state.Restarting)
        {
            StatusTitle.Text = "Ativando correção…";
            StatusDetail.Text = "O Windows precisa reconectar a porta USB do 8BitDo. Autorize se solicitado.";
        }
        else if (!state.Connected)
        {
            StatusTitle.Text = "Aguardando o 8BitDo";
            StatusDetail.Text = "Ligue o controle e conecte o receptor ou cabo USB.";
        }
        else
        {
            StatusTitle.Text = settings.Enabled ? "Ativando correção…" : "Correção desativada";
            StatusDetail.Text = "Controle físico conectado em XInput";
        }
    }

    private void SaveSettings()
    {
        save.Stop();
        try
        {
            LocalState.Write("ajustes.json", settings);
            SaveError.Visibility = Visibility.Collapsed;
        }
        catch (Exception error)
        {
            SaveError.Text = $"Falha ao salvar os ajustes. {error.Message}";
            SaveError.Visibility = Visibility.Visible;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel)
            Stop();
    }

    internal void Stop()
    {
        if (stopped)
            return;
        stopped = true;
        refresh.Stop();
        bridge.Dispose();
        SaveSettings();
    }
}

public sealed class TriggerView(string name, int initial, Action changed) : INotifyPropertyChanged
{
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");
    private bool connected;
    private int limit = initial;
    public string Name { get; } = name;
    public string RawName => $"{Name} original";
    public string CorrectedName => $"{Name} corrigido";
    public string LimitName => $"{Name} máximo físico";
    public int Raw { get; private set; }
    public int Corrected { get; private set; }
    public string RawLabel => connected ? Format(Raw) : "—";
    public string CorrectedLabel => connected ? Format(Corrected) : "—";
    public string LimitLabel => Format(Limit);
    public int Limit
    {
        get => limit;
        set
        {
            int clamped = Math.Clamp(value, 1, 255);
            if (clamped == limit)
                return;
            limit = clamped;
            Raise();
            Raise(nameof(LimitLabel));
            changed();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Display(bool isConnected, int raw, int corrected)
    {
        bool connectionChanged = isConnected != connected;
        connected = isConnected;
        if (Raw != raw || connectionChanged)
        {
            Raw = raw;
            Raise(nameof(Raw));
            Raise(nameof(RawLabel));
        }
        if (Corrected != corrected || connectionChanged)
        {
            Corrected = corrected;
            Raise(nameof(Corrected));
            Raise(nameof(CorrectedLabel));
        }
    }

    private static string Format(int value) => (value / 255.0).ToString("0.000", Portuguese);

    private void Raise([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
