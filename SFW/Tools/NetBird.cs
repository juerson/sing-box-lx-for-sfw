using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SagerNet;
using SFW.Settings;

namespace SFW.Tools;

internal sealed partial class ToolsPage
{
    private static string NetBirdPeerName(NetBirdPeer peer) =>
        peer.HostName.Length > 0 ? peer.HostName : peer.NetBirdIPs.FirstOrDefault() ?? peer.PublicKey;

    private static string NetBirdDotStyle(NetBirdPeer peer) => peer.Connection switch
    {
        "connected" => "GoodDotStyle",
        "idle" => "IdleDotStyle",
        "connecting" => "CautionDotStyle",
        _ => "NeutralDotStyle",
    };

    private sealed class NetBirdSession : ToolSession, INetBirdStatusHandler
    {
        public string Tag { get; }
        public NetBirdEndpointStatus Endpoint { get; private set; }
        public event Action? Updated;
        private readonly Action<string> _failed;

        public NetBirdSession(CommandClient client, string tag, Action<string> failed)
        {
            Tag = tag;
            _failed = failed;
            _ = StartAsync(() => client.SubscribeNetBirdStatus(tag, this)!, s => s.Close());
        }

        public void OnStatusUpdate(NetBirdEndpointStatus status)
        {
            var peers = status.Peers.OrderBy(p => p.Connection switch
            {
                "connected" => 0,
                "connecting" or "idle" => 1,
                _ => 2,
            }).ThenBy(NetBirdPeerName).ToArray();
            Post(() =>
            {
                Endpoint = status with { Peers = peers };
                Updated?.Invoke();
            });
        }

        public override void OnError(string message) => Post(() => _failed(message));

        public string PeerName(string publicKey)
        {
            foreach (var peer in Endpoint.Peers)
                if (peer.PublicKey == publicKey) return NetBirdPeerName(peer);
            return publicKey;
        }

        public string SelectedExitName => Endpoint.ExitNode.Selection.Mode switch
        {
            Libbox.NetBirdExitNodeNetwork => Endpoint.ExitNode.Selection.NetworkID,
            Libbox.NetBirdExitNodePeer => PeerName(Endpoint.ExitNode.Selection.PublicKey),
            _ => Endpoint.ExitNode.DefaultExitNode,
        };

        public string ExitNodeText()
        {
            var exit = Endpoint.ExitNode;
            var names = new List<string>();
            if (exit.HasIPv4) names.Add(PeerName(exit.IPv4.PublicKey));
            if (exit.HasIPv6) names.Add(PeerName(exit.IPv6.PublicKey));
            if (names.Count > 0) return string.Join(", ", names.Distinct());
            if (exit.Selection.Mode == Libbox.NetBirdExitNodeDisabled) return L.Get("Disabled");
            if (exit.Error.Length > 0) return L.Get("Unavailable");
            if (exit.Selection.Mode == Libbox.NetBirdExitNodeDefault && exit.DefaultExitNode.Length == 0) return L.Get("Default");
            return Endpoint.Status.State == "connected" ? L.Get("NotConnected") : SelectedExitName;
        }
    }

    private sealed class NetBirdEndpointPage : ToolSubView
    {
        private readonly ToolsPage _page;
        private readonly NetBirdSession _session;
        private readonly SettingsCard _state = ToolUI.KeyValueCard(L.Get("State"), "", glyph: AppIcons.Pulse);
        private readonly SettingsCard _reauth = ToolUI.ActionCard(L.Get("Reauthenticate"), AppIcons.Key);
        private readonly SettingsCard _self;
        private readonly SettingsCard _exit;
        private readonly SettingsCard _networks;
        private readonly SettingsCard _lastError = new() { Header = L.Get("LastError"), Visibility = Visibility.Collapsed };
        private readonly VpnAuthSection _auth;
        private readonly SettingsGroup _devices = new();
        private readonly TextBlock _devicesHeading = ToolUI.SectionHeading(L.Get("Devices"));
        private readonly Dictionary<string, PeerListRow> _rows = [];
        public override UIElement View { get; }

