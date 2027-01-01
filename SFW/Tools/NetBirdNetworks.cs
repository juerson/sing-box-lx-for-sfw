using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SagerNet;
using SFW.Settings;

namespace SFW.Tools;

internal sealed partial class ToolsPage
{
    private sealed class NetBirdNetworksPage : ToolSubView
    {
        private readonly ToolsPage _page;
        private readonly NetBirdSession _session;
        private readonly SettingsGroup _group = new();
        private readonly Dictionary<string, NetworkRow> _rows = [];
        public override UIElement View { get; }

        public NetBirdNetworksPage(ToolsPage page, NetBirdSession session) : base(L.Get("Networks"))
        {
            _page = page;
            _session = session;
            var root = ToolUI.PageStack();
            root.Children.Add(_group);
            View = ToolUI.PageScroll(root);
            session.Updated += Refresh;
            Refresh();
        }

        private void Refresh()
        {
            var networks = _session.Endpoint.Networks;
            if (networks.Length == 0)
            {
                _page.PopIfCurrent(this);
                return;
            }
            var keys = networks.Select(n => n.ID).ToHashSet();
            foreach (var key in _rows.Keys.Where(k => !keys.Contains(k)).ToArray())
            {
                _group.Items.Remove(_rows[key].Card);
                _rows.Remove(key);
            }
            foreach (var network in networks)
            {
                if (!_rows.TryGetValue(network.ID, out var row))
                {
                    row = new NetworkRow(_page, _session, network.ID);
                    _rows.Add(network.ID, row);
                    _group.Items.Add(row.Card);
                }
                row.Update(network);
            }
        }

        public override void Dispose() => _session.Updated -= Refresh;

        private sealed class NetworkRow
        {
            private readonly ToggleSwitch _toggle;
            private readonly Microsoft.UI.Xaml.Shapes.Ellipse _dot = ToolUI.StatusDot(StatusTone.Neutral);
            private readonly TextBlock _routes = new() { Style = AppTheme.Style("DetailStyle"), TextWrapping = TextWrapping.Wrap };
            private bool _enabled;
            private bool _pending;
            public SettingsCard Card { get; }

            public NetworkRow(ToolsPage page, NetBirdSession session, string id)
            {
                _toggle = ToolUI.CreateToggle(id);
                var labels = new StackPanel
                {
                    Spacing = 2,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { new TextBlock { Text = id, TextTrimming = TextTrimming.CharacterEllipsis }, _routes },
                };
                Grid.SetColumn(labels, 1);
                Grid.SetColumn(_toggle, 2);
                Card = new SettingsCard
                {
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new Grid
                    {
                        ColumnSpacing = 12,
                        ColumnDefinitions =
                        {
                            new ColumnDefinition { Width = GridLength.Auto },
                            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                            new ColumnDefinition { Width = GridLength.Auto },
                        },
                        Children = { _dot, labels, _toggle },
                    },
                };
                _toggle.Toggled += async (_, _) =>
                {
                    var enabled = _toggle.IsOn;
                    if (enabled == _enabled || page._client is not { } client) return;
                    _pending = true;
                    _toggle.IsEnabled = false;
                    try { await Task.Run(() => client.SetNetBirdNetworks(session.Tag, [id], enabled)); }
                    catch (Exception error)
                    {
                        _pending = false;
                        _toggle.IsOn = _enabled;
                        _toggle.IsEnabled = true;
                        if (!session.IsClosed) page.ShowError(error.Message);
                    }
                };
            }

            public void Update(NetBirdNetwork network)
            {
                _dot.Style = AppTheme.Style(network.Routes.Any(r => r.ActivePeer.Length > 0) ? "GoodDotStyle" : "NeutralDotStyle");
                _routes.Text = string.Join(", ", network.Routes.SelectMany(r => r.Prefix.Length == 0 ? r.Domains : [r.Prefix]));
                _enabled = network.Enabled;
                if (_pending && _toggle.IsOn != _enabled) return;
                _pending = false;
                _toggle.IsOn = _enabled;
                _toggle.IsEnabled = true;
            }
        }
    }

