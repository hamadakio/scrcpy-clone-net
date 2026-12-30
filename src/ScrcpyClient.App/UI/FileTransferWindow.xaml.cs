using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using ScrcpyClient.Adb;

namespace ScrcpyClient.UI;

public partial class FileTransferWindow : Window
{
    private readonly AdbManager _adb;
    private readonly AdbDevice _device;
    private readonly ObservableCollection<string> _apkQueue = [];
    private List<AdbRemoteEntry> _allEntries = [];
    private string _currentPath = "/sdcard/Download";
    private bool _isBusy;

    public FileTransferWindow(AdbManager adb, AdbDevice device, int initialTabIndex = 0)
    {
        InitializeComponent();
        _adb = adb;
        _device = device;

        DeviceSubtitleText.Text = $"{device.DisplayName}  •  {device.Serial}  •  {device.VersionLabel}";
        ApkQueueList.ItemsSource = _apkQueue;
        _apkQueue.CollectionChanged += (_, _) =>
        {
            ApkEmptyHint.Visibility = _apkQueue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        };

        MainTabControl.SelectedIndex = Math.Clamp(initialTabIndex, 0, 1);
        Loaded += async (_, _) => await LoadDirectoryAsync(_currentPath);
    }

    // ================= FILE TRANSFER TAB =================

    private async Task LoadDirectoryAsync(string path)
    {
        if (_isBusy)
            return;

        string normalized = AdbParser.NormalizeRemotePath(path);
        SetBusy(true, $"Listando {normalized}...");
        try
        {
            _allEntries = await _adb.ListRemoteDirectoryAsync(_device.Serial, normalized);
            _currentPath = normalized;
            RemotePathTextBox.Text = _currentPath;
            ApplyHiddenFilter();
            SetStatus($"{RemoteFilesList.Items.Count} item(ns) em {_currentPath}  •  Arraste arquivos aqui para enviar.");
        }
        catch (Exception ex)
        {
            SetStatus($"Erro ao listar {normalized}: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ApplyHiddenFilter()
    {
        bool showHidden = ShowHiddenCheck.IsChecked == true;
        RemoteFilesList.ItemsSource = showHidden
            ? _allEntries
            : _allEntries.Where(e => !e.IsHidden).ToList();
    }

    private void ShowHiddenCheck_Changed(object sender, RoutedEventArgs e) => ApplyHiddenFilter();

    private async void QuickFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
            await LoadDirectoryAsync(path);
    }

    private async void NavigateUp_Click(object sender, RoutedEventArgs e)
    {
        string normalized = AdbParser.NormalizeRemotePath(_currentPath);
        if (normalized == "/")
            return;

        int lastSlash = normalized.LastIndexOf('/');
        string parent = lastSlash <= 0 ? "/" : normalized[..lastSlash];
        await LoadDirectoryAsync(parent);
    }

    private async void NavigateGo_Click(object sender, RoutedEventArgs e)
        => await LoadDirectoryAsync(RemotePathTextBox.Text);

    private async void RemotePathTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await LoadDirectoryAsync(RemotePathTextBox.Text);
        }
    }

    private async void RefreshFolder_Click(object sender, RoutedEventArgs e)
        => await LoadDirectoryAsync(_currentPath);

