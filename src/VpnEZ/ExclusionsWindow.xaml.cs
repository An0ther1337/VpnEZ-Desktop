using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using VpnEZ.Localization;
using VpnEZ.Services.SplitTunnel;

namespace VpnEZ;

public partial class ExclusionsWindow : Window
{
    private readonly SplitTunnelController _controller;
    private readonly Action<string>? _log;
    private readonly ObservableCollection<string> _exclusions = [];
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public ExclusionsWindow(SplitTunnelController controller, Action<string>? log)
    {
        InitializeComponent();
        _controller = controller;
        _log = log;
        ExclusionsList.ItemsSource = _exclusions;

        var config = controller.LoadConfig();
        EnableCheckBox.IsChecked = config.Enabled;
        foreach (var path in config.Exclusions)
            _exclusions.Add(path);

        _statusTimer.Tick += (_, _) => UpdateStatus();
        Loaded += (_, _) =>
        {
            UpdateStatus();
            _statusTimer.Start();
        };
        Closed += (_, _) => _statusTimer.Stop();
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.T("Exclusions.FileDialogTitle"),
            Filter = Loc.T("Exclusions.FileDialogFilter"),
            Multiselect = true,
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) != true)
            return;

        foreach (var file in dialog.FileNames)
        {
            if (!_exclusions.Any(p => string.Equals(p, file, StringComparison.OrdinalIgnoreCase)))
                _exclusions.Add(file);
        }
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in ExclusionsList.SelectedItems.Cast<string>().ToList())
            _exclusions.Remove(item);
    }

    private void ExclusionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RemoveButton.IsEnabled = ExclusionsList.SelectedItems.Count > 0;
    }

    private async void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        var config = new SplitTunnelConfig
        {
            Enabled = EnableCheckBox.IsChecked == true,
            Exclusions = _exclusions.ToList(),
        };

        if (config.Enabled && config.Exclusions.Count == 0)
        {
            MessageBox.Show(
                this,
                Loc.T("Exclusions.NeedOne"),
                Loc.T("Exclusions.DialogTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            _controller.SaveConfig(config);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                Loc.F("Exclusions.SaveFailed", ex.Message),
                Loc.T("Exclusions.DialogTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _log?.Invoke(config.Enabled
            ? Loc.F("Exclusions.SavedCount", config.Exclusions.Count)
            : Loc.T("Exclusions.SavedDisabled"));

        ApplyButton.IsEnabled = false;
        try
        {
            if (config.Enabled)
                await _controller.EnsureAgentRunningAsync(_log);
        }
        finally
        {
            ApplyButton.IsEnabled = true;
        }

        UpdateStatus();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void UpdateStatus()
    {
        var saved = _controller.LoadConfig();
        if (!saved.Enabled || saved.Exclusions.Count == 0)
        {
            SetStatusText(Loc.T("Exclusions.Disabled"), "#FFD400");
            AdaptersText.Text = string.Empty;
            SetLogText(string.Empty);
            return;
        }

        var status = _controller.ReadStatus();
        var running = _controller.IsAgentRunning;

        if (status is null || (DateTime.Now - status.UpdatedAt).TotalSeconds > 3)
        {
            SetStatusText(
                running ? Loc.T("Exclusions.WaitingAgent") : Loc.T("Exclusions.AgentNotRunning"),
                running ? "#FFD400" : "#FFFFFF");
            AdaptersText.Text = string.Empty;
            SetLogText(string.Empty);
            return;
        }

        switch (status.Phase)
        {
            case "Engaged":
                SetStatusText(string.IsNullOrEmpty(status.Message) ? Loc.T("Exclusions.ActiveDefault") : status.Message, "#39FF14");
                break;
            case "Ready":
                SetStatusText(string.IsNullOrEmpty(status.Message) ? Loc.T("Exclusions.DriverReady") : status.Message, "#FFD400");
                break;
            case "Error":
                SetStatusText(Loc.F("Exclusions.ErrorPrefix", status.Message), "#FF3B3B");
                break;
            case "Starting":
                SetStatusText(Loc.T("Exclusions.Starting"), "#FFD400");
                break;
            case "Stopped":
                SetStatusText(Loc.T("Exclusions.Stopped"), "#FFD400");
                break;
            default:
                SetStatusText(string.IsNullOrEmpty(status.Message) ? status.Phase : status.Message, "#FFD400");
                break;
        }

        AdaptersText.Text = Loc.F("Exclusions.ExcludedCount", status.Configured);

        SetLogText(string.Join(Environment.NewLine, status.Log));
    }

    private void SetStatusText(string text, string color)
    {
        if (StatusText.Text == text)
            return;
        StatusText.Text = text;
        StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    }

    private void SetLogText(string text)
    {
        if (AgentLogTextBox.Text == text)
            return;
        AgentLogTextBox.Text = text;
        AgentLogTextBox.ScrollToEnd();
    }
}
