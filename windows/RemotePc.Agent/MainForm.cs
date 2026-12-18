using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using QRCoder;
using RemotePc.Agent.Models;
using RemotePc.Agent.Services;

namespace RemotePc.Agent;

public sealed class MainForm : Form
{
    private readonly SystemStatusProvider _statusProvider = new();
    private readonly WindowsActionService _actionService = new();
    private readonly AuditLog _auditLog = new();
    private readonly ProtectedDeviceStore _deviceStore = new();
    private readonly ServerCertificateStore _certificateStore = new();
    private readonly PairingManager _pairingManager;
    private readonly CommandExecutionCache _commandExecutionCache = new(new ProtectedCommandResultStore());
    private readonly Label _computerNameValue = new();
    private readonly Label _windowsVersionValue = new();
    private readonly Label _batteryValue = new();
    private readonly Label _updatedValue = new();
    private readonly System.Windows.Forms.Timer _refreshTimer = new();
    private readonly System.Windows.Forms.Timer _pairingTimer = new();
    private readonly ComboBox _networkAddressPicker = new();
    private readonly Label _connectionStatus = new();
    private readonly Label _pairingStatus = new();
    private readonly PictureBox _pairingQr = new();
    private readonly FlowLayoutPanel _pairedDevices = new();
    private readonly Button _startControlButton = new();
    private readonly Button _startPairingButton = new();
    private readonly Button _copyPairingJsonButton = new();
    private readonly Button _renewCertificateButton = new();
    private string? _activePairingJson;
    private readonly Label _certificateInfo = new();
    private readonly CheckBox _startupCheckBox = new();
    private readonly TextBox _activityHistory = new();
    private readonly StartupSettings _startupSettings = new();
    private readonly AgentCapabilitySettings _capabilitySettings = new();
    private readonly RelaySettings _relaySettings = new();
    private readonly CheckBox _relayEnabledCheckBox = new();
    private readonly TextBox _relayUrlTextBox = new();
    private readonly Button _relayApplyButton = new();
    private readonly Label _relayStatusLabel = new();
    private readonly NotifyIcon _trayIcon = new();
    private readonly bool _startMinimized;
    private ControlApiServer? _controlServer;
    private RelayTunnelClient? _relayTunnelClient;
    private MdnsAdvertisement? _mdnsAdvertisement;
    private X509Certificate2? _serverCertificate;
    private PairingPayload? _activePairing;

    public MainForm(bool startMinimized = false)
    {
        _startMinimized = startMinimized;
        _pairingManager = new PairingManager(_deviceStore);
        _pairingManager.ApprovalRequested += OnPairingApprovalRequested;
        Text = "Remote PC Control - Windows Agent";
        MinimumSize = new Size(620, 480);
        Size = new Size(760, 820);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10);

        BuildLayout();
        ConfigureTrayIcon();
        PopulateNetworkAddresses();
        RefreshPairedDevices();
        RefreshActivityHistory();

