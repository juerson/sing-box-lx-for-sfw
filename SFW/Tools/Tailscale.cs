using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using SagerNet;
using SFW.Profiles;
using SFW.Settings;
using SFW.Terminal;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;

namespace SFW.Tools;

internal sealed partial class ToolsPage
{
    private static StatusTone TailscaleStateTone(string state) => state switch
    {
        "Running" => StatusTone.Good,
        "NeedsLogin" or "NeedsMachineAuth" => StatusTone.Caution,
        "Starting" => StatusTone.Caution,
        _ => StatusTone.Neutral,
    };

    internal TailscaleEndpointStatus? FindTailscaleEndpoint(string tag)
    {
        foreach (var endpoint in _tailscaleEndpoints)
            if (endpoint.EndpointTag == tag) return endpoint;
        return null;
    }

    internal async Task<bool> ShowTailscaleDialogAsync(string tag, ContentDialog dialog, Func<TailscaleEndpointStatus, bool> isCurrent)
    {
        if (FindTailscaleEndpoint(tag) is not { } endpoint || !isCurrent(endpoint)) return false;
        var current = true;
        void Update()
        {
            if (FindTailscaleEndpoint(tag) is { } status && isCurrent(status)) return;
            current = false;
            DialogQueue.Close(dialog);
        }

        TailscaleUpdated += Update;
        try
        {
            await ShowSessionDialogAsync(dialog);
            return current;
        }
        finally { TailscaleUpdated -= Update; }
    }

    private sealed class TailscaleEndpointPage : ToolSubView
    {
        private readonly ToolsPage _page;
        private readonly string _tag;
        private readonly ScrollViewer _scroll;
        private readonly StackPanel _root;
        private readonly SettingsGroup _statusGroup = new();