        public NetBirdEndpointPage(ToolsPage page, VPNEndpointStatus status) : base(page.VpnTitle(status))
        {
            _page = page;
            _session = new NetBirdSession(page._client!, status.EndpointTag, message =>
            {
                _page.PopIfCurrent(this);
                _page.ShowError(message);
            });
            _reauth.Click += async (_, _) =>
            {
                if (_page._client is not { } client) return;
                _reauth.IsBusy = true;
                _reauth.IsEnabled = false;
                try { await Task.Run(() => client.NetBirdLogin(_session.Tag)); }
                catch (Exception error) { if (!_session.IsClosed) _page.ShowError(error.Message); }
                finally
                {
                    _reauth.IsBusy = false;
                    _reauth.IsEnabled = true;
                }
            };
            _self = ToolUI.NavigationCard(L.Get("ThisDevice"), AppIcons.Desktop, onClick: () =>
                _page.Push(new NetBirdPeerPage(_page, _session, _session.Endpoint.LocalPeer.PublicKey, true)));
            _exit = ToolUI.NavigationCard(L.Get("ExitNode"), AppIcons.GlobeArrowForward, onClick: () =>
                _page.Push(new NetBirdExitNodePage(_page, _session)));
            _networks = ToolUI.NavigationCard(L.Get("Networks"), AppIcons.Router, onClick: () =>
                _page.Push(new NetBirdNetworksPage(_page, _session)));
            _auth = new VpnAuthSection(page);
            var root = ToolUI.PageStack();
            root.Children.Add(ToolUI.SectionHeading(L.Get("Status"), first: true));
            root.Children.Add(new SettingsGroup { Items = { _state, _lastError, _reauth, _self, _exit, _networks } });
            root.Children.Add(_auth.View);
            root.Children.Add(_devicesHeading);
            root.Children.Add(_devices);
            View = ToolUI.PageScroll(root);
            _reauth.Visibility = _self.Visibility = _exit.Visibility = _networks.Visibility =
                _devicesHeading.Visibility = _devices.Visibility = Visibility.Collapsed;
            UpdateStatus(status);
            _page.VpnUpdated += UpdateTitle;
            _session.Updated += Refresh;
        }

        private void UpdateTitle()
        {
            foreach (var status in _page._vpnEndpoints)
            {
                if (status.EndpointTag != _session.Tag || status.EndpointType != "netbird") continue;
                Title = _page.VpnTitle(status);
                return;
            }
            _page.PopIfCurrent(this);
        }

        private void UpdateStatus(VPNEndpointStatus status)
        {
            _state.Content = StatePill(TunnelStateTone(status.State), status.StateText);
            if (_lastError.Description != status.LastError)
            {
                _lastError.Description = status.LastError;
                _lastError.Visibility = status.LastError.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                _lastError.Content = status.LastError.Length > 0 ? ToolUI.CopyButton(status.LastError, L.Get("Copy")) : null;
            }
            _auth.Update(status);
        }

        private void Refresh()
        {
            var endpoint = _session.Endpoint;
            UpdateStatus(endpoint.Status);
            _reauth.Visibility = !endpoint.Registered && endpoint.Status.State == "error"
                ? Visibility.Visible : Visibility.Collapsed;
            _self.Visibility = endpoint.HasLocalPeer ? Visibility.Visible : Visibility.Collapsed;
            if (endpoint.HasLocalPeer) _self.Content = ToolUI.ValueText(NetBirdPeerName(endpoint.LocalPeer));
            var exit = endpoint.ExitNode;
            var hasExit = endpoint.HasLocalPeer && (endpoint.ExitNodes.Length > 0 || exit.DefaultExitNode.Length > 0 ||
                exit.Selection.Mode is Libbox.NetBirdExitNodeNetwork or Libbox.NetBirdExitNodePeer);
            _exit.Visibility = hasExit ? Visibility.Visible : Visibility.Collapsed;
            if (hasExit) _exit.Content = ToolUI.ValueText(_session.ExitNodeText());
            _networks.Visibility = endpoint.HasLocalPeer && endpoint.Networks.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (endpoint.Networks.Length > 0)
                _networks.Content = ToolUI.ValueText($"{endpoint.Networks.Count(n => n.Enabled)}/{endpoint.Networks.Length}");

            _devicesHeading.Visibility = _devices.Visibility = endpoint.Peers.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            var keys = endpoint.Peers.Select(p => p.PublicKey).ToHashSet();
            foreach (var key in _rows.Keys.Where(k => !keys.Contains(k)).ToArray())
            {
                _devices.Items.Remove(_rows[key].Card);
                _rows.Remove(key);
            }
            foreach (var (index, peer) in endpoint.Peers.Index())
            {
                var key = peer.PublicKey;
                if (!_rows.TryGetValue(key, out var row))
                {
                    row = new PeerListRow();
                    row.Card.Click += (_, _) => _page.Push(new NetBirdPeerPage(_page, _session, key, false));
                    _rows.Add(key, row);
                    _devices.Items.Insert(index, row.Card);
                }
                else if (!ReferenceEquals(_devices.Items[index], row.Card))
                {
                    _devices.Items.Remove(row.Card);
                    _devices.Items.Insert(index, row.Card);
                }
                var badges = new List<(string, StatusTone)>();
                if (peer.ExitNodeOption) badges.Add((L.Get("ExitNode"), StatusTone.Accent));
                if (peer.Expired) badges.Add((L.Get("Expired"), StatusTone.Bad));
                row.Update(NetBirdPeerName(peer), peer.NetBirdIPs.FirstOrDefault() ?? "", NetBirdDotStyle(peer), badges);
            }
        }

        public override void Dispose()
        {
            _page.VpnUpdated -= UpdateTitle;
            _auth.Dispose();
            _session.Updated -= Refresh;
            _session.Dispose();
        }
    }

