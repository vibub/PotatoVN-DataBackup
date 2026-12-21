using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PotatoVN.App.PluginBase.BackupUi;
using PotatoVN.Backup.Core;
using PotatoVN.Backup.Core.Engine;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace UiSmoke;

internal static class Program
{
    public static string Output => Path.GetFullPath(Environment.GetEnvironmentVariable("POTATOVN_UI_SMOKE_OUTPUT") ?? Path.Combine(AppContext.BaseDirectory, "screenshots"));
    public static bool Interactive => Environment.GetEnvironmentVariable("POTATOVN_UI_SMOKE_INTERACTIVE") == "1" || Environment.GetCommandLineArgs().Contains("--interactive");
    [STAThread]
    public static void Main()
    {
        Directory.CreateDirectory(Output);
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(initialization =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                _ = new SmokeApp();
            });
        }
        catch (Exception e) { File.WriteAllText(Path.Combine(Output, "error.txt"), e.ToString()); Environment.ExitCode = 1; }
    }
}

public sealed partial class SmokeApp : Application
{
    private Window? _window;
    public SmokeApp()
    {
        InitializeComponent();
        UnhandledException += (_, args) => { File.WriteAllText(Path.Combine(Program.Output, "error.txt"), args.Exception.ToString()); args.Handled = true; Exit(); };
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
#pragma warning disable CS0618
        GalgameManager.WinApp.Base.Helpers.UiThreadInvokeHelper.Init(DispatcherQueue.GetForCurrentThread());
#pragma warning restore CS0618
        if (Environment.GetEnvironmentVariable("POTATOVN_UI_SMOKE_TASKS_ONLY") == "1")
        {
            _ = RunHeadlessTransferChecksAsync();
            return;
        }
        var controller = new DemoController();
        var view = new BackupSettingsView(controller, () => WinRT.Interop.WindowNative.GetWindowHandle(_window!));
        // 模拟插件管理页：宿主标题占据一部分高度，设置控件位于外层滚动容器中。
        var host = new Grid { RequestedTheme = ElementTheme.Light, Background = new SolidColorBrush(Microsoft.UI.Colors.White) };
        host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        host.Children.Add(new TextBlock
        {
            Text = "插件 · 云备份设置", FontSize = 28,
            Margin = new Thickness(24), Height = 48,
            VerticalAlignment = VerticalAlignment.Center
        });
        var hostPanel = new StackPanel();
        hostPanel.Children.Add(view);
        var hostScroll = new ScrollViewer
        {
            Content = hostPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(hostScroll, 1);
        host.Children.Add(hostScroll);
        _window = new Window { Title = "PotatoVN 云备份 · 隔离界面测试", Content = host };
        _window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1180, 850));
        bool started = false;
        view.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            if (Program.Interactive)
            {
                await Task.Delay(400);
                double scale = host.XamlRoot.RasterizationScale;
                _window.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1080 * scale), (int)(760 * scale)));
                Pivot pages = FindAll<Pivot>(view).Single(pivot => AutomationProperties.GetName(pivot) == "设置页面");
                pages.SelectedIndex = 1;
                await Task.Delay(200);
                ScrollViewer content = FindAll<ScrollViewer>(view).Single(scroll => AutomationProperties.GetName(scroll) == "设置内容");
                content.ChangeView(null, content.ScrollableHeight, null, true);
                File.WriteAllLines(Path.Combine(Program.Output, "interactive-ready.txt"),
                    ["Interactive synthetic picker check is ready.", "Synthetic game root: " + controller.GetGames()[0].LocalDirectory,
                    "Synthetic save folder: " + Path.Combine(controller.GetGames()[0].LocalDirectory!, "save")]);
                if (Environment.GetEnvironmentVariable("POTATOVN_UI_SMOKE_INTERACTIVE_PICKER") == "1")
                {
                    pages.SelectedIndex = 4;
                    await Task.Delay(100);
                    ListView pending = Field<ListView>(view, "_pendingList");
                    PendingChecks(pending).First().IsChecked = true;
                    var configure = typeof(BackupSettingsView).GetMethod("ConfigurePendingTargetAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    _ = (Task)configure.Invoke(view, [CancellationToken.None])!;
                }
                return;
            }
            List<string> results = [];
            try
            {
                await Task.Delay(700);
                Pivot navigation = FindAll<Pivot>(view).Single(pivot => AutomationProperties.GetName(pivot) == "设置页面");
                Check(navigation.Items.Count == 6, "应能通过固定导航访问全部六个设置页面。");
                if (Environment.GetEnvironmentVariable("POTATOVN_UI_SMOKE_MATCHING_ONLY") == "1")
                {
                    await RunMatchingSmokeAsync(view, controller, results);
                    File.WriteAllLines(Path.Combine(Program.Output, "result.txt"), results);
                    return;
                }
                if (Environment.GetEnvironmentVariable("POTATOVN_UI_SMOKE_PICKERS_ONLY") == "1")
                {
                    navigation.SelectedIndex = 1;
                    await Task.Delay(200);
                    await CheckGameSelectionAsync(view, controller, host, navigation, results);
                    await CheckSaveSuggestionAsync(view, controller, results);
                    await CheckSaveLocationMenuAsync(view, controller, navigation, results);
                    await CheckPresentationAsync(view, controller, host, navigation, results);
                    await RunMatchingSmokeAsync(view, controller, results);
                    File.WriteAllLines(Path.Combine(Program.Output, "result.txt"), results);
                    return;
                }
                if (Environment.GetEnvironmentVariable("POTATOVN_UI_SMOKE_PROFILES_ONLY") == "1")
                {
                    await CheckProviderGuideLinksAsync(view, controller, results);
                    await CheckProfileSwitchingAsync(view, controller, results);
                    await CheckFirstRunSettingsAsync(hostPanel, view, results);
                    File.WriteAllLines(Path.Combine(Program.Output, "result.txt"), results);
                    return;
                }
                await CheckFeedbackScopeAsync(view, controller, navigation, results);
                await CheckFeedbackExpiryAsync(view, results);
                await CheckProviderGuideLinksAsync(view, controller, results);
                await CheckBackupTaskAsync(view, controller, results);
                // 上一项在连接页底部操作。先离开该页，保证第一轮也实际触发切页。
                navigation.SelectedIndex = 1;
                foreach (var size in new[] { (Width: 1440, Height: 900), (Width: 1080, Height: 760), (Width: 760, Height: 620), (Width: 620, Height: 540) })
                {
                    // AppWindow 使用物理像素；按当前缩放换算后验证同等逻辑尺寸。
                    double scale = host.XamlRoot.RasterizationScale;
                    _window.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale)));
                    await Task.Delay(350);
                    double? footerBottom = null;
                    for (int index = 0; index < navigation.Items.Count; index++)
                    {
                        navigation.SelectedIndex = index;
                        await Task.Delay(160);
                        ShowLayoutFeedback(view);
                        TextBlock saveState = Field<TextBlock>(view, "_saveState");
                        saveState.Visibility = Visibility.Visible;
                        host.UpdateLayout();
                        Button backup = FindButton(view, "立即备份");
                        Button save = FindButton(view, "保存设置");
                        InfoBar feedback = FindAll<InfoBar>(view).Single();
                        ScrollViewer contentScroll = FindAll<ScrollViewer>(view).Single(scroll => AutomationProperties.GetName(scroll) == "设置内容");
                        AssertVisible(navigation, hostScroll, "页面导航");
                        AssertVisible(save, hostScroll, "保存设置");
                        AssertVisible(backup, hostScroll, "立即备份");
                        AssertVisible(saveState, hostScroll, "未保存提示");
                        AssertVisible(feedback, hostScroll, "操作反馈");
                        Button logs = FindButton(view, "查看日志");
                        var footerActions = (ActionRow)VisualTreeHelper.GetParent(save);
                        double currentFooterBottom = PositionY(footerActions, hostScroll) + footerActions.ActualHeight;
                        footerBottom ??= currentFooterBottom;
                        Check(Math.Abs(currentFooterBottom - footerBottom.Value) < 1, "切页时底部操作栏应保持同一高度。");
                        Check(Math.Abs(VerticalCenter(saveState, footerActions) - VerticalCenter(logs, footerActions)) < 1,
                            "未保存提示应与底部按钮对齐。");
                        double gap = logs.TransformToVisual(footerActions).TransformPoint(new Windows.Foundation.Point()).X
                            - backup.TransformToVisual(footerActions).TransformPoint(new Windows.Foundation.Point()).X - backup.ActualWidth;
                        Check(Math.Abs(gap - 8) < 1, "隐藏取消按钮后不应留下额外间距。");
                        AssertActionRowsAligned(view);
                        Check(hostScroll.ScrollableHeight < 2, "设置控件撑高了宿主滚动区域，反馈和操作会被卷走。");
                        AssertPageAlignment(contentScroll, save, index);
                        Check(contentScroll.VerticalOffset <= 1 && contentScroll.ViewportHeight > 0,
                            $"切换页签后正文应从顶部开始，并保有可用高度。窗口 {size}，页签 {index}，偏移 {contentScroll.VerticalOffset}，高度 {contentScroll.ViewportHeight}。");
                        if (index == 1)
                        {
                            TextBlock heading = FindAll<TextBlock>(contentScroll).Single(text => text.Text == "手动备份内容");
                            Button jump = FindButton(view, "配置存档位置");
                            double headingCenter = PositionY(heading, contentScroll) + heading.ActualHeight / 2;
                            double jumpCenter = PositionY(jump, contentScroll) + jump.ActualHeight / 2;
                            Check(Math.Abs(headingCenter - jumpCenter) < 1, "存档快捷入口应与手动备份标题垂直居中。");
                            CheckBox configured = Field<CheckBox>(view, "_saveGameConfigured");
                            double filterY = PositionY(configured, contentScroll);
                            Check(configured.ActualHeight > 0 &&
                                Math.Abs(PositionY(Field<CheckBox>(view, "_saveGameUnconfigured"), contentScroll) - filterY) < 1 &&
                                Math.Abs(PositionY(Field<CheckBox>(view, "_saveGameLocal"), contentScroll) - filterY) < 1 &&
                                Math.Abs(PositionY(Field<CheckBox>(view, "_saveGameCandidates"), contentScroll) - filterY) < 1,
                                "四个存档筛选条件应排在同一行。");
                        }
                        if (index == 4)
                        {
                            ListView saves = Field<ListView>(view, "_pendingList");
                            Button configure = FindButton(view, "设置所选目标…");
                            var offset = configure.TransformToVisual(saves).TransformPoint(new Windows.Foundation.Point());
                            Check(size.Width >= 760 ? offset.X < -100 : offset.X is >= 0 and <= 20 && offset.Y < 0,
                                "待恢复选择操作应在宽窗口的列表左侧、窄窗口的列表上方。");
                            Button refresh = FindButton(view, "刷新状态");
                            TextBlock summary = Field<TextBlock>(view, "_pendingSummary");
                            Check(PositionY(refresh, saves) < 0, "刷新入口应在筛选结果上方。");
                            double refreshCenter = PositionY(refresh, contentScroll) + refresh.ActualHeight / 2;
                            double summaryCenter = PositionY(summary, contentScroll) + summary.ActualHeight / 2;
                            Check(Math.Abs(refreshCenter - summaryCenter) < 1, "刷新按钮应与左侧统计文字垂直居中对齐。");
                        }
                        if (index == 5)
                        {
                            Button apply = FindButton(view, "确认并关联此游戏库…");
                            TextBlock timing = FindAll<TextBlock>(contentScroll).Single(text => text.Text == "确认后立即生效");
                            double applyBottom = PositionY(apply, contentScroll) + apply.ActualHeight;
                            double timingBottom = PositionY(timing, contentScroll) + timing.ActualHeight;
                            Check(Math.Abs(applyBottom - timingBottom) < 1, "立即生效提示的下边缘应与关联按钮对齐。");
                        }
                        if (size.Width == 1080) await CaptureAsync(host, $"settings-{size.Width}x{size.Height}-page-{index}-top.png");
                        double navigationY = PositionY(navigation, hostScroll);
                        double actionY = PositionY(save, hostScroll);
                        contentScroll.ChangeView(null, contentScroll.ScrollableHeight, null, true);
                        await Task.Delay(100);
                        var pageContent = (FrameworkElement)contentScroll.Content;
                        double contentBottom = PositionY(pageContent, contentScroll) + pageContent.ActualHeight;
                        Check(contentBottom <= contentScroll.ActualHeight + 1, "正文末尾应能完整滚动到可视区域。");
                        AssertVisible(feedback, hostScroll, "滚动后的操作反馈");
                        AssertVisible(backup, hostScroll, "滚动后的立即备份");
                        Check(Math.Abs(PositionY(navigation, hostScroll) - navigationY) < 1 && Math.Abs(PositionY(save, hostScroll) - actionY) < 1,
                            "滚动设置内容时移动了固定导航或底部操作。");
                        await CaptureAsync(host, $"settings-{size.Width}x{size.Height}-page-{index}.png");
                        string page = ((PivotItem)navigation.Items[index]).Header is TextBlock header ? header.Text : ((PivotItem)navigation.Items[index]).Header?.ToString() ?? "";
                        results.Add($"PASS layout {size.Width}x{size.Height} {page}: content left-aligned with footer; no horizontal clipping; navigation/actions/feedback visible; outer scroll {hostScroll.ScrollableHeight:0.##}; content scroll {contentScroll.ScrollableHeight:0.##}");
                        if (index == 0)
                        {
                            InvokeButton(FindButton(view, "查看日志"));
                            await Task.Delay(100);
                            host.UpdateLayout();
                            TextBox log = Field<TextBox>(view, "_logText");
                            Check(log.Visibility == Visibility.Visible && log.Text.Contains("布局检查"), "展开日志应展示最近的操作结果。");
                            AssertVisible(log, hostScroll, "展开的操作日志");
                            AssertVisible(navigation, hostScroll, "日志展开时的页面导航");
                            AssertVisible(save, hostScroll, "日志展开时的保存按钮");
                            AssertVisible(feedback, hostScroll, "日志展开时的操作反馈");
                            Check(Math.Abs(PositionY(footerActions, hostScroll) + footerActions.ActualHeight - footerBottom.Value) < 1,
                                "展开日志后底部操作栏应保持原位。");
                            AssertActionRowsAligned(view);
                            Check(hostScroll.ScrollableHeight < 2, "展开日志后不应撑高宿主滚动区域。");
                            await CaptureAsync(host, $"settings-{size.Width}x{size.Height}-log-open.png");
                            InvokeButton(FindButton(view, "收起日志"));
                            await Task.Delay(80);
                            Check(log.Visibility == Visibility.Collapsed, "收起日志后应恢复设置内容空间。");
                            results.Add($"PASS log-toggle {size.Width}x{size.Height}: recent results visible; navigation/actions/feedback stay in viewport");
                        }
                        saveState.Visibility = Visibility.Collapsed;
                    }
                    navigation.SelectedIndex = 4;
                    await Task.Delay(120);
                    controller.ShowEmptyPending = true;
                    InvokeButton(FindButton(view, "刷新状态"));
                    await WaitIdleAsync(view);
                    host.UpdateLayout();
                    ScrollViewer emptyScroll = Field<ScrollViewer>(view, "_pageScroll");
                    AssertPageAlignment(emptyScroll, FindButton(view, "保存设置"), 4);
                    Check(Field<ListView>(view, "_pendingList").Items.Count == 0 && Field<TextBlock>(view, "_pendingEmpty").Visibility == Visibility.Visible,
                        "空数据检查应展示待恢复存档的空状态。");
                    await CaptureAsync(host, $"settings-{size.Width}x{size.Height}-pending-empty.png");
                    results.Add($"PASS empty-pending-layout {size.Width}x{size.Height}: zero entries stay left-aligned without clipping");
                    controller.ShowEmptyPending = false;
                    InvokeButton(FindButton(view, "刷新状态"));
                    await WaitIdleAsync(view);
                }
                // 恢复常规尺寸，避免对话框验证被小窗口截断。
                double normalScale = host.XamlRoot.RasterizationScale;
                _window.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1080 * normalScale), (int)(760 * normalScale)));
                await Task.Delay(250);
                navigation.SelectedIndex = 2;
                await Task.Delay(120);
                CheckAutomationInputs(view, results);
                navigation.SelectedIndex = 0;
                await Task.Delay(120);
                await CheckProfileSwitchingAsync(view, controller, results);
                await CheckSettingsCommitAsync(view, controller, results);
                navigation.SelectedIndex = 1;
                await Task.Delay(160);
                await CheckGameSelectionAsync(view, controller, host, navigation, results);
                await CheckSaveSuggestionAsync(view, controller, results);
                await CheckSaveLocationMenuAsync(view, controller, navigation, results);
                await CheckPresentationAsync(view, controller, host, navigation, results);
                await CheckFirstRunSettingsAsync(hostPanel, view, results);
                navigation.SelectedIndex = 4;
                await Task.Delay(120);
                await CheckPendingTargetSwitchAsync(view, controller, results);
                await CheckPendingAndLibraryFiltersAsync(view, controller, navigation, results);
                await CheckHistoryUiAsync(view, controller, host, navigation, results);
                navigation.SelectedIndex = 0;
                await RunMatchingSmokeAsync(view, controller, results);
                File.WriteAllLines(Path.Combine(Program.Output, "result.txt"), results);
            }
            catch (Exception error)
            {
                File.WriteAllLines(Path.Combine(Program.Output, "result.txt"), results);
                File.WriteAllText(Path.Combine(Program.Output, "error.txt"), error.ToString());
                Environment.ExitCode = 1;
            }
            finally { _window.Close(); Exit(); }
        };
        _window.Activate();
    }

    private async Task RunHeadlessTransferChecksAsync()
    {
        var results = new List<string>();
        try
        {
            await CheckCloudTransferTasksAsync(results);
            File.WriteAllLines(Path.Combine(Program.Output, "result.txt"), results);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(Program.Output, "error.txt"), error.ToString());
            Environment.ExitCode = 1;
        }
        finally { Exit(); }
    }

    private static Button FindButton(DependencyObject view, string label) =>
        FindAll<Button>(view).Single(button => button.Content as string == label);

    private static double PositionY(FrameworkElement element, UIElement viewport) =>
        element.TransformToVisual(viewport).TransformPoint(new Windows.Foundation.Point()).Y;

    private static double VerticalCenter(FrameworkElement element, UIElement viewport) =>
        PositionY(element, viewport) + element.ActualHeight / 2;

    private static void AssertActionRowsAligned(DependencyObject root)
    {
        foreach (ActionRow row in FindAll<ActionRow>(root))
        {
            double previousX = double.PositiveInfinity;
            double lineCenter = 0;
            foreach (FrameworkElement child in row.Children.OfType<FrameworkElement>())
            {
                if (child.Visibility != Visibility.Visible || child.ActualHeight <= 0 || child.ActualWidth <= 0) continue;
                double x = child.TransformToVisual(row).TransformPoint(new Windows.Foundation.Point()).X;
                double center = VerticalCenter(child, row);
                if (x <= previousX) lineCenter = center;
                Check(Math.Abs(center - lineCenter) < 1,
                    $"同一操作行的 {child.GetType().Name} 应垂直居中（中心 {center:0.##}，同排 {lineCenter:0.##}）。");
                previousX = x;
            }
        }
    }

    private static void AssertPageAlignment(ScrollViewer scroll, Button save, int pageIndex)
    {
        string[] titles = ["连接云盘", "手动备份内容", "自动备份", "从云端恢复", "待恢复存档", "关联这台电脑的游戏库"];
        TextBlock title = FindAll<TextBlock>(scroll).Single(block => block.Text == titles[pageIndex]);
        var page = (FrameworkElement)scroll.Content;
        double titleLeft = title.TransformToVisual(scroll).TransformPoint(new Windows.Foundation.Point()).X;
        double footerLeft = save.TransformToVisual(scroll).TransformPoint(new Windows.Foundation.Point()).X;
        double pageLeft = page.TransformToVisual(scroll).TransformPoint(new Windows.Foundation.Point()).X;
        if (scroll.VerticalOffset <= 1)
        {
            double titleTop = PositionY(title, scroll);
            Check(titleTop >= -1 && titleTop + title.ActualHeight <= scroll.ActualHeight + 1,
                $"{titles[pageIndex]}切换到顶部时标题应完整显示。");
        }
        Check(Math.Abs(titleLeft - footerLeft) < 1 && Math.Abs(titleLeft - scroll.Padding.Left) < 1,
            $"{titles[pageIndex]}内容未与底部操作左对齐：标题 X={titleLeft:0.##}，操作 X={footerLeft:0.##}。");
        Check(pageLeft >= -1 && pageLeft + page.ActualWidth <= scroll.ActualWidth - scroll.Padding.Right + 1 && scroll.ScrollableWidth < 1,
            $"{titles[pageIndex]}内容发生横向裁切：左边缘={pageLeft:0.##}，宽度={page.ActualWidth:0.##}，视口={scroll.ActualWidth:0.##}。");
    }

    private static void AssertVisible(FrameworkElement element, FrameworkElement viewport, string label)
    {
        Windows.Foundation.Point point = element.TransformToVisual(viewport).TransformPoint(new Windows.Foundation.Point());
        Check(element.ActualWidth > 0 && element.ActualHeight > 0 && point.X >= -1 && point.Y >= -1 &&
            point.X + element.ActualWidth <= viewport.ActualWidth + 1 && point.Y + element.ActualHeight <= viewport.ActualHeight + 1,
            $"{label}超出宿主可视区域：位置({point.X:0.#},{point.Y:0.#}) 大小{element.ActualWidth:0.#}×{element.ActualHeight:0.#}，可视区域{viewport.ActualWidth:0.#}×{viewport.ActualHeight:0.#}。");
    }

    private static void ShowLayoutFeedback(BackupSettingsView view)
    {
        MethodInfo method = typeof(BackupSettingsView).GetMethod("ShowMessage", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("找不到操作反馈入口。");
        method.Invoke(view, ["布局检查：操作结果会显示在这里，滚动设置时仍然可见。", InfoBarSeverity.Informational]);
    }

    private static T Field<T>(BackupSettingsView view, string name) where T : class =>
        typeof(BackupSettingsView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(view) as T
        ?? throw new InvalidOperationException("找不到设置控件：" + name);

    private static async Task CheckFeedbackScopeAsync(BackupSettingsView view, DemoController controller, Pivot navigation, List<string> results)
    {
        TextBlock status = Field<TextBlock>(view, "_status");
        InfoBar feedback = Field<InfoBar>(view, "_feedback");
        Check(Field<TextBlock>(view, "_saveState").Visibility == Visibility.Collapsed, "设置未修改时不应常驻显示已保存提示。");
        for (int index = 0; index < navigation.Items.Count; index++)
        {
            navigation.SelectedIndex = index;
            await Task.Delay(60);
            Check((status.Visibility == Visibility.Visible) == (index == 4), "加载时的待恢复刷新结果只能在待恢复存档页显示。");
        }
        results.Add("PASS initial-refresh-scope: automatic pending refresh stays on the pending tab; saved settings label stays hidden");

        navigation.SelectedIndex = 4;
        await Task.Delay(80);
        var refresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        controller.PendingRefreshWait = refresh.Task;
        InvokeButton(FindButton(view, "刷新状态"));
        await Task.Delay(100);
        Check(controller.IsBusy, "刷新检查应等待模拟任务完成。");
        navigation.SelectedIndex = 1;
        await Task.Delay(100);
        Check(status.Visibility == Visibility.Visible && status.Text.Contains("正在刷新"), "运行进度应在切换页签后仍可查看。");
        refresh.SetResult();
        await WaitIdleAsync(view);
        controller.PendingRefreshWait = null;
        Check(status.Visibility == Visibility.Collapsed && feedback.Visibility == Visibility.Collapsed, "待恢复刷新完成后不应在其他页面显示结果。");
        navigation.SelectedIndex = 4;
        await Task.Delay(80);
        Check(feedback.Visibility == Visibility.Visible && feedback.Message == "待恢复存档已刷新。" && status.Visibility == Visibility.Collapsed,
            "返回待恢复页应只显示一条刷新结果，不能同时重复显示控制器状态。");
        results.Add("PASS refresh-completion-scope: progress follows a running task across tabs; completion stays on its originating tab without duplicate status");

        await WaitForUiAsync(() => FindAll<Button>(view).Any(button => Equals(button.Content, "全选筛选结果") && button.IsEnabled),
            "返回待恢复页后应可批量选择存档。");
        InvokeButton(FindButton(view, "全选筛选结果"));
        await WaitIdleAsync(view);
        Check(PendingChecks(Field<ListView>(view, "_pendingList")).Any(check => check.IsChecked == true) && !feedback.IsOpen && status.Visibility == Visibility.Collapsed,
            "全选应直接更新列表，不额外显示成功提示。");
        InvokeButton(FindButton(view, "取消选择"));
        await WaitIdleAsync(view);
        Check(PendingChecks(Field<ListView>(view, "_pendingList")).All(check => check.IsChecked != true) && !feedback.IsOpen, "取消选择不应额外显示完成提示。");
        Check(!FindButton(view, "设置所选目标…").IsEnabled && !FindButton(view, "恢复所选存档").IsEnabled &&
            Field<TextBlock>(view, "_pendingRestoreHint").Text.Contains("选择一项"),
            "未选项目时应禁用选择相关操作并说明下一步。");
        typeof(BackupSettingsView).GetMethod("ShowMessage", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(view, ["模拟恢复失败。", InfoBarSeverity.Error]);
        Check(feedback.IsOpen && feedback.Severity == InfoBarSeverity.Error && feedback.Visibility == Visibility.Visible,
            "错误应显示在当前页签。");
        navigation.SelectedIndex = 3;
        await Task.Delay(80);
        Check(feedback.Visibility == Visibility.Collapsed, "错误反馈不应出现在无关页面。");
        navigation.SelectedIndex = 4;
        await Task.Delay(80);
        Check(feedback.Visibility == Visibility.Visible, "返回原页面应保留尚未处理的错误。");
        feedback.IsOpen = false;
        Check(status.Visibility == Visibility.Collapsed, "关闭反馈后不应重新冒出旧状态。");
        results.Add("PASS selection-and-errors: selection updates stay silent; errors are retained on their tab; dismissing feedback does not reveal stale status");
        navigation.SelectedIndex = 0;
    }

    private static async Task CheckFeedbackExpiryAsync(BackupSettingsView view, List<string> results)
    {
        var show = typeof(BackupSettingsView).GetMethod("ShowMessage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        InfoBar feedback = Field<InfoBar>(view, "_feedback");
        DispatcherTimer timer = Field<DispatcherTimer>(view, "_feedbackTimer");
        show.Invoke(view, ["成功结果计时检查", InfoBarSeverity.Success]);
        Check(feedback.IsOpen && timer.IsEnabled, "成功提示应打开并启动计时。");
        await Task.Delay(2200);
        show.Invoke(view, ["新的普通结果计时检查", InfoBarSeverity.Informational]);
        await Task.Delay(2000);
        Check(feedback.IsOpen, "新提示不能被上一次提示的计时提前关闭。");
        await Task.Delay(2300);
        Check(!feedback.IsOpen && feedback.Visibility == Visibility.Collapsed && !timer.IsEnabled &&
            Field<TextBlock>(view, "_status").Visibility == Visibility.Collapsed,
            "普通提示应在4秒后收起，且不能露出旧状态。");
        Check(Field<TextBox>(view, "_logText").Text.Contains("新的普通结果计时检查"), "收起提示后应保留操作日志。");
        results.Add("PASS feedback-expiry: success/information expire after 4 seconds; replacement restarts timer; no stale status; logs retained");

        show.Invoke(view, ["旧成功结果", InfoBarSeverity.Success]);
        show.Invoke(view, ["错误结果计时检查", InfoBarSeverity.Error]);
        await Task.Delay(4300);
        Check(feedback.IsOpen && !timer.IsEnabled && feedback.Severity == InfoBarSeverity.Error,
            "错误提示应保留，旧成功提示不能关闭后来的错误。");
        show.Invoke(view, ["警告结果计时检查", InfoBarSeverity.Warning]);
        Check(feedback.IsOpen && !timer.IsEnabled, "警告应等待手动关闭。");
        show.Invoke(view, ["手动关闭检查", InfoBarSeverity.Success]);
        feedback.IsOpen = false;
        Check(!timer.IsEnabled, "手动关闭应停止计时。");
        results.Add("PASS feedback-retention: errors/warnings persist; replacing a timed result stops its timer; manual close stops timer");
    }

    private static void CheckAutomationInputs(BackupSettingsView view, List<string> results)
    {
        ToggleSwitch timer = Field<ToggleSwitch>(view, "_timer");
        ToggleSwitch onExit = Field<ToggleSwitch>(view, "_onExit");
        NumberBox interval = Field<NumberBox>(view, "_interval");
        NumberBox exitDelay = Field<NumberBox>(view, "_exitDelay");
        timer.IsOn = false;
        onExit.IsOn = false;
        Check(!interval.IsEnabled && !exitDelay.IsEnabled, "关闭自动备份时应禁用对应的时间输入。");
        timer.IsOn = true;
        Check(interval.IsEnabled && !exitDelay.IsEnabled, "定时备份应只启用自己的间隔输入。");
        onExit.IsOn = true;
        Check(interval.IsEnabled && exitDelay.IsEnabled, "开启游戏退出备份时应启用等待时间。");
        timer.IsOn = false;
        onExit.IsOn = false;
        results.Add("PASS automation-inputs: timer and exit delay independently follow switches");
    }

    private static async Task CheckProviderGuideLinksAsync(BackupSettingsView view, DemoController controller, List<string> results)
    {
        ComboBox providers = Field<ComboBox>(view, "_providerKind");
        StackPanel oneDrive = Field<StackPanel>(view, "_oauthFields");
        StackPanel google = Field<StackPanel>(view, "_googleFields");
        const string guideUrl = "https://github.com/vibub/PotatoVN-DataBackup/blob/sample/doc/cloud-providers.md";

        foreach (var (kind, fields, section) in new[]
        {
            (ProviderKind.OneDrive, oneDrive, "onedrive"),
            (ProviderKind.GoogleDrive, google, "google-drive")
        })
        {
            providers.IsDropDownOpen = true;
            await Task.Delay(80);
            providers.SelectedItem = providers.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, kind));
            Check(fields.Visibility == Visibility.Collapsed, "选择下拉项的回调内不应切换表单。");
            providers.IsDropDownOpen = false;
            await Task.Delay(120);
            await WaitForUiAsync(() => fields.Visibility == Visibility.Visible &&
                (fields == oneDrive ? google : oneDrive).Visibility == Visibility.Collapsed &&
                fields.Children[0] is StackPanel note &&
                note.Children[0] is TextBlock { TextWrapping: TextWrapping.Wrap } &&
                note.Children[1] is HyperlinkButton { Content: "配置教程" } link &&
                link.IsLoaded && link.ActualHeight > 0 &&
                link.NavigateUri.AbsoluteUri == $"{guideUrl}#{section}",
                $"{kind} 应在实际加载的表单中显示对应教程按钮。");
        }

        providers.SelectedItem = providers.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, ProviderKind.WebDav));
        await Task.Delay(120);
        Check(oneDrive.Visibility == Visibility.Collapsed && google.Visibility == Visibility.Collapsed,
            "WebDAV 表单应隐藏两种 OAuth 渠道的教程链接。");
        Check(Field<TextBlock>(view, "_saveState").Visibility == Visibility.Collapsed, "切回已保存的 WebDAV 类型后，表单内容未改变。");
        results.Add("PASS provider-guide-links: loaded dropdown switches display the correct guide; reverting the provider keeps the form clean");

        ComboBox profiles = Field<ComboBox>(view, "_profilePick");
        ComboBoxItem[] savedItems = profiles.Items.OfType<ComboBoxItem>().ToArray();
        StackPanel webDav = Field<StackPanel>(view, "_webDavFields");
        TextBlock saveState = Field<TextBlock>(view, "_saveState");
        PasswordBox password = Field<PasswordBox>(view, "_password");
        foreach (int index in new[] { 2, 0, 3, 0 })
        {
            Guid? activeBeforeChoice = controller.Settings.ActiveProfileId;
            ProviderProfile selected = controller.Settings.Profiles[index];
            profiles.IsDropDownOpen = true;
            await Task.Delay(80);
            profiles.SelectedIndex = index;
            Check(controller.Settings.ActiveProfileId == activeBeforeChoice,
                "选择下拉项的回调内不应切换已保存渠道。");
            profiles.IsDropDownOpen = false;
            await Task.Delay(120);
            await WaitForUiAsync(() => controller.Settings.ActiveProfileId == selected.Id && profiles.IsEnabled &&
                providers.SelectedItem is ComboBoxItem provider && Equals(provider.Tag, selected.Kind) &&
                saveState.Visibility == Visibility.Collapsed && password.Password.Length == 0,
                "切换已保存渠道时，不提示修改，也不回填旧 WebDAV 密码。");
            Check(profiles.Items.OfType<ComboBoxItem>().SequenceEqual(savedItems), "切换已保存渠道时应保留原来的下拉项。");
        }
        await WaitForUiAsync(() => webDav.Visibility == Visibility.Visible && password.IsLoaded &&
            password.IsEnabled && password.ActualHeight > 0, "WebDAV 密码框应已加载并可编辑。");
        password.Password = "synthetic-new-password";
        await WaitForUiAsync(() => saveState.Visibility == Visibility.Visible, "输入新 WebDAV 密码后应提示未保存。");
        password.Password = "";
        await WaitForUiAsync(() => saveState.Visibility == Visibility.Collapsed, "清空新输入的密码后应恢复未修改状态。");
        results.Add("PASS saved-provider-switching: WebDAV and OAuth profiles switch cleanly; typing and clearing a replacement password updates the form state");
    }

    private static async Task CheckProfileSwitchingAsync(BackupSettingsView view, DemoController controller, List<string> results)
    {
        ComboBox profiles = Field<ComboBox>(view, "_profilePick");
        TextBox endpoint = Field<TextBox>(view, "_endpoint");
        Guid firstId = controller.Settings.Profiles[0].Id;
        Guid secondId = controller.Settings.Profiles[1].Id;
        profiles.SelectedIndex = 1;
        await Task.Delay(120);
        Check(controller.Settings.ActiveProfileId == secondId, "选择渠道后应同步用于备份与恢复，不应再要求设为当前。");
        string original = endpoint.Text;
        endpoint.Text = "https://edited.invalid/dav/";
        await Task.Delay(80);
        profiles.SelectedIndex = 0;
        ContentDialog cancel = await WaitDialogAsync(view, "渠道信息尚未保存");
        cancel.Hide();
        await WaitIdleAsync(view);
        Check(controller.Settings.ActiveProfileId == secondId && endpoint.Text == "https://edited.invalid/dav/", "继续编辑时应保留原渠道及未保存输入。");
        profiles.SelectedIndex = 0;
        ContentDialog discard = await WaitDialogAsync(view, "渠道信息尚未保存");
        InvokeButton(FindAll<Button>(discard).Single(button => button.Name == "SecondaryButton"));
        await WaitIdleAsync(view);
        Check(controller.Settings.ActiveProfileId == firstId && controller.Settings.Profiles[1].Endpoint == original,
            "放弃修改后应切换渠道，且不保存被放弃的输入。");
        endpoint.Text = "https://saved.invalid/dav/";
        await Task.Delay(80);
        profiles.SelectedIndex = 1;
        ContentDialog save = await WaitDialogAsync(view, "渠道信息尚未保存");
        InvokePrimary(save);
        await WaitIdleAsync(view);
        Check(controller.Settings.ActiveProfileId == secondId && controller.Settings.Profiles[0].Endpoint == "https://saved.invalid/dav/",
            "保存并继续应先保存编辑内容，再切换使用的渠道。");
        Check(typeof(BackupSettingsView).GetField("_remotePath", BindingFlags.Instance | BindingFlags.NonPublic) == null,
            "云端目录不应再作为独立配置输入。");
        Check(Field<Button>(view, "_authorizeChannel").Visibility == Visibility.Collapsed, "WebDAV 不应显示浏览器授权按钮。");
        int savedCount = profiles.Items.Count;
        InvokeButton(FindButton(view, "添加渠道"));
        await WaitForUiAsync(() => profiles.IsEnabled && profiles.Items.Count == savedCount + 1,
            "添加渠道应显示未保存的草稿。");
        ComboBoxItem[] savedItems = profiles.Items.OfType<ComboBoxItem>().Take(savedCount).ToArray();
        profiles.SelectedItem = savedItems[1];
        await WaitForUiAsync(() => controller.Settings.ActiveProfileId == secondId &&
            profiles.Items.OfType<ComboBoxItem>().SequenceEqual(savedItems), "离开空白草稿时应只移除草稿项。");
        results.Add("PASS profile-switching: cancel, discard, save, and leaving a blank draft preserve the intended channel state");
    }

    private static async Task CheckSettingsCommitAsync(BackupSettingsView view, DemoController controller, List<string> results)
    {
        var checks = Field<Dictionary<BackupContent, CheckBox>>(view, "_contentChecks");
        var automaticChecks = Field<Dictionary<BackupContent, CheckBox>>(view, "_automaticContentChecks");
        CheckBox covers = checks[BackupContent.Covers];
        ToggleSwitch timer = Field<ToggleSwitch>(view, "_timer");
        BackupContent contentBefore = controller.Settings.Content;
        BackupContent automaticBefore = controller.Settings.GetBackupContent(true);
        bool timerBefore = controller.Settings.TimerEnabled;
        covers.IsChecked = !contentBefore.HasFlag(BackupContent.Covers);
        foreach (var pair in automaticChecks) pair.Value.IsChecked = pair.Key == BackupContent.Saves;
        timer.IsOn = !timerBefore;
        Check(controller.Settings.Content == contentBefore && controller.Settings.GetBackupContent(true) == automaticBefore && controller.Settings.TimerEnabled == timerBefore,
            "编辑内容与自动开关时不应提前改变已生效配置。");
        TextBlock saveState = Field<TextBlock>(view, "_saveState");
        Check(saveState.Visibility == Visibility.Visible && saveState.Text == "有未保存的设置", "编辑后应显示未保存状态。");
        await SaveSettingsAsync(view);
        Check(controller.Settings.Content.HasFlag(BackupContent.Covers) == covers.IsChecked && controller.Settings.AutomaticContent == BackupContent.Saves && controller.Settings.TimerEnabled == timer.IsOn,
            "保存后应提交内容和自动备份设置。");
        Check(saveState.Visibility == Visibility.Collapsed, "提交成功后应收起未保存状态。");
        results.Add("PASS settings-commit: manual content and saves-only automatic content stay independent; both remain drafts until save");
    }

    private static async Task CheckSaveSuggestionAsync(BackupSettingsView view, DemoController controller, List<string> results)
    {
        GameIdentity game = controller.GetGames()[0];
        string expected = Path.Combine(game.LocalDirectory!, "save");
        ListView games = Field<ListView>(view, "_saveGame");
        games.SelectedItem = games.Items.OfType<ListViewItem>().Single(item => ((GameIdentity)item.Tag).Id == game.Id);
        await Task.Delay(120);
        Check(Field<TextBlock>(view, "_saveGameTitle").Text == game.Name, "存档游戏选择器应显示游戏名，安装目录应单独标注。");
        Check(!controller.Settings.SaveConfigs.Any(config => config.GameId == game.Id), "候选位置显示时不应自动添加为备份位置。");
        var suggestions = Field<StackPanel>(view, "_saveSuggestions");
        var heading = suggestions.Children.OfType<TextBlock>().Single(t => t.Text == "候选位置");
        var candidateRow = suggestions.Children.OfType<StackPanel>().Single();
        var badge = candidateRow.Children.OfType<Border>().Single();
        var badgeText = (TextBlock)badge.Child;
        var hint = Field<TextBlock>(view, "_saveLocationHint");
        double Left(FrameworkElement element) => element.TransformToVisual(hint).TransformPoint(new Windows.Foundation.Point()).X;
        Check(badgeText.ActualWidth > 0 && Math.Abs(Left(badgeText)) < 1 && Math.Abs(Left(heading)) < 1 &&
            candidateRow.Children.OfType<TextBlock>().All(text => Math.Abs(Left(text)) < 1),
            $"候选标签文字应与提示、标题、来源和路径左对齐。偏移 {Left(badgeText)}。");
        await CaptureAsync(Field<StackPanel>(view, "_saveGameDetails"), "save-candidate-alignment.png");
        results.Add("PASS candidate-alignment: candidate label, heading, source, path and count share the same left edge");
        InvokeButton(FindButton(view, "检查并添加…"));
        ContentDialog cancelled = await WaitDialogAsync(view, "添加存档位置");
        TextBox candidate = FindAll<TextBox>(cancelled).Single(input => input.Header as string == "存档路径");
        Check(candidate.Text == expected, "候选确认应包含完整save路径，不能退回游戏根目录。");
        Check(FindAll<TextBlock>(cancelled).Any(text => text.Text.Contains("save")), "候选预览应显示save相对规则。");
        Check(FindAll<TextBlock>(cancelled).Any(text => text.Text.StartsWith("已识别为文件夹")) &&
            !FindAll<CheckBox>(cancelled).Any(check => Equals(check.Content, "备份单个文件")), "现有文件夹应自动识别，无需勾选类型。");
        int opened = controller.OpenedFolders.Count;
        InvokeButton(FindButton(cancelled, "打开文件夹"));
        await WaitForUiAsync(() => controller.OpenedFolders.Count == opened + 1, "检查候选时应能打开文件夹。");
        Check(controller.OpenedFolders.Last() == expected && candidate.Text == expected, "打开文件夹必须使用当前候选目录并保留输入。");
        cancelled.Hide();
        await WaitIdleAsync(view);
        Check(!controller.Settings.SaveConfigs.Any(config => config.GameId == game.Id), "取消候选确认不应写入备份位置。");
        Check(!Field<InfoBar>(view, "_feedback").IsOpen, "取消候选确认不应弹出未修改或成功提示。");
        var candidates = Field<CheckBox>(view, "_saveGameCandidates");
        candidates.IsChecked = true;
        await WaitForUiAsync(() => games.Items.Count == 1 && games.SelectedItem != null, "候选筛选应仅显示有未确认位置的游戏。");
        InvokeButton(FindButton(view, "检查并添加…"));
        ContentDialog confirmed = await WaitDialogAsync(view, "添加存档位置");
        await CaptureAsync(confirmed, "save-candidate-confirmation.png");
        InvokePrimary(confirmed);
        await WaitIdleAsync(view);
        SaveLocation location = controller.Settings.SaveConfigs.Single(config => config.GameId == game.Id).Locations.Single();
        await WaitForUiAsync(() => games.Items.Count == 0, "确认最后一个位置后，应从候选筛选中移除游戏及尾分隔符变体。");
        Check(Field<TextBlock>(view, "_saveGameTitle").Text == game.Name, "候选全部确认后应保留详情页。");
        candidates.IsChecked = false;
        await WaitForUiAsync(() => games.SelectedItem != null, "取消候选筛选后应恢复当前游戏。");
        results.Add("PASS candidate-filter-save: confirmed and duplicate paths leave the results without changing the active game");
        Check(location.BaseKind == SaveBaseKind.GameRoot && location.RelativePath.Replace('\\', '/') == "save",
            "确认候选后应保存为游戏目录下的save相对规则。");
        ListView roots = Field<ListView>(view, "_saveRoots");
        Check(roots.Items.Count == 1 && ((ListViewItem)roots.Items[0]).Tag.ToString()!.Contains(expected), "已保存位置应展示完整save路径，不能只展示安装目录。");
        results.Add("PASS save-candidate: full save path and relative rule shown; candidate stays unconfigured until confirmed; cancel leaves settings unchanged");
        Check(!FindAll<Button>(view).Any(button => button.Content as string == "检查并添加…"), "已加入备份的位置不应再次作为未配置候选显示。");
        int savesBefore = controller.SaveCalls;
        MethodInfo edit = typeof(BackupSettingsView).GetMethod("EditSaveLocationAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Task duplicate = (Task)edit.Invoke(view, [null, expected + Path.DirectorySeparatorChar, false, CancellationToken.None])!;
        ContentDialog duplicateDialog = await WaitDialogAsync(view, "添加存档位置");
        InvokePrimary(duplicateDialog);
        await Task.Delay(150);
        Check(!duplicate.IsCompleted && FindAll<InfoBar>(duplicateDialog).Any(info => info.IsOpen && info.Message.Contains("已加入备份")),
            "重复添加同一存档路径时应保留对话框并明确提示已加入备份。");
        Check(controller.SaveCalls == savesBefore && controller.Settings.SaveConfigs.Single(config => config.GameId == game.Id).Locations.Count == 1,
            "重复添加及路径尾分隔符变化不应写配置或增加位置。");
        duplicateDialog.Hide();
        await duplicate;
        await CheckLooseSaveSuggestionsAsync(view, controller, results);
        results.Add("PASS save-path-deduplication: trailing separator candidates collapse; configured candidate disappears; repeated manual add is rejected without writes");
    }

    private static async Task CheckLooseSaveSuggestionsAsync(BackupSettingsView view, DemoController controller, List<string> results)
    {
        var game = controller.GetGames()[0];
        var config = controller.Settings.SaveConfigs.Single(c => c.GameId == game.Id);
        string original = game.LocalDirectory!;
        string root = Directory.CreateDirectory(Path.Combine(original, "loose")).FullName;
        string[] names = ["story_sf.sav", "story_tyrano_auto_save.sav", "story_tyrano_data.sav"];
        foreach (var file in names.Append("snapshot_blob.bin")) File.WriteAllText(Path.Combine(root, file), "demo");
        var pending = new TaskCompletionSource<IReadOnlyList<SavePathSuggestion>>();
        CancellationToken previous = default;
        int calls = 0;
        controller.SuggestionsOverride = (selected, token) =>
        {
            if (++calls == 1) { previous = token; return pending.Task; }
            return Task.Run(() => SaveArchiveService.FindSavePathSuggestions(selected, [], token, [], ""), token);
        };
        try
        {
            game.LocalDirectory = root;
            InvokeButton(FindButton(view, "重新检查存档位置"));
            await WaitIdleAsync(view);
            ListView games = Field<ListView>(view, "_saveGame");
            games.SelectedItem = games.Items.OfType<ListViewItem>().Single(row => ((GameIdentity)row.Tag).Id != game.Id);
            Check(previous.IsCancellationRequested, "切换游戏必须取消旧检测。");
            games.SelectedItem = games.Items.OfType<ListViewItem>().Single(row => ((GameIdentity)row.Tag).Id == game.Id);
            await WaitForUiAsync(() => FindAll<Button>(view).Any(b => Equals(b.Content, "检查并批量添加…")), "没有显示散存档候选。");
            pending.SetResult([new SavePathSuggestion(Path.Combine(root, "stale.sav"), true, "过期候选")]);
            await Task.Delay(100);
            Check(!FindAll<Button>(view).Any(b => Equals(b.Content, "检查并添加…")), "过期结果不得混入新候选。");
            int before = controller.SaveCalls;
            InvokeButton(FindButton(view, "检查并批量添加…"));
            var picker = await WaitDialogAsync(view, "选择存档文件或文件夹");
            var list = FindAll<ListView>(picker).Single();
            Check(list.SelectedItems.Count == names.Length && list.SelectedItems.OfType<ListViewItem>().All(row =>
                FindAll<TextBlock>((DependencyObject)row.Content).Any(text => names.Contains(text.Text))),
                "必须只预选根目录内的三个存档文件。");
            InvokeButton(FindButton(picker, "打开文件夹"));
            await WaitForUiAsync(() => controller.OpenedFolders.LastOrDefault() == root, "批量检查应打开当前浏览的目录。");
            Check(list.SelectedItems.Count == names.Length, "打开目录不应影响存档预选。");
            picker.Hide();
            await WaitIdleAsync(view);
            Check(before == controller.SaveCalls, "取消散存档候选不应保存。");
            InvokeButton(FindButton(view, "检查并批量添加…"));
            picker = await WaitDialogAsync(view, "选择存档文件或文件夹");
            list = FindAll<ListView>(picker).Single();
            list.SelectedItems.RemoveAt(0);
            InvokePrimary(picker);
            await WaitIdleAsync(view);
            await WaitForUiAsync(() => FindAll<Button>(view).Any(b => Equals(b.Content, "检查并添加…")), "未确认的文件应保留为单个候选。");
            Check(controller.SaveCalls == before + 1 && config.Locations.Count(l => l.IsFile && l.BaseKind == SaveBaseKind.GameRoot &&
                names.Contains(l.RelativePath)) == 2, "只能一次保存用户选中的两个散存档。");
            results.Add("PASS loose-save-candidates: real discovery, stale scan cancellation, preselection, cancel, subset and remaining candidate");
        }
        finally
        {
            controller.SuggestionsOverride = null;
            game.LocalDirectory = original;
            config.Locations.RemoveAll(l => names.Contains(l.RelativePath));
            InvokeButton(FindButton(view, "重新检查存档位置"));
            await WaitIdleAsync(view);
        }
    }

    private async Task CheckFirstRunSettingsAsync(StackPanel hostPanel, BackupSettingsView originalView, List<string> results)
    {
        var controller = new DemoController();
        controller.Settings.Profiles.Clear();
        controller.Settings.ActiveProfileId = null;
        var view = new BackupSettingsView(controller, () => WinRT.Interop.WindowNative.GetWindowHandle(_window!));
        hostPanel.Children.Clear();
        hostPanel.Children.Add(view);
        await Task.Delay(200);
        Field<TextBox>(view, "_deviceName").Text = "新设备（合成测试）";
        await SaveSettingsAsync(view);
        Check(controller.SaveCalls == 1 && controller.Settings.Profiles.Count == 0 && controller.Settings.DeviceName == "新设备（合成测试）",
            "首次运行应允许先保存其他设置，无需验证空白渠道表单。");
        Field<TextBox>(view, "_endpoint").Text = "https://first-run.invalid/dav/";
        await Task.Delay(80);
        Field<ToggleSwitch>(view, "_timer").IsOn = true;
        Check(controller.Settings.Profiles.Count == 0 && !controller.Settings.TimerEnabled,
            "首次填写渠道并打开自动备份时仍应等待保存。");
        await SaveSettingsAsync(view);
        Check(controller.Settings.Profiles.Count == 1 && controller.Settings.ActiveProfileId == controller.Settings.Profiles[0].Id && controller.Settings.TimerEnabled,
            "首次保存应同时添加渠道、设为当前并保存自动备份。");
        Check(controller.Settings.Profiles[0].RepositoryFolder == "PotatoVN_Data", "新渠道应采用固定的 PotatoVN_Data 目录。");
        results.Add("PASS first-run-settings: other settings save without a channel; completed draft and automation save together into PotatoVN_Data");
        hostPanel.Children.Clear();
        hostPanel.Children.Add(originalView);
        await Task.Delay(200);
    }

    private static Task SaveSettingsAsync(BackupSettingsView view)
    {
        MethodInfo method = typeof(BackupSettingsView).GetMethod("SaveAllSettingsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (Task)method.Invoke(view, null)!;
    }

    private static async Task CheckPendingTargetSwitchAsync(BackupSettingsView view, DemoController controller, List<string> results)
    {
        ListView pending = Field<ListView>(view, "_pendingList");
        PendingRestore entry = controller.GetPending().Single(item => item.Status == RestoreStatus.Ready);
        string? previousOverride = entry.TargetOverride;
        entry.TargetOverride = Path.Combine(Program.Output, "old-game-target");
        foreach (CheckBox check in PendingChecks(pending)) check.IsChecked = ((PendingRestore)check.Tag).Id == entry.Id;
        MethodInfo method = typeof(BackupSettingsView).GetMethod("ConfigurePendingTargetAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        int operationsBefore = controller.OperationCalls;
        Task operation = (Task)method.Invoke(view, [CancellationToken.None])!;
        ContentDialog dialog = await WaitDialogAsync(view, "设置存档恢复位置");
        GameSearchPicker game = FindAll<GameSearchPicker>(dialog).Single();
        TextBox target = FindAll<TextBox>(dialog).Single(input => input.Header as string == "本机目标路径");
        Check(target.Text == entry.TargetOverride, "恢复位置对话框应显示已有自定义目标。");
        await EnterGameQueryAsync(game, "星夜旅程 starlightrunner");
        Check(game.HasPendingQuery && game.SelectedId == entry.LocalGameId && target.Text == entry.TargetOverride &&
            game.Results.Items.OfType<ListViewItem>().Count(row => ((GameSearchItem)row.Tag).Id != null) == 1,
            "按中文名和 EXE 筛选待恢复目标不应自动改选或清空原目标。");
        Guid anotherGame = controller.GetGames().First(candidate => candidate.Id != entry.LocalGameId).Id;
        game.SelectedId = anotherGame;
        Check(target.Text.Length == 0, "更换恢复对应游戏时必须清除旧游戏的自定义路径。");
        await CaptureAsync(dialog, "pending-target-switch.png");
        dialog.Hide();
        await operation;
        Check(controller.OperationCalls == operationsBefore, "取消恢复位置编辑不应保存或触发恢复操作。");
        entry.TargetOverride = previousOverride;
        results.Add("PASS pending-target-switch: changing game clears old custom path; cancelling performs no configuration or restore call");
    }

    private static async Task WaitIdleAsync(BackupSettingsView view)
    {
        FieldInfo operation = typeof(BackupSettingsView).GetField("_operationCts", BindingFlags.Instance | BindingFlags.NonPublic)!;
        for (int attempt = 0; attempt < 50; attempt++)
        {
            await Task.Delay(40);
            if (operation.GetValue(view) == null) return;
        }
        throw new InvalidOperationException("操作未在预期时间内完成。");
    }

    private static void InvokeButton(Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        if (peer.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
            throw new InvalidOperationException("测试按钮不支持自动调用。");
        invoke.Invoke();
    }

    private static string CreateEmpty(string path) { File.WriteAllBytes(path, []); return path; }
    private static IEnumerable<T> FindAll<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T target) yield return target;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            foreach (T child in FindAll<T>(VisualTreeHelper.GetChild(parent, index))) yield return child;
    }
    private static IEnumerable<CheckBox> PendingChecks(ListView pending) => pending.Items.OfType<ListViewItem>()
        .SelectMany(item => ((StackPanel)item.Tag).Children.OfType<CheckBox>());

    private static async Task CheckPendingAndLibraryFiltersAsync(BackupSettingsView view, DemoController controller,
        Pivot navigation, List<string> results)
    {
        ListView pending = Field<ListView>(view, "_pendingList");
        Button restore = FindButton(view, "恢复所选存档");
        Button configure = FindButton(view, "设置所选目标…");
        TextBlock hint = Field<TextBlock>(view, "_pendingRestoreHint");
        DropDownButton filterButton = Field<DropDownButton>(view, "_pendingVersionFilterButton");
        ScrollViewer page = Field<ScrollViewer>(view, "_pageScroll");
        var filter = (Flyout)filterButton.Flyout;
        bool opened = false;
        filter.Opened += (_, _) => opened = true;
        double listTop = PositionY(pending, page);
        double extent = page.ExtentHeight;
        filter.ShowAt(filterButton);
        await WaitForUiAsync(() => opened, "版本筛选应打开原生浮层。");
        Check(Math.Abs(PositionY(pending, page) - listTop) < 1 && Math.Abs(page.ExtentHeight - extent) < 1,
            "打开版本筛选浮层不得挤占正文高度。");
        filter.Hide();
        await Task.Delay(100);

        Check(pending.Items.Count == 2, "结果中每款游戏应只显示一组。");
        var gameRow = pending.Items.OfType<ListViewItem>().Single(item =>
            ((StackPanel)item.Tag).Children.OfType<CheckBox>().Any(check => ((PendingRestore)check.Tag).Status == RestoreStatus.Ready));
        var gameContent = (StackPanel)((Border)gameRow.Content).Child;
        var header = (Grid)gameContent.Children[0];
        ComboBox versionPicker = header.Children.OfType<ComboBox>().Single();
        Check(Grid.GetColumn(versionPicker) == 1 && versionPicker.Items.Count == 3,
            "游戏右侧应可选择新旧快照和未记录版本的暂存。");
        var ready = PendingChecks(pending).Single(check => ((PendingRestore)check.Tag).Status == RestoreStatus.Ready);
        var restored = PendingChecks(pending).Single(check => ((PendingRestore)check.Tag).Status == RestoreStatus.Restored);
        foreach (CheckBox check in PendingChecks(pending)) check.IsChecked = check == ready;
        Check(restore.IsEnabled && configure.IsEnabled, "选中一个有效目标后应可设置或恢复。");
        restored.IsChecked = true;
        Check(!restore.IsEnabled && !configure.IsEnabled && hint.Text.Contains("同一目标"),
            "多个位置指向同一目标时应就地提示冲突并禁用恢复。");
        var latest = versionPicker.SelectedItem;
        string older = controller.GetPending().Single(item => item.Status == RestoreStatus.PendingPath).BackupVersions.Single()
            .CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        versionPicker.SelectedItem = versionPicker.Items.OfType<ComboBoxItem>()
            .Single(item => ToolTipService.GetToolTip(item) is string label && label.StartsWith(older, StringComparison.Ordinal));
        Check(PendingChecks(pending).Any(check => ((PendingRestore)check.Tag).Status == RestoreStatus.PendingPath) &&
            !PendingChecks(pending).Any(check => ((PendingRestore)check.Tag).Status == RestoreStatus.Restored),
            "选择较旧快照应替换本游戏的存档位置。");
        Check(PendingChecks(pending).Count(check => check.IsChecked == true) == 1 &&
            PendingChecks(pending).Single(check => check.IsChecked == true).Tag == ready.Tag,
            "切换快照只保留同一份共用存档的勾选。");
        versionPicker.SelectedItem = latest;
        foreach (CheckBox check in PendingChecks(pending)) check.IsChecked = false;

        var statuses = Field<Dictionary<RestoreStatus, CheckBox>>(view, "_pendingStatusFilters");
        statuses[RestoreStatus.Ready].IsChecked = true;
        statuses[RestoreStatus.Restored].IsChecked = true;
        Check(PendingChecks(pending).Count() == 2, "状态勾选应显示任一选中状态。");
        StackPanel versionFilters = Field<StackPanel>(view, "_pendingVersionFilters");
        CheckBox[] versions = versionFilters.Children.OfType<CheckBox>().ToArray();
        Check(versions.Length == 3 && ((TextBlock)versions[0].Content).Text.Contains("2 个游戏") &&
            ((TextBlock)versions[2].Content).Text.Contains("版本未记录"), "过滤项应按真实备份快照和旧暂存归组。");
        versions[0].IsChecked = true;
        Check(PendingChecks(pending).Count() == 2, "版本与状态筛选应取交集。");
        statuses[RestoreStatus.Ready].IsChecked = false;
        statuses[RestoreStatus.Restored].IsChecked = false;
        Check(pending.Items.Count == 2 && PendingChecks(pending).Count() == 3, "同一快照应显示其中的多款游戏及其地址。");
        versions[1].IsChecked = true;
        Check(PendingChecks(pending).Count(check => ((PendingRestore)check.Tag).Status == RestoreStatus.Ready) == 1,
            "多选快照时，同一份存档只显示一次。");
        versions[0].IsChecked = false;
        versions[1].IsChecked = false;
        versions[2].IsChecked = true;
        Check(PendingChecks(pending).Single().Tag is PendingRestore { Status: RestoreStatus.Failed },
            "旧暂存筛选应显示版本未记录的任务。");
        versions[2].IsChecked = false;
        var search = Field<TextBox>(view, "_pendingSearch");
        search.Text = "星空の旅 StarlightRunner.exe 演示设备";
        await WaitForUiAsync(() => pending.Items.Count == 1 && PendingChecks(pending).Any(check =>
            ((PendingRestore)check.Tag).LocalGameId == controller.GetGames()[0].Id), "待恢复区应按关联游戏原名、EXE 与设备组合筛选。");
        search.Text = "仅保留游戏信息";
        await WaitForUiAsync(() => pending.Items.Count == 1 && PendingChecks(pending).Any(check => check.Tag is PendingRestore { Status: RestoreStatus.PendingLink }),
            "输入游戏名应直接定位待恢复条目。");
        PendingChecks(pending).Single().IsChecked = true;
        Check(configure.IsEnabled && !restore.IsEnabled && hint.Text.Contains("设置所选目标"),
            "缺少目标时应保留设置入口，并在恢复按钮旁说明操作。");
        search.Text = "";
        await WaitForUiAsync(() => pending.Items.Count == 2, "清除搜索后应恢复全部游戏。");
        foreach (CheckBox check in PendingChecks(pending)) check.IsChecked = false;

        navigation.SelectedIndex = 5;
        await Task.Delay(120);
        StackPanel libraries = Field<StackPanel>(view, "_libraryRows");
        ComboBox picker = FindAll<ComboBox>(libraries).Single(combo => Equals(combo.Header, "选择现有游戏库"));
        TextBox target = FindAll<TextBox>(libraries).Single(box => Equals(box.Header, "或指定本机文件夹"));
        Button apply = FindButton(libraries, "确认并关联此游戏库…");
        Check(!apply.IsEnabled, "没有目标时应禁用关联。");
        string original = controller.Settings.LibraryMappings.Single().OriginalPath;
        TextBlock oldPath = FindAll<TextBlock>(libraries).Single(block => block.Text == original);
        Check(oldPath.TextWrapping == TextWrapping.Wrap && oldPath.IsTextSelectionEnabled, "旧设备路径应完整显示、可换行和复制。");
        picker.SelectedIndex = 0;
        await Task.Delay(50);
        LocalLibrary local = controller.GetLocalLibraries().Single();
        Check(target.Text == local.Path && apply.IsEnabled, "选择本机库应填入其真实路径并启用关联。");
        target.Text = Path.Combine(local.Path, "save");
        await Task.Delay(50);
        Check(picker.SelectedItem == null, "手动编辑路径后不能仍提交上一个库的ID。");
        InvokeButton(apply);
        ContentDialog confirm = await WaitDialogAsync(view, "确认游戏库对应位置");
        Check(FindAll<TextBlock>(confirm).Any(block => block.Text.Contains(target.Text)), "确认时应显示本机目标。");
        confirm.Hide();
        await WaitIdleAsync(view);
        Check(controller.LastLibraryAssociation == null, "取消关联不应调用保存。");
        InvokeButton(FindButton(libraries, "确认并关联此游戏库…"));
        InvokePrimary(await WaitDialogAsync(view, "确认游戏库对应位置"));
        await WaitIdleAsync(view);
        Check(controller.LastLibraryAssociation is { } saved && saved.Path == target.Text && saved.LibraryId == null,
            "确认自定义目录后应只传递实际路径。");
        results.Add("PASS pending-versions-and-library: one row per game, version switching and shared selection, overlay without reflow, snapshot/status search, conflict hints and library confirmation");
    }

    private static T? Find<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T target) return target;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (Find<T>(VisualTreeHelper.GetChild(parent, i)) is { } child) return child;
        return null;
    }
}