        private readonly Ellipse _stateDot = ToolUI.StatusDot(StatusTone.Neutral);
        private readonly TextBlock _stateText = new()
        {
            Style = AppTheme.Style("NeutralTextStyle"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly TextBlock _selfName = ToolUI.ValueText();
        private readonly SettingsCard _selfCard;
        private readonly TextBlock _exitNodeName = ToolUI.ValueText();
        private readonly SettingsCard _exitNodeCard;
        private readonly ContentPresenter _taildropAccessory = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly SettingsCard _taildropCard;
        private readonly SettingsCard _authUrlCard;
        private readonly SettingsCard _authQrCard;
        private readonly SettingsCard _reauthCard;

        private readonly StackPanel _groupsHost = new() { Spacing = 0 };
        private readonly Dictionary<long, PeerGroupSection> _groups = [];
        private string _authUrl = "";
        private string _selfStableId = "";

        public override UIElement View => _scroll;

        public TailscaleEndpointPage(ToolsPage page, string tag)
            : base(page._tailscaleEndpoints.Length > 1 && tag.Length > 0 ? $"Tailscale: {tag}" : "Tailscale")
        {
            _page = page;
            _tag = tag;
            _root = ToolUI.PageStack();

            _root.Children.Add(ToolUI.SectionHeading(L.Get("Status"), first: true));
            var stateValue = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _stateDot, _stateText },
            };
            _statusGroup.Items.Add(ToolUI.KeyValueCard(L.Get("State"), "", customValue: stateValue, glyph: AppIcons.Pulse));

            _selfCard = ToolUI.NavigationCard(L.Get("ThisDevice"), AppIcons.Desktop, content: _selfName, onClick: () =>
            {
                if (_selfStableId.Length > 0)
                    _page.Push(new TailscalePeerPage(_page, _tag, _selfStableId, isSelf: true));
            });
            _selfCard.Visibility = Visibility.Collapsed;
            _statusGroup.Items.Add(_selfCard);

            _exitNodeCard = ToolUI.NavigationCard(L.Get("ExitNode"), AppIcons.GlobeArrowForward, content: _exitNodeName,
                onClick: () => _page.Push(new TailscaleExitNodePage(_page, _tag)));
            _exitNodeCard.Visibility = Visibility.Collapsed;
            _statusGroup.Items.Add(_exitNodeCard);

            _taildropCard = ToolUI.NavigationCard("Taildrop", AppIcons.ArrowSwap, content: _taildropAccessory,
                onClick: () => _page.OpenTaildropPage(_tag));
            _taildropCard.Visibility = Visibility.Collapsed;
            _statusGroup.Items.Add(_taildropCard);

            _authUrlCard = ToolUI.ActionCard(L.Get("OpenAuthURL"), AppIcons.Open, onClick: async () =>
            {
                if (_authUrl.Length == 0) return;
                try { await OpenUrlAsync(_authUrl); }
                catch (Exception error) { _page.ShowError(error.Message); }
            });
            _authUrlCard.Visibility = Visibility.Collapsed;
            _statusGroup.Items.Add(_authUrlCard);

            _authQrCard = ToolUI.ActionCard(L.Get("ShowAuthURLQRCode"), AppIcons.QrCode, onClick: async () =>
            {
                var url = _authUrl;
                if (url.Length == 0) return;
                try
                {
                    var dialog = await ProfileShare.CreateLinkDialogAsync(url, L.Get("AuthURL"), showAddress: true);
                    await _page.ShowTailscaleDialogAsync(_tag, dialog, status => status.BackendState != "Stopped" && status.AuthURL == url);
                }
                catch (Exception error) { _page.ShowError(error.Message); }
            });
            _authQrCard.Visibility = Visibility.Collapsed;
            _statusGroup.Items.Add(_authQrCard);

            SettingsCard? reauthCard = null;
            reauthCard = ToolUI.ActionCard(L.Get("Reauthenticate"), AppIcons.Key, onClick: async () =>
            {
                if (_page._client is not { } client) return;
                reauthCard!.IsEnabled = false;
                reauthCard.IsBusy = true;
                try { await Task.Run(() => client.TailscaleReauthenticate(_tag)); }
                catch (Exception error) { if (client == _page._client) _page.ShowError(error.Message); }
                finally
                {
                    reauthCard.IsBusy = false;
                    reauthCard.IsEnabled = true;
                }
            });
            _reauthCard = reauthCard;
            _reauthCard.Visibility = Visibility.Collapsed;
            _statusGroup.Items.Add(_reauthCard);

            _root.Children.Add(_statusGroup);
            _root.Children.Add(_groupsHost);
            _scroll = ToolUI.PageScroll(_root);

            _page.TailscaleUpdated += Refresh;
            _page.TaildropSendsUpdated += Refresh;
            Refresh();
        }

