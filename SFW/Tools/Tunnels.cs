using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SagerNet;
using SFW.Profiles;
using SFW.Settings;
using Windows.System;

namespace SFW.Tools;

internal sealed partial class ToolsPage
{
    private static StatusTone TunnelStateTone(string state) => state switch
    {
        "connected" => StatusTone.Good,
        "auth-pending" => StatusTone.Caution,
        "connecting" => StatusTone.Caution,
        "error" => StatusTone.Bad,
        _ => StatusTone.Neutral,
    };

    private static void FocusWhenLoaded(Control control)
    {
        control.Loaded += Focus;

        void Focus(object sender, RoutedEventArgs args)
        {
            control.Loaded -= Focus;
            control.Focus(FocusState.Programmatic);
        }
    }

    private static SettingsCard MessageCard(string text, bool secondary = false) => new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Left,
        Content = new TextBlock
        {
            Text = text,
            Style = secondary ? AppTheme.Style("DetailStyle") : null,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        },
    };

    private string VpnTitle(VPNEndpointStatus endpoint) =>
        _vpnEndpoints.Any(e => e.ProtocolName == endpoint.ProtocolName && e.EndpointTag != endpoint.EndpointTag)
            ? $"{endpoint.ProtocolName}: {endpoint.EndpointTag}"
            : endpoint.ProtocolName;

    private sealed class VpnEndpointPage : ToolSubView
    {
        private readonly ToolsPage _page;
        private readonly string _tag;
        private readonly ScrollViewer _scroll;
        private readonly SettingsGroup _statusGroup = new();
        private readonly VpnAuthSection _auth;

        private readonly record struct Row(string Label, string Value, bool Mono = false);
        private (string State, string Text, string LastError) _state;
        private Row[] _rows = [];

        public override UIElement View => _scroll;

        public VpnEndpointPage(ToolsPage page, VPNEndpointStatus endpoint) : base(page.VpnTitle(endpoint))
        {
            _page = page;
            _tag = endpoint.EndpointTag;
            var root = ToolUI.PageStack();
            root.Children.Add(ToolUI.SectionHeading(L.Get("Status"), first: true));
            root.Children.Add(_statusGroup);
            _auth = new VpnAuthSection(page);
            root.Children.Add(_auth.View);
            _scroll = ToolUI.PageScroll(root);

            _page.VpnUpdated += Refresh;
            Update(endpoint);
        }

        private void Refresh()
        {
            foreach (var endpoint in _page._vpnEndpoints)
            {
                if (endpoint.EndpointTag != _tag) continue;
                Title = _page.VpnTitle(endpoint);
                Update(endpoint);
                return;
            }
            _page.PopIfCurrent(this);
        }

        private void Update(VPNEndpointStatus endpoint)
        {
            _auth.Update(endpoint);
            var state = (endpoint.State, endpoint.StateText, endpoint.LastError);
            var info = endpoint.TunnelInfo;
            Row[] rows = endpoint.HasTunnelInfo ?
            [
                new(L.Get("Server"), info.Server),
                new(L.Get("Flavor"), info.Flavor),
                new(L.Get("Transport"), info.Transport),
                new(L.Get("Network"), info.Network),
                new(L.Get("Cipher"), info.Cipher),
                new(L.Get("Authentication"), info.AuthMethod),
                new(L.Get("LocalAddress"), info.LocalAddress, true),
                new(L.Get("RemoteAddress"), info.RemoteAddress, true),
                new("IPv4", string.Join(", ", info.IPv4), true),
                new("IPv6", string.Join(", ", info.IPv6), true),
                new("DNS", string.Join(", ", info.DNS), true),
                new("MTU", info.MTU > 0 ? info.MTU.ToString() : "", true),
                new(L.Get("Connected"), info.ConnectedSince > 0 ? ToolUI.FormatRelativeTime(info.ConnectedSince) : ""),
            ] : [];
            if (_state == state && _rows.SequenceEqual(rows)) return;
            _state = state;
            _rows = rows;
            _statusGroup.Items.Clear();
            _statusGroup.Items.Add(ToolUI.KeyValueCard(L.Get("State"), "", customValue: StatePill(TunnelStateTone(endpoint.State), endpoint.StateText)));
            if (endpoint.LastError.Length > 0) _statusGroup.Items.Add(ToolUI.KeyValueCard(L.Get("LastError"), endpoint.LastError));
            foreach (var row in rows)
                if (row.Value.Length > 0) _statusGroup.Items.Add(ToolUI.KeyValueCard(row.Label, row.Value, row.Mono));
        }

        public override void Dispose()
        {
            _page.VpnUpdated -= Refresh;
            _auth.Dispose();
        }
    }

    private sealed class VpnAuthSection : IDisposable
    {
        private readonly ToolsPage _page;
        private readonly SettingsGroup _authGroup = new();
        private VPNAuthChallenge? _challenge;
        private string _error = "";

        public StackPanel View { get; } = new() { Visibility = Visibility.Collapsed };

        public VpnAuthSection(ToolsPage page)
        {
            _page = page;
            View.Children.Add(ToolUI.SectionHeading(L.Get("Authentication")));
            View.Children.Add(_authGroup);
        }

        public void Update(VPNEndpointStatus endpoint)
        {
            var previous = _challenge;
            _challenge = endpoint.HasAuthChallenge ? endpoint.AuthChallenge : null;
            var error = _challenge is { Error.Length: > 0 } failed ? failed.Error : endpoint.Error;
            if (error.Length > 0 && (error != _error || previous?.Target != _challenge?.Target)) _page.ShowError(error);
            _error = error;

            var changed = previous?.Target != _challenge?.Target || previous?.Deadline != _challenge?.Deadline ||
                previous?.HasForm != _challenge?.HasForm || previous?.HasBrowser != _challenge?.HasBrowser ||
                previous?.HasLinks != _challenge?.HasLinks;
            if (previous is { HasLinks: true } old && _challenge is { HasLinks: true } current)
                changed |= old.Links.CanRequestDeviceCode != current.Links.CanRequestDeviceCode ||
                    !old.Links.URLs.SequenceEqual(current.Links.URLs);
            if (!changed) return;

            _authGroup.Items.Clear();
            _authGroup.IsEnabled = true;
            if (endpoint.HasAuthChallenge) BuildChallenge(endpoint);
            View.Visibility = _authGroup.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BuildChallenge(VPNEndpointStatus endpoint)
        {
            var challenge = endpoint.AuthChallenge;
            if (challenge.Banner.Length > 0) _authGroup.Items.Add(MessageCard(challenge.Banner, secondary: true));
            if (challenge.Message.Length > 0) _authGroup.Items.Add(MessageCard(challenge.Message));
            if (challenge.Username.Length > 0) _authGroup.Items.Add(ToolUI.KeyValueCard(L.Get("UsernameLabel"), challenge.Username));
            if (challenge.Deadline > 0) _authGroup.Items.Add(MessageCard(FormatDeadline(challenge.Deadline), secondary: true));
            if (challenge.HasForm)
                BuildForm(challenge);
            else if (challenge.HasBrowser)
                BuildBrowserAction(endpoint);
            else if (challenge.HasLinks)
            {
                foreach (var link in challenge.Links.URLs) BuildLink(link);
                if (challenge.Links.CanRequestDeviceCode) BuildDeviceCodeAction(challenge.Target);
            }
        }

        private static string FormatDeadline(long deadline) =>
            L.Format("ExpiresAt", DateTimeOffset.FromUnixTimeSeconds(deadline).ToLocalTime().ToString("G"));

        private void BuildLink(VPNAuthURL link)
        {
            if (link.Code.Length > 0)
            {
                var code = ToolUI.KeyValueCard(L.Get("Code"), link.Code, mono: true, glyph: AppIcons.Key);
                code.TrailingContent = ToolUI.CopyButton(link.Code, L.Format("CopyField", L.Get("Code")));
                _authGroup.Items.Add(code);
            }

            var card = link.Local && !_page._local
                ? new SettingsCard { Header = L.Get("AuthURL"), Glyph = AppIcons.Link }
                : ToolUI.ActionCard(L.Get(link.Code.Length > 0 ? "OpenVerificationPage" : "OpenAuthURL"), AppIcons.Open, onClick: async () =>
                {
                    try { await OpenUrlAsync(link.URL); }
                    catch (Exception error) { _page.ShowError(error.Message); }
                });
            if (link.Local) card.Description = L.Get("LocalLogin");
            if (link.Deadline > 0)
            {
                var expires = FormatDeadline(link.Deadline);
                card.Description = link.Local ? $"{card.Description}\n{expires}" : expires;
            }
            card.TrailingContent = ToolUI.CopyButton(link.URL, L.Format("CopyField", L.Get("AuthURL")));
            _authGroup.Items.Add(card);
            if (link.Local) return;

            var qr = new SettingsCard { HorizontalContentAlignment = HorizontalAlignment.Center };
            _authGroup.Items.Add(qr);
            _ = ShowQrAsync(qr, link.URL);
        }

        private async Task ShowQrAsync(SettingsCard card, string url)
        {
            try
            {
                var image = new Image { Width = 300, Height = 300 };
                card.Content = await ProfileShare.CreateQrImageAsync(image, url);
            }
            catch (Exception error)
            {
                if (_challenge == null || !_authGroup.Items.Remove(card)) return;
                _page.ShowError(error.Message);
            }
        }

        private void BuildDeviceCodeAction(VPNAuthTarget target)
        {
            var request = ToolUI.ActionCard(L.Get("RequestDeviceCode"), AppIcons.QrCode);
            request.Click += async (_, _) =>
            {
                if (_page._client is not { } client) return;
                request.IsBusy = true;
                request.IsEnabled = false;
                try { await Task.Run(() => client.RequestVPNDeviceCode(target)); }
                catch (Exception error)
                {
                    if (_challenge?.Target == target) _page.ShowError(error.Message);
                }
                finally
                {
                    request.IsBusy = false;
                    request.IsEnabled = true;
                }
            };
            _authGroup.Items.Add(request);
        }

        private async Task RespondAsync(VPNAuthChallenge challenge, SettingsCard action, Action<CommandClient> send)
        {
            if (!_authGroup.IsEnabled || _page._client is not { } client) return;
            var label = action.Header;
            action.Header = L.Get("Verifying");
            action.IsBusy = true;
            _authGroup.IsEnabled = false;
            try { await Task.Run(() => send(client)); }
            catch (Exception error)
            {
                if (client != _page._client || _challenge?.Target != challenge.Target) return;
                action.Header = label;
                action.IsBusy = false;
                _authGroup.IsEnabled = true;
                _page.ShowError(error.Message);
            }
        }

        private void BuildBrowserAction(VPNEndpointStatus endpoint)
        {
            var signIn = ToolUI.ActionCard(L.Get("Continue"));
            signIn.Click += async (_, _) =>
            {
                signIn.IsEnabled = false;
                try
                {
                    if (await _page.SignInAsync(endpoint) is not { } result) return;
                    var challenge = endpoint.AuthChallenge;
                    await RespondAsync(challenge, signIn, client => client.SubmitVPNBrowserResponse(challenge.Target, result));
                }
                catch (Exception error) { _page.ShowError(error.Message); }
                finally { signIn.IsEnabled = true; }
            };
            _authGroup.Items.Add(signIn);
        }

        private void BuildForm(VPNAuthChallenge challenge)
        {
            var fields = challenge.Form.Fields;
            var submit = ToolUI.ActionCard(fields.Length == 0 ? L.Get("Continue") : L.Get("Submit"));
            var answers = new List<Func<VPNFormValue>>();

            var focused = false;
            foreach (var field in fields)
            {
                var (input, read) = FormControl(field);
                AutomationProperties.SetName(input, field.Label);
                _authGroup.Items.Add(ToolUI.ControlCard(field.Label, input));
                answers.Add(() => new VPNFormValue(field.SubmissionKey, read()));
                if (input is ComboBox) continue;
                if (!focused && field.Value.Length == 0)
                {
                    FocusWhenLoaded(input);
                    focused = true;
                }
                input.KeyDown += async (_, args) =>
                {
                    if (args.Key != VirtualKey.Enter) return;
                    args.Handled = true;
                    await SubmitAsync();
                };
            }

            Task SubmitAsync()
            {
                var values = answers.Select(read => read()).ToArray();
                return RespondAsync(challenge, submit, client => client.SubmitVPNFormResponse(challenge.Target, values));
            }

            submit.Click += async (_, _) => await SubmitAsync();
            _authGroup.Items.Add(submit);
        }

        private static (Control Input, Func<string> Read) FormControl(VPNAuthFormField field)
        {
            switch (field.Kind)
            {
                case "select":
                    var choices = new ComboBox
                    {
                        Style = AppTheme.Style("SettingsComboBoxStyle"),
                        ItemsSource = field.Options.Select(o => o.Label).ToArray(),
                        SelectedIndex = Array.FindIndex(field.Options, option => option.Value == field.Value),
                        Width = 240,
                    };
                    return (choices, () => field.Options[choices.SelectedIndex].Value);
                case "password":
                    var password = new PasswordBox { Style = AppTheme.Style("SettingsPasswordBoxStyle"), Password = field.Value };
                    return (password, () => password.Password);
                default:
                    var text = new TextBox { Style = AppTheme.Style("SettingsTextBoxStyle"), Text = field.Value };
                    return (text, () => text.Text);
            }
        }

        public void Dispose() => _challenge = null;
    }
}
