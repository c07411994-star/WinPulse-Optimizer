using System.Windows;
using Microsoft.Win32;
using WinPulseOptimizer.Services;

namespace WinPulseOptimizer;

public partial class InstallLocalWindow : Window
{
    public LocalInstallOptions? SelectedOptions { get; private set; }

    public InstallLocalWindow()
    {
        InitializeComponent();
        WindowChromeHelper.EnableDarkTitleBar(this);

        TxtTargetDir.Text = LocalInstallService.DefaultInstallDirectory;

        bool hasPortableData = LocalInstallService.HasPortableDataToMigrate();
        RowMigrateData.Visibility = hasPortableData ? Visibility.Visible : Visibility.Collapsed;
        ChkMigrateData.IsChecked = hasPortableData;
    }

    private void BtnBrowseDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "選擇 WinPulse 本機安裝資料夾",
            InitialDirectory = LocalInstallService.DefaultInstallDirectory
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            TxtTargetDir.Text = dialog.FolderName;
            TxtValidationError.Visibility = Visibility.Collapsed;
        }
    }

    private void BtnResetDefaultDir_Click(object sender, RoutedEventArgs e)
    {
        TxtTargetDir.Text = LocalInstallService.DefaultInstallDirectory;
        TxtValidationError.Visibility = Visibility.Collapsed;
    }

    private void BtnConfirmInstall_Click(object sender, RoutedEventArgs e)
    {
        var dir = TxtTargetDir.Text.Trim();
        var (isValid, error) = LocalInstallService.ValidateTargetDirectory(dir);
        if (!isValid)
        {
            TxtValidationError.Text = error;
            TxtValidationError.Visibility = Visibility.Visible;
            return;
        }

        SelectedOptions = new LocalInstallOptions(
            TargetDirectory: dir,
            MigratePortableData: ChkMigrateData.IsChecked == true,
            CreateStartMenuShortcut: ChkStartMenu.IsChecked == true,
            CreateDesktopShortcut: ChkDesktop.IsChecked == true,
            RegisterWindowsUninstaller: ChkRegisterUninstall.IsChecked == true);

        DialogResult = true;
        Close();
    }
}
