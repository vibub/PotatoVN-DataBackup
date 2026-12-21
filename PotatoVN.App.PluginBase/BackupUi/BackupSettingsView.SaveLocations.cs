using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PotatoVN.Backup.Core;
using PotatoVN.Backup.Core.Engine;

namespace PotatoVN.App.PluginBase.BackupUi;

public sealed partial class BackupSettingsView
{
    private const long SaveSizeWarningBytes = 10L * 1024 * 1024;

    private readonly ListView _saveGame = new() { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 360, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _saveGameSearch = TextInput("搜索存档游戏", GameSearch.Placeholder);
    private readonly CheckBox _saveGameConfigured = new() { Content = "已配置存档", MinWidth = 0 };
    private readonly CheckBox _saveGameUnconfigured = new() { Content = "未配置存档", MinWidth = 0 };
    private readonly CheckBox _saveGameLocal = new() { Content = "本机目录有效", MinWidth = 0 };
    private readonly CheckBox _saveGameCandidates = new() { Content = "存在候选位置", MinWidth = 0 };
    private readonly TextBlock _saveLocationHeading = SectionHeading("各游戏存档位置");
    private readonly TextBlock _saveGameCount = SecondaryText("");
    private readonly TextBlock _saveGameHidden = SecondaryText("当前配置的游戏不在筛选结果中。");
    private readonly TextBlock _saveGameEmpty = Note("");
    private readonly TextBlock _saveGameTitle = Heading("", "BodyStrongTextBlockStyle");
    private readonly StackPanel _saveGameDetails = Stack();
    private readonly ScrollViewer _saveGameDetailsScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Top
    };
    private readonly Grid _saveGameLayout = new() { ColumnSpacing = 20, RowSpacing = 12 };
    private IReadOnlyList<GameIdentity> _saveGames = Array.Empty<GameIdentity>();
    private Guid? _saveGameId;
    private static Guid? _lastSaveGameId;
    private bool _refreshingSaveGames;
    private readonly ListView _saveRoots = new() { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 250 };
    private readonly TextBlock _saveLocationHint = Note("");
    private readonly Border _saveCover = new() { Width = 96, Height = 136, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Top };
    private readonly StackPanel _saveGameBadges = Stack(6);
    private readonly Grid _saveGameBrowser = new();
    private Guid? _coverGameId;
    private readonly StackPanel _saveSuggestions = Stack(8);
    private CancellationTokenSource? _saveScan;
    private CancellationTokenSource? _candidateScan;
    // 仅在勾选期间保留结果。缺少条目表示尚未检查，null 表示检查失败。
    private readonly Dictionary<Guid, bool?> _candidateResults = new();