    private sealed class NetBirdPeerPage : ToolSubView
    {
        private readonly ToolsPage _page;
        private readonly NetBirdSession _session;
        private readonly string _key;
        private readonly bool _self;
        private readonly SettingsGroup _addresses = new();
        private readonly SettingsGroup _details = new();
        private readonly StackPanel _detailsSection = new();
        private readonly PingSection _ping;
        private NetBirdPeer? _previous;
        public override UIElement View { get; }

        public NetBirdPeerPage(ToolsPage page, NetBirdSession session, string key, bool self) : base("")
        {
            _page = page;
            _session = session;
            _key = key;
            _self = self;
            var root = ToolUI.PageStack();
            if (self)
            {
                root.Children.Add(ToolUI.SectionHeading(L.Get("Network"), first: true));
                var logout = ToolUI.ActionCard(L.Get("LogOut"), AppIcons.SignOut, destructive: true);
                logout.Click += async (_, _) =>
                {
                    if (page._client is not { } client) return;
                    logout.IsEnabled = false;
                    logout.IsBusy = true;
                    try
                    {
                        await Task.Run(() => client.NetBirdLogout(session.Tag));
                        page.PopIfCurrent(this);
                    }
                    catch (Exception error) { if (!session.IsClosed) page.ShowError(error.Message); }
                    finally
                    {
                        logout.IsBusy = false;
                        logout.IsEnabled = true;
                    }
                };
                root.Children.Add(new SettingsGroup { Items = { logout } });
            }
            root.Children.Add(ToolUI.SectionHeading(L.Get("NetBirdAddresses"), first: !self));
            root.Children.Add(_addresses);
            _ping = new PingSection(page, (client, results, failed) =>
                new NetBirdPing(client, session.Tag, key, results.Update, failed));
            if (!self)
            {
                root.Children.Add(_ping.View);
                _detailsSection.Children.Add(ToolUI.SectionHeading(L.Get("Details")));
                _detailsSection.Children.Add(_details);
                root.Children.Add(_detailsSection);
            }
            View = ToolUI.PageScroll(root);
            session.Updated += Refresh;
            Refresh();
        }

        private void Refresh()
        {
            var endpoint = _session.Endpoint;
            var peer = _self && endpoint.HasLocalPeer
                ? endpoint.LocalPeer
                : endpoint.Peers.FirstOrDefault(p => p.PublicKey == _key);
            if (peer.PublicKey != _key)
            {
                _page.PopIfCurrent(this);
                return;
            }
            var name = NetBirdPeerName(peer);
            Breadcrumb = _self ? new(name) : new(name, peer.Connection switch
            {
                "connected" => L.Get("Connected"),
                "connecting" => L.Get("Connecting"),
                "idle" => L.Get("Idle"),
                _ => L.Get("NotConnected"),
            }, AppTheme.Style(NetBirdDotStyle(peer)));
            var previous = _previous;
            _previous = peer;
            if (previous is not { } old || old.FQDN != peer.FQDN || !old.NetBirdIPs.SequenceEqual(peer.NetBirdIPs))
            {
                _addresses.Items.Clear();
                if (peer.FQDN.Length > 0) _addresses.Items.Add(AddressCard(Libbox.FormatFQDN(peer.FQDN), "FQDN"));
                foreach (var ip in peer.NetBirdIPs) _addresses.Items.Add(AddressCard(ip, ip.Contains(':') ? "IPv6" : "IPv4"));
            }
            if (_self) return;
            _ping.Update(peer);
            if (previous?.Expired == peer.Expired && previous?.ExitNodeOption == peer.ExitNodeOption && previous?.ExitNode == peer.ExitNode) return;
            _details.Items.Clear();
            if (peer.Expired)
                _details.Items.Add(ToolUI.KeyValueCard(L.Get("KeyExpiry"), L.Get("Expired"), tone: StatusTone.Bad));
            if (peer.ExitNodeOption)
                _details.Items.Add(ToolUI.KeyValueCard(L.Get("ExitNode"), peer.ExitNode ? L.Get("Active") : L.Get("Available")));
            _detailsSection.Visibility = _details.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        public override void OnNavigatedFrom() => _ping.Stop();

        public override void Dispose()
        {
            _ping.Stop();
            _session.Updated -= Refresh;
        }
    }

    private sealed class NetBirdPing : ToolSession, INetBirdPingHandler
    {
        private readonly Action<NetBirdPingResult> _sample;
        private readonly Action<string> _failed;

        public NetBirdPing(CommandClient client, string tag, string key, Action<NetBirdPingResult> sample, Action<string> failed)
        {
            _sample = sample;
            _failed = failed;
            _ = StartAsync(() => client.StartNetBirdPing(tag, key, this)!, s => s.Close());
        }

        public void OnPingResult(NetBirdPingResult result) => Post(() => _sample(result));
        public override void OnError(string message) => Post(() => _failed(message));
    }
}
