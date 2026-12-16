using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FleetMate.Core.Config;
using FleetMate.Core.Inventory;
using FleetMate.Core.Models.Inventory;
using FleetMate.Core.Services.Inventory;
using FleetMate.GUI.Views.Shared.Widgets;
using FleetMate.GUI.Views.Shared;

namespace FleetMate.GUI.Views.Inventory;

public partial class AssetsPage : Page
{
    private readonly FleetMateConfig _config;
    /// <summary>The selected inventory backend (Snipe-IT or Ledgine) the list reads.</summary>
    private IInventoryAssetSource? _inventory;
    private List<SnipeAsset> _allAssets = new();
    private SnipeAsset? _selectedAsset;
    private bool _isInitialLoadDone;
    private bool _isLoading;
    /// <summary>When a deep link last opened an asset. The click that picked
    /// the link can land on this list as it appears and select the wrong row,
    /// so row clicks are ignored briefly after.</summary>
    private DateTime _deepLinkOpenedAt = DateTime.MinValue;
    private static readonly TimeSpan DeepLinkClickGuard = TimeSpan.FromMilliseconds(500);

    // Search, filters and sort (FleetMate.Core): most recently touched first
    // by default (macOS parity); a header click sorts by that column, again flips it.
    private readonly AssetListQuery _query = new();

    public AssetsPage()
    {
        InitializeComponent();
        AgentContextMenu.Attach(AssetListView);
        InitColumns();
        AssetListView.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,
            new RoutedEventHandler(OnColumnHeaderClicked));
        _config = Application.Current is App currentApp ? currentApp.Config : FleetMateConfig.Load();

        if (Application.Current is App app && app.InventorySource != null)
        {
            _inventory = app.InventorySource;
        }

        DetailPanel.CloseRequested += (_, _) =>
        {
            AssetListView.SelectedItem = null;
            _selectedAsset = null;
            DetailHost.Visibility = Visibility.Collapsed;
        };
        DetailPanel.ReAllocateRequested += async (_, _) => await ReAllocateSelectedAsync();
        DetailPanel.Changed += async (_, _) => await LoadAssetsAsync();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        // The page is cached across tab switches, so a deep link is checked on
        // every visit, not just the first.
        if (_isInitialLoadDone)
        {
            await ApplyPendingAssetLinkAsync();
            return;
        }
        _isInitialLoadDone = true;

        if (_inventory == null || !_inventory.IsConfigured)
        {
            if (!_config.UsesSnipeInventory)
                NotConfiguredText.Text = "Add the Ledgine endpoint and its Entra audience (CellarumUrl, CellarumOidcAudience) in Settings. FleetMate obtains an Entra token from the Windows broker.";
            NotConfiguredText.Visibility = Visibility.Visible;
            return;
        }

