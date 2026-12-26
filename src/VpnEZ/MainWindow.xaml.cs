using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using VpnEZ.Localization;
using VpnEZ.Models;
using VpnEZ.Services;
using VpnEZ.Services.SplitTunnel;

namespace VpnEZ;

public partial class MainWindow : Window
{
    private const string GitHubUrl = "https://github.com/An0ther1337/Vpn-Ez-Desktop";

    private readonly VpnGateApiClient _apiClient = new();
    private readonly ServerRepository _repository = new();
    private readonly SstpProbeService _probe = new();
    private readonly SstpConnectionService _connection = new();
    private readonly NetworkResetService _resetNetwork = new();
    private readonly SplitTunnelController _splitTunnel = new();
    private readonly ObservableCollection<ServerLocation> _locations = [];

    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _connectCts;
    private bool _disconnectRequested;
    private bool _resetInProgress;
    private readonly System.Windows.Threading.DispatcherTimer _connectionTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime? _connectedAt;

    public MainWindow()
    {
        InitializeComponent();
        LocationsList.ItemsSource = _locations;
        _connectionTimer.Tick += ConnectionTimer_Tick;

        Loaded += (_, _) => _ = Task.Run(() => RasApi.CleanupStaleEntries("VpnEZ_"));
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_refreshCts is not null)
            return;

        _refreshCts = new CancellationTokenSource();
        var ct = _refreshCts.Token;

        RefreshButton.IsEnabled = false;
        RefreshButton.Content = Loc.T("Main.Refreshing");

