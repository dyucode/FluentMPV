using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;
using WinUIMpvPlayer.Core;

namespace WinUIMpvPlayer.UI;

/// <summary>
/// Modern two-pane Network Media Library (SMB / WebDAV / Emby & Jellyfin):
/// dedicated Add/Edit Source Wizard, Win32 SMB auto-share discovery & native FolderPicker,
/// clickable breadcrumbs, instant search, sort, Grid/Poster vs List view, Pin to Home,
/// and automatic sibling episode queueing.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "WinUI Window lifecycle disposes _engine, _thumbnailService, and _welcomeThumbs in MainWindow_Closed.")]
public sealed partial class MainWindow
{
    private IReadOnlyList<RemoteMediaItem> _currentRemoteItems = Array.Empty<RemoteMediaItem>();
    private List<RemoteMediaItem> _filteredRemoteItems = new();
    private bool _isRemoteGridView;
    private bool _userChoseRemoteViewMode;
    private NetworkServerType _wizardProtocol = NetworkServerType.SmbShare;
    private string? _editingServerId;

    private void OpenNetworkLibraryButton_Click(object sender, RoutedEventArgs e) => ToggleNetworkLibraryOverlay();
    private void CloseNetworkLibraryButton_Click(object sender, RoutedEventArgs e) => CloseNetworkLibraryOverlay();

    private void ToggleNetworkLibraryOverlay()
    {
        if (NetworkLibraryOverlay.Visibility == Visibility.Visible)
        {
            CloseNetworkLibraryOverlay();
            return;
        }

        CloseActivePopover();
        ApplyOverlayThemeHarmony();
        RefreshServerListUi();
        UpdateRemoteViewToggleVisuals();
        NetworkLibraryOverlay.Visibility = Visibility.Visible;
        ShowChrome(keepVisible: true);

        // Auto-open first saved server if none active yet
        if (_activeRemoteServer == null)
        {
            var allServers = _serverStore.GetAll();
            var first = allServers.Count > 0 ? allServers[0] : null;
            if (first != null)
            {
                ServerListView.SelectedItem = first;
                _ = ConnectAndBrowseServerAsync(first, null, first.Name, resetStack: true);
            }
            else
            {
                ShowRemoteEmptyState(
                    "\uE8CE",
                    "连接你的局域网 NAS 或媒体服务器",
                    "支持 SMB 一键选共享文件夹、输入主机名自动发现共享目录，以及 WebDAV、Emby / Jellyfin 零转码直连。",
                    showRetry: false,
                    showEdit: false,
                    showAdd: true);
            }
        }
    }

    private void CloseNetworkLibraryOverlay()
    {
        AddServerModal.Visibility = Visibility.Collapsed;
        NetworkLibraryOverlay.Visibility = Visibility.Collapsed;
        SyncOverlayLockWithController();
        ResetAutoHideTimer();
    }

    private void RefreshServerListUi()
    {
        var all = _serverStore.GetAll();
        ServerListView.ItemsSource = all;
        RebuildWelcomeSourcesList();
    }

    // =========================================================================
    // Add / Edit Source Wizard Modal
    // =========================================================================
    private void OpenAddServerModalButton_Click(object sender, RoutedEventArgs e)
    {
        OpenServerWizard(editProfile: null);
    }

