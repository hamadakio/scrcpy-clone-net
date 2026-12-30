using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace ScrcpyClient.Installer;

public partial class MainWindow : Window
{
    private readonly bool _isUpdateMode;
    private readonly int? _waitForPid;
    private readonly string? _cliSourceZip;
    private readonly bool _relaunchAfter;

    public MainWindow(
        bool isUpdateMode = false,
        int? waitForPid = null,
        string? sourceZip = null,
        string? targetDir = null,
        bool relaunchAfter = false)
    {
        InitializeComponent();

        _isUpdateMode = isUpdateMode;
        _waitForPid = waitForPid;
        _cliSourceZip = sourceZip;
        _relaunchAfter = relaunchAfter;

        var existingDir = InstallerEngine.GetExistingInstallDir();
        InstallDirTextBox.Text = !string.IsNullOrWhiteSpace(targetDir)
            ? targetDir
            : (existingDir ?? InstallerEngine.GetDefaultInstallDir());

        if (!string.IsNullOrWhiteSpace(existingDir) && Directory.Exists(existingDir))
        {
            UninstallButton.Visibility = Visibility.Visible;
            InstallButton.Content = "Atualizar / Reinstalar";
        }

        var siblingZip = InstallerEngine.FindSiblingZip();
        if (!string.IsNullOrWhiteSpace(sourceZip) && File.Exists(sourceZip))
        {
            SourceLocalZipRadio.IsChecked = true;
            LocalZipTextBox.Text = sourceZip;
        }
        else if (siblingZip is not null)
        {
            SourceLocalZipRadio.IsChecked = true;
            LocalZipTextBox.Text = siblingZip;
        }

        if (_isUpdateMode)
        {
            TitleText.Text = "Atualizando Scrcpy Clone .NET...";
            SubtitleText.Text = "Aguarde enquanto os novos arquivos são instalados.";
            LaunchAfterCheck.IsChecked = relaunchAfter;
            Loaded += async (_, _) => await ExecuteInstallAsync(autoClose: true);
        }
    }

    private void SourceRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (LocalZipRow is not null)
            LocalZipRow.IsEnabled = SourceLocalZipRadio.IsChecked == true;
    }

    private void BrowseDirButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Escolha a pasta de instalação",
            InitialDirectory = Directory.Exists(InstallDirTextBox.Text) ? InstallDirTextBox.Text : null,
        };
        if (dialog.ShowDialog(this) == true)
            InstallDirTextBox.Text = dialog.FolderName;
    }

    private void BrowseZipButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Selecione ScrcpyClient-win-x64.zip",
            Filter = "Pacote Zip (*.zip)|*.zip|Todos (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) == true)
        {
            LocalZipTextBox.Text = dialog.FileName;
            SourceLocalZipRadio.IsChecked = true;
        }
    }

    private async void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteInstallAsync(autoClose: false);
    }

    private async Task ExecuteInstallAsync(bool autoClose)
    {
        string installDir = InstallDirTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(installDir))
        {
            StatusText.Text = "Informe uma pasta de instalação válida.";
            return;
        }

        InstallButton.IsEnabled = false;
        UninstallButton.IsEnabled = false;
        CancelButton.IsEnabled = false;

        try
        {
            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                Progress.Value = p.Percent;
                StatusText.Text = p.Status;
            });

            string zipPath;
            string version = InstallerEngine.GetInstallerVersion();

            if (!string.IsNullOrWhiteSpace(_cliSourceZip) && File.Exists(_cliSourceZip))
            {
                zipPath = _cliSourceZip;
            }
            else if (SourceLocalZipRadio.IsChecked == true)
            {
                zipPath = LocalZipTextBox.Text.Trim();
                if (!File.Exists(zipPath))
                    throw new FileNotFoundException("Selecione um arquivo .zip válido.");
            }
            else
            {
                StatusText.Text = "Consultando última release no GitHub...";
                var release = await InstallerEngine.FetchLatestReleaseAsync();
                version = release.Version;
                zipPath = await InstallerEngine.DownloadLatestZipAsync(release, progress);
            }

            await InstallerEngine.InstallFromZipAsync(
                zipPath,
                installDir,
                version,
                createDesktopShortcut: DesktopShortcutCheck.IsChecked == true,
                waitForPid: _waitForPid,
                progress: progress);

            if (LaunchAfterCheck.IsChecked == true || _relaunchAfter)
                InstallerEngine.LaunchInstalledApp(installDir);

            if (autoClose)
            {
                Close();
                return;
            }

            MessageBox.Show(
                this,
                $"Scrcpy Clone .NET instalado com sucesso em:\n{installDir}",
                "Instalação concluída",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Close();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Erro: {ex.Message}";
            MessageBox.Show(this, $"Falha na instalação/atualização:\n{ex.Message}", "Erro", MessageBoxButton.OK, MessageBoxImage.Error);
            InstallButton.IsEnabled = true;
            UninstallButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
        }
    }

    private void UninstallButton_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this,
            "Deseja desinstalar o Scrcpy Clone .NET?",
            "Confirmar desinstalação",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        InstallerEngine.Uninstall(InstallDirTextBox.Text.Trim());
        MessageBox.Show(this, "Desinstalação concluída.", "Scrcpy Clone .NET", MessageBoxButton.OK, MessageBoxImage.Information);
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();
}
