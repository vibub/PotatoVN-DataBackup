using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace PotatoVN.App.PluginBase.BackupUi;

public sealed partial class BackupSettingsView
{
    private static string? _lastSavePickerDirectory;

    private static Border SaveTypeBadge(bool isFile) =>
        isFile ? StatusBadge("文件") : StatusBadge("文件夹", StatusTone.Info);

    private Button OpenSaveFolderButton(Func<string?> currentPath, InfoBar error)
    {
        var button = new Button { Content = "打开文件夹" };
        button.Click += async (_, _) =>
        {
            try
            {
                // 点击时再读取当前路径，只向系统传递目录，不启动存档文件。
                string? path = currentPath();
                if (path == null || !Path.IsPathFullyQualified(path)) throw new IOException("请先选择完整路径。");
                path = NormalizeSavePath(path);
                string? folder = File.Exists(path) ? Path.GetDirectoryName(path) : path;
                if (!Directory.Exists(folder)) throw new IOException("目录不存在或无法访问。");
                error.IsOpen = false;
                await _controller.OpenFolderAsync(folder);
            }
            catch (Exception exception)
            {
                error.Message = $"无法打开文件夹。{exception.GetBaseException().Message}";
                error.IsOpen = true;
            }
        };
        return button;
    }

    private async Task<IReadOnlyList<PickedSavePath>> PickSavePathsAsync(string? preferredDirectory, IReadOnlyList<PickedSavePath> previous)
    {
        string? directory = null;
        var error = new InfoBar { Severity = InfoBarSeverity.Error };
        var address = TextInput("浏览目录", "输入文件夹路径，如 %APPDATA%");
        var up = new Button { Content = "上一级" };
        var go = new Button { Content = "前往" };
        var open = OpenSaveFolderButton(() => directory, error);
        var navigation = Row();
        navigation.Children.Add(up);
        navigation.Children.Add(go);
        navigation.Children.Add(open);
        var choices = new ListView { SelectionMode = ListViewSelectionMode.Extended, IsItemClickEnabled = false,
            Height = Math.Clamp((XamlRoot?.Size.Height ?? 680) - 340, 120, 320) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(choices, "可选文件和文件夹");
        var body = Stack(8);
        body.Children.Add(address);
        body.Children.Add(navigation);
        body.Children.Add(SecondaryText("双击打开文件夹，按 Ctrl 或 Shift 可多选。"));
        body.Children.Add(error);
        body.Children.Add(choices);
        ContentDialog dialog = NewDialog("选择存档文件或文件夹", body, "添加所选项");
        dialog.SecondaryButtonText = "添加当前文件夹";

        void UpdateButtons()
        {
            dialog.IsPrimaryButtonEnabled = directory != null && choices.SelectedItems.Count > 0;
            dialog.IsSecondaryButtonEnabled = directory != null && Path.GetDirectoryName(directory) != null;
            dialog.DefaultButton = dialog.IsPrimaryButtonEnabled ? ContentDialogButton.Primary : ContentDialogButton.Close;
            up.IsEnabled = open.IsEnabled = directory != null;
        }

        void Navigate(string? target)
        {
            try
            {
                string? folder = target == null ? null : NormalizeSavePath(Environment.ExpandEnvironmentVariables(target.Trim().Trim('"')));
                var entries = (folder == null
                    ? DriveInfo.GetDrives().Where(drive => drive.IsReady).Select(drive => new PickedSavePath(drive.Name, false))
                    : new DirectoryInfo(folder).EnumerateFileSystemInfos().Select(item => new PickedSavePath(item.FullName, item is FileInfo)))
                    .OrderBy(item => item.IsFile).ThenBy(item => Path.GetFileName(item.Path), StringComparer.CurrentCultureIgnoreCase).ToArray();
                directory = folder;
                if (folder != null) _lastSavePickerDirectory = folder;
                address.Text = folder ?? "";
                choices.Items.Clear();
                foreach (PickedSavePath entry in entries)
                {
                    var label = Row();
                    label.Children.Add(SaveTypeBadge(entry.IsFile));
                    label.Children.Add(Heading(folder == null ? entry.Path : Path.GetFileName(entry.Path), "BodyTextBlockStyle"));
                    choices.Items.Add(new ListViewItem { Tag = entry, Content = label });
                }
                error.IsOpen = false;
                UpdateButtons();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                error.Message = $"无法打开此文件夹。{exception.Message}";
                error.IsOpen = true;
            }
        }

        void GoToAddress()
        {
            if (string.IsNullOrWhiteSpace(address.Text)) Navigate(null);
            else if (Path.IsPathFullyQualified(Environment.ExpandEnvironmentVariables(address.Text.Trim().Trim('"'))))
                Navigate(address.Text);
            else
            {
                error.Message = "请输入完整的文件夹路径。";
                error.IsOpen = true;
            }
        }

        bool OpenFolder(object originalSource)
        {
            DependencyObject? element = originalSource as DependencyObject;
            while (element != null && !ReferenceEquals(element, choices))
            {
                if (element is ListViewItem { Tag: PickedSavePath { IsFile: false } entry })
                {
                    Navigate(entry.Path);
                    return true;
                }
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }

        choices.SelectionChanged += (_, _) => UpdateButtons();
        choices.DoubleTapped += (_, args) => args.Handled = OpenFolder(args.OriginalSource);
        choices.KeyDown += (_, args) => { if (args.Key == VirtualKey.Enter) args.Handled = OpenFolder(args.OriginalSource); };
        address.KeyDown += (_, args) =>
        {
            if (args.Key != VirtualKey.Enter) return;
            args.Handled = true;
            GoToAddress();
        };
        up.Click += (_, _) => { if (directory != null) Navigate(Path.GetDirectoryName(directory)); };
        go.Click += (_, _) => GoToAddress();

        Navigate(Directory.Exists(preferredDirectory) ? preferredDirectory :
            Directory.Exists(_lastSavePickerDirectory) ? _lastSavePickerDirectory : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var previouslySelected = previous.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (ListViewItem row in choices.Items.OfType<ListViewItem>())
            if (row.Tag is PickedSavePath item && previouslySelected.Contains(item.Path)) choices.SelectedItems.Add(row);
        UpdateButtons();
        ContentDialogResult result = await dialog.ShowAsync();
        return result switch
        {
            ContentDialogResult.Primary => choices.SelectedItems.OfType<ListViewItem>().Select(item => (PickedSavePath)item.Tag).ToArray(),
            ContentDialogResult.Secondary when directory != null => [new PickedSavePath(directory, false)],
            _ => []
        };
    }

    private sealed record PickedSavePath(string Path, bool IsFile);

    private Task<string?> PickPathAsync(bool file = false, string? preferredDirectory = null)
    {
        // 使用宿主实际 Window，兼容没有 ContentIslandEnvironment 的旧宿主。
        IntPtr handle = _getWindowHandle?.Invoke() ?? IntPtr.Zero;
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException("未能取得主窗口，请重新打开云备份页面后再选择路径。");
        return Task.FromResult(DesktopPathPicker.Pick(handle, file, preferredDirectory));
    }

    private Button BrowsePathButton(TextBox target, bool file = false, string? preferredDirectory = null)
    {
        var button = new Button { Content = file ? "浏览文件…" : "浏览文件夹…" };
        button.Click += async (_, _) =>
        {
            try
            {
                string? path = await PickPathAsync(file, preferredDirectory);
                if (path != null) target.Text = path;
            }
            catch (Exception error) { ShowMessage(error.GetBaseException().Message, InfoBarSeverity.Error); }
        };
        return button;
    }
}
