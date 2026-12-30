using System.Windows;
using Microsoft.Win32;

namespace ScrcpyClient.Updates;

public partial class UpdateWindow : Window
{
    private UpdateReleaseInfo? _latestRelease;
    private readonly Action _requestAppExit;

    public UpdateWindow(Action requestAppExit, UpdateCheckResult? initialResult = null)
    {
        InitializeComponent();
        _requestAppExit = requestAppExit;
        CurrentVersionText.Text = $"Versão atual: v{GitHubUpdateService.GetCurrentVersionString()}";

        if (initialResult is not null)
            ApplyCheckResult(initialResult);
        else
            Loaded += async (_, _) => await RunCheckAsync();
    }

    private async Task RunCheckAsync()
    {
        CheckButton.IsEnabled = false;
        DownloadUpdateButton.IsEnabled = false;
        StatusText.Text = "Verificando novas versões no GitHub Releases...";

        var result = await GitHubUpdateService.CheckForUpdateAsync();
        ApplyCheckResult(result);
        CheckButton.IsEnabled = true;
    }

    private void ApplyCheckResult(UpdateCheckResult result)
    {
        _latestRelease = result.Latest;

        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            StatusText.Text = result.ErrorMessage;
            DownloadUpdateButton.IsEnabled = false;
            return;
        }

        if (result.IsUpdateAvailable && result.Latest is not null)
        {
            StatusText.Text = $"Nova versão disponível: {result.Latest.TagName} ({result.Latest.Title})";
            NotesText.Text = string.IsNullOrWhiteSpace(result.Latest.Notes)
                ? "Sem notas de versão informadas."
                : result.Latest.Notes;
            DownloadUpdateButton.IsEnabled = !string.IsNullOrWhiteSpace(result.Latest.ZipDownloadUrl);
        }
        else if (result.Latest is not null)
        {
            StatusText.Text = $"Você já está na versão mais recente (v{result.CurrentVersion}).";
            NotesText.Text = string.IsNullOrWhiteSpace(result.Latest.Notes)
                ? $"Última release publicada: {result.Latest.TagName}"
                : $"Última release ({result.Latest.TagName}):\n\n{result.Latest.Notes}";
            DownloadUpdateButton.IsEnabled = false;
        }
    }

    private async void CheckButton_Click(object sender, RoutedEventArgs e)
    {
        await RunCheckAsync();
    }

    private async void DownloadUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_latestRelease is null)
            return;

        CheckButton.IsEnabled = false;
        DownloadUpdateButton.IsEnabled = false;
        LocalZipButton.IsEnabled = false;
        DownloadProgress.Visibility = Visibility.Visible;
        DownloadProgress.Value = 0;
        StatusText.Text = $"Baixando {_latestRelease.TagName}...";

        try
        {
            var progress = new Progress<double>(p =>
            {
                DownloadProgress.Value = p;
                StatusText.Text = $"Baixando {_latestRelease.TagName}... {p:0}%";
            });

            var zipPath = await GitHubUpdateService.DownloadReleaseZipAsync(_latestRelease, progress);
            StatusText.Text = "Aplicando atualização e reiniciando...";
            GitHubUpdateService.LaunchUpdateAndExit(zipPath);
            Close();
            _requestAppExit();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Erro ao atualizar: {ex.Message}";
            CheckButton.IsEnabled = true;
            DownloadUpdateButton.IsEnabled = true;
            LocalZipButton.IsEnabled = true;
            DownloadProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void LocalZipButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Selecione o pacote de atualização (.zip)",
            Filter = "Pacote Scrcpy Clone (*.zip)|*.zip|Todos os arquivos (*.*)|*.*",
        };

        if (dialog.ShowDialog(this) != true)
            return;

        if (!GitHubUpdateService.ValidateUpdateZip(dialog.FileName))
        {
            MessageBox.Show(
                this,
                "O arquivo selecionado não contém ScrcpyClient.exe na raiz do .zip.",
                "Arquivo inválido",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            GitHubUpdateService.LaunchUpdateAndExit(dialog.FileName);
            Close();
            _requestAppExit();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Erro ao aplicar atualização: {ex.Message}", "Erro", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenReleasesButton_Click(object sender, RoutedEventArgs e)
    {
        GitHubUpdateService.OpenReleasesPage(_latestRelease?.HtmlUrl);
    }
}
