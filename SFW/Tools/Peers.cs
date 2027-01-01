using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SagerNet;
using SFW.Settings;
using Windows.Foundation;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using Polyline = Microsoft.UI.Xaml.Shapes.Polyline;

namespace SFW.Tools;

internal sealed partial class ToolsPage
{
    private static SettingsCard AddressCard(string address, string label) => new()
    {
        Header = address,
        Description = label,
        Content = ToolUI.CopyButton(address, L.Format("CopyField", label)),
    };

    private static SettingsCard ExitNodeCard(string name, bool selected, Action select,
        string? description = null, string? dotStyle = null, string? active = null, string? error = null)
    {
        var body = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        if (dotStyle != null)
        {
            body.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = GridLength.Auto });
            body.Children.Add(new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Style = AppTheme.Style(dotStyle) });
        }
        var labels = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis } },
        };
        if (!string.IsNullOrEmpty(description))
            labels.Children.Add(new TextBlock { Text = description, Style = AppTheme.Style("DetailStyle") });
        if (!string.IsNullOrEmpty(active))
            labels.Children.Add(new TextBlock { Text = active, Style = AppTheme.Style("GoodTextStyle") });
        if (selected && !string.IsNullOrEmpty(error))
            labels.Children.Add(new TextBlock { Text = error, Style = AppTheme.Style("BadTextStyle"), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(labels, body.ColumnDefinitions.Count - 2);
        body.Children.Add(labels);
        if (selected)
        {
            var check = AppIcons.Create(AppIcons.Checkmark, 14, AppTheme.Style("AccentIconStyle"));
            check.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(check, body.ColumnDefinitions.Count - 1);
            body.Children.Add(check);
        }
        var card = new SettingsCard
        {
            IsClickEnabled = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = body,
        };
        AutomationProperties.SetName(card, name);
        card.Click += (_, _) => select();
        return card;
    }

    private class PeerListRow
    {
        private readonly Ellipse _dot = ToolUI.StatusDot(StatusTone.Neutral);
        private readonly TextBlock _name = new() { TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _ip = new() { Style = AppTheme.Style("DetailStyle") };
        private readonly StackPanel _badges = new() { Orientation = Orientation.Horizontal, Spacing = 4, Visibility = Visibility.Collapsed };
        private string _badgeSignature = "";

        public SettingsCard Card { get; }

        public PeerListRow()
        {
            var textStack = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _name, _ip, _badges },
            };
            var content = new Grid
            {
                ColumnSpacing = 12,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                },
                Children = { _dot, textStack },
            };
            Grid.SetColumn(textStack, 1);

            Card = new SettingsCard
            {
                Style = AppTheme.Style("SettingsNavigationCardStyle"),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = content,
            };
        }

        public void Update(string displayName, string firstIp, string dotStyle, List<(string Text, StatusTone Tone)> badges)
        {
            _dot.Style = AppTheme.Style(dotStyle);
            _name.Text = displayName;
            AutomationProperties.SetName(Card, displayName);
            _ip.Text = firstIp;
            _ip.Visibility = firstIp.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            var sig = string.Join("|", badges.Select(b => $"{b.Text}:{(int)b.Tone}"));
            if (sig != _badgeSignature)
            {
                _badgeSignature = sig;
                _badges.Children.Clear();
                foreach (var (text, tone) in badges) _badges.Children.Add(ToolUI.BadgePill(text, tone));
                _badges.Visibility = badges.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private sealed class PingSection
    {
        private readonly ToolsPage _page;
        private readonly Func<CommandClient, PingResults, Action<string>, ToolSession> _start;
        private readonly PingResults _pingResults = new();
        private readonly Button _pingButton;
        private readonly FontIcon _pingButtonIcon = AppIcons.Create(AppIcons.Play, 14);
        private ToolSession? _ping;

        public StackPanel View { get; } = new();

        public PingSection(ToolsPage page, Func<CommandClient, PingResults, Action<string>, ToolSession> start)
        {
            _page = page;
            _start = start;
            _pingButton = new Button
            {
                Style = AppTheme.Style("SettingsIconButtonStyle"),
                Content = _pingButtonIcon,
            };
            AutomationProperties.SetName(_pingButton, L.Get("Ping"));
            ToolTipService.SetToolTip(_pingButton, L.Get("Ping"));
            _pingButton.Click += (_, _) => TogglePing();
            var pingHeader = new Grid
            {
                Margin = new Thickness(1, 20, 0, 6),
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
                Children =
                {
                    new TextBlock
                    {
                        Text = L.Get("Ping"),
                        Style = AppTheme.Style("BodyStrongTextBlockStyle"),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    _pingButton,
                },
            };
            Grid.SetColumn(_pingButton, 1);
            View.Visibility = Visibility.Collapsed;
            View.Children.Add(pingHeader);
            View.Children.Add(_pingResults.View);
        }

        public void SetVisible(bool visible)
        {
            View.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) Stop();
        }

        public void Update(NetBirdPeer peer)
        {
            SetVisible(!peer.Expired);
            _pingResults.SetPeer(peer);
        }

        private void TogglePing()
        {
            if (_ping != null)
            {
                Stop();
                return;
            }
            if (_page._client is not { } client) return;
            _pingResults.Start();
            _pingButtonIcon.Glyph = AppIcons.Stop;
            ToolTipService.SetToolTip(_pingButton, L.Get("Stop"));
            _ping = _start(client, _pingResults, error =>
            {
                Stop();
                _page.ShowError(error);
            });
            _page._activities.Add(_ping);
        }

        public void Stop()
        {
            if (_ping == null) return;
            _page._activities.Remove(_ping);
            _ping.Dispose();
            _ping = null;
            _pingResults.Stop();
            _pingButtonIcon.Glyph = AppIcons.Play;
            ToolTipService.SetToolTip(_pingButton, L.Get("Ping"));
        }
    }

    private sealed class PingResults
    {
        private readonly FontIcon _icon = AppIcons.Create(AppIcons.Link, 14);
        private readonly TextBlock _connection = new() { FontWeight = FontWeights.SemiBold };
        private readonly TextBlock _latency = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _routeTitle = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _routeValue = new()
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            Style = AppTheme.Style("NeutralTextStyle"),
            TextAlignment = TextAlignment.Right,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly TextBlock _message = new()
        {
            Text = L.Get("NoData"),
            Style = AppTheme.Style("NeutralTextStyle"),
            TextWrapping = TextWrapping.Wrap,
        };
        private readonly SettingsCard _summaryCard;
        private readonly SettingsCard _routeCard;
        private readonly SettingsCard _sparklineCard;
        private readonly SettingsCard _messageCard;
        private readonly PingSparkline _sparkline = new();
        private readonly List<double> _latencyHistory = [];
        private PingRoute? _peerRoute;
        private PingRoute? _sampleRoute;
        private bool _running;
        private string _error = "";

        private readonly record struct PingRoute(string Label, StatusTone Tone, string Glyph, string Title, string Value)
        {
            public static PingRoute Direct(string endpoint) =>
                new(L.Get("DirectConnection"), StatusTone.Good, AppIcons.Link, L.Get("Endpoint"), endpoint);

            public static PingRoute Relayed(string relay) =>
                new(L.Get("RelayedConnection"), StatusTone.Caution, AppIcons.ArrowRouting, L.Get("RelayServer"), relay);
        }

        public SettingsGroup View { get; }

        public PingResults()
        {
            var connection = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _icon, _connection },
            };
            _summaryCard = ResultCard(connection, _latency, GridLength.Auto);
            _routeCard = ResultCard(_routeTitle, _routeValue, new GridLength(3, GridUnitType.Star));
            _sparklineCard = new SettingsCard
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = _sparkline.View,
                Visibility = Visibility.Collapsed,
            };
            _messageCard = new SettingsCard
            {
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = _message,
            };
            View = new SettingsGroup { Items = { _summaryCard, _routeCard, _sparklineCard, _messageCard } };
        }

        private static SettingsCard ResultCard(UIElement label, TextBlock value, GridLength valueWidth)
        {
            Grid.SetColumn(value, 1);
            return new SettingsCard
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Visibility = Visibility.Collapsed,
                Content = new Grid
                {
                    ColumnSpacing = 16,
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) },
                        new ColumnDefinition { Width = valueWidth },
                    },
                    Children = { label, value },
                },
            };
        }

        public void SetPeer(NetBirdPeer peer)
        {
            PingRoute? route = peer.Connection != "connected" ? null :
                peer.Relayed ? PingRoute.Relayed(peer.RelayServer) : PingRoute.Direct(peer.Endpoint);
            if (_peerRoute == route) return;
            _peerRoute = route;
            Refresh();
        }

        public void Start()
        {
            _running = true;
            _error = "";
            _sampleRoute = null;
            _latencyHistory.Clear();
            Refresh();
        }

        public void Stop()
        {
            _running = false;
            _sparklineCard.Visibility = Visibility.Collapsed;
            Refresh();
        }

        public void Update(TailscalePingResult result)
        {
            var route = result.IsDirect
                ? PingRoute.Direct(result.Endpoint)
                : result.PeerRelay.Length > 0
                    ? new PingRoute(L.Get("PeerRelayConnection"), StatusTone.Accent, AppIcons.ArrowRouting, L.Get("PeerRelay"), result.PeerRelay)
                    : new PingRoute(L.Get("DERPRelayedConnection"), StatusTone.Caution, AppIcons.ArrowRouting, L.Get("DERPRegion"), result.DERPRegionCode);
            AddSample(result.LatencyMs, route, result.Error);
        }

        public void Update(NetBirdPingResult result)
        {
            var route = result.IsDirect ? PingRoute.Direct(result.Endpoint) : PingRoute.Relayed(result.RelayServer);
            AddSample(result.LatencyMs, route, result.Error);
        }

        private void AddSample(double latencyMs, PingRoute route, string error)
        {
            _error = error;
            if (error.Length == 0)
            {
                _sampleRoute = route;
                _latencyHistory.Add(latencyMs);
                if (_latencyHistory.Count > 30) _latencyHistory.RemoveAt(0);
                if (_latencyHistory.Count > 1)
                {
                    _sparkline.Update(_latencyHistory, AppTheme.Style(route.Tone == StatusTone.Good ? "GoodLineStyle" : "AccentLineStyle"));
                    _sparklineCard.Visibility = Visibility.Visible;
                }
            }
            Refresh();
        }

        private void Refresh()
        {
            var current = _running ? _sampleRoute ?? _peerRoute : _peerRoute ?? _sampleRoute;
            _summaryCard.Visibility = current.HasValue ? Visibility.Visible : Visibility.Collapsed;
            _routeCard.Visibility = current is { Value.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
            if (current is { } route)
            {
                _icon.Glyph = route.Glyph;
                _icon.Style = AppTheme.Style($"{route.Tone}IconStyle");
                _connection.Text = route.Label;
                _connection.Style = AppTheme.Style($"{route.Tone}TextStyle");
                _latency.Text = _latencyHistory.Count == 0 ? "" : $"{(int)_latencyHistory[^1]} ms";
                _routeTitle.Text = route.Title;
                _routeValue.Text = route.Value;
            }
            var failed = _error.Length > 0;
            _messageCard.Visibility = failed || !current.HasValue ? Visibility.Visible : Visibility.Collapsed;
            _messageCard.IsBusy = _running && !failed && !current.HasValue;
            _message.Text = failed ? _error : L.Get(_running ? "Connecting" : "NoData");
            _message.Style = AppTheme.Style(failed ? "BadTextStyle" : "NeutralTextStyle");
        }
    }

    private sealed class PingSparkline
    {
        private const double ChartHeight = 80;
        private readonly Canvas _canvas = new() { Height = ChartHeight };
        private readonly Polyline _polyline = new() { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        private readonly TextBlock _tickTop = TickLabel();
        private readonly TextBlock _tickHigh = TickLabel();
        private readonly TextBlock _tickLow = TickLabel();
        private readonly TextBlock _tickBottom = TickLabel("0ms");
        private double[] _samples = [];
        private double _maxMs = 1;

        public Grid View { get; }

        public PingSparkline()
        {
            _canvas.Children.Add(_polyline);
            _canvas.SizeChanged += (_, args) => LayoutPoints(args.NewSize.Width);
            _canvas.Loaded += (_, _) => LayoutPoints(_canvas.ActualWidth);

            var scale = new Grid
            {
                Height = ChartHeight,
                Width = 48,
                RowDefinitions =
                {
                    new RowDefinition { Height = GridLength.Auto },
                    new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                    new RowDefinition { Height = GridLength.Auto },
                    new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                    new RowDefinition { Height = GridLength.Auto },
                    new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                    new RowDefinition { Height = GridLength.Auto },
                },
            };
            Grid.SetRow(_tickTop, 0);
            Grid.SetRow(_tickHigh, 2);
            Grid.SetRow(_tickLow, 4);
            Grid.SetRow(_tickBottom, 6);
            scale.Children.Add(_tickTop);
            scale.Children.Add(_tickHigh);
            scale.Children.Add(_tickLow);
            scale.Children.Add(_tickBottom);

            View = new Grid
            {
                Margin = new Thickness(0, 4, 0, 4),
                ColumnSpacing = 8,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
                Children = { _canvas, scale },
            };
            Grid.SetColumn(scale, 1);
        }

        private static TextBlock TickLabel(string text = "") => new()
        {
            Text = text,
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = AppTheme.Style("NeutralTextStyle"),
        };

        public void Update(List<double> samples, Style? lineStyle)
        {
            _samples = [.. samples];
            _maxMs = Math.Max((int)Math.Ceiling(_samples.Max() * 1.2), 1);
            var max = (int)_maxMs;
            _tickTop.Text = $"{max}ms";
            _tickHigh.Text = $"{max * 2 / 3}ms";
            _tickLow.Text = $"{max / 3}ms";
            _polyline.Style = lineStyle;
            LayoutPoints(_canvas.ActualWidth);
        }

        private void LayoutPoints(double width)
        {
            if (width <= 2 || _samples.Length < 2) return;
            var points = new PointCollection();
            var step = width / (_samples.Length - 1);
            for (var i = 0; i < _samples.Length; i++)
            {
                var y = ChartHeight - 4 - Math.Clamp(_samples[i] / _maxMs, 0, 1) * (ChartHeight - 8);
                points.Add(new Point(i * step, y));
            }
            _polyline.Points = points;
        }
    }
}