        await LoadAssetsAsync();
    }

    /// <summary>
    /// Open the asset a Dashboard row linked to: clear search and filters so
    /// it can't be hidden, then select and scroll to it. While the list is
    /// still loading the link waits for the load to finish; an asset missing
    /// from the list is fetched by id.
    /// </summary>
    private async Task ApplyPendingAssetLinkAsync()
    {
        if (_isLoading || _inventory == null) return;
        if ((Application.Current as App)?.PendingNavigateAssetId is not { } assetId) return;
        ((App)Application.Current).PendingNavigateAssetId = null;

        var asset = _allAssets.FirstOrDefault(a => a.Id == assetId);
        if (asset == null)
        {
            try
            {
                asset = await _inventory.FetchAssetAsync(assetId);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[inventory] Linked asset {Id} could not be read", assetId);
                return;
            }
            if (asset == null) return;
            _allAssets.Add(asset);
            UpdateFilterOptions();
        }

        SearchBox.Text = "";
        ClearFilters();

        var row = (AssetListView.ItemsSource as IEnumerable<SnipeAsset>)?.FirstOrDefault(a => a.Id == assetId);
        if (row == null) return;
        _deepLinkOpenedAt = DateTime.UtcNow;
        _selectedAsset = row; // so the guard below lets this selection through
        AssetListView.SelectedItem = row;
        AssetListView.ScrollIntoView(row);
    }

    private async Task LoadAssetsAsync()
    {
        if (_inventory == null) return;

        try
        {
            _isLoading = true;
            LoadingOverlay.Visibility = Visibility.Visible;
            _allAssets = await _inventory.FetchAllAssetsAsync(forceRefresh: true);
            NotConfiguredText.Visibility = Visibility.Collapsed;
            UpdateFilterOptions();
            UpdateDisplay();

            // Keep the open detail in sync with the fresh row.
            if (_selectedAsset != null)
            {
                var fresh = _allAssets.FirstOrDefault(a => a.Id == _selectedAsset.Id);
                if (fresh != null)
                {
                    _selectedAsset = fresh;
                    DetailPanel.Show(fresh);
                }
            }
        }
        catch (Exception ex)
        {
            // Said in the page, where the empty list would otherwise read as
            // an inventory with nothing in it.
            var reason = InventoryAssetSources.Describe(ex, _inventory.Backend);
            _allAssets = new List<SnipeAsset>();
            AssetListView.ItemsSource = _allAssets;
            AssetCountLabel.Text = InventoryFigures.AssetsFailureHeadline(reason);
            NotConfiguredText.Text = reason;
            NotConfiguredText.Visibility = Visibility.Visible;
            if (Application.Current is App app) app.SetAssetsLoadError(reason);
        }
        finally
        {
            _isLoading = false;
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }

        await ApplyPendingAssetLinkAsync();
    }

    /// <summary>Each filter's combo box, in <see cref="AssetListQuery.Filters"/> order.</summary>
    private IEnumerable<(AssetFilter Filter, ComboBox Combo)> FilterCombos => new[]
    {
        (AssetFilter.Status, StatusFilterComboBox), (AssetFilter.StatusType, StatusTypeFilterComboBox),
        (AssetFilter.Category, CategoryFilterComboBox), (AssetFilter.Platform, PlatformFilterComboBox),
        (AssetFilter.Manufacturer, ManufacturerFilterComboBox), (AssetFilter.Model, ModelFilterComboBox),
        (AssetFilter.Usage, UsageFilterComboBox), (AssetFilter.Catalog, CatalogFilterComboBox),
        (AssetFilter.Area, AreaFilterComboBox), (AssetFilter.Location, LocationFilterComboBox),
    };

    private void UpdateDisplay()
    {
        _query.Search = SearchBox.Text ?? "";
        foreach (var (filter, combo) in FilterCombos) _query[filter] = combo.SelectedItem?.ToString();
        var list = _query.Apply(_allAssets);
        AssetListView.ItemsSource = list;
        AssetCountLabel.Text = $"{list.Count} assets";
    }

    private void OnColumnHeaderClicked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader header ||
            header.Column?.Header is not string field || string.IsNullOrEmpty(field))
            return;
        _query.SortBy(field);
        UpdateDisplay();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateDisplay();

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => UpdateDisplay();

    private void OnClearFiltersClicked(object sender, RoutedEventArgs e) => ClearFilters();

    private void ClearFilters()
    {
        StatusFilterComboBox.SelectedIndex = 0;
        StatusTypeFilterComboBox.SelectedIndex = 0;
        CategoryFilterComboBox.SelectedIndex = 0;
        PlatformFilterComboBox.SelectedIndex = 0;
        ManufacturerFilterComboBox.SelectedIndex = 0;
        ModelFilterComboBox.SelectedIndex = 0;
        UsageFilterComboBox.SelectedIndex = 0;
        CatalogFilterComboBox.SelectedIndex = 0;
        AreaFilterComboBox.SelectedIndex = 0;
        LocationFilterComboBox.SelectedIndex = 0;
        UpdateDisplay();
    }

    private void UpdateFilterOptions()
    {
        foreach (var (filter, combo) in FilterCombos)
        {
            combo.ItemsSource = AssetListQuery.Options(_allAssets, filter);
            combo.SelectedIndex = 0;
        }
    }

    private async void OnRefreshClicked(object sender, RoutedEventArgs e)
    {
        await LoadAssetsAsync();
    }

    // MARK: - Selection & Detail Sidebar

    private void AssetListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        FleetMate.GUI.Views.Terminal.ContextPublisher.Asset(AssetListView.SelectedItem as SnipeAsset);
        if (AssetListView.SelectedItem is SnipeAsset asset)
        {
            // A stray click right after a deep link: put the linked asset back.
            if (_selectedAsset != null && asset.Id != _selectedAsset.Id &&
                DateTime.UtcNow - _deepLinkOpenedAt < DeepLinkClickGuard)
            {
                var linked = _selectedAsset;
                Dispatcher.BeginInvoke(() => AssetListView.SelectedItem = linked);
                return;
            }
            _selectedAsset = asset;
            DetailHost.Visibility = Visibility.Visible;
            DetailPlaceholder.Visibility = Visibility.Collapsed;
            DetailPanel.Show(asset);
        }
    }

    // MARK: - Re-Allocate

    private async Task ReAllocateSelectedAsync()
    {
        // Re-Allocate checks out to Snipe-IT's integer user ids; Ledgine has no
        // equivalent here, so the detail shows the button as unavailable.
        if (_selectedAsset == null || _inventory is not SnipeAssetSource { Snipe: var snipeService }) return;

        var dialog = new ReAllocateDialog(snipeService, _selectedAsset);
        var result = dialog.ShowDialog();

        if (result != true || dialog.SelectedUserId is not { } userId) return;

        try
        {
            LoadingOverlay.Visibility = Visibility.Visible;
            if (await AssetReallocation.RunAsync(snipeService, _selectedAsset, userId, dialog.Note) is { } failure)
            {
                MessageBox.Show(failure, "Re-Allocate", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            await LoadAssetsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Re-allocate failed: {ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }
    }
}

/// <summary>
/// Dialog for selecting a user to re-allocate an asset to
/// </summary>
public class ReAllocateDialog : Window
{
    private readonly SnipeService _snipeService;
    private readonly SnipeAsset _asset;
    private TextBox _searchBox = null!;
    private ListView _userList = null!;
    private TextBox _noteBox = null!;
    private Button _confirmButton = null!;

    public int? SelectedUserId { get; private set; }
    public string? Note { get; private set; }

    public ReAllocateDialog(SnipeService snipeService, SnipeAsset asset)
    {
        _snipeService = snipeService;
        _asset = asset;

        Title = $"Re-Allocate: {asset.DisplayName}";
        Width = 500;
        Height = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Owner = Application.Current.MainWindow;

        BuildUI();
    }

    private void BuildUI()
    {
        var root = new StackPanel { Margin = new Thickness(16) };

        root.Children.Add(new TextBlock
        {
            Text = $"Select a new user for {_asset.DisplayName} ({_asset.AssetTag})",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12),
            TextWrapping = TextWrapping.Wrap
        });

        // Search
        var searchPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        _searchBox = new TextBox { Width = 350 };
        _searchBox.SetValue(ModernWpf.Controls.Primitives.ControlHelper.PlaceholderTextProperty, "Search users...");
        _searchBox.KeyDown += async (s, e) => { if (e.Key == Key.Enter) await SearchUsersAsync(); };
        var searchBtn = new Button { Content = "Search", Margin = new Thickness(8, 0, 0, 0) };
        searchBtn.Click += async (s, e) => await SearchUsersAsync();
        searchPanel.Children.Add(_searchBox);
        searchPanel.Children.Add(searchBtn);
        root.Children.Add(searchPanel);

        // User list
        _userList = new ListView { Height = 250, SelectionMode = SelectionMode.Single };
        _userList.SelectionChanged += (s, e) =>
        {
            _confirmButton.IsEnabled = _userList.SelectedItem is SnipeUser;
        };
        root.Children.Add(_userList);

        // Note
        root.Children.Add(new TextBlock
        {
            Text = "Note (optional):",
            Margin = new Thickness(0, 12, 0, 4),
            FontSize = 12
        });
        _noteBox = new TextBox { Height = 60, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        root.Children.Add(_noteBox);

        // Buttons
        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var cancelBtn = new Button { Content = "Cancel", Margin = new Thickness(0, 0, 8, 0) };
        cancelBtn.Click += (s, e) => { DialogResult = false; Close(); };
        _confirmButton = new Button { Content = "Re-Allocate", IsEnabled = false };
        _confirmButton.Click += (s, e) =>
        {
            if (_userList.SelectedItem is SnipeUser user)
            {
                SelectedUserId = user.Id;
                Note = string.IsNullOrWhiteSpace(_noteBox.Text) ? null : _noteBox.Text.Trim();
                DialogResult = true;
                Close();
            }
        };
        btnPanel.Children.Add(cancelBtn);
        btnPanel.Children.Add(_confirmButton);
        root.Children.Add(btnPanel);

        Content = root;
    }

    private async Task SearchUsersAsync()
    {
        var query = _searchBox.Text?.Trim();
        if (string.IsNullOrEmpty(query)) return;

        try
        {
            var users = await _snipeService.GetUsersAsync(search: query);
            _userList.ItemsSource = users;
            _userList.DisplayMemberPath = "Name";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"User search failed: {ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