    private void BuildSaveLocationControls(StackPanel panel)
    {
        var toolbar = Stack(8);
        var filters = Row();
        filters.Children.Add(_saveGameConfigured);
        filters.Children.Add(_saveGameUnconfigured);
        filters.Children.Add(_saveGameLocal);
        filters.Children.Add(_saveGameCandidates);
        toolbar.Children.Add(filters);
        toolbar.Children.Add(_saveGameCount);
        _saveGameBrowser.Children.Add(_saveGame);
        _saveGameBrowser.Children.Add(_saveGameEmpty);
        _saveGameLayout.ColumnDefinitions.Add(new ColumnDefinition());
        _saveGameLayout.ColumnDefinitions.Add(new ColumnDefinition());
        for (int index = 0; index < 4; index++)
            _saveGameLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _saveGameLayout.Children.Add(_saveGameSearch);
        Grid.SetRow(toolbar, 1);
        Grid.SetColumnSpan(toolbar, 2);
        _saveGameLayout.Children.Add(toolbar);
        Grid.SetRow(_saveGameBrowser, 2);
        _saveGameLayout.Children.Add(_saveGameBrowser);
        _saveGameDetailsScroll.Content = _saveGameDetails;
        _saveGameLayout.Children.Add(_saveGameDetailsScroll);
        void Arrange()
        {
            bool wide = _saveGameLayout.ActualWidth >= 780;
            _saveGameLayout.ColumnDefinitions[0].Width = wide ? new GridLength(300) : new GridLength(1, GridUnitType.Star);
            _saveGameLayout.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Grid.SetColumn(_saveGameDetailsScroll, wide ? 1 : 0);
            Grid.SetRow(_saveGameDetailsScroll, wide ? 2 : 3);
            // 宽窗口让游戏列表与详情共享可用高度，详情再长也在自己的列内滚动。
            _saveGame.MaxHeight = wide ? Math.Max(360, _pageScroll.ActualHeight - 104) : 360;
            _saveGameDetailsScroll.MaxHeight = wide ? _saveGame.MaxHeight : double.PositiveInfinity;
            _saveGameDetailsScroll.VerticalScrollMode = wide ? ScrollMode.Auto : ScrollMode.Disabled;
            _saveGameDetailsScroll.VerticalScrollBarVisibility = wide ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            _saveRoots.MaxHeight = wide ? double.PositiveInfinity : 250;
        }
        _saveGameLayout.SizeChanged += (_, _) => Arrange();
        _pageScroll.SizeChanged += (_, _) => Arrange();
        Arrange();
        panel.Children.Add(_saveGameLayout);
        panel = _saveGameDetails;
        var header = new Grid { ColumnSpacing = 16 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(_saveCover);
        var identity = Stack(10);
        identity.Children.Add(_saveGameTitle);
        identity.Children.Add(_saveGameBadges);
        identity.Children.Add(_saveGameHidden);
        Grid.SetColumn(identity, 1);
        header.Children.Add(identity);
        panel.Children.Add(header);
        var locations = Stack(8);
        locations.Children.Add(SectionHeading("存档位置"));
        var locationActions = Row();
        var addMenu = new MenuFlyout();
        void AddChoice(string label, Func<CancellationToken, Task> add)
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += async (_, _) => await RunAsync(add, successMessage: "存档位置已保存。");
            addMenu.Items.Add(item);
        }
        AddChoice("选择文件或文件夹…", ct => AddPickedSaveLocationsAsync(ct));
        AddChoice("手动填写位置…", ct => EditSaveLocationAsync(null, ct: ct));
        var addLocation = new DropDownButton { Content = "添加存档位置", Flyout = addMenu };
        _operationControls.Add((addLocation, () => _saveGameId != null));
        locationActions.Children.Add(addLocation);
        locationActions.Children.Add(ActionButton("重新检查存档位置", _ =>
        {
            _coverGameId = null;
            RefreshSaveLocations();
            return Task.CompletedTask;
        }, style: "SubtleButtonStyle"));
        locations.Children.Add(locationActions);
        locations.Children.Add(_saveLocationHint);
        locations.Children.Add(_saveRoots);
        var actions = Row();
        actions.Children.Add(ActionButton("编辑所选位置…", async ct =>
        {
            if (_saveRoots.SelectedItem is not ListViewItem { Tag: SaveLocationChoice choice }) throw new InvalidOperationException("请先选择一个存档位置。");
            await EditSaveLocationAsync(choice.Location, ct: ct);
        }, successMessage: "存档位置已保存。", canExecute: () => _saveRoots.SelectedItem != null, style: "SubtleButtonStyle"));
        actions.Children.Add(ActionButton("移除所选位置", async _ =>
        {
            if (_saveGameId is not Guid gameId || _saveRoots.SelectedItem is not ListViewItem { Tag: SaveLocationChoice choice })
                throw new InvalidOperationException("请先选择一个存档位置。");
            if (await DialogAsync("移除存档位置", Note("停止备份这个位置？本机存档和云端备份都不会删除。"), "移除") != ContentDialogResult.Primary)
                return;
            _controller.Settings.SaveConfigs.First(c => c.GameId == gameId).Locations.Remove(choice.Location);
            _controller.Settings.CustomSavePaths.Remove(choice.Location.Id);
            await _controller.SaveSettingsAsync();
            RefreshGameSelection();
            RefreshSaveLocations();
        }, successMessage: "已停止备份所选位置。", canExecute: () => _saveRoots.SelectedItem != null, style: "SubtleButtonStyle"));
        locations.Children.Add(actions);
        locations.Children.Add(_saveSuggestions);
        panel.Children.Add(Surface(locations));
        AutomationProperties.SetName(_saveGame, "配置存档的游戏");
        AutomationProperties.SetName(_saveRoots, "已配置的存档位置");
        _saveRoots.SelectionChanged += (_, _) => RefreshOperationControls();
        _saveGame.SelectionChanged += (_, _) =>
        {
            if (_refreshingSaveGames || _saveGame.SelectedItem is not ListViewItem { Tag: GameIdentity game }) return;
            _saveGameId = _lastSaveGameId = game.Id;
            RefreshSaveLocations();
            _saveGameDetailsScroll.ChangeView(null, 0, null, true);
        };
        _saveGameSearch.TextChanged += (_, _) => RenderSaveGameChoices();
        BindSaveStatusFilters(_saveGameConfigured, _saveGameUnconfigured, RenderSaveGameChoices);
        _saveGameLocal.Checked += (_, _) => RenderSaveGameChoices();
        _saveGameLocal.Unchecked += (_, _) => RenderSaveGameChoices();
        _saveGameCandidates.Checked += (_, _) => RefreshCandidateFilter();
        _saveGameCandidates.Unchecked += (_, _) => RefreshCandidateFilter();
        RefreshSaveGameChoices();
    }

