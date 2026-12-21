using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using PotatoVN.App.PluginBase.BackupUi;
using PotatoVN.Backup.Core;
using PotatoVN.Backup.Core.Engine;

namespace UiSmoke;

public sealed partial class SmokeApp
{
    private async Task CheckGameSelectionAsync(BackupSettingsView view, DemoController controller, Grid host, Pivot navigation, List<string> results)
    {
        var games = (List<GameIdentity>)controller.GetGames();
        var added = Enumerable.Range(0, 64).Select(index => new GameIdentity
        {
            Id = Guid.NewGuid(), Name = $"{(index < 32 ? "甲组" : "乙组")} SAVE 日本語 {index:00}",
            SourceIds = new() { ["Bangumi"] = $"picker-{index}" }
        }).ToArray();
        games.AddRange(added);
        HashSet<Guid> selected = Field<HashSet<Guid>>(view, "_selectedGameIds");
        Guid[] original = selected.ToArray();
        CheckBox specific = Field<CheckBox>(view, "_specificGames");
        CheckBox localScope = Field<CheckBox>(view, "_localGames");
        CheckBox remoteScope = Field<CheckBox>(view, "_nonLocalGames");
        bool? originalSpecific = specific.IsChecked;
        TextBox search = Field<TextBox>(view, "_gameSearch");
        TextBox saveSearch = Field<TextBox>(view, "_saveGameSearch");
        CheckBox only = Field<CheckBox>(view, "_onlySelectedGames");
        CheckBox scopeConfigured = Field<CheckBox>(view, "_scopeConfigured");
        CheckBox scopeUnconfigured = Field<CheckBox>(view, "_scopeUnconfigured");
        CheckBox configured = Field<CheckBox>(view, "_saveGameConfigured");
        CheckBox unconfigured = Field<CheckBox>(view, "_saveGameUnconfigured");
        CheckBox local = Field<CheckBox>(view, "_saveGameLocal");
        CheckBox candidates = Field<CheckBox>(view, "_saveGameCandidates");
        try
        {
            InvokeButton(FindButton(view, "刷新游戏列表"));
            await WaitIdleAsync(view);
            specific.IsChecked = true;
            selected.Clear();
            search.Text = "甲组";
            await Task.Delay(80);
            InvokeButton(FindButton(view, "选中筛选结果"));
            Check(selected.Count == 32 && selected.All(id => added.Any(game => game.Id == id && game.Name.StartsWith("甲组"))),
                $"批量选择应仅选中当前搜索的32款游戏，实际 {selected.Count}。");
            search.Text = "乙组";
            await WaitForUiAsync(() => Field<ListView>(view, "_gameSelection").Items.OfType<ListViewItem>()
                .All(item => ((GameIdentity)item.Tag).Name.StartsWith("乙组")), "乙组筛选未更新。");
            var list = Field<ListView>(view, "_gameSelection");
            list.SelectedItems.Add(list.Items[0]);
            Check(selected.Count == 33, "切换筛选后勾选新游戏不能丢失之前的32款。");
            search.Text = "不存在的合成游戏";
            await Task.Delay(80);
            await WaitForUiAsync(() => list.Items.Count == 0, "空搜索未更新。");
            Check(list.Items.Count == 0 && selected.Count == 33 && Field<TextBlock>(view, "_gameSelectionEmpty").Visibility == Visibility.Visible,
                "空搜索结果应保留全部选择并显示空状态。");
            only.IsChecked = true;
            search.Text = "";
            await Task.Delay(80);
            await WaitForUiAsync(() => list.Items.Count == 33, "已选列表未更新。");
            Check(list.Items.Count == 33, "只看已选应跨搜索展示全部已选游戏。");
            ListViewItem removed = (ListViewItem)list.Items[0];
            list.SelectedItems.Remove(removed);
            Check(selected.Count == 32 && list.Items.Count == 32 && !selected.Contains(((GameIdentity)removed.Tag).Id),
                "只看已选时取消勾选应立即移除该行及对应ID。");
            specific.IsChecked = false;
            Check(Field<StackPanel>(view, "_manualGameScope").Visibility == Visibility.Collapsed && selected.Count == 32,
                "切到全部游戏应隐藏手选区且保留手选草稿。");
            specific.IsChecked = true;
            only.IsChecked = false;
            search.Text = "ｓａｖｅ 日本語";
            await Task.Delay(80);
            await WaitForUiAsync(() => list.Items.Count == 64, "全半角搜索未更新。");
            Check(list.Items.Count == 64, "搜索应支持多个词、大小写及全半角，不应按名称合并游戏。");
            results.Add("PASS game-scope-search: 64 games; filtered batch selection; hidden IDs survive filters; selected-only removal; all-games draft; width/case-insensitive multiword search");
            search.Text = "";
            await Task.Delay(80);
            remoteScope.IsChecked = false;
            Check(list.Items.Count == 1 && ((GameIdentity)((ListViewItem)list.Items[0]).Tag).Id == games[0].Id && selected.Count == 32,
                "本地范围应只显示有效目录游戏，并保留范围外的指定游戏草稿。");
            localScope.IsChecked = false;
            Check(list.Items.Count == 0, "都不勾选时不能显示全部游戏。");
            remoteScope.IsChecked = true;
            Check(list.Items.Count == 65 && list.Items.OfType<ListViewItem>().All(item => !Directory.Exists(((GameIdentity)item.Tag).LocalDirectory)),
                "非本地范围应包含未关联或已卸载游戏。");
            localScope.IsChecked = true;
            Check(list.Items.Count == 66 && selected.Count == 32, "两类范围共同选择或手选草稿恢复失败。");
            results.Add("PASS game-category-scope: local/nonlocal independently filter; neither is empty; both include all; hidden selected IDs survive scope switches");

            Guid[] previouslySelected = selected.ToArray();
            Guid configuredId = added[33].Id;
            Guid emptyConfigId = added[34].Id;
            controller.Settings.SaveConfigs.Add(new GameSaveConfig { GameId = configuredId, Locations = [new SaveLocation { RelativePath = "save" }] });
            controller.Settings.SaveConfigs.Add(new GameSaveConfig { GameId = emptyConfigId });
            search.Text = "甲组";
            scopeConfigured.IsChecked = true;
            Check(list.Items.Count == 0, "搜索与存档状态应取交集。");
            search.Text = "乙组";
            await WaitForUiAsync(() => list.Items.Count == 1, "已配置存档筛选未更新。");
            Check(((GameIdentity)((ListViewItem)list.Items[0]).Tag).Id == configuredId,
                "已配置存档只包含有存档位置的游戏。");
            InvokeButton(FindButton(view, "选中筛选结果"));
            Check(selected.SetEquals(previouslySelected.Append(configuredId)), "批量选择应加入符合筛选的游戏并保留隐藏勾选。");
            only.IsChecked = true;
            Check(list.Items.Count == 1, "只看已选可与存档状态同时使用。");
            InvokeButton(FindButton(view, "取消筛选结果选择"));
            Check(selected.SetEquals(previouslySelected) && list.Items.Count == 0, "批量取消应只影响当前筛选结果。");

            only.IsChecked = false;
            scopeUnconfigured.IsChecked = true;
            Check(scopeConfigured.IsChecked == false && list.Items.Count == 31 &&
                list.Items.OfType<ListViewItem>().Any(item => ((GameIdentity)item.Tag).Id == emptyConfigId),
                "未配置存档应取消另一状态并包含无存档位置的游戏。");
            scopeUnconfigured.IsChecked = false;
            controller.Settings.SaveConfigs.RemoveAll(config => config.GameId == configuredId || config.GameId == emptyConfigId);
            search.Text = "";
            await WaitForUiAsync(() => list.Items.Count == 66, "清除筛选后应重新显示当前范围的全部游戏。");
            results.Add("PASS scope-save-filters: configured and unconfigured are exclusive; search and selected-only combine; bulk actions preserve hidden selections");

            ListView saveGames = Field<ListView>(view, "_saveGame");
            search.Text = "星空の旅 星夜旅程 ＳｔａｒｌｉｇｈｔＲｕｎｎｅｒ synthetic-game";
            await WaitForUiAsync(() => list.Items.Count == 1 && ((GameIdentity)((ListViewItem)list.Items[0]).Tag).Id == games[0].Id,
                "备份搜索应同时匹配日文原名、中文名、全角 EXE 和目录名。");
            Check(selected.SetEquals(previouslySelected), "按别名筛选不得变更已选 ID。");
            search.Text = "";
            saveSearch.Text = "夜の図書館";
            await WaitForUiAsync(() => saveGames.Items.Count == 1 && ((GameIdentity)((ListViewItem)saveGames.Items[0]).Tag).Id == games[1].Id,
                "缺少安装目录及中文名的游戏应可按原名搜索。");
            saveSearch.Text = "繁星之旅 starlightrunner.exe";
            await WaitForUiAsync(() => saveGames.Items.Count == 1 && ((GameIdentity)((ListViewItem)saveGames.Items[0]).Tag).Id == games[0].Id,
                "存档搜索应包含旧中文名和启动程序文件名。");
            results.Add("PASS game-search-aliases: multilingual titles, legacy name, EXE, folder, missing fields and preserved selection");
            saveSearch.Text = "甲组";
            await WaitForUiAsync(() => saveGames.Items.Count == 32 && saveGames.Items.OfType<ListViewItem>()
                .All(item => ((GameIdentity)item.Tag).Name.StartsWith("甲组")), "存档甲组筛选未更新。");
            GameIdentity chosen = added[12];
            saveGames.SelectedItem = saveGames.Items.OfType<ListViewItem>().Single(item => ((GameIdentity)item.Tag).Id == chosen.Id);
            Check(Field<TextBlock>(view, "_saveGameTitle").Text == chosen.Name, "点击游戏列表应更新该游戏的存档详情。");
            saveSearch.Text = "乙组";
            await WaitForUiAsync(() => saveGames.Items.Count == 32 && saveGames.Items.OfType<ListViewItem>()
                .All(item => ((GameIdentity)item.Tag).Name.StartsWith("乙组")), "存档乙组筛选未更新。");
            Check(Field<TextBlock>(view, "_saveGameTitle").Text == chosen.Name && (Guid?)typeof(BackupSettingsView).GetField("_saveGameId", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(view) == chosen.Id,
                "筛选隐藏当前游戏时不能静默切换详情。");
            InvokeButton(FindButton(view, "刷新游戏列表"));
            await WaitIdleAsync(view);
            Check(saveSearch.Text == "乙组" && (Guid?)typeof(BackupSettingsView).GetField("_saveGameId", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(view) == chosen.Id,
                "刷新列表应保留搜索词与当前配置的游戏ID。");
            saveSearch.Text = "";
            await Task.Delay(80);
            await WaitForUiAsync(() => saveGames.Items.Count == 66, "存档列表未复原。");
            controller.Settings.SaveConfigs.Add(new GameSaveConfig { GameId = chosen.Id, Locations = [new SaveLocation { RelativePath = "save" }] });
            configured.IsChecked = true;
            await WaitForUiAsync(() => saveGames.Items.Count == 1, "已配置筛选未更新。");
            Check(saveGames.Items.Count == 1 && ((GameIdentity)((ListViewItem)saveGames.Items[0]).Tag).Id == chosen.Id,
                "已配置筛选应只包含存在确认存档位置的游戏。");
            unconfigured.IsChecked = true;
            Check(configured.IsChecked == false, "勾选未配置时应取消已配置。");
            await WaitForUiAsync(() => saveGames.Items.Count == 65, "未配置筛选未更新。");
            Check(saveGames.Items.Count == 65, "未配置筛选不应包含已有位置的游戏。");
            configured.IsChecked = true;
            Check(unconfigured.IsChecked == false, "勾选已配置时应取消未配置。");
            local.IsChecked = true;
            await WaitForUiAsync(() => saveGames.Items.Count == 0, "已配置与本机目录的组合筛选未更新。");
            Check(configured.IsChecked == true && local.IsChecked == true, "目录条件可与已配置同时勾选。");
            unconfigured.IsChecked = true;
            Check(configured.IsChecked == false && local.IsChecked == true, "切换配置条件应保留目录条件。");
            await WaitForUiAsync(() => saveGames.Items.Count == 1 &&
                ((GameIdentity)((ListViewItem)saveGames.Items[0]).Tag).Id == games[0].Id, "本机目录筛选未更新。");
            Check(saveGames.Items.Count == 1, "本机目录有效筛选应使用实际存在的目录。");
            configured.IsChecked = false;
            unconfigured.IsChecked = false;
            local.IsChecked = false;
            saveSearch.Text = "没有结果";
            await Task.Delay(80);
            await WaitForUiAsync(() => saveGames.Items.Count == 0 &&
                Field<TextBlock>(view, "_saveGameEmpty").Visibility == Visibility.Visible, "存档空结果未更新。");
            Check(saveGames.Items.Count == 0 && Field<TextBlock>(view, "_saveGameEmpty").Visibility == Visibility.Visible,
                "存档游戏列表也应显示空搜索状态。");
            saveSearch.Text = "";
            await Task.Delay(80);
            await WaitForUiAsync(() => saveGames.Items.Count == 66, "存档列表未复原。");
            results.Add("PASS save-game-search: master/detail stays on explicit ID when filtered out; refresh retains query; mutually exclusive configured/unconfigured checkboxes; valid-directory intersection; no filters shows all; empty state");

            search.Text = "";
            await Task.Delay(80);
            specific.IsChecked = false;
            var multipleLocations = new GameSaveConfig { GameId = games[0].Id,
                Locations = Enumerable.Range(1, 8).Select(index => new SaveLocation { RelativePath = $"save/slot{index}.sav", IsFile = true }).ToList() };
            controller.Settings.SaveConfigs.Add(multipleLocations);
            saveGames.SelectedItem = saveGames.Items.OfType<ListViewItem>().Single(item => ((GameIdentity)item.Tag).Id == games[0].Id);
            InvokeButton(FindButton(view, "重新检查存档位置"));
            await WaitIdleAsync(view);
            var delayed = new TaskCompletionSource<IReadOnlyList<SavePathSuggestion>>();
            CancellationToken firstScan = default;
            controller.SuggestionsOverride = (_, token) => { firstScan = token; return delayed.Task; };
            candidates.IsChecked = true;
            var count = Field<TextBlock>(view, "_saveGameCount");
            Check(count.Text.Contains("正在检查候选位置"), "等待后台检查时应显示进度。");
            candidates.IsChecked = false;
            Check(firstScan.IsCancellationRequested && saveGames.Items.Count == 66, "取消勾选应中止扫描并还原游戏列表。");
            int scans = 0;
            controller.SuggestionsOverride = (game, _) =>
            {
                scans++;
                if (game.Id == added[3].Id) throw new IOException("模拟单个游戏检查失败");
                return Task.FromResult<IReadOnlyList<SavePathSuggestion>>(game.Id == games[0].Id || game.Id == games[1].Id
                    ? [new SavePathSuggestion(Path.Combine(games[0].LocalDirectory!, "save"), false, "隔离检查")] : []);
            };
            candidates.IsChecked = true;
            delayed.SetResult([new SavePathSuggestion(Path.Combine(games[0].LocalDirectory!, "stale"), false, "旧结果")]);
            await WaitForUiAsync(() => saveGames.Items.Count == 2 && count.Text.Contains("1 款检查失败"), "单个检查失败不应中断其余游戏。");
            Check(scans == games.Count, "应检查整个游戏列表，包括从未点选的游戏。");
            unconfigured.IsChecked = true;
            Check(saveGames.Items.Count == 1 && ((GameIdentity)((ListViewItem)saveGames.Items[0]).Tag).Id == games[1].Id,
                "未配置游戏也可存在候选。");
            local.IsChecked = true;
            Check(saveGames.Items.Count == 0, "候选和本机目录筛选应取交集。");
            configured.IsChecked = true;
            saveSearch.Text = "星夜旅程";
            await WaitForUiAsync(() => saveGames.Items.Count == 1 && saveGames.SelectedItem != null,
                "已配置其他位置的游戏仍可按中文名搜出剩余候选。");
            Check(scans == games.Count, "组合筛选不应重新扫描游戏库。");
            controller.SuggestionsOverride = null;
            InvokeButton(FindButton(view, "刷新游戏列表"));
            await WaitIdleAsync(view);
            Check(saveGames.Items.Count == 1 && !count.Text.Contains("检查失败"), "刷新游戏列表应更新候选并清除旧错误。");
            saveSearch.Text = "";
            configured.IsChecked = local.IsChecked = candidates.IsChecked = false;
            await WaitForUiAsync(() => saveGames.Items.Count == 66, "清空候选和搜索条件后应还原游戏列表。");
            results.Add("PASS candidate-filter: on-demand scan, cancellation, independent failures, aliases, configured and local intersection, refresh");
            ScrollViewer content = Field<ScrollViewer>(view, "_pageScroll");
            foreach (int width in new[] { 1080, 620 })
            {
                double scale = host.XamlRoot.RasterizationScale;
                _window!.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(width * scale), (int)(760 * scale)));
                await Task.Delay(180);
                Grid layout = Field<Grid>(view, "_saveGameLayout");
                ScrollViewer details = Field<ScrollViewer>(view, "_saveGameDetailsScroll");
                var detailsOffset = details.TransformToVisual(saveGames).TransformPoint(new Windows.Foundation.Point());
                Check(width == 1080 ? detailsOffset.X > 300 && Math.Abs(detailsOffset.Y) < 1
                        : Math.Abs(detailsOffset.X) < 1 && detailsOffset.Y >= saveGames.ActualHeight,
                    "存档列表在宽窗口应左右分栏，窄窗口应上下排列。");
                Check(saveGames.ActualHeight <= saveGames.MaxHeight + 1 && content.ScrollableWidth < 1, "大量游戏不能撑高选择列表或造成横向裁切。");
                if (width == 1080)
                    Check(Math.Abs(details.ActualHeight - saveGames.ActualHeight) < 1 && details.ScrollableHeight > 0,
                        "多个存档位置应在右栏内部滚动，左右栏底部保持对齐。");
                double top = layout.TransformToVisual(content).TransformPoint(new Windows.Foundation.Point()).Y + content.VerticalOffset;
                content.ChangeView(null, Math.Max(0, top - 4), null, true);
                await Task.Delay(100);
                saveSearch.Focus(FocusState.Programmatic);
                await CaptureAsync(host, $"game-picker-{width}-light.png");
                host.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 32, 32, 32));
                host.RequestedTheme = ElementTheme.Dark;
                await Task.Delay(150);
                await CaptureAsync(host, $"game-picker-{width}-dark.png");
                host.RequestedTheme = ElementTheme.Light;
                host.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
            }
            controller.Settings.SaveConfigs.Remove(multipleLocations);
            results.Add("PASS game-picker-responsive: 66 games and eight save locations; aligned bounded wide columns and narrow stacking");
        }
        finally
        {
            games.RemoveAll(game => added.Any(candidate => candidate.Id == game.Id));
            controller.SuggestionsOverride = null;
            candidates.IsChecked = false;
            controller.Settings.SaveConfigs.RemoveAll(config => added.Any(game => game.Id == config.GameId));
            selected.Clear();
            selected.UnionWith(original);
            search.Text = "";
            await Task.Delay(80);
            saveSearch.Text = "";
            await Task.Delay(80);
            configured.IsChecked = false;
            unconfigured.IsChecked = false;
            local.IsChecked = false;
            only.IsChecked = false;
            scopeConfigured.IsChecked = false;
            scopeUnconfigured.IsChecked = false;
            localScope.IsChecked = true;
            remoteScope.IsChecked = true;
            specific.IsChecked = originalSpecific;
            InvokeButton(FindButton(view, "刷新游戏列表"));
            await WaitIdleAsync(view);
            double scale = host.XamlRoot.RasterizationScale;
            _window!.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1080 * scale), (int)(760 * scale)));
            await Task.Delay(150);
        }
    }

    private static async Task WaitForUiAsync(Func<bool> ready, string message)
    {
        for (int attempt = 0; attempt < 80 && !ready(); attempt++) await Task.Delay(25);
        Check(ready(), message);
    }

    private static async Task EnterGameQueryAsync(GameSearchPicker picker, string text)
    {
        picker.SearchBox.Text = text;
        await Task.Delay(120);
    }
}