        private void Refresh()
        {
            if (_page.FindTailscaleEndpoint(_tag) is not { } endpoint)
            {
                _page.PopIfCurrent(this);
                return;
            }
            Title = _page._tailscaleEndpoints.Length > 1 && _tag.Length > 0 ? $"Tailscale: {_tag}" : "Tailscale";
            var running = endpoint.BackendState == "Running";
            _stateDot.Style = AppTheme.Style($"{TailscaleStateTone(endpoint.BackendState)}DotStyle");
            _stateText.Text = endpoint.StateText;

            if (running && endpoint.HasLocalPeer)
            {
                _selfStableId = endpoint.LocalPeer.StableID;
                _selfName.Text = SshTarget.PeerName(endpoint.LocalPeer);
                _selfCard.Visibility = Visibility.Visible;
            }
            else
            {
                _selfStableId = "";
                _selfCard.Visibility = Visibility.Collapsed;
            }

            var hasExitCandidates = endpoint.UserGroups.SelectMany(g => g.Peers)
                .Any(p => p.ExitNodeOption && (!endpoint.HasLocalPeer || p.StableID != endpoint.LocalPeer.StableID));
            if (running && (hasExitCandidates || endpoint.HasExitNode))
            {
                _exitNodeName.Text = endpoint.HasExitNode ? SshTarget.PeerName(endpoint.ExitNode) : L.Get("Disabled");
                _exitNodeCard.Visibility = Visibility.Visible;
            }
            else
            {
                _exitNodeCard.Visibility = Visibility.Collapsed;
            }

            var supportsTaildrop = _page._status?.SupportsTaildrop == true;
            var hasSendSessions = _page.HasTaildropSends(_tag);
            var pending = endpoint.WaitingFileCount + endpoint.ReceivingFileCount;
            if (running && supportsTaildrop && (pending > 0 || hasSendSessions))
            {
                _taildropAccessory.Content = _page.HasFailedTaildropSends(_tag)
                    ? ToolUI.BadgePill("!", StatusTone.Bad)
                    : endpoint.WaitingFileCount > 0
                        ? ToolUI.ValueText(endpoint.WaitingFileCount.ToString())
                        : endpoint.ReceivingFileCount > 0
                            ? ToolUI.ValueText(L.Get("Receive"))
                            : _page.IsSendingTaildrop(_tag)
                                ? ToolUI.ValueText(L.Get("Send"))
                                : null;
                _taildropCard.Visibility = Visibility.Visible;
            }
            else
            {
                _taildropCard.Visibility = Visibility.Collapsed;
            }

            _authUrl = endpoint.BackendState == "Stopped" ? "" : endpoint.AuthURL;
            var hasAuthUrl = _authUrl.Length > 0;
            _authUrlCard.Visibility = hasAuthUrl ? Visibility.Visible : Visibility.Collapsed;
            _authQrCard.Visibility = hasAuthUrl ? Visibility.Visible : Visibility.Collapsed;

            _reauthCard.Visibility = _page._status?.SupportsReauthentication == true &&
                !endpoint.KeyAuth && !hasAuthUrl && endpoint.BackendState == "NeedsLogin"
                ? Visibility.Visible : Visibility.Collapsed;

            SyncGroups(endpoint, running, supportsTaildrop);
        }

        private void SyncGroups(TailscaleEndpointStatus endpoint, bool running, bool supportsTaildrop)
        {
            if (!running)
            {
                _groups.Clear();
                _groupsHost.Children.Clear();
                return;
            }
            var activeGroups = new HashSet<long>();
            var groupIndex = 0;
            foreach (var group in endpoint.UserGroups)
            {
                if (group.Peers.Length == 0) continue;
                activeGroups.Add(group.UserID);
                if (!_groups.TryGetValue(group.UserID, out var section))
                {
                    section = new PeerGroupSection(_page, _tag);
                    _groups.Add(group.UserID, section);
                    _groupsHost.Children.Insert(Math.Min(groupIndex, _groupsHost.Children.Count), section.View);
                }
                else
                {
                    var currentIndex = _groupsHost.Children.IndexOf(section.View);
                    if (currentIndex != groupIndex)
                    {
                        _groupsHost.Children.Remove(section.View);
                        _groupsHost.Children.Insert(Math.Min(groupIndex, _groupsHost.Children.Count), section.View);
                    }
                }
                section.Update(endpoint, group, supportsTaildrop);
                groupIndex++;
            }
            foreach (var id in _groups.Keys.Where(id => !activeGroups.Contains(id)).ToArray())
            {
                _groupsHost.Children.Remove(_groups[id].View);
                _groups.Remove(id);
            }
        }

        public override void Dispose()
        {
            _page.TailscaleUpdated -= Refresh;
            _page.TaildropSendsUpdated -= Refresh;
        }
    }

    private sealed class PeerGroupSection
    {
        private readonly ToolsPage _page;
        private readonly string _tag;
        private readonly TextBlock _heading;
        private readonly SettingsGroup _group = new();
        private readonly Dictionary<string, TailscalePeerRow> _rows = [];

        public StackPanel View { get; }

        public PeerGroupSection(ToolsPage page, string tag)
        {
            _page = page;
            _tag = tag;
            _heading = ToolUI.SectionHeading("");
            View = new StackPanel { Children = { _heading, _group } };
        }