    private static void BindSaveStatusFilters(CheckBox configured, CheckBox unconfigured, Action refresh)
    {
        void ClearOtherOrRefresh(CheckBox other)
        {
            if (other.IsChecked == true) other.IsChecked = false;
            else refresh();
        }

        configured.Checked += (_, _) => ClearOtherOrRefresh(unconfigured);
        unconfigured.Checked += (_, _) => ClearOtherOrRefresh(configured);
        configured.Unchecked += (_, _) => refresh();
        unconfigured.Unchecked += (_, _) => refresh();
    }

    private async Task AddPickedSaveLocationsAsync(CancellationToken ct, IReadOnlyList<PickedSavePath>? suggested = null)
    {
        if (_saveGameId is not Guid gameId) throw new InvalidOperationException("请先选择一个游戏。");
        GameIdentity game = _controller.GetGames().First(item => item.Id == gameId);
        GameSaveConfig? config = _controller.Settings.SaveConfigs.FirstOrDefault(item => item.GameId == gameId);
        IReadOnlyList<PickedSavePath> paths = suggested ?? [];
        string? initialDirectory = game.LocalDirectory;
        while (true)
        {
            paths = await PickSavePathsAsync(initialDirectory, paths);
            initialDirectory = _lastSavePickerDirectory;
            if (paths.Count == 0) return;
            var configured = (config?.Locations ?? []).Select(location => SaveLocationPath(location, game))
                .OfType<string>().Select(NormalizeSavePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var additions = paths.Where(item => configured.Add(NormalizeSavePath(item.Path)))
                .Select(item => (item.Path, Location: DescribeSaveLocation(game, item.Path, item.IsFile))).ToArray();
            if (additions.Length == 0) throw new InvalidOperationException("所选存档位置已加入备份。");

            var warnings = await Task.Run(() => additions.Select(item => (item.Path,
                    Result: MeasureSaveLocation(item.Path, item.Location.IsFile, ct)))
                .Where(item => item.Result.Bytes > SaveSizeWarningBytes || item.Result.Error != null).ToArray(), ct);
            ct.ThrowIfCancellationRequested();
            if (warnings.Length > 0)
            {
                var body = Stack(8);
                foreach (var item in warnings)
                {
                    body.Children.Add(PathText(item.Path));
                    body.Children.Add(Note(item.Result.Error ?? $"{BackupChangeSummary.Size(item.Result.Bytes!.Value)}，超过 10 MB。"));
                }
                if (await DialogAsync("检查所选存档大小", new ScrollViewer { Content = body, MaxHeight = 350 },
                        "继续保存", "返回选择") != ContentDialogResult.Primary)
                {
                    _operationDismissed = false;
                    continue;
                }
            }

            ct.ThrowIfCancellationRequested();
            await SaveNewLocationsAsync(gameId, config, additions.Select(item => item.Location).ToArray());
            int skipped = paths.Count - additions.Length;
            ShowMessage($"已添加 {additions.Length} 处存档位置。" + (skipped > 0 ? $"已跳过 {skipped} 处重复位置。" : ""), InfoBarSeverity.Success);
            return;
        }
    }

    private void RefreshSaveGameChoices()
    {
        _saveGames = _controller.GetGames().OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        Guid? previous = _saveGameId ?? _lastSaveGameId;
        _saveGameId = _saveGames.FirstOrDefault(game => game.Id == previous)?.Id ?? _saveGames.FirstOrDefault()?.Id;
        _lastSaveGameId = _saveGameId;
        if (_saveGameCandidates.IsChecked == true) RefreshCandidateFilter();
        RefreshSaveLocations();
    }

    private void RefreshCandidateFilter()
    {
        _candidateScan?.Cancel();
        _candidateScan = null;
        _candidateResults.Clear();
        if (_saveGameCandidates.IsChecked == true) _ = ScanSaveCandidatesAsync();
        else RenderSaveGameChoices();
    }

    private async Task ScanSaveCandidatesAsync()
    {
        using var scan = new CancellationTokenSource();
        _candidateScan = scan;
        RenderSaveGameChoices();
        long nextUpdate = 0;
        try
        {
            // 逐款检查，避免同时为整个游戏库启动磁盘扫描。修改搜索或其他勾选只过滤现有结果。
            foreach (GameIdentity game in _saveGames)
            {
                if (_candidateResults.ContainsKey(game.Id)) continue;
                bool? available;
                try { available = (await AvailableSaveSuggestionsAsync(game, scan.Token)).Length > 0; }
                catch (OperationCanceledException) when (scan.IsCancellationRequested) { return; }
                catch (Exception) { available = null; }
                if (scan.IsCancellationRequested) return;
                // 右侧单独检查的结果优先，避免覆盖用户刚确认的位置。
                _candidateResults.TryAdd(game.Id, available);
                if (Environment.TickCount64 < nextUpdate) continue;
                RenderSaveGameChoices();
                nextUpdate = Environment.TickCount64 + 250;
            }
        }
        finally
        {
            if (_candidateScan == scan)
            {
                _candidateScan = null;
                if (!scan.IsCancellationRequested) RenderSaveGameChoices();
            }
        }
    }

    private void RenderSaveGameChoices()
    {
        var counts = _controller.Settings.SaveConfigs.ToDictionary(config => config.GameId, config => config.Locations.Count);
        GameIdentity[] visible = _saveGames.Where(game =>
            (_saveGameCandidates.IsChecked != true || _candidateResults.GetValueOrDefault(game.Id) == true) &&
            GameSearch.Matches(_saveGameSearch.Text, game) &&
            (_saveGameConfigured.IsChecked != true || counts.GetValueOrDefault(game.Id) > 0) &&
            (_saveGameUnconfigured.IsChecked != true || counts.GetValueOrDefault(game.Id) == 0) &&
            (_saveGameLocal.IsChecked != true || Directory.Exists(game.LocalDirectory))).ToArray();
        _refreshingSaveGames = true;
        // 只改状态文字时复用原行，保留列表的滚动位置。
        bool sameRows = _saveGame.Items.OfType<ListViewItem>().Select(item => ((GameIdentity)item.Tag).Id).SequenceEqual(visible.Select(game => game.Id));
        if (!sameRows) _saveGame.Items.Clear();
        for (int index = 0; index < visible.Length; index++)
        {
            GameIdentity game = visible[index];
            int count = counts.GetValueOrDefault(game.Id);
            string state = count == 0 ? "未配置存档" : $"已配置 {count} 处";
            ListViewItem row = GameListItem(game, state, count == 0 ? StatusTone.Neutral : StatusTone.Success,
                !Directory.Exists(game.LocalDirectory));
            if (sameRows)
            {
                var existing = (ListViewItem)_saveGame.Items[index];
                object content = row.Content;
                row.Content = null;
                existing.Content = content;
                existing.Tag = game;
            }
            else _saveGame.Items.Add(row);
        }
        _saveGame.SelectedItem = _saveGame.Items.OfType<ListViewItem>().FirstOrDefault(item => ((GameIdentity)item.Tag).Id == _saveGameId);
        _refreshingSaveGames = false;
        _saveGameCount.Text = $"{visible.Length} / {_saveGames.Count} 款游戏";
        if (_candidateScan != null) _saveGameCount.Text += $" · 正在检查候选位置 {_candidateResults.Count} / {_saveGames.Count}";
        int failed = _candidateResults.Values.Count(result => result == null);
        if (failed > 0) _saveGameCount.Text += $" · {failed} 款检查失败";
        _saveGameHidden.Visibility = _saveGameId != null && _saveGame.SelectedItem == null ? Visibility.Visible : Visibility.Collapsed;
        _saveGame.Visibility = visible.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _saveGameEmpty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _saveGameEmpty.Text = _saveGames.Count == 0 ? "暂无游戏。" : _candidateScan != null ? "正在检查候选位置…" : "无匹配游戏。";
    }

    private void RefreshSaveLocations()
    {
        string? selectedLocation = (_saveRoots.SelectedItem as ListViewItem)?.Tag is SaveLocationChoice previous ? previous.Location.Id : null;
        _saveRoots.Items.Clear();
        _saveScan?.Cancel();
        _saveSuggestions.Children.Clear();
        RenderSaveGameChoices();
        _saveGameDetailsScroll.Visibility = _saveGameId == null ? Visibility.Collapsed : Visibility.Visible;
        if (_saveGameId is not Guid gameId)
        {
            _saveLocationHint.Text = "暂无游戏。请先在 PotatoVN 中添加游戏，再配置存档位置。";
            return;
        }
        GameIdentity? game = _controller.GetGames().FirstOrDefault(g => g.Id == gameId);
        GameSaveConfig? config = _controller.Settings.SaveConfigs.FirstOrDefault(c => c.GameId == gameId);
        _saveGameTitle.Text = game?.Name ?? "游戏已不在当前游戏库中";
        int count = config?.Locations.Count ?? 0;
        _saveGameBadges.Children.Clear();
        _saveGameBadges.Children.Add(StatusBadge(count == 0 ? "未配置存档" : $"已配置 {count} 处",
            count == 0 ? StatusTone.Neutral : StatusTone.Success));
        if (!Directory.Exists(game?.LocalDirectory)) _saveGameBadges.Children.Add(StatusBadge("未关联", StatusTone.Warning));
        RefreshGameCover(gameId);
        _saveLocationHint.Text = "正在检查存档位置…";
        _saveLocationHint.Visibility = Visibility.Visible;
        _saveRoots.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (config != null)
            foreach (SaveLocation location in config.Locations)
            {
                string path = SaveLocationPath(location, game) ?? $"{SaveBaseLabel(location.BaseKind)}\\{location.RelativePath}";
                var row = Stack(6);
                var labels = Row();
                labels.Children.Add(SaveTypeBadge(location.IsFile));
                if (!File.Exists(path) && !Directory.Exists(path)) labels.Children.Add(StatusBadge("路径不存在", StatusTone.Warning));
                row.Children.Add(labels);
                row.Children.Add(PathText(path));
                _saveRoots.Items.Add(new ListViewItem { Tag = new SaveLocationChoice(location, path), Content = row,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 8, 8, 10), Margin = new Thickness(0, 0, 0, 6) });
            }
        _saveRoots.SelectedItem = _saveRoots.Items.OfType<ListViewItem>()
            .FirstOrDefault(row => row.Tag is SaveLocationChoice choice && choice.Location.Id == selectedLocation);
        RefreshOperationControls();
        if (game != null) _ = LoadSaveSuggestionsAsync(game);
        else _saveLocationHint.Visibility = Visibility.Collapsed;
    }