        _refreshTimer.Interval = 15_000;
        _refreshTimer.Tick += (_, _) =>
        {
            RefreshStatus();
            RefreshActivityHistory();
        };
        _refreshTimer.Start();
        _pairingTimer.Interval = 1_000;
        _pairingTimer.Tick += (_, _) => UpdatePairingExpiry();
        Shown += async (_, _) =>
        {
            RefreshStatus();
            if (_relaySettings.GetConfig().AutoStartControl)
            {
                await EnableLocalControlAsync(skipConsentPrompt: true);
            }
            if (_startMinimized)
            {
                BeginInvoke((Action)HideToTray);
            }
        };
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized)
            {
                HideToTray();
            }
        };
        FormClosing += (_, _) => StopServices();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(24),
            AutoSize = false
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var heading = new Label
        {
            Text = "Windows Agent",
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 8)
        };
        root.Controls.Add(heading, 0, 0);

        var scopeNotice = new Label
        {
            Text = "Local-only foundation. Pairing and network access are not active.",
            AutoSize = true,
            ForeColor = Color.DarkSlateBlue,
            Margin = new Padding(0, 0, 0, 20)
        };
        root.Controls.Add(scopeNotice, 0, 1);

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            AutoSize = true
        };
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.Controls.Add(BuildStatusPanel(), 0, 0);
        var featurePanels = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true
        };
        featurePanels.Controls.Add(BuildActionsPanel());
        featurePanels.Controls.Add(BuildConnectionPanel());
        featurePanels.Controls.Add(BuildRelayPanel());
        featurePanels.Controls.Add(BuildCapabilitiesPanel());
        featurePanels.Controls.Add(BuildPairedDevicesPanel());
        featurePanels.Controls.Add(BuildActivityPanel());
        content.Controls.Add(featurePanels, 0, 1);
        root.Controls.Add(content, 0, 2);

        var refreshButton = new Button
        {
            Text = "Refresh status",
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            Padding = new Padding(12, 6, 12, 6)
        };
        refreshButton.Click += (_, _) => RefreshStatus();
        root.Controls.Add(refreshButton, 0, 3);

        Controls.Add(root);
    }

    private Control BuildConnectionPanel()
    {
        var group = new GroupBox
        {
            Text = "Secure local connection",
            AutoSize = true,
            Dock = DockStyle.Top,
            Padding = new Padding(12),
            Margin = new Padding(0, 0, 0, 12)
        };
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 7
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _networkAddressPicker.DropDownStyle = ComboBoxStyle.DropDownList;
        _networkAddressPicker.Width = 220;
        _connectionStatus.Text = "Remote access is disabled.";
        _connectionStatus.AutoSize = true;
        _startupCheckBox.Text = "Start at sign-in (minimize to tray)";
        _startupCheckBox.AutoSize = true;
        _startupCheckBox.Enabled = _startupSettings.CanConfigure;
        if (!_startupSettings.CanConfigure)
        {
            _startupCheckBox.Text = "Start at sign-in (available in published build)";
        }
        else
        {
            try
            {
                _startupCheckBox.Checked = _startupSettings.IsEnabled();
            }
            catch (Exception exception) when (exception is SecurityException or IOException or UnauthorizedAccessException)
            {
                _startupCheckBox.Enabled = false;
                _connectionStatus.Text = $"Startup setting unavailable: {exception.Message}";
            }
        }
        _startupCheckBox.CheckedChanged += StartupCheckBoxChanged;
        _startControlButton.Text = "Enable local control";
        _startControlButton.AutoSize = true;
        _startControlButton.Click += async (_, _) => await ToggleLocalControlAsync();
        _startPairingButton.Text = "Create pairing QR";
        _startPairingButton.AutoSize = true;
        _startPairingButton.Enabled = false;
        _startPairingButton.Click += (_, _) => CreatePairingQr();
        _copyPairingJsonButton.Text = "Copy Pairing JSON";
        _copyPairingJsonButton.AutoSize = true;
        _copyPairingJsonButton.Enabled = false;
        _copyPairingJsonButton.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_activePairingJson))
            {
                Clipboard.SetText(_activePairingJson);
                _pairingStatus.Text = "Pairing JSON copied to clipboard! Paste it into TaskBoo's 'Paste QR' box.";
            }
        };
        _renewCertificateButton.Text = "Renew TLS certificate";
        _renewCertificateButton.AutoSize = true;
        _renewCertificateButton.Enabled = false;
        _renewCertificateButton.Click += async (_, _) => await RenewCertificateAsync();
        _certificateInfo.AutoSize = true;
        _certificateInfo.ForeColor = Color.DimGray;
        _pairingStatus.Text = "Pair a phone only when you can approve it here.";
        _pairingStatus.AutoSize = true;
        _pairingQr.Size = new Size(240, 240);
        _pairingQr.SizeMode = PictureBoxSizeMode.Zoom;
        _pairingQr.Visible = false;

        var pairingButtons = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0)
        };
        pairingButtons.Controls.Add(_startPairingButton);
        pairingButtons.Controls.Add(_copyPairingJsonButton);
        pairingButtons.Controls.Add(_renewCertificateButton);

        layout.Controls.Add(_networkAddressPicker, 0, 0);
        layout.Controls.Add(_startControlButton, 1, 0);
        layout.Controls.Add(_startupCheckBox, 0, 1);
        layout.SetColumnSpan(_startupCheckBox, 2);
        layout.Controls.Add(_connectionStatus, 0, 2);
        layout.SetColumnSpan(_connectionStatus, 2);
        layout.Controls.Add(pairingButtons, 0, 3);
        layout.SetColumnSpan(pairingButtons, 2);
        layout.Controls.Add(_pairingStatus, 0, 4);
        layout.SetColumnSpan(_pairingStatus, 2);
        layout.Controls.Add(_pairingQr, 0, 5);
        layout.SetColumnSpan(_pairingQr, 2);
        layout.Controls.Add(_certificateInfo, 0, 6);
        layout.SetColumnSpan(_certificateInfo, 2);
        group.Controls.Add(layout);
        return group;
    }

    private Control BuildActivityPanel()
    {
        var group = new GroupBox
        {
            Text = "Recent activity",
            AutoSize = true,
            Dock = DockStyle.Top,
            Padding = new Padding(12),
            Margin = new Padding(0, 0, 0, 12)
        };
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        var refreshButton = new Button { Text = "Refresh activity", AutoSize = true };
        refreshButton.Click += (_, _) => RefreshActivityHistory();
        _activityHistory.Multiline = true;
        _activityHistory.ReadOnly = true;
        _activityHistory.ScrollBars = ScrollBars.Vertical;
        _activityHistory.WordWrap = false;
        _activityHistory.Width = 680;
        _activityHistory.Height = 180;
        layout.Controls.Add(refreshButton, 0, 0);
        layout.Controls.Add(_activityHistory, 0, 1);
        group.Controls.Add(layout);
        return group;
    }

    private void RefreshActivityHistory()
    {
        try
        {
            var entries = _auditLog.ReadRecent(50).Reverse();
            _activityHistory.Text = string.Join(
                Environment.NewLine,
                entries.Select(entry =>
                    $"{entry.Timestamp.ToLocalTime():g}  {entry.Operation}  {entry.Outcome}"));
            if (string.IsNullOrEmpty(_activityHistory.Text))
            {
                _activityHistory.Text = "No activity recorded yet.";
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _activityHistory.Text = $"Unable to read the activity log: {exception.Message}";
        }
    }

    private void ConfigureTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Exit", null, (_, _) => Close());
        _trayIcon.Text = "Remote PC Control";
        _trayIcon.Icon = SystemIcons.Application;
        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        _trayIcon.Visible = false;
    }

    private void HideToTray()
    {
        Hide();
        _trayIcon.Visible = true;
    }

    private void RestoreFromTray()
    {
        _trayIcon.Visible = false;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void UpdateStartupSetting()
    {
        if (!_startupCheckBox.Enabled)
        {
            return;
        }

        try
        {
            _startupSettings.SetEnabled(_startupCheckBox.Checked);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or UnauthorizedAccessException or SecurityException or IOException)
        {
            _startupCheckBox.CheckedChanged -= StartupCheckBoxChanged;
            _startupCheckBox.Checked = !_startupCheckBox.Checked;
            _startupCheckBox.CheckedChanged += StartupCheckBoxChanged;
            MessageBox.Show(this, exception.Message, "Unable to update startup setting",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void StartupCheckBoxChanged(object? sender, EventArgs e) => UpdateStartupSetting();

    private Control BuildPairedDevicesPanel()
    {
        var group = new GroupBox
        {
            Text = "Authorized phones",
            AutoSize = true,
            Dock = DockStyle.Top,
            Padding = new Padding(12),
            Margin = new Padding(0, 0, 0, 12)
        };
        _pairedDevices.AutoSize = true;
        _pairedDevices.Dock = DockStyle.Fill;
        _pairedDevices.FlowDirection = FlowDirection.TopDown;
        _pairedDevices.WrapContents = false;
        group.Controls.Add(_pairedDevices);
        return group;
    }

    private void PopulateNetworkAddresses()
    {
        var addresses = EnumeratePrivateAddresses();
        _networkAddressPicker.Items.Clear();
        foreach (var address in addresses)
        {
            _networkAddressPicker.Items.Add(new NetworkAddressChoice(address));
        }

        if (_networkAddressPicker.Items.Count > 0)
        {
            _networkAddressPicker.SelectedIndex = 0;
        }
        else
        {
            _connectionStatus.Text = "No private IPv4 network address is available.";
            _startControlButton.Enabled = false;
        }
    }

    private static IReadOnlyList<IPAddress> EnumeratePrivateAddresses()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up)
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .Select(unicast => unicast.Address)
            .Where(IsPrivateIpv4)
            .Distinct()
            .OrderBy(address => address.ToString(), StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsPrivateIpv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
               bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
               bytes[0] == 192 && bytes[1] == 168;
    }

    private async Task ToggleLocalControlAsync()
    {
        if (_controlServer is not null)
        {
            _relaySettings.SetAutoStartControl(false);
            StopLocalControl();
            return;
        }

        await EnableLocalControlAsync(skipConsentPrompt: false);
    }

    private async Task EnableLocalControlAsync(bool skipConsentPrompt)
    {
        if (_controlServer is not null)
        {
            return;
        }

        if (_networkAddressPicker.SelectedItem is not NetworkAddressChoice selected)
        {
            if (!skipConsentPrompt)
            {
                MessageBox.Show(this, "Select a private Wi-Fi network address first.",
                    "Local control unavailable", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return;
        }

        if (!skipConsentPrompt)
        {
            var consent = MessageBox.Show(
                this,
                $"Enable authenticated local control on {selected.Address}:{ControlApiServer.Port}?\n\n" +
                "The agent listens only on this private IPv4 address. It will not open a firewall port. " +
                "Your network may block incoming connections until you explicitly allow this app on a trusted private network.",
                "Enable local control",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (consent != DialogResult.Yes)
            {
                return;
            }
        }

        try
        {
            _serverCertificate = _certificateStore.LoadOrCreate(EnumeratePrivateAddresses());
            if (!_serverCertificate.MatchesHostname(selected.Address.ToString()))
            {
                throw new InvalidOperationException(
                    "The saved TLS certificate does not match this network address. " +
                    "Re-pairing is required after the laptop's network identity changes.");
            }

            _controlServer = new ControlApiServer(
                _pairingManager,
                _statusProvider,
                _actionService,
                _auditLog,
                _commandExecutionCache,
                _capabilitySettings);
            await _controlServer.StartAsync(selected.Address, _serverCertificate);
            _startControlButton.Text = "Pause local control";
            _networkAddressPicker.Enabled = false;
            _startPairingButton.Enabled = true;
            _renewCertificateButton.Enabled = true;
            _connectionStatus.Text = $"Listening securely on {selected.Address}:{ControlApiServer.Port}.";
            UpdateCertificateInfo();
            await StartMdnsAdvertisementAsync(selected);
            StartRelayTunnelIfEnabled(selected.Address);
            _relaySettings.SetAutoStartControl(true);
        }
        catch (Exception exception) when (
            exception is IOException or SocketException or CryptographicException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (_controlServer is not null)
            {
                await _controlServer.DisposeAsync();
                _controlServer = null;
            }

            _serverCertificate?.Dispose();
            _serverCertificate = null;
            MessageBox.Show(this, exception.Message, "Unable to enable local control",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void StopLocalControl()
    {
        StopRelayTunnel();
        _pairingManager.StopPairing();
        _activePairing = null;
        _pairingTimer.Stop();
        _pairingQr.Visible = false;
        ReplaceQrImage(null);
        StopMdnsAdvertisementAsync().GetAwaiter().GetResult();
        _trayIcon.Visible = false;
        _startPairingButton.Enabled = false;
        _copyPairingJsonButton.Enabled = false;
        _activePairingJson = null;
        _renewCertificateButton.Enabled = false;
        _certificateInfo.Text = string.Empty;

        if (_controlServer is not null)
        {
            _controlServer.StopAsync().GetAwaiter().GetResult();
            _controlServer = null;
        }

        _serverCertificate?.Dispose();
        _serverCertificate = null;
        _startControlButton.Text = "Enable local control";
        _networkAddressPicker.Enabled = true;
        _connectionStatus.Text = "Remote access is paused.";
    }

    private void UpdateCertificateInfo()
    {
        if (_serverCertificate is null)
        {
            _certificateInfo.Text = string.Empty;
            return;
        }

        var fingerprint = ServerCertificateStore.GetSha256Fingerprint(_serverCertificate);
        _certificateInfo.Text =
            $"TLS SHA-256 {fingerprint[..16]}…  ·  expires {_serverCertificate.NotAfter.ToLocalTime():d}";
    }

    private async Task StartMdnsAdvertisementAsync(NetworkAddressChoice selected)
    {
        await StopMdnsAdvertisementAsync();
        if (_serverCertificate is null)
        {
            return;
        }

        var advertisement = new MdnsAdvertisement(
            selected.Address,
            Environment.MachineName,
            ControlApiServer.Port,
            ServerCertificateStore.GetSha256Fingerprint(_serverCertificate));
        try
        {
            await advertisement.StartAsync();
            _mdnsAdvertisement = advertisement;
        }
        catch (Exception)
        {
            await advertisement.DisposeAsync();
            _connectionStatus.Text += " Local discovery (mDNS) is unavailable.";
        }
    }

    private async Task StopMdnsAdvertisementAsync()
    {
        var advertisement = Interlocked.Exchange(ref _mdnsAdvertisement, null);
        if (advertisement is not null)
        {
            await advertisement.DisposeAsync();
        }
    }

    private async Task RenewCertificateAsync()
    {
        if (_controlServer is null || _serverCertificate is null ||
            _networkAddressPicker.SelectedItem is not NetworkAddressChoice selected)
        {
            return;
        }

        var existingServer = _controlServer;

        var confirmation = MessageBox.Show(
            this,
            "Renew the local TLS certificate?\n\n" +
            "Every phone pins the current certificate. All authorized phones will be revoked " +
            "and must be removed from the Android app and paired again with a new QR code.",
            "Renew TLS certificate",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (confirmation != DialogResult.Yes)
        {
            return;
        }

        _renewCertificateButton.Enabled = false;
        _startPairingButton.Enabled = false;
        try
        {
            _pairingManager.StopPairing();
            _activePairing = null;
            _activePairingJson = null;
            _copyPairingJsonButton.Enabled = false;
            _pairingTimer.Stop();
            _pairingQr.Visible = false;
            ReplaceQrImage(null);

            await StopMdnsAdvertisementAsync();
            await existingServer.StopAsync();
            _controlServer = null;
            _serverCertificate.Dispose();
            _serverCertificate = null;

            var rotated = _certificateStore.Rotate(EnumeratePrivateAddresses());
            if (!rotated.MatchesHostname(selected.Address.ToString()))
            {
                rotated.Dispose();
                throw new InvalidOperationException(
                    "The renewed certificate does not match the selected network address.");
            }

            _serverCertificate = rotated;
            var revokedCount = _pairingManager.RevokeAll();
            _controlServer = new ControlApiServer(
                _pairingManager,
                _statusProvider,
                _actionService,
                _auditLog,
                _commandExecutionCache,
                _capabilitySettings);
            await _controlServer.StartAsync(selected.Address, _serverCertificate);

            _renewCertificateButton.Enabled = true;
            _startPairingButton.Enabled = true;
            _connectionStatus.Text = $"Listening securely on {selected.Address}:{ControlApiServer.Port}.";
            UpdateCertificateInfo();
            await StartMdnsAdvertisementAsync(selected);
            StartRelayTunnelIfEnabled(selected.Address);
            _relaySettings.SetAutoStartControl(true);
            RefreshPairedDevices();
            RefreshActivityHistory();

            try
            {
                _auditLog.Record("certificate:rotate", $"completed; {revokedCount} phone(s) revoked");
                RefreshActivityHistory();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, exception.Message, "Unable to write the activity log",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            MessageBox.Show(
                this,
                "The TLS certificate was renewed. Create a new pairing QR and pair each phone again.",
                "Certificate renewed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception exception) when (
            exception is IOException or SocketException or CryptographicException or UnauthorizedAccessException or InvalidOperationException)
        {
            await StopMdnsAdvertisementAsync();
            _serverCertificate?.Dispose();
            _serverCertificate = null;
            _controlServer = null;
            _startControlButton.Text = "Enable local control";
            _networkAddressPicker.Enabled = true;
            _startPairingButton.Enabled = false;
            _renewCertificateButton.Enabled = false;
            _certificateInfo.Text = string.Empty;
            _connectionStatus.Text = "Remote access is paused after certificate renewal failed.";
            MessageBox.Show(this, exception.Message, "Unable to renew the certificate",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void CreatePairingQr()
    {
        if (_controlServer is null || _serverCertificate is null ||
            _networkAddressPicker.SelectedItem is not NetworkAddressChoice selected)
        {
            return;
        }

        try
        {
            _pairingManager.StopPairing();
            var (token, expiresAt) = _pairingManager.BeginPairing(DateTimeOffset.UtcNow);
            var relayConfig = _relaySettings.GetConfig();
            _activePairing = new PairingPayload(
                1,
                Environment.MachineName,
                selected.Address.ToString(),
                ControlApiServer.Port,
                ServerCertificateStore.GetSha256Fingerprint(_serverCertificate),
                token,
                expiresAt.ToUnixTimeSeconds(),
                ComputerId: relayConfig.Enabled && !string.IsNullOrWhiteSpace(relayConfig.RelayUrl) ? relayConfig.ComputerId : null,
                RelayUrl: relayConfig.Enabled && !string.IsNullOrWhiteSpace(relayConfig.RelayUrl) ? relayConfig.RelayUrl : null);
            var qrJson = JsonSerializer.Serialize(
                _activePairing,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            _activePairingJson = qrJson;
            _copyPairingJsonButton.Enabled = true;
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(qrJson, QRCodeGenerator.ECCLevel.Q);
            using var code = new QRCode(data);
            ReplaceQrImage(code.GetGraphic(8));
            _pairingQr.Visible = true;
            _pairingStatus.Text = $"Temporary code expires at {expiresAt.ToLocalTime():t}. Approve the phone on this laptop.";
            _pairingTimer.Start();

            if (relayConfig.Enabled && !string.IsNullOrWhiteSpace(relayConfig.RelayUrl))
            {
                var quickCode = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
                _ = PublishQuickCodeAsync(relayConfig.RelayUrl, quickCode, qrJson, expiresAt);
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or CryptographicException or IOException or UnauthorizedAccessException)
        {
            _pairingManager.StopPairing();
            _activePairing = null;
            _activePairingJson = null;
            _copyPairingJsonButton.Enabled = false;
            MessageBox.Show(this, exception.Message, "Unable to create pairing code",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task PublishQuickCodeAsync(string relayUrl, string quickCode, string qrJson, DateTimeOffset expiresAt)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var url = $"{relayUrl.TrimEnd('/')}/pair/quick/{quickCode}";
            using var content = new StringContent(qrJson, System.Text.Encoding.UTF8, "application/json");
            using var resp = await http.PostAsync(url, content);
            if (resp.IsSuccessStatusCode && IsHandleCreated && !IsDisposed)
            {
                BeginInvoke(() =>
                {
                    _pairingStatus.Text = $"Quick Code: {quickCode}  (expires {expiresAt.ToLocalTime():t}) — Enter this in TaskBoo!";
                });
            }
        }
        catch
        {
        }
    }

    private void UpdatePairingExpiry()
    {
        if (_activePairing is null)
        {
            _pairingTimer.Stop();
            return;
        }

        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(_activePairing.ExpiresAtUnixSeconds);
        if (DateTimeOffset.UtcNow < expiresAt)
        {
            return;
        }

        _pairingManager.StopPairing();
        _activePairing = null;
        _pairingTimer.Stop();
        _pairingQr.Visible = false;
        ReplaceQrImage(null);
        _pairingStatus.Text = "Pairing code expired. Create a new code to try again.";
    }

    private void OnPairingApprovalRequested(PendingPairing request)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            _pairingManager.Resolve(request.ApprovalId, approve: false, DateTimeOffset.UtcNow);
            return;
        }

        BeginInvoke((Action)(() =>
        {
            var approval = MessageBox.Show(
                this,
                $"Allow this phone to control this computer?\n\nName: {request.DeviceName}\nDevice ID: {request.DeviceId}\n\n" +
                "Approve only if you initiated this pairing on your phone.",
                "Approve phone pairing",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);

            var accepted = approval == DialogResult.Yes;
            try
            {
                if (!_pairingManager.Resolve(request.ApprovalId, accepted, DateTimeOffset.UtcNow))
                {
                    _pairingStatus.Text = "Pairing request expired before it could be approved.";
                    return;
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or CryptographicException)
            {
                _pairingManager.Resolve(request.ApprovalId, approve: false, DateTimeOffset.UtcNow);
                _pairingStatus.Text = "Pairing could not be saved.";
                MessageBox.Show(this, exception.Message, "Pairing storage failed",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _pairingStatus.Text = accepted
                ? $"Authorized {request.DeviceName}. The phone can now connect."
                : $"Rejected pairing for {request.DeviceName}.";
            RefreshPairedDevices();
            try
            {
                _auditLog.Record($"pair:{request.DeviceId}", accepted ? "approved" : "rejected");
                RefreshActivityHistory();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, exception.Message, "Unable to write the activity log",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }));
    }

    private void RefreshPairedDevices()
    {
        _pairedDevices.SuspendLayout();
        _pairedDevices.Controls.Clear();
        var devices = _pairingManager.GetDevices();
        if (devices.Count == 0)
        {
            _pairedDevices.Controls.Add(new Label
            {
                Text = "No authorized phones.",
                AutoSize = true,
                Margin = new Padding(3, 5, 3, 5)
            });
        }

        foreach (var device in devices)
        {
            var row = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                Width = 660,
                Margin = new Padding(3, 4, 3, 4)
            };
            row.Controls.Add(new Label
            {
                Text = $"{device.Name}  ·  paired {device.PairedAt.ToLocalTime():g}",
                AutoSize = true,
                Width = 500,
                Margin = new Padding(3, 7, 8, 3)
            });
            var revokeButton = new Button { Text = "Revoke", AutoSize = true };
            revokeButton.Click += (_, _) => RevokeDevice(device);
            row.Controls.Add(revokeButton);
            var rePairButton = new Button { Text = "Re-pair", AutoSize = true };
            rePairButton.Click += (_, _) => RePairDevice(device);
            row.Controls.Add(rePairButton);
            _pairedDevices.Controls.Add(row);
        }

        _pairedDevices.ResumeLayout();
    }

    private void RevokeDevice(PairedDevice device)
    {
        if (MessageBox.Show(this, $"Revoke access for {device.Name}?", "Revoke phone",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            _pairingManager.Revoke(device.DeviceId);
            _auditLog.Record($"revoke:{device.DeviceId}", "completed");
            RefreshActivityHistory();
            RefreshPairedDevices();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            MessageBox.Show(this, exception.Message, "Unable to revoke phone",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void RePairDevice(PairedDevice device)
    {
        if (_controlServer is null || _serverCertificate is null)
        {
            MessageBox.Show(this, "Enable local control before rotating a phone credential.",
                "Local control is paused", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (MessageBox.Show(
                this,
                $"Rotate the credential for {device.Name}?\n\n" +
                "This revokes the current key and creates a new pairing QR. " +
                "Remove this computer from the Android app first, then scan the new code.",
                "Rotate phone credential",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            _pairingManager.Revoke(device.DeviceId);
            _auditLog.Record($"rotate:{device.DeviceId}", "revoked-for-repair");
            RefreshPairedDevices();
            RefreshActivityHistory();
            CreatePairingQr();
            _pairingStatus.Text =
                $"New credential QR ready. Remove {device.Name} on Android, then scan this code.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            MessageBox.Show(this, exception.Message, "Unable to rotate the phone credential",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ReplaceQrImage(Image? image)
    {
        var previous = _pairingQr.Image;
        _pairingQr.Image = image;
        previous?.Dispose();
    }

    private void StopServices()
    {
        StopRelayTunnel();
        _refreshTimer.Stop();
        _pairingTimer.Stop();
        _pairingManager.StopPairing();
        StopMdnsAdvertisementAsync().GetAwaiter().GetResult();
        if (_controlServer is not null)
        {
            _controlServer.StopAsync().GetAwaiter().GetResult();
            _controlServer = null;
        }

        _serverCertificate?.Dispose();
        _serverCertificate = null;
        ReplaceQrImage(null);
        _refreshTimer.Dispose();
        _pairingTimer.Dispose();
    }

    private sealed record NetworkAddressChoice(IPAddress Address)
    {
        public override string ToString() => Address.ToString();
    }

    private Control BuildStatusPanel()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 4,
            Padding = new Padding(0, 0, 0, 18)
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        AddStatusRow(panel, 0, "Computer", _computerNameValue);
        AddStatusRow(panel, 1, "Windows", _windowsVersionValue);
        AddStatusRow(panel, 2, "Battery", _batteryValue);
        AddStatusRow(panel, 3, "Updated", _updatedValue);
        return panel;
    }

    private Control BuildRelayPanel()
    {
        var config = _relaySettings.GetConfig();
        var group = new GroupBox
        {
            Text = "Anywhere Relay (Optional - Cross-Network Access)",
            AutoSize = true,
            Dock = DockStyle.Top,
            Padding = new Padding(12),
            Margin = new Padding(0, 0, 0, 12)
        };
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 4
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _relayEnabledCheckBox.Text = "Enable remote relay (control from outside Wi-Fi / mobile data)";
        _relayEnabledCheckBox.AutoSize = true;
        _relayEnabledCheckBox.Checked = config.Enabled;

        _relayUrlTextBox.PlaceholderText = "https://your-relay-server.example.com";
        _relayUrlTextBox.Text = config.RelayUrl;
        _relayUrlTextBox.Width = 340;

        _relayApplyButton.Text = "Save & Reconnect";
        _relayApplyButton.AutoSize = true;
        _relayApplyButton.Click += (_, _) => ApplyRelaySettings();

        _relayStatusLabel.Text = $"Computer ID: {config.ComputerId} — {(config.Enabled ? "Waiting for local control..." : "Relay disabled.")}";
        _relayStatusLabel.AutoSize = true;
        _relayStatusLabel.ForeColor = Color.DimGray;

        layout.Controls.Add(_relayEnabledCheckBox, 0, 0);
        layout.SetColumnSpan(_relayEnabledCheckBox, 2);
        layout.Controls.Add(_relayUrlTextBox, 0, 1);
        layout.Controls.Add(_relayApplyButton, 1, 1);
        layout.Controls.Add(_relayStatusLabel, 0, 2);
        layout.SetColumnSpan(_relayStatusLabel, 2);
        group.Controls.Add(layout);
        return group;
    }

    private void ApplyRelaySettings()
    {
        var enabled = _relayEnabledCheckBox.Checked;
        var url = _relayUrlTextBox.Text.Trim();
        if (enabled && (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
            parsed.Scheme is not ("http" or "https")))
        {
            MessageBox.Show(this, "Enter a valid http:// or https:// Relay Server URL.", "Invalid Relay URL",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var config = _relaySettings.Update(enabled, url);
        StopRelayTunnel();
        if (_controlServer is not null && _networkAddressPicker.SelectedItem is NetworkAddressChoice selected)
        {
            StartRelayTunnelIfEnabled(selected.Address);
        }
        else
        {
            _relayStatusLabel.Text = $"Computer ID: {config.ComputerId} — {(config.Enabled ? "Saved. Enable local control to connect." : "Relay disabled.")}";
        }
    }

    private void StartRelayTunnelIfEnabled(IPAddress localAddress)
    {
        var config = _relaySettings.GetConfig();
        if (!config.Enabled || string.IsNullOrWhiteSpace(config.RelayUrl) || _serverCertificate is null)
        {
            _relayStatusLabel.Text = $"Computer ID: {config.ComputerId} — Relay disabled.";
            return;
        }

        var localUri = new Uri($"https://{localAddress}:{ControlApiServer.Port}");
        _relayTunnelClient = new RelayTunnelClient(
            config.RelayUrl,
            config.ComputerId,
            config.RelaySecret,
            localUri,
            _serverCertificate);
        _relayTunnelClient.StatusChanged += status =>
        {
            if (IsHandleCreated && !IsDisposed)
            {
                BeginInvoke(() => _relayStatusLabel.Text = $"Computer ID: {config.ComputerId} — {status}");
            }
        };
        _relayTunnelClient.Start();
    }

    private void StopRelayTunnel()
    {
        var client = Interlocked.Exchange(ref _relayTunnelClient, null);
        if (client is not null)
        {
            client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private Control BuildCapabilitiesPanel()
    {
        var group = new GroupBox
        {
            Text = "Remote Capabilities (Explicit Host Toggles)",
            AutoSize = true,
            Dock = DockStyle.Top,
            Padding = new Padding(12),
            Margin = new Padding(0, 0, 0, 12)
        };
        var layout = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        };

        var snapshot = _capabilitySettings.GetSnapshot();
        AddCapabilityCheckBox(layout, "Mouse, trackpad & keyboard input", RemoteCapability.Input, snapshot.Input);
        AddCapabilityCheckBox(layout, "Media, volume & brightness controls", RemoteCapability.Media, snapshot.Media);
        AddCapabilityCheckBox(layout, "File browser, open, upload & delete", RemoteCapability.Files, snapshot.Files);
        AddCapabilityCheckBox(layout, "Live screen mirroring", RemoteCapability.Screen, snapshot.Screen);
        AddCapabilityCheckBox(layout, "App launcher & Task Manager (processes)", RemoteCapability.AppsAndProcesses, snapshot.AppsAndProcesses);
        AddCapabilityCheckBox(layout, "Remote PowerShell terminal", RemoteCapability.Terminal, snapshot.Terminal);

        var note = new Label
        {
            Text = "Paired phones can only use capabilities checked here.",
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(0, 6, 0, 0)
        };
        layout.Controls.Add(note);
        group.Controls.Add(layout);
        return group;
    }

    private void AddCapabilityCheckBox(FlowLayoutPanel panel, string label, RemoteCapability capability, bool initialChecked)
    {
        var checkBox = new CheckBox
        {
            Text = label,
            Checked = initialChecked,
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 2)
        };
        checkBox.CheckedChanged += (_, _) =>
        {
            _capabilitySettings.SetEnabled(capability, checkBox.Checked);
            _auditLog.Record($"capability:{capability}", checkBox.Checked ? "enabled" : "disabled");
            RefreshActivityHistory();
        };
        panel.Controls.Add(checkBox);
    }

    private Control BuildActionsPanel()
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            Padding = new Padding(0, 4, 0, 12)
        };

        AddActionButton(panel, "Lock this PC", LocalPowerAction.Lock);
        AddActionButton(panel, "Sleep this PC", LocalPowerAction.Sleep);
        AddActionButton(panel, "Shut down", LocalPowerAction.ShutDown);
        AddActionButton(panel, "Restart", LocalPowerAction.Restart);
        return panel;
    }

    private static void AddStatusRow(TableLayoutPanel panel, int row, string labelText, Label value)
    {
        var label = new Label
        {
            Text = labelText,
            AutoSize = true,
            Margin = new Padding(0, 5, 12, 5)
        };
        value.AutoSize = true;
        value.Margin = new Padding(0, 5, 0, 5);
        panel.Controls.Add(label, 0, row);
        panel.Controls.Add(value, 1, row);
    }

    private void AddActionButton(FlowLayoutPanel panel, string text, LocalPowerAction action)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(125, 48),
            Margin = new Padding(0, 0, 10, 10)
        };
        button.Click += (_, _) => RunLocalAction(action);
        panel.Controls.Add(button);
    }

    private void RefreshStatus()
    {
        try
        {
            var status = _statusProvider.GetCurrentStatus();
            _computerNameValue.Text = status.ComputerName;
            _windowsVersionValue.Text = status.WindowsVersion;
            _batteryValue.Text = SystemStatusFormatter.FormatBattery(status.BatteryPercent);
            _updatedValue.Text = status.CapturedAt.ToString("g");
        }
        catch (InvalidOperationException exception)
        {
            MessageBox.Show(this, exception.Message, "Unable to refresh status",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void RunLocalAction(LocalPowerAction action)
    {
        if (RequiresConfirmation(action))
        {
            var confirmation = MessageBox.Show(
                this,
                $"Are you sure you want to {GetActionDescription(action)} this computer?",
                "Confirm power action",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (confirmation != DialogResult.Yes)
            {
                RecordAudit(action, "cancelled");
                return;
            }
        }

        var result = _actionService.Execute(action);
        var auditMessage = TryRecordAudit(action, result.Accepted ? "accepted" : "failed");
        var icon = result.Accepted ? MessageBoxIcon.Information : MessageBoxIcon.Error;
        MessageBox.Show(this, JoinMessages(result.Message, auditMessage),
            GetActionDescription(action), MessageBoxButtons.OK, icon);
    }

    private static bool RequiresConfirmation(LocalPowerAction action) =>
        action is LocalPowerAction.Sleep or LocalPowerAction.ShutDown or LocalPowerAction.Restart;

    private static string GetActionDescription(LocalPowerAction action) => action switch
    {
        LocalPowerAction.Lock => "lock",
        LocalPowerAction.Sleep => "put to sleep",
        LocalPowerAction.ShutDown => "shut down",
        LocalPowerAction.Restart => "restart",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
    };

    private void RecordAudit(LocalPowerAction action, string outcome)
    {
        var message = TryRecordAudit(action, outcome);
        if (message is not null)
        {
            MessageBox.Show(this, message, "Audit log unavailable",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private string? TryRecordAudit(LocalPowerAction action, string outcome)
    {
        try
        {
            _auditLog.Record(action.ToString(), outcome);
            RefreshActivityHistory();
            return null;
        }
        catch (IOException exception)
        {
            return $"The action result could not be written to the activity log: {exception.Message}";
        }
        catch (UnauthorizedAccessException exception)
        {
            return $"The activity log is not accessible: {exception.Message}";
        }
    }

    private static string JoinMessages(string result, string? auditMessage) =>
        auditMessage is null ? result : $"{result}{Environment.NewLine}{Environment.NewLine}{auditMessage}";
}