        public void Update(TailscaleEndpointStatus endpoint, TailscaleUserGroup group, bool supportsTaildrop)
        {
            _heading.Text = group.DisplayName.Length > 0 ? group.DisplayName : group.LoginName;
            var active = new HashSet<string>();
            foreach (var peer in group.Peers)
            {
                active.Add(peer.StableID);
                var isLocal = endpoint.HasLocalPeer && peer.StableID == endpoint.LocalPeer.StableID;
                var canSend = supportsTaildrop && !isLocal && peer.Online && peer.CanReceiveFiles && endpoint.CanShareFiles;
                if (!_rows.TryGetValue(peer.StableID, out var row))
                {
                    row = new TailscalePeerRow(_page, _tag, peer.StableID);
                    _rows.Add(peer.StableID, row);
                    _group.Items.Add(row.Card);
                }
                row.Update(peer, isLocal, canSend);
            }
            foreach (var id in _rows.Keys.Where(id => !active.Contains(id)).ToArray())
            {
                _group.Items.Remove(_rows[id].Card);
                _rows.Remove(id);
            }
        }
    }

    private sealed class TailscalePeerRow : PeerListRow
    {
        private readonly ToolsPage _page;
        private readonly string _tag;
        private readonly string _stableId;
        private TailscalePeer _peer;
        private bool _isLocal;
        private bool _canSend;
        private bool _canSsh;