    private async Task<SavePathSuggestion[]> AvailableSaveSuggestionsAsync(GameIdentity game, CancellationToken ct)
    {
        var suggestions = await _controller.GetSavePathSuggestionsAsync(game, ct);
        ct.ThrowIfCancellationRequested();
        // 详情和筛选共用同一规则，扫描期间刚保存的位置也要排除。
        var config = _controller.Settings.SaveConfigs.FirstOrDefault(item => item.GameId == game.Id);
        var seen = (config?.Locations ?? []).Select(location => SaveLocationPath(location, game))
            .Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => NormalizeSavePath(path!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return suggestions.Where(item => seen.Add(NormalizeSavePath(item.Path))).ToArray();
    }

    private void UpdateCandidateResult(Guid gameId, bool? available)
    {
        if (_saveGameCandidates.IsChecked != true) return;
        if (_candidateResults.TryGetValue(gameId, out bool? previous) && previous == available) return;
        _candidateResults[gameId] = available;
        RenderSaveGameChoices();
    }

    private async Task LoadSaveSuggestionsAsync(GameIdentity game)
    {
        using var scan = new CancellationTokenSource();
        _saveScan = scan;
        try
        {
            var available = await AvailableSaveSuggestionsAsync(game, scan.Token);
            // 即使上一轮已完成磁盘扫描，切换游戏或重新检查后也不能展示过期结果。
            if (scan.IsCancellationRequested || _saveGameId != game.Id) return;
            UpdateCandidateResult(game.Id, available.Length > 0);
            _saveLocationHint.Text = available.Length > 0 ? $"{available.Length} 个候选位置待确认"
                : _saveRoots.Items.Count == 0 ? "添加存档文件夹或文件。" : "";
            _saveLocationHint.Visibility = _saveLocationHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            ShowSaveSuggestions(game, available);
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!scan.IsCancellationRequested)
            {
                UpdateCandidateResult(game.Id, null);
                _saveLocationHint.Text = $"无法检查存档位置。{error.Message}";
            }
        }
        finally
        {
            if (_saveScan == scan) _saveScan = null;
        }
    }