    private void EditServerItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is NetworkServerProfile profile)
        {
            OpenServerWizard(editProfile: profile);
        }
    }

    private void EditActiveServerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeRemoteServer != null)
        {
            OpenServerWizard(editProfile: _activeRemoteServer);
        }
    }

    private void DeleteServerItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is NetworkServerProfile profile)
        {
            _serverStore.Remove(profile.Id);
            RefreshServerListUi();
            if (_activeRemoteServer?.Id == profile.Id)
            {
                _activeRemoteServer = null;
                _currentRemoteItems = Array.Empty<RemoteMediaItem>();
                _filteredRemoteItems.Clear();
                _remoteNavStack.Clear();
                RemoteItemsListView.ItemsSource = null;
                RemoteItemsGridView.ItemsSource = null;
                RebuildRemoteBreadcrumbs();
                PinCurrentFolderBtn.Visibility = Visibility.Collapsed;
                RemoteRefreshBtn.IsEnabled = false;
                ShowRemoteEmptyState("\uE74D", "已移除该网络来源", "可在左侧选择其他来源，或点击下方按钮添加新来源。", false, false, true);
            }
            ShowOsd("\uE74D", $"已移除来源：{profile.Name}");
        }
    }

    private void OpenServerWizard(NetworkServerProfile? editProfile)
    {
        _editingServerId = editProfile?.Id;
        AddServerModalTitle.Text = editProfile == null ? "添加网络来源" : "编辑网络来源";
        SaveServerBtn.Content = editProfile == null ? "保存并连接" : "保存更改";
        TestConnectionResultBorder.Visibility = Visibility.Collapsed;

        var proto = editProfile?.Type ?? NetworkServerType.SmbShare;
        SelectWizardProtocol(proto);

        NewServerNameBox.Text = editProfile?.Name ?? string.Empty;
        NewServerEndpointBox.Text = editProfile?.Endpoint ?? string.Empty;
        NewServerUserBox.Text = editProfile?.Username ?? string.Empty;
        NewServerSecretBox.Password = editProfile?.Secret ?? string.Empty;

        AddServerModal.Visibility = Visibility.Visible;
    }

    private void CloseAddServerModalButton_Click(object sender, RoutedEventArgs e)
    {
        AddServerModal.Visibility = Visibility.Collapsed;
    }

    private void SelectProtocolCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            var proto = tag switch
            {
                "webdav" => NetworkServerType.WebDav,
                "emby" => NetworkServerType.EmbyJellyfin,
                _ => NetworkServerType.SmbShare
            };
            SelectWizardProtocol(proto);
        }
    }

    private void SelectWizardProtocol(NetworkServerType proto)
    {
        _wizardProtocol = proto;
        TestConnectionResultBorder.Visibility = Visibility.Collapsed;

        var accent = (Brush)Application.Current.Resources["FmAccentBrush"];
        var normalBorder = (Brush)Application.Current.Resources["FmLineBrush"];
        var activeBg = new SolidColorBrush(Windows.UI.Color.FromArgb(32, 255, 255, 255));
        var idleBg = new SolidColorBrush(Windows.UI.Color.FromArgb(14, 255, 255, 255));

        void StyleCard(Button b, bool selected)
        {
            b.BorderThickness = new Thickness(selected ? 2 : 1);
            b.BorderBrush = selected ? accent : normalBorder;
            b.Background = selected ? activeBg : idleBg;
        }

        StyleCard(ProtoSmbBtn, proto == NetworkServerType.SmbShare);
        StyleCard(ProtoWebDavBtn, proto == NetworkServerType.WebDav);
        StyleCard(ProtoEmbyBtn, proto == NetworkServerType.EmbyJellyfin);

        BrowseSmbFolderBtn.Visibility = proto == NetworkServerType.SmbShare ? Visibility.Visible : Visibility.Collapsed;

        switch (proto)
        {
            case NetworkServerType.SmbShare:
                NewServerEndpointLabel.Text = "服务器主机名、IP 或共享路径";
                NewServerEndpointBox.PlaceholderText = @"danielyu 或 \\192.168.1.10\Movies";
                NewServerHintText.Text = "支持直接输主机名自动列出共享目录，或点右侧「浏览文件夹…」直接选取共享目录。";
                NewServerUserBox.Header = "用户名 (可选)";
                NewServerUserBox.PlaceholderText = "匿名共享可留空";
                NewServerSecretBox.Header = "密码 (可选)";
                NewServerSecretBox.PlaceholderText = "局域网共享密码";
                break;

            case NetworkServerType.WebDav:
                NewServerEndpointLabel.Text = "WebDAV 服务地址";
                NewServerEndpointBox.PlaceholderText = "https://nas:5244/dav";
                NewServerHintText.Text = "支持 Alist、群晖、飞牛 fnOS、威联通、极空间等标准 WebDAV 直链。";
                NewServerUserBox.Header = "用户名";
                NewServerUserBox.PlaceholderText = "WebDAV 账号";
                NewServerSecretBox.Header = "密码";
                NewServerSecretBox.PlaceholderText = "WebDAV 密码";
                break;

            case NetworkServerType.EmbyJellyfin:
                NewServerEndpointLabel.Text = "Emby / Jellyfin 服务器地址";
                NewServerEndpointBox.PlaceholderText = "http://192.168.1.10:8096";
                NewServerHintText.Text = "推荐直接填「用户名 + 密码」登录；也可留空用户名，在密码框直接填 API Key。";
                NewServerUserBox.Header = "用户名 (推荐)";
                NewServerUserBox.PlaceholderText = "Emby / Jellyfin 账号";
                NewServerSecretBox.Header = "密码 或 API Key";
                NewServerSecretBox.PlaceholderText = "登录密码（或 API Key）";
                break;
        }
    }

    private async void BrowseSmbFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, _hwnd);
            var folder = await picker.PickSingleFolderAsync();
            if (folder != null && !string.IsNullOrWhiteSpace(folder.Path))
            {
                NewServerEndpointBox.Text = folder.Path;
                if (string.IsNullOrWhiteSpace(NewServerNameBox.Text))
                {
                    NewServerNameBox.Text = folder.Name;
                }
                TestConnectionResultBorder.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("SMB FolderPicker failed", ex);
            ShowTestResultBanner(false, $"打开文件夹选择器失败：{ex.Message}");
        }
    }

    private NetworkServerProfile BuildProfileFromWizard()
    {
        var rawEndpoint = (NewServerEndpointBox.Text ?? string.Empty).Trim();
        var endpoint = _wizardProtocol == NetworkServerType.SmbShare
            ? NetworkLibraryService.NormalizeSmbEndpoint(rawEndpoint)
            : rawEndpoint;

        var defaultName = _wizardProtocol == NetworkServerType.SmbShare
            ? Path.GetFileName(endpoint.TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : endpoint.TrimStart('\\')
            : endpoint;

        var profile = new NetworkServerProfile
        {
            Id = _editingServerId ?? Guid.NewGuid().ToString("N"),
            Name = string.IsNullOrWhiteSpace(NewServerNameBox.Text) ? defaultName : NewServerNameBox.Text.Trim(),
            Type = _wizardProtocol,
            Endpoint = endpoint,
            Username = (NewServerUserBox.Text ?? string.Empty).Trim(),
            Secret = NewServerSecretBox.Password ?? string.Empty
        };
        return profile;
    }

    private async void TestServerConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        var profile = BuildProfileFromWizard();
        if (string.IsNullOrWhiteSpace(profile.Endpoint))
        {
            ShowTestResultBanner(false, "请先填写服务器地址或共享路径。");
            return;
        }

        TestConnectionBtn.IsEnabled = false;
        SaveServerBtn.IsEnabled = false;
        ShowTestResultBanner(true, "正在测试连接…", neutral: true);

        try
        {
            var res = await NetworkLibraryService.TestConnectionAsync(profile);
            ShowTestResultBanner(res.Success, res.Message);
        }
        finally
        {
            TestConnectionBtn.IsEnabled = true;
            SaveServerBtn.IsEnabled = true;
        }
    }

    private void ShowTestResultBanner(bool ok, string message, bool neutral = false)
    {
        TestConnectionResultBorder.Visibility = Visibility.Visible;
        if (neutral)
        {
            TestConnectionResultBorder.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(24, 255, 255, 255));
            TestConnectionResultText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 255, 255, 255));
        }
        else if (ok)
        {
            TestConnectionResultBorder.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(36, 74, 222, 128));
            TestConnectionResultText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 134, 239, 172));
        }
        else
        {
            TestConnectionResultBorder.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(36, 248, 113, 113));
            TestConnectionResultText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 252, 165, 165));
        }
        TestConnectionResultText.Text = message;
    }

    private async void AddServerButton_Click(object sender, RoutedEventArgs e)
    {
        var profile = BuildProfileFromWizard();
        if (string.IsNullOrWhiteSpace(profile.Endpoint))
        {
            ShowTestResultBanner(false, "请先填写服务器地址或点击「浏览文件夹…」。");
            return;
        }

        _serverStore.AddOrUpdate(profile);
        RefreshServerListUi();
        AddServerModal.Visibility = Visibility.Collapsed;

        await ConnectAndBrowseServerAsync(profile, null, profile.Name, resetStack: true);
    }

    // =========================================================================
    // Two-Pane Browser: Navigation, Breadcrumbs, Search, Sort, View & Playback
    // =========================================================================
    private async void ServerListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is NetworkServerProfile profile)
        {
            await ConnectAndBrowseServerAsync(profile, null, profile.Name, resetStack: true);
        }
    }

    private async void RemoteRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeRemoteServer == null || _remoteNavStack.Count == 0) return;
        var top = _remoteNavStack.Pop();
        await ConnectAndBrowseServerAsync(_activeRemoteServer, top.Key, top.Label, resetStack: false);
    }

    private async void RemoteBackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeRemoteServer == null || _remoteNavStack.Count <= 1) return;
        _remoteNavStack.Pop();
        var prev = _remoteNavStack.Pop();
        await ConnectAndBrowseServerAsync(_activeRemoteServer, prev.Key, prev.Label, resetStack: false);
    }

    private void PinCurrentFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeRemoteServer == null || _remoteNavStack.Count <= 1) return;
        var current = _remoteNavStack.Peek();
        if (string.IsNullOrWhiteSpace(current.Key)) return;

        var pinned = new NetworkServerProfile
        {
            Name = current.Label,
            Type = _activeRemoteServer.Type,
            Endpoint = _activeRemoteServer.Type == NetworkServerType.EmbyJellyfin
                ? _activeRemoteServer.Endpoint
                : current.Key,
            Username = _activeRemoteServer.Username,
            Secret = _activeRemoteServer.Secret,
            UserId = _activeRemoteServer.UserId,
            AccessToken = _activeRemoteServer.AccessToken
        };

        _serverStore.AddOrUpdate(pinned);
        RefreshServerListUi();
        ShowOsd("\uE718", $"已收藏「{pinned.Name}」到首页来源");
    }

    private void RemoteSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyRemoteFilterAndSort();

    private void RemoteSortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isConstructed) return;
        ApplyRemoteFilterAndSort();
    }

    private void RemoteViewList_Click(object sender, RoutedEventArgs e)
    {
        _userChoseRemoteViewMode = true;
        _isRemoteGridView = false;
        UpdateRemoteViewToggleVisuals();
        ApplyRemoteFilterAndSort();
    }

    private void RemoteViewGrid_Click(object sender, RoutedEventArgs e)
    {
        _userChoseRemoteViewMode = true;
        _isRemoteGridView = true;
        UpdateRemoteViewToggleVisuals();
        ApplyRemoteFilterAndSort();
    }

    private void UpdateRemoteViewToggleVisuals()
    {
        var accent = (Brush)Application.Current.Resources["FmAccentBrush"];
        var normal = (Brush)Application.Current.Resources["FmLineBrush"];
        RemoteViewListBtn.BorderBrush = !_isRemoteGridView ? accent : normal;
        RemoteViewGridBtn.BorderBrush = _isRemoteGridView ? accent : normal;
    }

    private async Task ConnectAndBrowseServerAsync(NetworkServerProfile server, string? pathOrParentId, string label, bool resetStack)
    {
        _activeRemoteServer = server;
        if (resetStack)
        {
            _remoteNavStack.Clear();
            RemoteSearchBox.Text = string.Empty;
        }
        _remoteNavStack.Push((pathOrParentId, label));
        RemoteBackBtn.IsEnabled = _remoteNavStack.Count > 1;
        RemoteRefreshBtn.IsEnabled = true;
        PinCurrentFolderBtn.Visibility = (_remoteNavStack.Count > 1 && server.Type != NetworkServerType.EmbyJellyfin)
            ? Visibility.Visible
            : Visibility.Collapsed;

        RebuildRemoteBreadcrumbs();
        RemoteStatusText.Text = string.Empty;
        RemoteEmptyState.Visibility = Visibility.Collapsed;
        RemoteLoadingRing.Visibility = Visibility.Visible;
        RemoteLoadingRing.IsActive = true;

        try
        {
            var items = await NetworkLibraryService.BrowseAsync(server, pathOrParentId);
            // Persist any newly acquired Emby/Jellyfin AccessToken or UserId
            if (server.Type == NetworkServerType.EmbyJellyfin && !string.IsNullOrWhiteSpace(server.AccessToken))
            {
                _serverStore.AddOrUpdate(server);
            }

            _currentRemoteItems = items;

            // Auto-enable Grid/Poster view when browsing Emby/Jellyfin posters (unless user manually toggled)
            if (!_userChoseRemoteViewMode)
            {
                _isRemoteGridView = server.Type == NetworkServerType.EmbyJellyfin && items.Any(i => i.HasPoster);
                UpdateRemoteViewToggleVisuals();
            }

            ApplyRemoteFilterAndSort();
        }
        catch (Exception ex)
        {
            _currentRemoteItems = Array.Empty<RemoteMediaItem>();
            _filteredRemoteItems.Clear();
            RemoteItemsListView.ItemsSource = null;
            RemoteItemsGridView.ItemsSource = null;
            RemoteItemsListView.Visibility = Visibility.Collapsed;
            RemoteItemsGridView.Visibility = Visibility.Collapsed;
            ShowRemoteEmptyState("\uE783", "无法连接到此来源", ex.Message, showRetry: true, showEdit: true, showAdd: false);
            RemoteStatusText.Text = "连接失败";
            AppLogger.Error($"NetworkLibrary browse failed ({server.Type})", ex);
        }
        finally
        {
            RemoteLoadingRing.IsActive = false;
            RemoteLoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void RebuildRemoteBreadcrumbs()
    {
        RemoteBreadcrumbPanel.Children.Clear();
        if (_remoteNavStack.Count == 0)
        {
            RemoteBreadcrumbPanel.Children.Add(new TextBlock
            {
                Text = "在左侧选择或添加网络来源",
                FontSize = 13,
                Foreground = (Brush)Application.Current.Resources["FmMutedTextBrush"],
                VerticalAlignment = VerticalAlignment.Center
            });
            return;
        }

        var crumbs = _remoteNavStack.Reverse().ToList();
        for (int i = 0; i < crumbs.Count; i++)
        {
            if (i > 0)
            {
                RemoteBreadcrumbPanel.Children.Add(new FontIcon
                {
                    Glyph = "\uE76C",
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(110, 255, 255, 255)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 1, 2, 0)
                });
            }

            int targetIndex = i;
            bool isLast = i == crumbs.Count - 1;
            var btn = new Button
            {
                Content = crumbs[i].Label,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 3, 6, 3),
                CornerRadius = new CornerRadius(6),
                FontSize = 13,
                FontWeight = isLast ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = new SolidColorBrush(isLast
                    ? Windows.UI.Color.FromArgb(245, 255, 255, 255)
                    : Windows.UI.Color.FromArgb(175, 255, 255, 255)),
                IsEnabled = !isLast
            };
            btn.Click += async (_, _) =>
            {
                if (_activeRemoteServer == null) return;
                var list = _remoteNavStack.Reverse().ToList();
                if (targetIndex < 0 || targetIndex >= list.Count) return;
                _remoteNavStack.Clear();
                for (int k = 0; k < targetIndex; k++) _remoteNavStack.Push(list[k]);
                await ConnectAndBrowseServerAsync(_activeRemoteServer, list[targetIndex].Key, list[targetIndex].Label, resetStack: false);
            };
            RemoteBreadcrumbPanel.Children.Add(btn);
        }
    }

    private void ApplyRemoteFilterAndSort()
    {
        var query = (RemoteSearchBox.Text ?? string.Empty).Trim();
        IEnumerable<RemoteMediaItem> seq = _currentRemoteItems;
        if (!string.IsNullOrWhiteSpace(query))
        {
            seq = seq.Where(i => i.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var sortTag = (RemoteSortCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "name";
        seq = sortTag switch
        {
            "size" => seq.OrderByDescending(i => i.IsFolder).ThenByDescending(i => i.SizeBytes).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
            "date" => seq.OrderByDescending(i => i.IsFolder).ThenByDescending(i => i.ModifiedUtc).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
            _ => seq.OrderByDescending(i => i.IsFolder).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
        };

        _filteredRemoteItems = seq.ToList();

        int folders = _filteredRemoteItems.Count(i => i.IsFolder);
        int videos = _filteredRemoteItems.Count - folders;
        RemoteCountText.Text = _activeRemoteServer == null
            ? "提示：点击任意视频将自动把同目录其余剧集加入播放队列"
            : $"{folders} 个文件夹 · {videos} 个媒体文件 · 点击视频自动入队连播";

        if (_filteredRemoteItems.Count == 0)
        {
            RemoteItemsListView.ItemsSource = null;
            RemoteItemsGridView.ItemsSource = null;
            RemoteItemsListView.Visibility = Visibility.Collapsed;
            RemoteItemsGridView.Visibility = Visibility.Collapsed;
            ShowRemoteEmptyState(
                "\uE8B7",
                string.IsNullOrWhiteSpace(query) ? "当前目录为空" : $"未找到匹配「{query}」的媒体",
                string.IsNullOrWhiteSpace(query) ? "此目录下没有子文件夹或受支持的视频/音频文件。" : "请尝试其他关键词或清空搜索框。",
                showRetry: false,
                showEdit: false,
                showAdd: false);
            return;
        }

        RemoteEmptyState.Visibility = Visibility.Collapsed;
        if (_isRemoteGridView)
        {
            RemoteItemsListView.Visibility = Visibility.Collapsed;
            RemoteItemsGridView.Visibility = Visibility.Visible;
            RemoteItemsGridView.ItemsSource = _filteredRemoteItems;
        }
        else
        {
            RemoteItemsGridView.Visibility = Visibility.Collapsed;
            RemoteItemsListView.Visibility = Visibility.Visible;
            RemoteItemsListView.ItemsSource = _filteredRemoteItems;
        }
    }

    private void ShowRemoteEmptyState(string glyph, string title, string subtitle, bool showRetry, bool showEdit, bool showAdd)
    {
        RemoteEmptyIcon.Glyph = glyph;
        RemoteEmptyTitleText.Text = title;
        RemoteEmptySubtitleText.Text = subtitle;
        RemoteRetryBtn.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
        RemoteEditActiveBtn.Visibility = showEdit ? Visibility.Visible : Visibility.Collapsed;
        RemoteEmptyAddBtn.Visibility = showAdd ? Visibility.Visible : Visibility.Collapsed;
        RemoteEmptyState.Visibility = Visibility.Visible;
    }

    private async void RemoteItemsListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not RemoteMediaItem item || _activeRemoteServer == null) return;

        if (item.IsFolder)
        {
            await ConnectAndBrowseServerAsync(_activeRemoteServer, item.PathOrId, item.Name, resetStack: false);
            return;
        }

        if (string.IsNullOrWhiteSpace(item.PlayableUrl)) return;

        // Auto-queue all sibling videos in the current network folder (Infuse-style seamless binge-watching!)
        var siblings = _filteredRemoteItems
            .Where(x => !x.IsFolder && !string.IsNullOrWhiteSpace(x.PlayableUrl))
            .ToList();
        int clickedIdx = siblings.FindIndex(x => string.Equals(x.PlayableUrl, item.PlayableUrl, StringComparison.OrdinalIgnoreCase));

        CloseNetworkLibraryOverlay();

        if (siblings.Count > 1 && clickedIdx >= 0)
        {
            SaveCurrentHistory(force: true);
            _playlist.Clear();
            _currentPlaylistIndex = -1;
            foreach (var media in siblings)
            {
                _playlist.Add(new PlaylistEntry
                {
                    PathOrUrl = media.PlayableUrl,
                    DisplayName = media.Name
                });
            }
            UpdatePlaylistSummary();
            PlayPlaylistIndex(clickedIdx);
            ShowOsd("\uE8CE", $"正在直连播放：{item.Name}（已入队 {siblings.Count} 集）");
        }
        else
        {
            OpenPaths(new[] { item.PlayableUrl });
            ShowOsd("\uE8CE", $"正在直连播放：{item.Name}");
        }
    }
}