internal sealed class DemoController : IBackupUiController
{
    private readonly List<GameIdentity> _games;
    private readonly List<PendingRestore> _pending;
    public BackupSettings Settings { get; } = new();
    public DemoController()
    {
        string local = Path.Combine(Program.Output, "synthetic-game"); Directory.CreateDirectory(local);
        string save = Path.Combine(local, "save");
        Directory.CreateDirectory(save);
        File.WriteAllText(Path.Combine(save, "slot001.sav"), "Synthetic save content for isolated UI checks.");
        _games = [new GameIdentity { Id = Guid.NewGuid(), Name = "本地游戏（演示）", LocalDirectory = local,
                LocalExecutablePath = Path.Combine(local, "StarlightRunner.exe"), LocalSaveNames = ["星空の旅", "星夜旅程", "繁星之旅"] },
            new GameIdentity { Id = Guid.NewGuid(), Name = "仅保留游戏信息的长名称游戏，用于验证窗口缩小时两行换行和状态标签仍然可读（演示）",
                LocalSaveNames = ["夜の図書館", null, ""] }];
        ProviderProfile profile = new() { Name = "演示 WebDAV", Endpoint = "https://example.invalid/dav/", Kind = ProviderKind.WebDav };
        Settings.Profiles.Add(profile); Settings.ActiveProfileId = profile.Id;
        Settings.Profiles.Add(new ProviderProfile { Name = "第二云盘（演示）", Endpoint = "https://second.invalid/dav/", Kind = ProviderKind.WebDav });
        Settings.Profiles.Add(new ProviderProfile { Name = "演示 OneDrive", Kind = ProviderKind.OneDrive, ClientId = "synthetic-onedrive" });
        Settings.Profiles.Add(new ProviderProfile { Name = "演示 Google Drive", Kind = ProviderKind.GoogleDrive, ClientId = "synthetic-google" });
        var now = DateTimeOffset.UtcNow;
        var current = new PendingBackupVersion("snapshots/current", now, "演示设备");
        var older = new PendingBackupVersion("snapshots/older", now.AddHours(-1), "演示设备");
        // 云端记录没有本机原名、中文名、目录和 EXE，必须按已关联的本机 ID 补充搜索词。
        var cloudGame = new GameIdentity { Id = Guid.NewGuid(), Name = _games[0].Name };
        _pending = Enum.GetValues<RestoreStatus>().Select(status => new PendingRestore
        {
            ProfileId = profile.Id, ProfileName = profile.Name, Status = status, LocationId = "demo-root",
            LocalGameId = status == RestoreStatus.PendingLink ? null : _games[0].Id,
            TargetPath = status is RestoreStatus.PendingLink or RestoreStatus.PendingPath ? null : Path.Combine(local, "savedata"),
            BackupVersions = status switch
            {
                RestoreStatus.Ready => [current, older],
                RestoreStatus.Restored or RestoreStatus.PendingLink => [current],
                RestoreStatus.PendingPath => [older],
                _ => []
            },
            Manifest = new SaveManifest { Game = status == RestoreStatus.PendingLink ? _games[1] : cloudGame, Id = status.ToString(), CapturedUtc = now,
                ManifestPath = "v1/saves/demo/" + status + "/manifest.json", Locations = [new SaveLocation { Id = "demo-root", BaseKind = SaveBaseKind.GameRoot, RelativePath = "savedata" }] }
        }).ToList();
        Settings.LibraryMappings.Add(new PendingLibraryMapping
        {
            Id = "demo-library", Name = "旧设备游戏库（演示）",
            OriginalPath = @"D:\Program\Galgame\Archive\LocalGames\HEAT-SOFT", SourceJson = """{"SourceType":1}"""
        });
        Libraries = [new LocalLibrary(Guid.NewGuid(), "本机游戏库（演示）", local, LibraryKind.Folder)];
    }
    public string? CoverOverride { get; set; }
    public string? GetGameCoverPath(Guid gameId) => gameId == _games[0].Id
        ? CoverOverride ?? Path.Combine(AppContext.BaseDirectory, "sample-cover.jpg") : null;
    public IReadOnlyList<GameIdentity> GetGames() => _games;
    public Func<GameIdentity, CancellationToken, Task<IReadOnlyList<SavePathSuggestion>>>? SuggestionsOverride { get; set; }
    public Task<IReadOnlyList<SavePathSuggestion>> GetSavePathSuggestionsAsync(GameIdentity game, CancellationToken ct)
    {
        if (SuggestionsOverride != null) return SuggestionsOverride(game, ct);
        return Task.FromResult<IReadOnlyList<SavePathSuggestion>>(game.Id == _games[0].Id
            ? [new SavePathSuggestion(Path.Combine(_games[0].LocalDirectory!, "save"), false, "隔离宿主检测候选"),
                new SavePathSuggestion(Path.Combine(_games[0].LocalDirectory!, "save") + Path.DirectorySeparatorChar, false, "尾分隔符相同路径候选")]
            : []);
    }
    public bool ShowEmptyPending { get; set; }
    public IReadOnlyList<PendingRestore> GetPending() => ShowEmptyPending ? Array.Empty<PendingRestore>() : _pending;
    public long PendingBytes => 1024 * 1024 * 12;
    public int? BackupProgressPercent { get; private set; }
    public int OpenDataFolderCalls { get; private set; }
    public Task OpenDataFolderAsync() { OpenDataFolderCalls++; return Task.CompletedTask; }
    public List<string> OpenedFolders { get; } = [];
    public bool FailOpenFolder { get; set; }
    public Task OpenFolderAsync(string path)
    {
        if (FailOpenFolder) throw new IOException("模拟目录打开失败");
        OpenedFolders.Add(path);
        return Task.CompletedTask;
    }
    public void SetBackupProgress(int? percent) { IsBusy = percent != null; BackupProgressPercent = percent; StateChanged?.Invoke(); }
    public bool IsBusy { get; private set; }
    public string Status { get; private set; } = "隔离界面检查：使用合成资料，不连接云端或真实游戏库。";
    public event Action? StateChanged;
    public Task? PendingRefreshWait { get; set; }
    public int SaveCalls { get; private set; }
    public int OperationCalls { get; private set; }
    public Task SaveSettingsAsync()
    {
        SaveCalls++;
        if (Program.Interactive) File.WriteAllText(Path.Combine(Program.Output, "interactive-state.json"), JsonSerializer.Serialize(Settings, BackupJson.Options));
        return Task.CompletedTask;
    }
    public async Task RefreshPendingAsync(CancellationToken token)
    {
        IsBusy = true;
        Status = "正在刷新待恢复区…";
        StateChanged?.Invoke();
        try
        {
            await (PendingRefreshWait ?? Task.CompletedTask);
            token.ThrowIfCancellationRequested();
            Status = "待恢复区已刷新。";
        }
        finally { IsBusy = false; StateChanged?.Invoke(); }
    }
    public void CancelCurrentOperation() { }
    private Task Disabled() { OperationCalls++; return Task.FromException(new InvalidOperationException("隔离界面检查不执行真实操作。")); }
    public Task SetSecretAsync(Guid id, string suffix, string value) => Disabled();
    public Task AuthorizeAsync(Guid id, CancellationToken token) => Disabled();
    public Task ProbeAsync(Guid id, CancellationToken token) => Disabled();
    public Task BackupAsync(CancellationToken token) => Disabled();
    public IReadOnlyList<SnapshotManifest> Snapshots { get; set; } = [];
    public Task<IReadOnlyList<SnapshotManifest>> ListSnapshotsAsync(CancellationToken token) => Task.FromResult(Snapshots);
    public Task RestoreSnapshotAsync(SnapshotManifest snapshot, BackupContent content, CancellationToken token, RestoreMatchingDecisions? matching = null) => Disabled();
    public Task ConfigureGameMappingAsync(Guid backupId, Guid localId, CancellationToken token)
    {
        OperationCalls++;
        Settings.GameMappings.RemoveAll(item => item.BackupGameId == backupId);
        Settings.GameMappings.Add(new GameMatchMapping { BackupGameId = backupId, LocalGameId = localId });
        return Task.CompletedTask;
    }
    public Task ConfigurePendingAsync(Guid id, Guid? game, string? path, CancellationToken token) => Disabled();
    public Task RestorePendingAsync(IReadOnlyList<Guid> ids, CancellationToken token) => Disabled();
    public Task ClearPendingAsync(IReadOnlyList<Guid> ids, CancellationToken token) => Disabled();
    private IReadOnlyList<LocalLibrary> Libraries { get; }
    public IReadOnlyList<LocalLibrary> GetLocalLibraries() => Libraries;
    public (string Path, Guid? LibraryId)? LastLibraryAssociation { get; private set; }
    public Task ApplyLibraryMappingAsync(string id, string target, Guid? targetLibraryId, CancellationToken token)
    {
        PendingLibraryMapping mapping = Settings.LibraryMappings.Single(item => item.Id == id);
        mapping.TargetPath = target;
        mapping.TargetLibraryId = targetLibraryId;
        LastLibraryAssociation = (target, targetLibraryId);
        return Task.CompletedTask;
    }
}