    private async void RemoteFilesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RemoteFilesList.SelectedItem is AdbRemoteEntry entry && entry.IsDirectory)
            await LoadDirectoryAsync(entry.FullPath);
    }

    private async void UploadFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = $"Enviar arquivos para {_currentPath}",
            Multiselect = true,
            Filter = "Todos os arquivos (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true || dialog.FileNames.Length == 0)
            return;

        await PushPathsAsync(dialog.FileNames);
    }

    private async void UploadFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = $"Escolha a pasta para enviar para {_currentPath}",
        };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;

        await PushPathsAsync([dialog.FolderName]);
    }

    private async Task PushPathsAsync(IReadOnlyList<string> localPaths)
    {
        if (_isBusy || localPaths.Count == 0)
            return;

        string targetDir = _currentPath.EndsWith('/') ? _currentPath : _currentPath + "/";
        SetBusy(true, $"Enviando {localPaths.Count} item(ns) para {_currentPath}...");
        int okCount = 0;
        var errors = new List<string>();

        try
        {
            foreach (var local in localPaths)
            {
                string name = Path.GetFileName(local.TrimEnd('\\', '/'));
                SetStatus($"Enviando {name} → {_currentPath}...");
                var res = await _adb.PushFileAsync(_device.Serial, local, targetDir);
                if (res.Success)
                    okCount++;
                else
                    errors.Add($"{name}: {res.StdErr} {res.StdOut}".Trim());
            }
        }
        finally
        {
            SetBusy(false);
        }

        await LoadDirectoryAsync(_currentPath);
        if (errors.Count == 0)
            SetStatus($"{okCount} item(ns) enviado(s) para {_currentPath}.");
        else
            MessageBox.Show(this, $"Enviados: {okCount}/{localPaths.Count}\n\nErros:\n{string.Join("\n", errors)}", "Transferência", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void DownloadSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = RemoteFilesList.SelectedItems.Cast<AdbRemoteEntry>().ToList();
        if (selected.Count == 0)
        {
            SetStatus("Selecione um ou mais arquivos/pastas para baixar.");
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Escolha a pasta de destino no PC",
        };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;

        SetBusy(true, $"Baixando {selected.Count} item(ns)...");
        int okCount = 0;
        var errors = new List<string>();

        try
        {
            foreach (var entry in selected)
            {
                SetStatus($"Baixando {entry.Name}...");
                string localDest = Path.Combine(dialog.FolderName, entry.Name);
                var res = await _adb.PullFileAsync(_device.Serial, entry.FullPath, localDest);
                if (res.Success)
                    okCount++;
                else
                    errors.Add($"{entry.Name}: {res.StdErr} {res.StdOut}".Trim());
            }
        }
        finally
        {
            SetBusy(false);
        }

        if (errors.Count == 0)
            SetStatus($"{okCount} item(ns) baixado(s) para {dialog.FolderName}.");
        else
            MessageBox.Show(this, $"Baixados: {okCount}/{selected.Count}\n\nErros:\n{string.Join("\n", errors)}", "Download", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        string? name = PromptFolderName();
        if (string.IsNullOrWhiteSpace(name))
            return;

        string target = _currentPath == "/" ? "/" + name.Trim() : _currentPath + "/" + name.Trim();
        SetBusy(true, $"Criando pasta {name}...");
        try
        {
            var res = await _adb.CreateRemoteDirectoryAsync(_device.Serial, target);
            if (!res.Success)
                MessageBox.Show(this, $"Não foi possível criar a pasta:\n{res.StdErr} {res.StdOut}".Trim(), "Erro", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }

        await LoadDirectoryAsync(_currentPath);
    }

    private string? PromptFolderName()
    {
        var prompt = new Window
        {
            Title = "Nova Pasta no Celular",
            Width = 360,
            Height = 155,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = (System.Windows.Media.Brush)FindResource("BgCanvasBrush"),
            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
        };

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Nome da nova pasta:", Margin = new Thickness(0, 0, 0, 6) });
        var tb = new TextBox
        {
            Style = (Style)FindResource("DarkTextBoxStyle"),
            Margin = new Thickness(0, 0, 0, 12),
        };
        panel.Children.Add(tb);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancelar", Style = (Style)FindResource("SecondaryButtonStyle"), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var ok = new Button { Content = "Criar", Style = (Style)FindResource("PrimaryButtonStyle"), IsDefault = true };
        ok.Click += (_, _) => prompt.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);

        prompt.Content = panel;
        prompt.Loaded += (_, _) => tb.Focus();
        return prompt.ShowDialog() == true ? tb.Text.Trim() : null;
    }

    private void FilesArea_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void FilesArea_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            await PushPathsAsync(files);
    }

    // ================= APK INSTALLER TAB =================

    private void SelectApks_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Selecione um ou mais arquivos APK",
            Filter = "Pacotes Android (*.apk)|*.apk|Todos os arquivos (*.*)|*.*",
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) != true)
            return;

        AddApksToQueue(dialog.FileNames);
    }

    private void AddApksToQueue(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) &&
                !_apkQueue.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                _apkQueue.Add(path);
            }
        }
    }

    private void ClearApks_Click(object sender, RoutedEventArgs e)
    {
        _apkQueue.Clear();
        ApkLogTextBox.Text = "Lista limpa.";
    }

    private void ApkArea_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void ApkArea_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            AddApksToQueue(files);
    }

    private async void InstallApks_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        if (_apkQueue.Count == 0)
        {
            SetStatus("Adicione pelo menos um arquivo .apk.");
            return;
        }

        bool replace = ApkReplaceCheck.IsChecked == true;
        bool downgrade = ApkDowngradeCheck.IsChecked == true;
        bool grant = ApkGrantPermsCheck.IsChecked == true;
        bool splitMultiple = ApkSplitMultipleCheck.IsChecked == true;

        var apks = _apkQueue.ToList();
        ApkLogTextBox.Clear();
        SetBusy(true, $"Instalando {apks.Count} APK(s) em {_device.DisplayName}...");

        try
        {
            if (splitMultiple && apks.Count > 1)
            {
                AppendApkLog($"[install-multiple] Instalando {apks.Count} splits juntos...");
                var res = await _adb.InstallMultipleApksAsync(_device.Serial, apks, replace, downgrade, grant);
                AppendApkLog(FormatResult(res));
                SetStatus(res.Success ? "Split APK instalado com sucesso!" : "Falha ao instalar Split APK.");
            }
            else
            {
                int okCount = 0;
                foreach (var apk in apks)
                {
                    string name = Path.GetFileName(apk);
                    AppendApkLog($"→ Instalando {name}...");
                    var res = await _adb.InstallApkAsync(_device.Serial, apk, replace, downgrade, grant);
                    AppendApkLog(FormatResult(res));
                    if (res.Success) okCount++;
                }
                SetStatus($"Concluído: {okCount}/{apks.Count} APK(s) instalado(s).");
            }
        }
        catch (Exception ex)
        {
            AppendApkLog($"ERRO: {ex.Message}");
            SetStatus($"Erro na instalação: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string FormatResult(AdbCommandResult res)
    {
        var combined = $"{res.StdOut}\n{res.StdErr}".Trim();
        if (string.IsNullOrEmpty(combined))
            return res.Success ? "Success" : $"Falha (código {res.ExitCode})";
        return combined;
    }

    private void AppendApkLog(string line)
    {
        ApkLogTextBox.AppendText(line + Environment.NewLine);
        ApkLogTextBox.ScrollToEnd();
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _isBusy = busy;
        BusyProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        UploadFilesButton.IsEnabled = !busy;
        UploadFolderButton.IsEnabled = !busy;
        DownloadSelectedButton.IsEnabled = !busy;
        NewFolderButton.IsEnabled = !busy;
        SelectApksButton.IsEnabled = !busy;
        ClearApksButton.IsEnabled = !busy;
        InstallApksButton.IsEnabled = !busy;
        if (status is not null)
            SetStatus(status);
    }

    private void SetStatus(string text) => StatusText.Text = text;
}