    private void ShowSaveSuggestions(GameIdentity game, SavePathSuggestion[] available)
    {
        if (available.Length == 0) return;
        _saveSuggestions.Children.Add(SectionHeading("候选位置"));
        string? root = game.LocalDirectory == null ? null : NormalizeSavePath(game.LocalDirectory);
        var looseFiles = available.Where(item => item.IsFile &&
            string.Equals(Path.GetDirectoryName(item.Path), root, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (looseFiles.Length > 1)
        {
            // 共用混合选择器、大小提醒和一次保存流程，不将游戏根目录加入配置。
            var files = looseFiles.Select(item => new PickedSavePath(item.Path, true)).ToArray();
            _saveSuggestions.Children.Add(SecondaryText($"游戏根目录内有 {files.Length} 个候选存档文件。"));
            _saveSuggestions.Children.Add(ActionButton("检查并批量添加…", ct => AddPickedSaveLocationsAsync(ct, files), trackBusy: false));
            available = available.Except(looseFiles).ToArray();
        }
        foreach (SavePathSuggestion candidate in available)
        {
            var suggestion = Stack(4);
            var badge = StatusBadge(candidate.IsFile ? "候选文件" : "候选文件夹", StatusTone.Info);
            // 标签背景借用卡片内边距，让文字与标题、来源和路径共用左边线。
            badge.Margin = new Thickness(-badge.Padding.Left - badge.BorderThickness.Left, 0, 0, 0);
            suggestion.Children.Add(badge);
            suggestion.Children.Add(SecondaryText(candidate.Source));
            suggestion.Children.Add(PathText(candidate.Path));
            var add = new Button { Content = "检查并添加…" };
            add.Click += async (_, _) => await RunAsync(ct => EditSaveLocationAsync(null, candidate.Path, candidate.IsFile, ct), successMessage: "存档位置已加入备份。");
            suggestion.Children.Add(add);
            _saveSuggestions.Children.Add(suggestion);
        }
    }

    private void RefreshGameCover(Guid gameId)
    {
        if (_coverGameId == gameId) return;
        _coverGameId = gameId;
        UIElement EmptyCover() => (UIElement)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            "<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "Background=\"{ThemeResource ControlFillColorSecondaryBrush}\">" +
            "<TextBlock Text=\"暂无封面\" FontSize=\"12\" Opacity=\"0.8\" " +
            "HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\"/></Border>");
        _saveCover.Child = EmptyCover();
        string? path = _controller.GetGameCoverPath(gameId);
        if (string.IsNullOrWhiteSpace(path) || !Uri.TryCreate(path, UriKind.Absolute, out Uri? uri) ||
            !uri.IsFile || !File.Exists(uri.LocalPath)) return;
        var image = new Image { Stretch = Stretch.UniformToFill, Source = new BitmapImage(uri) { DecodePixelWidth = 192 } };
        image.ImageFailed += (_, _) => { if (ReferenceEquals(_saveCover.Child, image)) _saveCover.Child = EmptyCover(); };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(image, "游戏封面");
        _saveCover.Child = image;
    }

    private string? SaveLocationPath(SaveLocation location, GameIdentity? game)
    {
        if (location.BaseKind == SaveBaseKind.Custom)
            return _controller.Settings.CustomSavePaths.GetValueOrDefault(location.Id) ?? location.CustomPath;
        string? root = location.BaseKind switch
        {
            SaveBaseKind.GameRoot => game?.LocalDirectory,
            SaveBaseKind.AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            SaveBaseKind.LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            SaveBaseKind.LocalLow => Path.Combine(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))!, "LocalLow"),
            SaveBaseKind.Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            _ => null
        };
        return string.IsNullOrWhiteSpace(root) ? null : Path.Combine(root, location.RelativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private async Task CheckSaveSizesAsync(CancellationToken ct)
    {
        var games = _controller.GetGames().ToDictionary(game => game.Id);
        var locations = _controller.Settings.SaveConfigs.SelectMany(config =>
        {
            GameIdentity? game = games.GetValueOrDefault(config.GameId);
            return config.Locations.Select(location => (Game: game?.Name ?? "已移除的游戏",
                Path: SaveLocationPath(location, game), location.IsFile));
        }).ToArray();
        var body = Stack(8);
        if (locations.Length == 0)
            body.Children.Add(Note("还没有配置存档位置。"));
        else
        {
            var sizes = await Task.Run(() => locations.Select(location => (location.Game, location.Path,
                Size: MeasureSaveLocation(location.Path, location.IsFile, ct))).ToArray(), ct);
            ct.ThrowIfCancellationRequested();
            int measured = sizes.Count(item => item.Size.Bytes.HasValue);
            int large = sizes.Count(item => item.Size.Bytes > SaveSizeWarningBytes);
            long total = sizes.Sum(item => item.Size.Bytes ?? 0);
            body.Children.Add(Note($"已测量 {measured}/{sizes.Length} 处，原始大小合计 {BackupChangeSummary.Size(total)}，{large} 处超过 10 MB。"));
            foreach (var item in sizes.OrderByDescending(item => item.Size.Bytes))
            {
                var row = Stack(4);
                string label = item.Size.Bytes is long bytes ? BackupChangeSummary.Size(bytes) : "无法检测";
                StatusTone tone = item.Size.Bytes switch
                {
                    null => StatusTone.Neutral,
                    > SaveSizeWarningBytes => StatusTone.Warning,
                    _ => StatusTone.Success
                };
                var heading = new Grid { ColumnSpacing = 8 };
                heading.ColumnDefinitions.Add(new ColumnDefinition());
                heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var name = Heading(item.Game, "BodyStrongTextBlockStyle");
                var badge = StatusBadge(label, tone);
                name.VerticalAlignment = badge.VerticalAlignment = VerticalAlignment.Center;
                heading.Children.Add(name);
                Grid.SetColumn(badge, 1);
                heading.Children.Add(badge);
                row.Children.Add(heading);
                row.Children.Add(item.Path is string path ? PathText(path) : SecondaryText("未找到本机路径。"));
                if (item.Size.Error != null) row.Children.Add(SecondaryText(item.Size.Error));
                body.Children.Add(row);
            }
        }
        await DialogAsync("存档大小检测", new ScrollViewer { Content = body, MaxHeight = 460 }, primary: "", close: "关闭");
    }

    private static (long? Bytes, string? Error) MeasureSaveLocation(string? path, bool isFile, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { return (path == null ? null : SaveArchiveService.MeasureSize(path, isFile, ct), null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return (null, error.Message); }
    }

    private async Task EditSaveLocationAsync(SaveLocation? existing, string? pickedPath = null, bool pickedFile = false, CancellationToken ct = default)
    {
        if (_saveGameId is not Guid gameId) throw new InvalidOperationException("请先选择一个游戏。");
        GameIdentity game = _controller.GetGames().First(g => g.Id == gameId);
        var path = TextInput("存档路径", "输入或粘贴完整路径");
        path.Text = pickedPath ?? (existing == null ? "" : SaveLocationPath(existing, game)) ?? "";
        string CurrentPath() => path.Text.Trim().Trim('"');
        // 尚未生成的路径无法可靠推断类型，编辑时沿用已保存的类型。
        var missingType = new ComboBox { Header = "路径类型", Visibility = Visibility.Collapsed };
        AddChoice(missingType, false, "文件夹");
        AddChoice(missingType, true, "文件");
        SelectChoice(missingType, existing?.IsFile ?? pickedFile);
        var preview = Note("");
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var open = OpenSaveFolderButton(CurrentPath, error);
        var actions = Row();
        actions.Children.Add(open);
        if (existing != null)
        {
            actions.Children.Add(BrowsePathButton(path, false, game.LocalDirectory));
            actions.Children.Add(BrowsePathButton(path, true, game.LocalDirectory));
        }
        var body = Stack();
        body.Children.Add(Note($"游戏：{game.Name}"));
        body.Children.Add(path);
        body.Children.Add(actions);
        body.Children.Add(missingType);
        body.Children.Add(preview);
        body.Children.Add(error);
        void UpdatePreview()
        {
            error.IsOpen = false;
            open.IsEnabled = false;
            missingType.Visibility = Visibility.Collapsed;
            string full = CurrentPath();
            if (!Path.IsPathFullyQualified(full)) { preview.Text = "请使用游戏专用的存档文件或子文件夹。"; return; }
            try
            {
                full = NormalizeSavePath(full);
                bool? isFile = ExistingPathIsFile(full);
                SaveLocation description = SaveArchiveService.Describe(full, game.LocalDirectory, isFile ?? Choice(missingType) is true);
                string location = description.BaseKind == SaveBaseKind.Custom
                    ? "此路径只保存在本机，在其他设备恢复时需要重新选择位置。"
                    : $"{SaveBaseLabel(description.BaseKind)} / {description.RelativePath}";
                if (isFile is bool file)
                {
                    open.IsEnabled = true;
                    preview.Text = (file ? "已识别为文件" : "已识别为文件夹") + " · " + location;
                }
                else
                {
                    missingType.Visibility = Visibility.Visible;
                    preview.Text = $"当前路径不存在或无法访问，请确认路径类型。产生存档后才会上传。\n{location}";
                }
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
            { preview.Text = "请检查存档路径。"; }
        }
        path.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();
        var dialog = NewDialog(existing == null ? "添加存档位置" : "编辑存档位置", body, "保存位置");
        SaveLocation? selected = null;
        string checkedPath = "";
        GameSaveConfig? config = _controller.Settings.SaveConfigs.FirstOrDefault(item => item.GameId == gameId);
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                string full = CurrentPath();
                if (!Path.IsPathFullyQualified(full)) throw new InvalidOperationException("请选择或填写完整的存档路径。");
                full = NormalizeSavePath(full);
                bool duplicate = config?.Locations.Where(item => item.Id != existing?.Id)
                    .Select(item => SaveLocationPath(item, game)).OfType<string>()
                    .Any(item => string.Equals(NormalizeSavePath(item), full, StringComparison.OrdinalIgnoreCase)) == true;
                if (duplicate) throw new InvalidOperationException("这个存档位置已加入备份，请编辑已有位置，不需要重复添加。");
                selected = DescribeSaveLocation(game, full, Choice(missingType) is true, detectType: true);
                checkedPath = full;
                error.IsOpen = false;
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or InvalidDataException or InvalidOperationException or NotSupportedException)
            {
                error.Message = exception.Message; error.IsOpen = true; args.Cancel = true;
            }
        };
        while (true)
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || selected == null) return;
            bool checkFile = selected.IsFile;
            var size = await Task.Run(() => MeasureSaveLocation(checkedPath, checkFile, ct), ct);
            ct.ThrowIfCancellationRequested();
            if (size.Bytes.GetValueOrDefault() <= SaveSizeWarningBytes && size.Error == null) break;

            string title = size.Error == null ? "存档位置超过 10 MB" : "无法检测存档大小";
            string detail = size.Bytes is long bytes
                ? $"原始大小为 {BackupChangeSummary.Size(bytes)}（{bytes:N0} 字节）。" + (checkFile ? "" : "子文件夹也会参与备份。")
                : size.Error!;
            if (await DialogAsync(title, Note(detail), "继续保存", "返回修改") == ContentDialogResult.Primary) break;
            _operationDismissed = false;
        }
        ct.ThrowIfCancellationRequested();
        if (existing == null)
        {
            await SaveNewLocationsAsync(gameId, config, [selected]);
            return;
        }
        existing.BaseKind = selected.BaseKind;
        existing.RelativePath = selected.RelativePath;
        existing.IsFile = selected.IsFile;
        existing.CustomPath = selected.CustomPath;
        if (existing.CustomPath != null) _controller.Settings.CustomSavePaths[existing.Id] = existing.CustomPath;
        else _controller.Settings.CustomSavePaths.Remove(existing.Id);
        await _controller.SaveSettingsAsync();
        RefreshSaveLocations();
    }

    private static string NormalizeSavePath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool? ExistingPathIsFile(string path) =>
        File.Exists(path) ? true : Directory.Exists(path) ? false : null;

    private static SaveLocation DescribeSaveLocation(GameIdentity game, string path, bool isFile, bool detectType = false)
    {
        string full = SaveArchiveService.ValidateTarget(path, game.LocalDirectory);
        bool? actual = ExistingPathIsFile(full);
        if (!detectType && actual.HasValue && actual != isFile)
            throw new InvalidOperationException("所选路径的类型已变化，请重新选择存档文件或文件夹。");
        return SaveArchiveService.Describe(full, game.LocalDirectory, actual ?? isFile);
    }

    private async Task SaveNewLocationsAsync(Guid gameId, GameSaveConfig? config, IReadOnlyList<SaveLocation> locations)
    {
        BackupSettings settings = _controller.Settings;
        bool created = config == null;
        config ??= new GameSaveConfig { GameId = gameId };
        if (created) settings.SaveConfigs.Add(config);
        config.Locations.AddRange(locations);
        foreach (SaveLocation location in locations)
            if (location.CustomPath != null) settings.CustomSavePaths[location.Id] = location.CustomPath;
        try { await _controller.SaveSettingsAsync(); }
        catch
        {
            if (created) settings.SaveConfigs.Remove(config);
            else
                foreach (SaveLocation location in locations) config.Locations.Remove(location);
            foreach (SaveLocation location in locations) settings.CustomSavePaths.Remove(location.Id);
            throw;
        }
        RefreshGameSelection();
        RefreshSaveLocations();
    }

    private static string SaveBaseLabel(SaveBaseKind kind) => kind switch
    {
        SaveBaseKind.GameRoot => "游戏目录", SaveBaseKind.AppData => "AppData（Roaming）",
        SaveBaseKind.LocalAppData => "AppData（Local）", SaveBaseKind.LocalLow => "AppData（LocalLow）",
        SaveBaseKind.Documents => "文档目录", _ => "本机自定义位置"
    };
    private sealed record SaveLocationChoice(SaveLocation Location, string Label)
    {
        public override string ToString() => Label;
    }
}
