using System.Windows;

namespace ScrcpyClient.Installer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var args = e.Args;
        if (HasFlag(args, "--uninstall"))
        {
            bool silent = HasFlag(args, "--silent");
            if (!silent)
            {
                var answer = MessageBox.Show(
                    "Deseja realmente desinstalar o Scrcpy Clone .NET?",
                    "Desinstalar Scrcpy Clone .NET",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes)
                {
                    Shutdown();
                    return;
                }
            }

            InstallerEngine.Uninstall(GetArgValue(args, "--target"));
            if (!silent)
            {
                MessageBox.Show(
                    "Scrcpy Clone .NET foi desinstalado com sucesso.",
                    "Desinstalação concluída",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

        bool isUpdateMode = HasFlag(args, "--update");
        int? waitPid = int.TryParse(GetArgValue(args, "--pid"), out int pid) ? pid : null;
        string? sourceZip = GetArgValue(args, "--source");
        string? targetDir = GetArgValue(args, "--target");
        bool relaunch = HasFlag(args, "--relaunch");

        var win = new MainWindow(isUpdateMode, waitPid, sourceZip, targetDir, relaunch);
        win.Show();
    }

    private static bool HasFlag(string[] args, string flag)
        => args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetArgValue(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