        public TailscalePeerRow(ToolsPage page, string tag, string stableId)
        {
            _page = page;
            _tag = tag;
            _stableId = stableId;
            Card.AllowDrop = true;
            Card.Click += (_, _) => _page.Push(new TailscalePeerPage(_page, _tag, _stableId, _isLocal));
            Card.ContextRequested += (_, args) =>
            {
                if (!_canSsh) return;
                var connect = new MenuFlyoutItem
                {
                    Text = L.Get("ConnectViaSSH"),
                    Icon = AppIcons.Create(AppIcons.WindowConsole),
                };
                connect.Click += (_, _) => _page.ConnectViaSsh(_tag, _peer);
                var menu = new MenuFlyout { Items = { connect } };
                if (args.TryGetPosition(Card, out var point))
                    menu.ShowAt(Card, new FlyoutShowOptions { Position = point });
                else
                    menu.ShowAt(Card);
                args.Handled = true;
            };
            Card.DragOver += (_, args) =>
            {
                if (!_canSend || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
                args.AcceptedOperation = DataPackageOperation.Copy;
            };
            Card.Drop += async (_, args) =>
            {
                if (!_canSend || _page._client is not { } client ||
                    !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
                var items = await args.DataView.GetStorageItemsAsync();
                var paths = items.OfType<StorageFile>().Select(file => file.Path).Where(p => p.Length > 0).ToArray();
                if (paths.Length == 0 || client != _page._client) return;
                _page.StartTaildropSend(_tag, _peer.StableID, SshTarget.PeerName(_peer), paths, openInbox: true);
            };
        }

        public void Update(TailscalePeer peer, bool isLocal, bool canSend)
        {
            _peer = peer;
            _isLocal = isLocal;
            _canSend = canSend;
            _canSsh = !isLocal && peer.Online && peer.SSHHostKeys.Length > 0 && peer.TailscaleIPs.Length > 0;
            Update(SshTarget.PeerName(peer), peer.TailscaleIPs.FirstOrDefault() ?? "",
                peer.Online ? "GoodDotStyle" : "NeutralDotStyle", BuildPeerBadges(peer));
        }

        private static List<(string Text, StatusTone Tone)> BuildPeerBadges(TailscalePeer peer)
        {
            var result = new List<(string, StatusTone)>();
            if (!peer.Online) return result;
            if (peer.ShareeNode) result.Add((L.Get("SharedIn"), StatusTone.Bad));
            if (peer.ExitNodeOption) result.Add((L.Get("ExitNode"), StatusTone.Accent));
            if (peer.Expired)
            {
                result.Add((L.Get("Expired"), StatusTone.Bad));
            }
            else if (peer.KeyExpiry > 0)
            {
                var remaining = DateTimeOffset.FromUnixTimeSeconds(peer.KeyExpiry) - DateTimeOffset.Now;
                if (remaining <= TimeSpan.FromDays(30))
                    result.Add((L.Format("ExpiresAt", ToolUI.FormatRelativeTime(peer.KeyExpiry)), StatusTone.Neutral));
            }
            else
            {
                result.Add((L.Get("KeyExpiryDisabled"), StatusTone.Neutral));
            }
            if (peer.SSHHostKeys.Length > 0) result.Add(("SSH", StatusTone.Good));
            return result;
        }
    }

    private sealed class TailscalePeerPage : ToolSubView
    {
        private readonly ToolsPage _page;
        private readonly string _tag;
        private readonly string _stableId;
        private readonly bool _isSelf;
        private readonly ScrollViewer _scroll;
        private readonly StackPanel _root;

        private readonly StackPanel _networkSection = new();
        private readonly StackPanel _networkGroups = new() { Spacing = 16 };
        private readonly TextBlock _addressesHeading;
        private readonly SettingsGroup _addressesGroup = new();
        private readonly SettingsGroup _detailsGroup = new();
        private readonly SettingsGroup _sshGroup = new() { Margin = new Thickness(0, 16, 0, 0) };
        private readonly SettingsCard _editSshCard;

        private readonly PingSection _pingSection;
        private readonly StackPanel _taildropSection = new();
        private TailscalePeer _peer;
        private string _addressesSignature = "";
        private string _networkSignature = "";
        private string _detailsSignature = "";

        public override UIElement View => _scroll;

        public TailscalePeerPage(ToolsPage page, string tag, string stableId, bool isSelf) : base("")
        {
            _page = page;
            _tag = tag;
            _stableId = stableId;
            _isSelf = isSelf;
            _root = ToolUI.PageStack();

            _networkSection.Visibility = Visibility.Collapsed;
            _networkSection.Children.Add(ToolUI.SectionHeading(L.Get("Network"), first: true));
            _networkSection.Children.Add(_networkGroups);
            _root.Children.Add(_networkSection);

            _addressesHeading = ToolUI.SectionHeading(L.Get("TailscaleAddresses"), first: true);
            _root.Children.Add(_addressesHeading);
            _root.Children.Add(_addressesGroup);

            _pingSection = new PingSection(page, (client, results, failed) =>
                new TailscalePing(client, _tag, _peer.TailscaleIPs[0], results.Update, failed));
            _root.Children.Add(_pingSection.View);

            BuildTaildropZone();
            _taildropSection.Visibility = Visibility.Collapsed;
            _root.Children.Add(_taildropSection);

            _root.Children.Add(ToolUI.SectionHeading(L.Get("Details")));
            _root.Children.Add(_detailsGroup);

            _editSshCard = ToolUI.NavigationCard(L.Get("EditSSHConfiguration"), AppIcons.Edit,
                onClick: () => _page.EditSshOptions(_tag, _peer));
            _sshGroup.Items.Add(_editSshCard);
            _sshGroup.Items.Add(ToolUI.NavigationCard(L.Get("ConnectViaSSH"), AppIcons.WindowConsole,
                onClick: () => _page.ConnectViaSsh(_tag, _peer)));
            _root.Children.Add(_sshGroup);

            _scroll = ToolUI.PageScroll(_root);
            _page.TailscaleUpdated += Refresh;
            SshTarget.OptionsSaved += Refresh;
            Refresh();
        }

        private void BuildTaildropZone()
        {
            _taildropSection.Children.Add(ToolUI.SectionHeading("Taildrop"));
            var dropCard = new SettingsCard
            {
                IsClickEnabled = true,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                AllowDrop = true,
                Content = new StackPanel
                {
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(0, 14, 0, 14),
                    Children =
                    {
                        AppIcons.Create(AppIcons.ArrowUpload, 18, AppTheme.Style("NeutralIconStyle")),
                        new TextBlock
                        {
                            Text = L.Get("DropFilesHereToSendOrClickToSelect"),
                            Style = AppTheme.Style("DetailStyle"),
                        },
                    },
                },
            };
            AutomationProperties.SetName(dropCard, L.Get("SendFilesViaTaildrop"));
            dropCard.Click += async (_, _) =>
            {
                if (_page._client is not { } client) return;
                try { await _page.SendFilesAsync(client, _tag, _peer); }
                catch (Exception error) { if (client == _page._client) _page.ShowError(error.Message); }
            };
            dropCard.DragOver += (_, args) =>
            {
                if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
                args.AcceptedOperation = DataPackageOperation.Copy;
            };
            dropCard.Drop += async (_, args) =>
            {
                if (_page._client is not { } client || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
                var items = await args.DataView.GetStorageItemsAsync();
                var paths = items.OfType<StorageFile>().Select(f => f.Path).Where(p => p.Length > 0).ToArray();
                if (paths.Length == 0 || client != _page._client) return;
                _page.StartTaildropSend(_tag, _peer.StableID, SshTarget.PeerName(_peer), paths, openInbox: true);
            };
            var group = new SettingsGroup();
            group.Items.Add(dropCard);
            _taildropSection.Children.Add(group);
        }

        private void Refresh()
        {
            if (_page.FindTailscaleEndpoint(_tag) is not { BackendState: "Running" } ep)
            {
                _page.PopIfCurrent(this);
                return;
            }
            TailscalePeer? found = null;
            if (_isSelf)
            {
                if (ep.HasLocalPeer) found = ep.LocalPeer;
            }
            else
            {
                foreach (var group in ep.UserGroups)
                {
                    foreach (var item in group.Peers)
                    {
                        if (item.StableID == _stableId)
                        {
                            found = item;
                            break;
                        }
                    }
                    if (found != null) break;
                }
            }
            if (found is not { } peer)
            {
                _page.PopIfCurrent(this);
                return;
            }
            _peer = peer;
            var name = SshTarget.PeerName(peer);
            Breadcrumb = _isSelf
                ? new(name)
                : new(name, peer.Online ? L.Get("Connected") : L.Get("NotConnected"),
                    AppTheme.Style(peer.Online ? "GoodDotStyle" : "NeutralDotStyle"));

            UpdateNetworkSection(ep);
            UpdateAddressesSection(peer);

            var interactive = !_isSelf && peer.Online;
            _pingSection.SetVisible(interactive && peer.TailscaleIPs.Length > 0);

            var canTaildrop = interactive && peer.CanReceiveFiles && ep.CanShareFiles &&
                _page._status?.SupportsTaildrop == true;
            _taildropSection.Visibility = canTaildrop ? Visibility.Visible : Visibility.Collapsed;

            UpdateDetailsSection(peer, interactive);
        }

        private void UpdateNetworkSection(TailscaleEndpointStatus ep)
        {
            var show = _isSelf && (ep.NetworkName.Length > 0 || !ep.KeyAuth);
            _networkSection.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _addressesHeading.Margin = show ? new Thickness(1, 20, 0, 6) : new Thickness(1, 0, 0, 6);
            if (!show) return;
            var reauth = _page._status?.SupportsReauthentication == true && !ep.KeyAuth;
            var sig = $"{ep.NetworkName}|{ep.KeyAuth}|{reauth}";
            if (sig == _networkSignature) return;
            _networkSignature = sig;
            _networkGroups.Children.Clear();
            if (ep.NetworkName.Length > 0)
                _networkGroups.Children.Add(new SettingsGroup { Items = { AddressCard(ep.NetworkName, L.Get("Network")) } });
            if (ep.KeyAuth) return;

            var actions = new SettingsGroup();
            _networkGroups.Children.Add(actions);
            if (reauth)
            {
                SettingsCard? reauthCard = null;
                reauthCard = ToolUI.ActionCard(L.Get("Reauthenticate"), AppIcons.Key, onClick: async () =>
                {
                    if (_page._client is not { } client) return;
                    reauthCard!.IsEnabled = false;
                    reauthCard.IsBusy = true;
                    try
                    {
                        await Task.Run(() => client.TailscaleReauthenticate(_tag));
                        _page.PopIfCurrent(this);
                    }
                    catch (Exception error)
                    {
                        if (client == _page._client) _page.ShowError(error.Message);
                    }
                    finally
                    {
                        reauthCard.IsBusy = false;
                        reauthCard.IsEnabled = true;
                    }
                });
                actions.Items.Add(reauthCard);
            }
            SettingsCard? logoutCard = null;
            logoutCard = ToolUI.ActionCard(L.Get("LogOut"), AppIcons.SignOut, destructive: true, onClick: async () =>
            {
                if (_page._client is not { } client) return;
                logoutCard!.IsEnabled = false;
                logoutCard.IsBusy = true;
                try
                {
                    await Task.Run(() => client.TailscaleLogout(_tag));
                    _page.PopIfCurrent(this);
                }
                catch (Exception error)
                {
                    if (client == _page._client) _page.ShowError(error.Message);
                }
                finally
                {
                    logoutCard.IsBusy = false;
                    logoutCard.IsEnabled = true;
                }
            });
            actions.Items.Add(logoutCard);
        }

        private void UpdateAddressesSection(TailscalePeer peer)
        {
            var sig = $"{peer.DNSName}|{peer.HostName}|{string.Join(",", peer.TailscaleIPs)}";
            if (sig == _addressesSignature) return;
            _addressesSignature = sig;
            _addressesGroup.Items.Clear();
            if (peer.DNSName.Length > 0)
                _addressesGroup.Items.Add(AddressCard(Libbox.FormatFQDN(peer.DNSName), "MagicDNS"));
            if (peer.HostName.Length > 0)
                _addressesGroup.Items.Add(AddressCard(peer.HostName, L.Get("Hostname")));
            foreach (var ip in peer.TailscaleIPs)
                _addressesGroup.Items.Add(AddressCard(ip, ip.Contains(':') ? "IPv6" : "IPv4"));
        }

        private void UpdateDetailsSection(TailscalePeer peer, bool interactive)
        {
            var hasSsh = peer.SSHHostKeys.Length > 0;
            var canConnect = hasSsh && interactive && peer.TailscaleIPs.Length > 0;
            _sshGroup.Visibility = canConnect ? Visibility.Visible : Visibility.Collapsed;
            _editSshCard.Visibility = canConnect && SshTarget.Remembered(_page._preferences, peer)
                ? Visibility.Visible : Visibility.Collapsed;

            var showSshInfo = hasSsh && !canConnect;
            var sig = $"{peer.Expired}|{peer.KeyExpiry}|{peer.OS}|{peer.Online}|{peer.LastSeen}|{peer.ExitNode}|{peer.ExitNodeOption}|{peer.ShareeNode}|{showSshInfo}";
            if (sig == _detailsSignature) return;
            _detailsSignature = sig;
            _detailsGroup.Items.Clear();

            if (peer.Expired)
                _detailsGroup.Items.Add(ToolUI.KeyValueCard(L.Get("KeyExpiry"), L.Get("Expired"), tone: StatusTone.Bad));
            else if (peer.KeyExpiry > 0)
                _detailsGroup.Items.Add(ToolUI.KeyValueCard(L.Get("KeyExpiry"), ToolUI.FormatRelativeTime(peer.KeyExpiry)));
            else
                _detailsGroup.Items.Add(ToolUI.KeyValueCard(L.Get("KeyExpiry"), L.Get("Disabled")));

            if (peer.OS.Length > 0) _detailsGroup.Items.Add(ToolUI.KeyValueCard(L.Get("OS"), peer.OS));
            if (!peer.Online && peer.LastSeen > 0)
                _detailsGroup.Items.Add(ToolUI.KeyValueCard(L.Get("LastSeen"), ToolUI.FormatRelativeTime(peer.LastSeen)));
            if (peer.ExitNode || peer.ExitNodeOption)
                _detailsGroup.Items.Add(ToolUI.KeyValueCard(L.Get("ExitNode"), peer.ExitNode ? L.Get("Active") : L.Get("Available")));
            if (peer.ShareeNode)
                _detailsGroup.Items.Add(ToolUI.KeyValueCard(L.Get("SharedIn"), L.Get("Yes")));

            if (showSshInfo)
                _detailsGroup.Items.Add(ToolUI.KeyValueCard("SSH", L.Get("Available")));
        }

        public override void OnNavigatedFrom() => _pingSection.Stop();

        public override void Dispose()
        {
            _pingSection.Stop();
            _page.TailscaleUpdated -= Refresh;
            SshTarget.OptionsSaved -= Refresh;
        }
    }

    private sealed class TailscaleExitNodePage : ToolSubView
    {
        private readonly ToolsPage _page;
        private readonly string _tag;
        private readonly ScrollViewer _scroll;
        private readonly TextBox _search = new() { PlaceholderText = L.Get("Search"), Margin = new Thickness(0, 0, 0, 12) };
        private readonly SettingsGroup _group = new();
        private bool _applying;

        public override UIElement View => _scroll;

        public TailscaleExitNodePage(ToolsPage page, string tag) : base(L.Get("ExitNode"))
        {
            _page = page;
            _tag = tag;
            var stack = ToolUI.PageStack();
            stack.Children.Add(_search);
            stack.Children.Add(_group);
            _scroll = ToolUI.PageScroll(stack);
            _search.TextChanged += (_, _) => Refresh();
            _page.TailscaleUpdated += Refresh;
            Refresh();
        }

        private void Refresh()
        {
            if (_page.FindTailscaleEndpoint(_tag) is not { } endpoint || endpoint.BackendState != "Running")
            {
                _page.PopIfCurrent(this);
                return;
            }
            var query = _search.Text.Trim();
            var selfId = endpoint.HasLocalPeer ? endpoint.LocalPeer.StableID : "";
            var activeId = endpoint.HasExitNode ? endpoint.ExitNode.StableID : "";

            var candidates = endpoint.UserGroups
                .SelectMany(group => group.Peers)
                .Where(peer => peer.ExitNodeOption && peer.StableID != selfId)
                .ToList();
            if (endpoint.HasExitNode && !candidates.Any(p => p.StableID == activeId))
                candidates.Insert(0, endpoint.ExitNode);

            _group.Items.Clear();

            _group.Items.Add(ExitNodeCard(L.Get("Disabled"), activeId.Length == 0, () => Select("")));

            foreach (var peer in candidates)
            {
                var name = SshTarget.PeerName(peer);
                if (query.Length > 0 &&
                    !name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !peer.HostName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !peer.DNSName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !peer.TailscaleIPs.Any(ip => ip.Contains(query, StringComparison.OrdinalIgnoreCase)))
                    continue;
                _group.Items.Add(ExitNodeCard(name, peer.StableID == activeId, () => Select(peer.StableID),
                    peer.TailscaleIPs.FirstOrDefault(), peer.Online ? "GoodDotStyle" : "NeutralDotStyle"));
            }
        }

        private async void Select(string stableId)
        {
            if (_applying || _page._client is not { } client) return;
            _applying = true;
            try
            {
                await Task.Run(() => client.SetTailscaleExitNode(_tag, stableId));
                _page.PopIfCurrent(this);
            }
            catch (Exception error)
            {
                if (client == _page._client) _page.ShowError(error.Message);
            }
            finally { _applying = false; }
        }

        public override void Dispose() => _page.TailscaleUpdated -= Refresh;
    }

    private sealed class TailscalePing : ToolSession, ITailscalePingHandler
    {
        private readonly Action<TailscalePingResult> _sample;
        private readonly Action<string> _failed;

        public TailscalePing(CommandClient client, string tag, string address,
            Action<TailscalePingResult> sample, Action<string> failed)
        {
            _sample = sample;
            _failed = failed;
            _ = StartAsync(() => client.StartTailscalePing(tag, address, this)!, s => s.Close());
        }

        public void OnPingResult(TailscalePingResult result) => Post(() => _sample(result));
        public override void OnError(string message) => Post(() => _failed(message));
    }
}
