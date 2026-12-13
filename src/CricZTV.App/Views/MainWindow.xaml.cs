using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CricZTV.App.Services;
using CricZTV.App.Views.Dialogs;
using CricZTV.Core.Models;
using CricZTV.Core.Parsers;

namespace CricZTV.App.Views;

public sealed class EventCardVm
{
    public required LiveEventItem Model { get; init; }
    public ImageSource EventLogo { get; set; } = ImageLoader.DefaultIcon;
    public ImageSource TeamAFlag { get; set; } = ImageLoader.DefaultIcon;
    public ImageSource TeamBFlag { get; set; } = ImageLoader.DefaultIcon;
    public string HeaderText => $"{Model.Sport} | {Model.Title}";
    public Visibility HotVisibility => Model.IsHot ? Visibility.Visible : Visibility.Collapsed;
    public EventLifecycleStatus Lifecycle => Model.ComputeStatus(DateTimeOffset.UtcNow);
    public Visibility LiveBadgeVisibility => Lifecycle == EventLifecycleStatus.Live ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TimeVisibility => Lifecycle == EventLifecycleStatus.Live ? Visibility.Collapsed : Visibility.Visible;
    public string DisplayTime => Model.FormatLocalStart().LocalTime;
    public string DisplayDate => Model.FormatLocalStart().LocalDate;
    public string StatusText => Model.FormatStatusText(DateTimeOffset.UtcNow);
}

public sealed class CategoryCardVm
{
    public required CategoryItem Model { get; init; }
    public ImageSource Image { get; set; } = ImageLoader.DefaultIcon;
}

public sealed class ChannelCardVm
{
    public required ChannelItem Model { get; init; }
    public ImageSource Logo { get; set; } = ImageLoader.DefaultIcon;
    public Brush StarBrush => Model.IsFavorite
        ? (Brush)Application.Current.FindResource("SandstormBrush")
        : (Brush)Application.Current.FindResource("Gray40Brush");
}

public partial class MainWindow : Window
{
    private enum ActiveSection
    {
        Events,
        Sports,
        Categories,
        Channels,
        Playlists,
        NetworkStream,
        Highlights,
        Favorites
    }

    private ActiveSection _section = ActiveSection.Events;
    private ActiveSection _returnSection = ActiveSection.Events;
    private bool _drawerOpen = true;
    private bool _isInitializing = true;

    private readonly List<LiveEventItem> _allEvents = new();
    private readonly List<CategoryItem> _allCategories = new();
    private readonly List<ChannelItem> _sportsChannels = new();
    private readonly List<ChannelItem> _allChannels = new();
    private readonly List<string> _channelGroups = new();
    private readonly List<HighlightItem> _allHighlights = new();
    private readonly Dictionary<string, string> _eventCatIcons = new(StringComparer.OrdinalIgnoreCase);

    private string _selectedSport = "All";
    private EventLifecycleStatus? _selectedLifecycleFilter;
    private string _selectedGroup = "All";
    private PlaylistEntry? _activePlaylist;
    private CategoryItem? _activeCategory;

    private readonly DispatcherTimer _countdownTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public MainWindow()
    {
        InitializeComponent();

        NsUaCombo.ItemsSource = StreamHeaderParser.UserAgentPresets.Keys.ToList();
        NsUaCombo.SelectedItem = "Default";

        _countdownTimer.Tick += (_, _) =>
        {
            if (_section == ActiveSection.Events && _allEvents.Count > 0)
                RenderEvents();
        };
        _countdownTimer.Start();

        _isInitializing = false;
        Loaded += async (_, _) => await InitializeViewsAsync();
    }

    private async Task InitializeViewsAsync()
    {
        UpdateBackendBadge();
        await LoadRemoteFeedsAsync();
        LoadPlaylists();
        LoadFavorites();
        LoadNsHistory();
        ShowSection(ActiveSection.Events);
    }

    private void UpdateBackendBadge()
    {
        if (App.CurrentApp.Config.IsBackendConnected)
        {
            BackendStatusText.Text = "Backend Connected";
            EventsAnnouncementText.Text = string.IsNullOrWhiteSpace(App.CurrentApp.Config.MessageBanner)
                ? "Connected to CricZ feed."
                : App.CurrentApp.Config.MessageBanner;
        }
        else
        {
            BackendStatusText.Text = "Local / IPTV Mode";
            EventsAnnouncementText.Text = "Remote backend unreachable — Playlists, Xtream Codes, Favourites & Network Streams are active.";
        }
    }