        try
        {
            var logProgress = new Progress<string>(AppendLog);

            var (csv, source) = await _apiClient.FetchCsvAsync(logProgress, ct);
            var total = _repository.LoadFromCsv(csv);
            AppendLog(Loc.F("Main.ServersReceived", total));

            await _probe.CheckAllAsync(_repository.Servers, logProgress, ct);

            var locations = _repository.GroupByLocation();
            foreach (var location in locations)
                location.ReachableCount = location.Servers.Count(s => s.IsReachable);

            _locations.Clear();
            foreach (var location in locations)
                _locations.Add(location);

            var reachable = _repository.Servers.Count(s => s.IsReachable);
            AppendLog(Loc.F("Main.LocationsSummary", locations.Count, reachable));
        }
        catch (OperationCanceledException)
        {
            AppendLog(Loc.T("Main.RefreshCanceled"));
        }
        catch (Exception ex)
        {
            AppendLog(Loc.F("Main.ErrorPrefix", ex.Message));
        }
        finally
        {
            _refreshCts.Dispose();
            _refreshCts = null;
            RefreshButton.IsEnabled = true;
            RefreshButton.Content = Loc.T("Main.Refresh");
        }
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        var help = new HelpWindow { Owner = this };
        help.ShowDialog();
    }

    private void ExclusionsButton_Click(object sender, RoutedEventArgs e)
    {
        var window = new ExclusionsWindow(_splitTunnel, AppendLog) { Owner = this };
        window.ShowDialog();
    }

    private void GitHubButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = GitHubUrl,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppendLog(Loc.F("Main.OpenGitHubFailed", ex.Message));
        }
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (LocationsList.SelectedItem is not ServerLocation location)
        {
            StatusValue.Text = Loc.T("Main.SelectLocationFirst");
            AppendLog(Loc.T("Main.LocationNotSelected"));
            return;
        }

        var cts = new CancellationTokenSource();
        _connectCts = cts;
        var ct = cts.Token;
        _disconnectRequested = false;

        ConnectButton.IsEnabled = false;
        DisconnectButton.IsEnabled = true;
        ConnectButton.Content = Loc.T("Main.Connecting");
        StatusValue.Text = Loc.T("Main.ConnectingStatus");
        SetProgressIndeterminate();

        try
        {
            var logProgress = new Progress<string>(AppendLog);
            if (!await _connection.ConnectAsync(location, logProgress, ct))
            {

                if (!_resetInProgress)
                    StatusValue.Text = _disconnectRequested ? Loc.T("Main.NotConnected") : Loc.T("Main.ConnectionCanceled");
                return;
            }

            SetProgressComplete();
            StatusValue.Text = Loc.T("Main.Connected");
            ServerValue.Text = location.Country;
            _connectedAt = DateTime.Now;
            DurationValue.Text = "00:00:00";
            _connectionTimer.Start();

            _ = _splitTunnel.EnsureAgentRunningAsync(AppendLog);
        }
        catch (OperationCanceledException)
        {
            if (!_resetInProgress)
                StatusValue.Text = _disconnectRequested ? Loc.T("Main.NotConnected") : Loc.T("Main.ConnectionCanceled");
        }
        catch (Exception ex)
        {
            if (_disconnectRequested)
            {
                if (!_resetInProgress)
                    StatusValue.Text = Loc.T("Main.NotConnected");
            }
            else
            {
                StatusValue.Text = Loc.T("Main.ConnectionError");
                AppendLog(Loc.F("Main.ConnectionErrorDetails", GetExceptionText(ex)));
            }
        }
        finally
        {

            if (!(_connection.IsConnected && !_disconnectRequested))
            {
                _connectedAt = null;
                _connectionTimer.Stop();
                DurationValue.Text = "—";
            }
            if (!_connection.IsConnected)
                ServerValue.Text = "—";
            ConnectButton.Content = Loc.T("Main.Connect");
            SetConnectionButtonsEnabled(true);
            if (!_resetInProgress)
            {
                if (_connection.IsConnected)
                    SetProgressComplete();
                else
                    SetProgressIdle();
            }
            if (ReferenceEquals(_connectCts, cts))
                _connectCts = null;
            cts.Dispose();
        }
    }

    private async void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {

        _disconnectRequested = true;
        CancelConnect();
        await DisconnectAsync();
    }

    private async void ResetNetworkButton_Click(object sender, RoutedEventArgs e)
    {

        _disconnectRequested = true;
        _resetInProgress = true;
        CancelConnect();
        ResetNetworkButton.IsEnabled = false;
        StatusValue.Text = Loc.T("Main.ResettingNetwork");
        try
        {
            var logProgress = new Progress<string>(AppendLog);

            if (_connection.HasActiveConnectionOrAttempt)
            {
                StatusValue.Text = Loc.T("Main.DisconnectingCurrent");
                await DisconnectAsync();
            }

            StatusValue.Text = Loc.T("Main.ResettingNetwork");
            SetProgressIdle();
            var completed = await _resetNetwork.ResetAsync(logProgress);
            StatusValue.Text = completed
                ? Loc.T("Main.NetworkResetDone")
                : Loc.T("Main.NetworkResetCanceled");
        }
        catch (Exception ex)
        {
            StatusValue.Text = Loc.T("Main.NetworkResetError");
            AppendLog(Loc.F("Main.NetworkResetErrorDetails", GetExceptionText(ex)));
        }
        finally
        {
            SetProgressIdle();
            ResetNetworkButton.IsEnabled = true;
            _resetInProgress = false;
        }
    }

    private void CancelConnect()
    {
        try
        {
            _connectCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {

        }
    }

    private async Task DisconnectAsync()
    {
        _connectionTimer.Stop();
        DurationValue.Text = "—";
        StatusValue.Text = Loc.T("Main.Disconnecting");
        SetProgressIdle();
        SetConnectionButtonsEnabled(false);
        try
        {
            var logProgress = new Progress<string>(AppendLog);

            await _connection.DisconnectAsync(logProgress);
        }
        catch (Exception ex)
        {
            AppendLog(Loc.F("Main.DisconnectError", GetExceptionText(ex)));
        }
        finally
        {
            StatusValue.Text = Loc.T("Main.NotConnected");
            ServerValue.Text = "—";
            _connectedAt = null;
            SetConnectionButtonsEnabled(true);
        }
    }

    private static string GetExceptionText(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is RasDialException ras)
                return ras.GetReason();
        }

        var text = ex.Message;
        var inner = ex.InnerException;
        while (inner is not null)
        {
            text += $". {inner.Message}";
            inner = inner.InnerException;
        }
        return text;
    }

    private void SetConnectionButtonsEnabled(bool interactive)
    {
        if (!interactive)
        {
            ConnectButton.IsEnabled = false;
            DisconnectButton.IsEnabled = false;
            return;
        }

        ConnectButton.IsEnabled = !_connection.IsConnected;
        DisconnectButton.IsEnabled = _connection.HasActiveConnectionOrAttempt;
    }

    private void ConnectionTimer_Tick(object? sender, EventArgs e)
    {
        if (_connection.IsConnected && _connection.ConnectedServer is { } server)
        {
            DurationValue.Text = _connectedAt is null
                ? "—"
                : (DateTime.Now - _connectedAt.Value).ToString(@"hh\:mm\:ss");
            StatusValue.Text = Loc.T("Main.Connected");
        }
        else if (_connectedAt is not null)
        {

            _connectionTimer.Stop();
            _connectedAt = null;
            DurationValue.Text = "—";
            StatusValue.Text = Loc.T("Main.ConnectionLost");
            ServerValue.Text = "—";
            SetProgressIdle();
            SetConnectionButtonsEnabled(true);
        }
    }

    private void SetProgressIndeterminate()
    {
        ConnectionProgress.Visibility = Visibility.Visible;
        ConnectionProgress.IsIndeterminate = true;
        ConnectionProgress.Value = 0;
    }

    private void SetProgressComplete()
    {
        ConnectionProgress.Visibility = Visibility.Visible;
        ConnectionProgress.IsIndeterminate = false;
        ConnectionProgress.Value = ConnectionProgress.Maximum;
    }

    private void SetProgressIdle()
    {
        ConnectionProgress.IsIndeterminate = false;
        ConnectionProgress.Value = 0;
        ConnectionProgress.Visibility = Visibility.Collapsed;
    }

    private void LocationsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LocationsList.SelectedItem is ServerLocation location)
        {
            SetCountryImage(location.CountryCode);
        }
        else
        {
            SetCountryImage(null);
        }
    }

    private void SetCountryImage(string? countryCode)
    {

        SelectedCountryImage.Source = Converters.FlagImageConverter.GetFlag(countryCode);
    }

    private void AppendLog(string message)
    {
        LogTextBox.AppendText($"{DateTime.Now:HH:mm:ss}  {message}{Environment.NewLine}");
        LogTextBox.ScrollToEnd();
    }

    public void LogException(Exception ex)
    {
        var text = GetExceptionText(ex);
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AppendLog(Loc.F("Main.UnexpectedError", text)));
            return;
        }
        AppendLog(Loc.F("Main.UnexpectedError", text));
    }
}