    private sealed class NetBirdExitNodePage : ToolSubView
    {
        private readonly ToolsPage _page;
        private readonly NetBirdSession _session;
        private readonly TextBox _search = new() { PlaceholderText = L.Get("Search"), Margin = new Thickness(0, 0, 0, 12) };
        private readonly SettingsGroup _options = new();
        private readonly SettingsGroup _networks = new();
        private readonly SettingsGroup _devices = new();
        private readonly TextBlock _networksHeading = ToolUI.SectionHeading(L.Get("Networks"));
        private readonly TextBlock _devicesHeading = ToolUI.SectionHeading(L.Get("Devices"));
        private bool _applying;
        public override UIElement View { get; }

        public NetBirdExitNodePage(ToolsPage page, NetBirdSession session) : base(L.Get("ExitNode"))
        {
            _page = page;
            _session = session;
            var root = ToolUI.PageStack();
            root.Children.Add(_search);
            root.Children.Add(_options);
            root.Children.Add(_networksHeading);
            root.Children.Add(_networks);
            root.Children.Add(_devicesHeading);
            root.Children.Add(_devices);
            View = ToolUI.PageScroll(root);
            _search.TextChanged += (_, _) => Refresh();
            session.Updated += Refresh;
            Refresh();
        }

        private void Refresh()
        {
            var endpoint = _session.Endpoint;
            if (!endpoint.HasLocalPeer)
            {
                _page.PopIfCurrent(this);
                return;
            }
            var query = _search.Text.Trim();
            var exit = endpoint.ExitNode;
            var selected = exit.Selection;
            var peers = endpoint.Peers.Where(p => p.ExitNodeOption).ToArray();
            _options.Items.Clear();
            _networks.Items.Clear();
            _devices.Items.Clear();

            SettingsCard Option(string name, NetBirdExitNodeSelection selection, string? description = null, string? dotStyle = null)
            {
                bool Matches(NetBirdActiveExitNode node) => selection.Mode switch
                {
                    Libbox.NetBirdExitNodeNetwork => node.NetworkID == selection.NetworkID,
                    Libbox.NetBirdExitNodePeer => node.PublicKey == selection.PublicKey,
                    _ => false,
                };
                var families = new List<string>();
                if (exit.HasIPv4 && Matches(exit.IPv4)) families.Add("IPv4");
                if (exit.HasIPv6 && Matches(exit.IPv6)) families.Add("IPv6");
                var active = families.Count > 0 ? $"{L.Get("Active")} ({string.Join(", ", families)})" : null;
                return ExitNodeCard(name, selected == selection, () => Select(selection), description, dotStyle, active, exit.Error);
            }

            _options.Items.Add(Option(L.Get("Default"), new(Libbox.NetBirdExitNodeDefault, "", ""), exit.DefaultExitNode));
            _options.Items.Add(Option(L.Get("Disabled"), new(Libbox.NetBirdExitNodeDisabled, "", "")));
            if ((selected.Mode == Libbox.NetBirdExitNodeNetwork && !endpoint.ExitNodes.Any(n => n.ID == selected.NetworkID)) ||
                (selected.Mode == Libbox.NetBirdExitNodePeer && !peers.Any(p => p.PublicKey == selected.PublicKey)))
                _options.Items.Add(Option(_session.SelectedExitName, selected));

            foreach (var network in endpoint.ExitNodes)
            {
                if (!network.ID.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                _networks.Items.Add(Option(network.ID, new(Libbox.NetBirdExitNodeNetwork, network.ID, "")));
            }
            foreach (var peer in peers)
            {
                var name = NetBirdPeerName(peer);
                if (!name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !peer.FQDN.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !peer.NetBirdIPs.Any(ip => ip.Contains(query, StringComparison.OrdinalIgnoreCase))) continue;
                _devices.Items.Add(Option(name, new(Libbox.NetBirdExitNodePeer, "", peer.PublicKey),
                    peer.NetBirdIPs.FirstOrDefault(), NetBirdDotStyle(peer)));
            }
            _networks.Visibility = _networksHeading.Visibility = _networks.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _devices.Visibility = _devicesHeading.Visibility = _devices.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void Select(NetBirdExitNodeSelection selection)
        {
            if (_applying || _page._client is not { } client) return;
            _applying = true;
            try
            {
                await Task.Run(() => client.SetNetBirdExitNode(_session.Tag, selection));
                _page.PopIfCurrent(this);
            }
            catch (Exception error) { if (!_session.IsClosed) _page.ShowError(error.Message); }
            finally { _applying = false; }
        }

        public override void Dispose() => _session.Updated -= Refresh;
    }
}