    private async Task LoadRemoteFeedsAsync()
    {
        _allEvents.Clear();
        _allCategories.Clear();
        _allHighlights.Clear();
        _sportsChannels.Clear();
        _eventCatIcons.Clear();

        var apiHost = App.CurrentApp.Settings.ApiHost.Trim();
        var customFeed = App.CurrentApp.Settings.CustomFeedUrl;
        if (!string.IsNullOrWhiteSpace(customFeed))
        {
            var resp = await App.CurrentApp.FeedClient.GetTextAsync(customFeed);
            if (resp.IsSuccess && !string.IsNullOrWhiteSpace(resp.Data))
            {
                TryParseCombinedOrTypedFeed(resp.Data);
            }
        }
        else
        {
            if (!App.CurrentApp.Config.IsBackendConnected)
            {
                var appUrl = AppConfig.ResolveEndpointUrl(apiHost, "app.txt");
                var appResp = await App.CurrentApp.FeedClient.GetTextAsync(appUrl);
                if (appResp.IsSuccess && !string.IsNullOrWhiteSpace(appResp.Data))
                {
                    try
                    {
                        App.CurrentApp.Config = JsonFeedParser.ParseAppConfig(appResp.Data, apiHost);
                    }
                    catch { }
                }
            }

            if (App.CurrentApp.Config.IsBackendConnected)
            {
                var evCatsTask = App.CurrentApp.FeedClient.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, "event_cats.txt"));
                var eventsTask = App.CurrentApp.FeedClient.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, "events.txt"));
                var catsTask = App.CurrentApp.FeedClient.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, "categories.txt"));
                var hlTask = App.CurrentApp.FeedClient.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, "highlights.txt"));

                var sportsSlug = App.CurrentApp.Config.SportsSlug;
                Task<Core.Services.FeedResult<string>>? sportsTask = !string.IsNullOrWhiteSpace(sportsSlug)
                    ? App.CurrentApp.FeedClient.GetTextAsync(AppConfig.ResolveEndpointUrl(apiHost, sportsSlug))
                    : null;

                if (sportsTask != null)
                    await Task.WhenAll(evCatsTask, eventsTask, catsTask, hlTask, sportsTask);
                else
                    await Task.WhenAll(evCatsTask, eventsTask, catsTask, hlTask);

                if (evCatsTask.Result.IsSuccess && !string.IsNullOrWhiteSpace(evCatsTask.Result.Data))
                {
                    try
                    {
                        foreach (var kv in JsonFeedParser.ParseEventCategoryIcons(evCatsTask.Result.Data))
                            _eventCatIcons[kv.Key] = kv.Value;
                    }
                    catch { }
                }

                if (eventsTask.Result.IsSuccess && !string.IsNullOrWhiteSpace(eventsTask.Result.Data))
                {
                    try { _allEvents.AddRange(JsonFeedParser.ParseEvents(eventsTask.Result.Data)); } catch { }
                }

                if (catsTask.Result.IsSuccess && !string.IsNullOrWhiteSpace(catsTask.Result.Data))
                {
                    try { _allCategories.AddRange(JsonFeedParser.ParseCategories(catsTask.Result.Data)); } catch { }
                }

                if (hlTask.Result.IsSuccess && !string.IsNullOrWhiteSpace(hlTask.Result.Data))
                {
                    try { _allHighlights.AddRange(JsonFeedParser.ParseHighlights(hlTask.Result.Data)); } catch { }
                }

                if (sportsTask != null && sportsTask.Result.IsSuccess && !string.IsNullOrWhiteSpace(sportsTask.Result.Data))
                {
                    try { _sportsChannels.AddRange(JsonFeedParser.ParseChannels(sportsTask.Result.Data, "Sports")); } catch { }
                }
            }
        }

        UpdateBackendBadge();
        RenderEvents();
        RenderCategories();
        RenderHighlights();
        if (_section == ActiveSection.Sports)
        {
            ShowSportsChannels();
        }
    }

    private void TryParseCombinedOrTypedFeed(string json)
    {
        try
        {
            var trimmed = json.TrimStart();
            if (trimmed.StartsWith('#'))
            {
                // Treat as M3U playlist feed
                var m3u = M3uParser.Parse(json, "Custom Feed");
                _allChannels.Clear();
                _allChannels.AddRange(m3u.Channels);
                return;
            }

            if (trimmed.StartsWith('['))
            {
                var events = JsonFeedParser.ParseEvents(json);
                if (events.Count > 0 && !string.IsNullOrWhiteSpace(events[0].TeamAName))
                {
                    _allEvents.AddRange(events);
                    return;
                }
                var cats = JsonFeedParser.ParseCategories(json);
                _allCategories.AddRange(cats);
            }
        }
        catch { }
    }

    private void ShowSection(ActiveSection section, string? customTitle = null)
    {
        _section = section;
        if (section == ActiveSection.Sports)
        {
            ShowSportsChannels();
        }

        EventsView.Visibility = section == ActiveSection.Events ? Visibility.Visible : Visibility.Collapsed;
        CategoriesView.Visibility = section == ActiveSection.Categories ? Visibility.Visible : Visibility.Collapsed;
        ChannelsView.Visibility = (section == ActiveSection.Channels || section == ActiveSection.Sports) ? Visibility.Visible : Visibility.Collapsed;
        PlaylistsView.Visibility = section == ActiveSection.Playlists ? Visibility.Visible : Visibility.Collapsed;
        NetworkStreamView.Visibility = section == ActiveSection.NetworkStream ? Visibility.Visible : Visibility.Collapsed;
        HighlightsView.Visibility = section == ActiveSection.Highlights ? Visibility.Visible : Visibility.Collapsed;
        FavoritesView.Visibility = section == ActiveSection.Favorites ? Visibility.Visible : Visibility.Collapsed;

        var isSubPage = section is ActiveSection.Channels or ActiveSection.Favorites or ActiveSection.Playlists or ActiveSection.NetworkStream or ActiveSection.Highlights;
        MenuOrBackPath.Data = (Geometry)FindResource(isSubPage ? "GeoBack" : "GeoMenu");

        ToolbarTitle.Text = customTitle ?? section switch
        {
            ActiveSection.Events => "CricZ TV",
            ActiveSection.Sports => "Sports",
            ActiveSection.Categories => "Categories",
            ActiveSection.Channels => _activePlaylist?.Title ?? _activeCategory?.Name ?? "Channels",
            ActiveSection.Playlists => "Playlists/IPTV",
            ActiveSection.NetworkStream => "Network Stream",
            ActiveSection.Highlights => "Highlights",
            ActiveSection.Favorites => "Favourite Channels",
            _ => "CricZ TV"
        };
    }

    private void ShowSportsChannels()
    {
        _activeCategory = null;
        _activePlaylist = null;
        _allChannels.Clear();
        _channelGroups.Clear();
        _selectedGroup = "All";
        _allChannels.AddRange(_sportsChannels);
        SyncFavoritesFlags();
        RenderChannels();
    }

    // --- Events Rendering ---

    private async void RenderEvents()
    {
        var query = SearchBox.Text.Trim();
        var now = DateTimeOffset.UtcNow;

        var bySport = string.Equals(_selectedSport, "All", StringComparison.OrdinalIgnoreCase)
            ? _allEvents
            : _allEvents.Where(e => string.Equals(e.Sport.Trim(), _selectedSport, StringComparison.OrdinalIgnoreCase)).ToList();

        var liveCount = bySport.Count(e => e.ComputeStatus(now) == EventLifecycleStatus.Live);
        var upCount = bySport.Count(e => e.ComputeStatus(now) == EventLifecycleStatus.Upcoming);
        var finCount = bySport.Count(e => e.ComputeStatus(now) == EventLifecycleStatus.Finished);

        ChipAll.Content = $"All ({bySport.Count})";
        ChipLive.Content = $"Live ({liveCount})";
        ChipUpcoming.Content = $"Upcoming ({upCount})";
        ChipFinished.Content = $"Finished ({finCount})";

        var badges = new List<SportBadgeItem>
        {
            new() { SportName = "All", TotalCount = _allEvents.Count }
        };
        var sportPriority = new[]
        {
            "All", "Cricket", "Football", "Tennis", "Basketball", "Motorsport", "UFC", "Boxing", "American football", "Baseball"
        };
        var groupedBadges = _allEvents
            .GroupBy(e => e.Sport.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new SportBadgeItem
            {
                SportName = g.Key,
                IconUrl = _eventCatIcons.GetValueOrDefault(g.Key, string.Empty),
                TotalCount = g.Count()
            })
            .OrderBy(b =>
            {
                var idx = Array.FindIndex(sportPriority, s => s.Equals(b.SportName, StringComparison.OrdinalIgnoreCase));
                return idx >= 0 ? idx : int.MaxValue;
            })
            .ThenBy(b => b.SportName, StringComparer.OrdinalIgnoreCase);
        badges.AddRange(groupedBadges);
        SportBadgesControl.ItemsSource = badges;

        // Match ub.k.U() ordering in Android APK:
        // 0 = Live + Hot, 1 = Live (chrono), 2 = Upcoming + Hot (<=24h), 3 = Upcoming (soonest first), 4 = Finished
        IEnumerable<LiveEventItem> filtered = bySport;
        if (_selectedLifecycleFilter.HasValue)
            filtered = filtered.Where(e => e.ComputeStatus(now) == _selectedLifecycleFilter.Value);

        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(e =>
                e.TeamAName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.TeamBName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Sport.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Title.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        filtered = filtered
            .OrderBy(e =>
            {
                var st = e.ComputeStatus(now);
                return st switch
                {
                    EventLifecycleStatus.Live => e.IsHot ? 0 : 1,
                    EventLifecycleStatus.Upcoming => (e.IsHot && e.IsWithinNext24Hours(now)) ? 2 : 3,
                    _ => 4
                };
            })
            .ThenBy(e => e.GetStartUtc() ?? DateTime.MaxValue);

        var vms = filtered.Select(e => new EventCardVm { Model = e }).ToList();
        EventsItemsControl.ItemsSource = vms;
        NoEventsPanel.Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var vm in vms)
        {
            vm.EventLogo = await ImageLoader.LoadAsync(vm.Model.EventLogoUrl);
            vm.TeamAFlag = await ImageLoader.LoadAsync(vm.Model.TeamAFlagUrl);
            vm.TeamBFlag = await ImageLoader.LoadAsync(vm.Model.TeamBFlagUrl);
        }
    }

    private void SportBadge_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string sport)
        {
            _selectedSport = sport;
            RenderEvents();
        }
    }

    private void EventChip_Checked(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (sender == ChipLive) _selectedLifecycleFilter = EventLifecycleStatus.Live;
        else if (sender == ChipUpcoming) _selectedLifecycleFilter = EventLifecycleStatus.Upcoming;
        else if (sender == ChipFinished) _selectedLifecycleFilter = EventLifecycleStatus.Finished;
        else _selectedLifecycleFilter = null;

        RenderEvents();
    }

    private async void EventCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is LiveEventItem ev)
        {
            var title = string.IsNullOrWhiteSpace(ev.TeamBName)
                ? (string.IsNullOrWhiteSpace(ev.TeamAName) ? ev.Title : ev.TeamAName)
                : $"{ev.TeamAName} vs {ev.TeamBName}";
            await PlayResolvedItemAsync(title, ev.StreamUrl, ev.LinksEndpoint, ev.LinkNames, null, ev);
        }
    }

    // --- Categories Rendering ---

    private async void RenderCategories()
    {
        var q = SearchBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _allCategories
            : _allCategories.Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var vms = filtered.Select(c => new CategoryCardVm { Model = c }).ToList();
        CategoriesItemsControl.ItemsSource = vms;
        NoCategoriesPanel.Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var vm in vms)
            vm.Image = await ImageLoader.LoadAsync(vm.Model.ImageUrl);
    }

    private async void CategoryCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is CategoryItem cat)
        {
            _activeCategory = cat;
            _activePlaylist = null;
            _returnSection = _section;
            ShowSection(ActiveSection.Channels, cat.Name);
            var resolved = AppConfig.ResolveEndpointUrl(App.CurrentApp.Settings.ApiHost, cat.EndpointOrUrl);
            await LoadChannelsFromUrlAsync(resolved, cat.Name, cat.SourceType);
        }
    }

    // --- Channels Rendering ---

    private async Task LoadChannelsFromUrlAsync(string urlOrPath, string title, string sourceType)
    {
        _allChannels.Clear();
        _channelGroups.Clear();
        _selectedGroup = "All";

        var resp = await App.CurrentApp.FeedClient.GetTextAsync(urlOrPath);
        if (resp.IsSuccess && !string.IsNullOrWhiteSpace(resp.Data))
        {
            if (string.Equals(sourceType, "m3u", StringComparison.OrdinalIgnoreCase) ||
                resp.Data.TrimStart().StartsWith('#'))
            {
                var parsed = M3uParser.Parse(resp.Data, title);
                _allChannels.AddRange(parsed.Channels);
                _channelGroups.Add("All");
                _channelGroups.AddRange(parsed.Groups);
            }
            else
            {
                try
                {
                    _allChannels.AddRange(JsonFeedParser.ParseChannels(resp.Data, title));
                }
                catch { }
            }
        }
        else if (!string.IsNullOrWhiteSpace(resp.ErrorMessage))
        {
            MessageBox.Show(this, $"Could not load '{title}':\n{resp.ErrorMessage}", "CricZ TV",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        SyncFavoritesFlags();
        RenderChannels();
    }

    private void SyncFavoritesFlags()
    {
        foreach (var ch in _allChannels)
        {
            var favKey = !string.IsNullOrWhiteSpace(ch.StreamUrl) ? ch.StreamUrl : ch.LinksEndpoint;
            ch.IsFavorite = App.CurrentApp.Database.IsFavorite(favKey);
        }
    }

    private async void RenderChannels()
    {
        if (_channelGroups.Count > 1)
        {
            GroupTabsControl.ItemsSource = _channelGroups;
            ChannelGroupsBar.Visibility = Visibility.Visible;
        }
        else
        {
            ChannelGroupsBar.Visibility = Visibility.Collapsed;
        }

        var q = SearchBox.Text.Trim();
        IEnumerable<ChannelItem> filtered = _allChannels;
        if (!string.Equals(_selectedGroup, "All", StringComparison.OrdinalIgnoreCase))
            filtered = filtered.Where(c => string.Equals(c.GroupTitle, _selectedGroup, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(q))
            filtered = filtered.Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase));

        var vms = filtered.Select(c => new ChannelCardVm { Model = c }).ToList();
        ChannelsItemsControl.ItemsSource = vms;
        NoChannelsText.Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var vm in vms.Take(120))
            vm.Logo = await ImageLoader.LoadAsync(vm.Model.LogoUrl);
    }

    private void GroupTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string grp)
        {
            _selectedGroup = grp;
            RenderChannels();
        }
    }

    private void ChooseGroup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ChooseGroupDialog(_channelGroups, _selectedGroup) { Owner = this };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.SelectedGroup))
        {
            _selectedGroup = dlg.SelectedGroup;
            RenderChannels();
        }
    }

    private async void ChannelCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindParentButton(dep) != null)
            return;

        if (sender is FrameworkElement fe && fe.Tag is ChannelItem ch)
        {
            var linksEp = ch.LinksEndpoint;
            var fallback = ch.StreamUrl;
            if (string.IsNullOrWhiteSpace(linksEp) &&
                (fallback.StartsWith("pro/", StringComparison.OrdinalIgnoreCase) ||
                 fallback.StartsWith("prohighighlts/", StringComparison.OrdinalIgnoreCase)))
            {
                linksEp = fallback;
                fallback = string.Empty;
            }

            if (ch.IsPlaylist && !string.IsNullOrWhiteSpace(linksEp))
            {
                _returnSection = _section;
                ShowSection(ActiveSection.Channels, ch.Name);
                var resolved = AppConfig.ResolveEndpointUrl(App.CurrentApp.Settings.ApiHost, linksEp);
                await LoadChannelsFromUrlAsync(resolved, ch.Name, "custom");
                return;
            }

            await PlayResolvedItemAsync(ch.Name, fallback, linksEp, ch.LinkNames, ch.LinkObjects, null, _allChannels);
        }
    }

    private static Button? FindParentButton(DependencyObject obj)
    {
        var cur = obj;
        while (cur != null)
        {
            if (cur is Button b) return b;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private void ToggleFavoriteCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is ChannelItem ch)
        {
            App.CurrentApp.Database.ToggleFavorite(ch);
            RenderChannels();
            LoadFavorites();
        }
        e.Handled = true;
    }

    private async Task PlayResolvedItemAsync(
        string title,
        string fallbackStreamUrl,
        string linksEndpoint,
        IReadOnlyList<string>? linkNames = null,
        IReadOnlyList<StreamLinkItem>? preloadedLinks = null,
        LiveEventItem? ev = null,
        IReadOnlyList<ChannelItem>? relatedChannels = null)
    {
        List<StreamLinkItem> links = preloadedLinks != null ? new List<StreamLinkItem>(preloadedLinks) : new();

        if (links.Count == 0 && !string.IsNullOrWhiteSpace(linksEndpoint))
        {
            var resolved = AppConfig.ResolveEndpointUrl(App.CurrentApp.Settings.ApiHost, linksEndpoint);
            var resp = await App.CurrentApp.FeedClient.GetTextAsync(resolved);
            if (resp.IsSuccess && !string.IsNullOrWhiteSpace(resp.Data))
            {
                try
                {
                    links = JsonFeedParser.ParseStreamLinks(resp.Data);
                }
                catch { }
            }
            else if (!string.IsNullOrWhiteSpace(resp.ErrorMessage))
            {
                MessageBox.Show(this, $"Could not fetch stream links for '{title}':\n{resp.ErrorMessage}", "CricZ TV",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        if (links.Count > 1)
        {
            var dlg = new LinksDialog(links) { Owner = this };
            if (dlg.ShowDialog() != true || dlg.SelectedLink == null) return;
            var chosenUrl = NormalizeLinkUrl(dlg.SelectedLink);
            App.CurrentApp.LaunchPlayer(title, chosenUrl, links.Select(l => l.DisplayLabel).ToList(), ev, relatedChannels, links);
            return;
        }

        if (links.Count == 1)
        {
            var chosenUrl = NormalizeLinkUrl(links[0]);
            App.CurrentApp.LaunchPlayer(title, chosenUrl, new[] { links[0].DisplayLabel }, ev, relatedChannels, links);
            return;
        }

        if (!string.IsNullOrWhiteSpace(fallbackStreamUrl))
        {
            if (linkNames != null && linkNames.Count > 1)
            {
                var dlg = new LinksDialog(linkNames) { Owner = this };
                if (dlg.ShowDialog() != true) return;
            }
            App.CurrentApp.LaunchPlayer(title, fallbackStreamUrl, linkNames, ev, relatedChannels);
            return;
        }

        MessageBox.Show(this, $"No playable stream links are currently available for '{title}'.", "CricZ TV",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static string NormalizeLinkUrl(StreamLinkItem link)
    {
        if (string.IsNullOrWhiteSpace(link.Url)) return string.Empty;
        if (!string.IsNullOrWhiteSpace(link.UserAgent) && !link.Url.Contains('|'))
        {
            return StreamHeaderParser.BuildPipeUrl(link.Url, link.UserAgent, link.Cookie, link.Referer, link.Origin);
        }
        return link.Url;
    }

    // --- Playlists / IPTV ---

    private void LoadPlaylists()
    {
        var q = SearchBox.Text.Trim();
        var items = App.CurrentApp.Database.GetPlaylists();
        if (!string.IsNullOrEmpty(q))
            items = items.Where(p => p.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        PlaylistsItemsControl.ItemsSource = items;
        NoPlaylistsPanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddPlaylistFab_Click(object sender, RoutedEventArgs e)
    {
        PlaylistAddMenu.PlacementTarget = AddPlaylistFab;
        PlaylistAddMenu.IsOpen = true;
    }

    private void AddXtream_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AddPlaylistDialog("Add Xtream Codes", isXtream: true) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            App.CurrentApp.Database.AddPlaylist(dlg.ResultEntry);
            LoadPlaylists();
        }
    }

    private void AddFromUrl_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AddPlaylistDialog("Add Playlist From URL") { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            App.CurrentApp.Database.AddPlaylist(dlg.ResultEntry);
            LoadPlaylists();
        }
    }

    private void PickPlaylistFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AddPlaylistDialog("Pick Playlist File", isFileMode: true) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            App.CurrentApp.Database.AddPlaylist(dlg.ResultEntry);
            LoadPlaylists();
        }
    }

    private async void PlaylistCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindParentButton(dep) != null)
            return;

        if (sender is FrameworkElement fe && fe.Tag is PlaylistEntry entry)
        {
            _activePlaylist = entry;
            _activeCategory = null;
            _returnSection = ActiveSection.Playlists;
            ShowSection(ActiveSection.Channels, entry.Title);

            if (entry.IsXtream)
            {
                _allChannels.Clear();
                _channelGroups.Clear();
                var res = await App.CurrentApp.XtreamClient.FetchLiveChannelsAsync(entry);
                if (res.IsSuccess && res.Data != null)
                {
                    _allChannels.AddRange(res.Data.Channels);
                    _channelGroups.Add("All");
                    _channelGroups.AddRange(res.Data.Groups);
                }
                else
                {
                    MessageBox.Show(this, $"Xtream playlist error:\n{res.ErrorMessage}", "CricZ TV",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                SyncFavoritesFlags();
                RenderChannels();
            }
            else
            {
                await LoadChannelsFromUrlAsync(entry.UrlOrPath, entry.Title, "m3u");
            }
        }
    }

    private void EditPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is PlaylistEntry entry)
        {
            var dlg = new AddPlaylistDialog("Edit Playlist Details", existing: entry) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                App.CurrentApp.Database.UpdatePlaylist(dlg.ResultEntry);
                LoadPlaylists();
            }
        }
        e.Handled = true;
    }

    private void DeletePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is PlaylistEntry entry)
        {
            App.CurrentApp.Database.DeletePlaylist(entry.Id);
            LoadPlaylists();
        }
        e.Handled = true;
    }

    // --- Favourites ---

    private async void LoadFavorites()
    {
        var q = SearchBox.Text.Trim();
        var favs = App.CurrentApp.Database.GetFavorites();
        if (!string.IsNullOrEmpty(q))
            favs = favs.Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var vms = favs.Select(c => new ChannelCardVm { Model = c }).ToList();
        FavoritesItemsControl.ItemsSource = vms;
        NoFavoritesText.Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var vm in vms)
            vm.Logo = await ImageLoader.LoadAsync(vm.Model.LogoUrl);
    }

    // --- Network Stream ---

    private void LoadNsHistory()
    {
        NsHistoryList.ItemsSource = App.CurrentApp.Database.GetNetworkStreamHistory();
    }

    private void NsUaCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NsCustomUaPanel == null) return;
        var selected = NsUaCombo.SelectedItem as string;
        NsCustomUaPanel.Visibility = string.Equals(selected, "Custom", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void NsPasteUrl_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
                NsUrlBox.Text = Clipboard.GetText().Trim();
        }
        catch { }
    }

    private void NsPlay_Click(object sender, RoutedEventArgs e)
    {
        var rawUrl = NsUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            MessageBox.Show(this, "Enter a stream URL to play.", "Network Stream",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var preset = NsUaCombo.SelectedItem as string ?? "Default";
        var ua = string.Equals(preset, "Custom", StringComparison.OrdinalIgnoreCase)
            ? NsCustomUaBox.Text.Trim()
            : StreamHeaderParser.UserAgentPresets.GetValueOrDefault(preset, string.Empty);

        var cookie = NsCookieBox.Text.Trim();
        var referer = NsRefererBox.Text.Trim();
        var origin = NsOriginBox.Text.Trim();
        var drmLic = NsDrmBox.Text.Trim();
        var title = string.IsNullOrWhiteSpace(NsTitleBox.Text) ? "Network Stream" : NsTitleBox.Text.Trim();

        var req = new NetworkStreamRequest
        {
            Title = title,
            StreamUrl = rawUrl,
            Cookie = cookie,
            Referer = referer,
            Origin = origin,
            UserAgent = ua,
            UserAgentPreset = preset,
            DrmType = NsDrmCombo.SelectedIndex,
            DrmLicense = drmLic
        };
        App.CurrentApp.Database.SaveNetworkStream(req);
        LoadNsHistory();

        var pipeUrl = StreamHeaderParser.BuildPipeUrl(
            rawUrl,
            string.IsNullOrWhiteSpace(ua) ? null : ua,
            string.IsNullOrWhiteSpace(cookie) ? null : cookie,
            string.IsNullOrWhiteSpace(referer) ? null : referer,
            string.IsNullOrWhiteSpace(origin) ? null : origin);

        var singleLink = new StreamLinkItem
        {
            Label = title,
            Url = pipeUrl,
            UserAgent = string.IsNullOrWhiteSpace(ua) ? null : ua,
            Cookie = string.IsNullOrWhiteSpace(cookie) ? null : cookie,
            Referer = string.IsNullOrWhiteSpace(referer) ? null : referer,
            Origin = string.IsNullOrWhiteSpace(origin) ? null : origin,
            DrmType = NsDrmCombo.SelectedIndex,
            DrmLicense = string.IsNullOrWhiteSpace(drmLic) ? null : drmLic,
            UseHeaders = !string.IsNullOrWhiteSpace(ua) || !string.IsNullOrWhiteSpace(cookie) ||
                         !string.IsNullOrWhiteSpace(referer) || !string.IsNullOrWhiteSpace(origin)
        };

        App.CurrentApp.LaunchPlayer(title, pipeUrl, new[] { title }, null, null, new[] { singleLink });
    }

    private void NsHistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NsHistoryList.SelectedItem is NetworkStreamRequest item)
        {
            NsTitleBox.Text = item.Title;
            NsUrlBox.Text = item.StreamUrl;
            NsCookieBox.Text = item.Cookie;
            NsRefererBox.Text = item.Referer;
            NsOriginBox.Text = item.Origin;
            NsDrmBox.Text = item.DrmLicense;
            NsDrmCombo.SelectedIndex = Math.Clamp(item.DrmType, 0, 2);
            NsUaCombo.SelectedItem = StreamHeaderParser.UserAgentPresets.ContainsKey(item.UserAgentPreset)
                ? item.UserAgentPreset
                : "Default";
            NsCustomUaBox.Text = item.UserAgent;
        }
    }

    private void DeleteNsHistory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is NetworkStreamRequest item)
        {
            App.CurrentApp.Database.DeleteNetworkStream(item.Id);
            LoadNsHistory();
        }
        e.Handled = true;
    }

    // --- Highlights ---

    private void RenderHighlights()
    {
        var q = SearchBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _allHighlights
            : _allHighlights.Where(h => h.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        HighlightsItemsControl.ItemsSource = filtered;
        NoHighlightsText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void HighlightCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is HighlightItem h)
        {
            var title = h.MatchSummary;
            await PlayResolvedItemAsync(title, h.StreamUrl, h.LinksEndpoint, h.LinkNames);
        }
    }

    // --- Navigation & Toolbar Actions ---

    private void MenuOrBack_Click(object sender, RoutedEventArgs e)
    {
        if (_section == ActiveSection.Channels)
        {
            ShowSection(_returnSection);
            return;
        }
        if (_section is ActiveSection.Favorites or ActiveSection.Playlists or ActiveSection.NetworkStream or ActiveSection.Highlights)
        {
            ShowSection(TabSports.IsChecked == true ? ActiveSection.Sports :
                        TabCategories.IsChecked == true ? ActiveSection.Categories : ActiveSection.Events);
            return;
        }

        _drawerOpen = !_drawerOpen;
        DrawerColumn.Width = _drawerOpen ? new GridLength(240) : new GridLength(0);
    }

    private void BottomTab_Checked(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (sender == TabSports) ShowSection(ActiveSection.Sports);
        else if (sender == TabCategories) ShowSection(ActiveSection.Categories);
        else ShowSection(ActiveSection.Events);
    }

    private void Favorites_Click(object sender, RoutedEventArgs e)
    {
        LoadFavorites();
        ShowSection(ActiveSection.Favorites);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        switch (_section)
        {
            case ActiveSection.Playlists:
                LoadPlaylists();
                break;
            case ActiveSection.Favorites:
                LoadFavorites();
                break;
            case ActiveSection.Channels when _activePlaylist != null:
                if (_activePlaylist.IsXtream)
                {
                    var res = await App.CurrentApp.XtreamClient.FetchLiveChannelsAsync(_activePlaylist);
                    if (res.IsSuccess && res.Data != null)
                    {
                        _allChannels.Clear();
                        _allChannels.AddRange(res.Data.Channels);
                        SyncFavoritesFlags();
                        RenderChannels();
                    }
                }
                else
                {
                    await LoadChannelsFromUrlAsync(_activePlaylist.UrlOrPath, _activePlaylist.Title, "m3u");
                }
                break;
            default:
                await LoadRemoteFeedsAsync();
                break;
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        switch (_section)
        {
            case ActiveSection.Events:
                RenderEvents();
                break;
            case ActiveSection.Categories:
                RenderCategories();
                break;
            case ActiveSection.Sports:
            case ActiveSection.Channels:
                RenderChannels();
                break;
            case ActiveSection.Playlists:
                LoadPlaylists();
                break;
            case ActiveSection.Highlights:
                RenderHighlights();
                break;
            case ActiveSection.Favorites:
                LoadFavorites();
                break;
        }
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e) => SearchBox.Clear();

    private void NavNetworkStream_Click(object sender, RoutedEventArgs e) => ShowSection(ActiveSection.NetworkStream);
    private void NavPlaylists_Click(object sender, RoutedEventArgs e) { LoadPlaylists(); ShowSection(ActiveSection.Playlists); }
    private void NavHighlights_Click(object sender, RoutedEventArgs e) { RenderHighlights(); ShowSection(ActiveSection.Highlights); }

    private void NavFloatingPlayer_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsDialogsWindow(SettingsDialogKind.FloatingPlayer, App.CurrentApp.Settings) { Owner = this };
        dlg.ShowDialog();
    }

    private void NavForceLowQuality_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsDialogsWindow(SettingsDialogKind.ForceLowQuality, App.CurrentApp.Settings) { Owner = this };
        dlg.ShowDialog();
    }

    private async void BackendSettings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsDialogsWindow(SettingsDialogKind.BackendFeed, App.CurrentApp.Settings) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            await LoadRemoteFeedsAsync();
            UpdateBackendBadge();
        }
    }

    private void NavCricketScore_Click(object sender, RoutedEventArgs e)
    {
        var url = App.CurrentApp.Config.CricketLiveUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            MessageBox.Show(this, "Cricket Score feed URL is provided by the remote backend, which is currently unavailable.",
                "Cricket Score", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        App.OpenExternalUrl(url);
    }

    private void NavFootballScore_Click(object sender, RoutedEventArgs e)
    {
        var url = App.CurrentApp.Config.FootballLiveUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            MessageBox.Show(this, "Football Score feed URL is provided by the remote backend, which is currently unavailable.",
                "Football Score", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        App.OpenExternalUrl(url);
    }

    private void NavTelegram_Click(object sender, RoutedEventArgs e) => App.OpenExternalUrl(App.CurrentApp.Config.TelegramUrl);
    private void NavWebsite_Click(object sender, RoutedEventArgs e) => App.OpenExternalUrl(App.CurrentApp.Config.WebUrl);
    private void NavExit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            Refresh_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _section == ActiveSection.Channels)
        {
            ShowSection(_returnSection);
            e.Handled = true;
        }
    }
}
