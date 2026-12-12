using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using TrayIcon = System.Drawing.Icon;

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
    private bool syncLimits;
    private bool syncControllers;
    private IReadOnlyList<ControllerEntry>? shownControllers;
    private bool exiting;
    private string? calibrationKey;
    private readonly Forms.NotifyIcon tray;
    private readonly Forms.ContextMenuStrip trayMenu;
    private readonly TrayIcon? trayIcon;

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
        trayMenu = new Forms.ContextMenuStrip();
        trayMenu.Items.Add("Abrir mrController", null, (_, _) => RestoreWindow());
        trayMenu.Items.Add("Sair", null, (_, _) => Exit());
        trayIcon = TrayIcon.ExtractAssociatedIcon(Environment.ProcessPath!);
        tray = new Forms.NotifyIcon { Text = "mrController", Icon = trayIcon, ContextMenuStrip = trayMenu };
        tray.DoubleClick += (_, _) => RestoreWindow();
        TrayCheckBox.IsChecked = settings.KeepInTray;
        tray.Visible = settings.KeepInTray;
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
        if (syncLimits)
            return;
        settings = settings.ChangeLimits(calibrationKey, new TriggerLimits(LeftTriggerView.Limit, RightTriggerView.Limit));
        bridge.Update(settings);
        save.Stop();
        save.Start();
    }

    private void ControllerChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (syncControllers || ControllerPicker.SelectedItem is not ControllerEntry entry)
            return;
        settings = settings with { SelectedController = entry.Id.Length == 0 ? null : entry.Id };
        bridge.Update(settings, toggle: true);
        SaveSettings();
        lastReading = null;
    }

    private void RefreshControllers()
    {
        var entries = bridge.Controllers;
        if (ReferenceEquals(entries, shownControllers))
            return;
        shownControllers = entries;
        var options = new List<ControllerEntry> { new("", "Automático") };
        foreach (var group in entries.GroupBy(entry => entry.Name))
        {
            int number = 0;
            foreach (var entry in group)
                options.Add(group.Count() == 1 ? entry : entry with { Name = $"{entry.Name} · {++number}" });
        }
        string selected = settings.SelectedController ?? "";
        if (!options.Any(entry => StringComparer.OrdinalIgnoreCase.Equals(entry.Id, selected)))
            options.Add(new ControllerEntry(selected, "Controle selecionado indisponível"));
        syncControllers = true;
        try
        {
            ControllerPicker.ItemsSource = options;
            ControllerPicker.SelectedItem = options.First(entry => StringComparer.OrdinalIgnoreCase.Equals(entry.Id, selected));
        }
        finally { syncControllers = false; }
    }

    private void Refresh()
    {
        RefreshControllers();
        var state = bridge.Current;
        if (state == lastReading)
            return;
        lastReading = state;
        if (calibrationKey != state.CalibrationKey)
        {
            calibrationKey = state.CalibrationKey;
            var limits = settings.For(calibrationKey);
            syncLimits = true;
            LeftTriggerView.Limit = limits.Left;
            RightTriggerView.Limit = limits.Right;
            syncLimits = false;
        }
        ControllerName.Text = state.Controller ?? "Correção de gatilhos";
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
            StatusDetail.Text = "O Windows precisa reconectar a porta USB do controle. Autorize se solicitado.";
        }
        else if (!state.Connected)
        {
            StatusTitle.Text = "Aguardando um controle";
            StatusDetail.Text = settings.SelectedController is null ? "Conecte um controle por USB ou Bluetooth."
                : "Reconecte o controle selecionado ou escolha outro na lista.";
        }
        else
        {
            StatusTitle.Text = settings.Enabled ? "Ativando correção…" : "Correção desativada";
            StatusDetail.Text = "Controle físico conectado";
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
        if (!e.Cancel && settings.KeepInTray && !exiting && !stopped && tray.Icon is not null)
        {
            e.Cancel = true;
            SaveSettings();
            refresh.Stop();
            Hide();
            return;
        }
        if (!e.Cancel)
            Stop();
    }

    private void TrayChanged(object sender, RoutedEventArgs e)
    {
        settings = settings with { KeepInTray = TrayCheckBox.IsChecked == true };
        tray.Visible = settings.KeepInTray;
        SaveSettings();
    }

    internal void RestoreWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Refresh();
        refresh.Start();
    }

    internal void Exit()
    {
        exiting = true;
        Close();
    }

    internal void Stop()
    {
        if (stopped)
            return;
        stopped = true;
        refresh.Stop();
        tray.Visible = false;
        tray.Dispose();
        trayMenu.Dispose();
        trayIcon?.Dispose();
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
