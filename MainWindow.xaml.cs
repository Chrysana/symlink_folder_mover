using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace FolderMover;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select the folder to move" };
        if (dialog.ShowDialog() == true)
        {
            SourcePath.Text = dialog.FolderName;
        }
    }

    private void BrowseDestination_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select destination parent folder" };
        if (dialog.ShowDialog() == true)
        {
            DestinationPath.Text = dialog.FolderName;
        }
    }

    private void Path_TextChanged(object sender, TextChangedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        var source = SourcePath.Text.Trim();
        var destParent = DestinationPath.Text.Trim();

        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(destParent))
        {
            PreviewPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var folderName = Path.GetFileName(source.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(folderName))
        {
            PreviewPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var finalDest = Path.Combine(destParent, folderName);
        PreviewMoveTo.Text = finalDest;
        PreviewSymlink.Text = $"{source}  →  {finalDest}";
        PreviewPanel.Visibility = Visibility.Visible;
    }

    private async void MoveAndLink_Click(object sender, RoutedEventArgs e)
    {
        var source = SourcePath.Text.Trim().TrimEnd('\\', '/');
        var destParent = DestinationPath.Text.Trim().TrimEnd('\\', '/');

        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(destParent))
        {
            MessageBox.Show("Please select both a source folder and a destination.", "Missing Input",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!Directory.Exists(source))
        {
            MessageBox.Show("Source folder does not exist.", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        if (new DirectoryInfo(source).Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            MessageBox.Show("The source folder is already a symbolic link — nothing to do.", "Already a Symlink",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!Directory.Exists(destParent))
        {
            MessageBox.Show("Destination parent folder does not exist.", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var folderName = Path.GetFileName(source);
        var finalDest = Path.Combine(destParent, folderName);

        if (source.Equals(finalDest, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Source and destination are the same folder.", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        bool overwrite = false;

        // Conflict check: destination exists and has files
        if (Directory.Exists(finalDest) && Directory.EnumerateFileSystemEntries(finalDest).Any())
        {
            var result = MessageBox.Show(
                $"The destination already exists and is not empty:\n{finalDest}\n\n" +
                "• Yes  — Merge (skip files that already exist at the destination)\n" +
                "• No   — Replace (overwrite files that already exist)\n" +
                "• Cancel — Abort",
                "Destination Not Empty",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Cancel) return;
            overwrite = result == MessageBoxResult.No;
        }

        MoveButton.IsEnabled = false;
        Log($"Starting move: {source}  →  {finalDest}");

        ProgressPanel.Visibility = Visibility.Visible;
        ProgressBar.IsIndeterminate = true;
        ProgressBar.Value = 0;
        ProgressStatus.Text = "Preparing...";
        ProgressPercent.Text = "";

        var progress = new Progress<ProgressInfo>(info =>
        {
            ProgressBar.IsIndeterminate = info.Indeterminate;
            if (!info.Indeterminate && info.Total > 0)
            {
                ProgressBar.Value = (double)info.Done / info.Total * 100;
                ProgressPercent.Text = $"{info.Done} / {info.Total}";
                Log($"[{info.Done + 1}/{info.Total}] {info.CurrentFile}");
            }
            else
            {
                ProgressPercent.Text = "";
            }
            ProgressStatus.Text = info.CurrentFile;
        });

        try
        {
            await Task.Run(() => MoveDirectory(source, finalDest, overwrite, progress));
        }
        catch (Exception ex)
        {
            Log($"ERROR during move: {ex.Message}");
            MessageBox.Show($"Failed to move folder:\n{ex.Message}", "Move Failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
            ProgressPanel.Visibility = Visibility.Collapsed;
            MoveButton.IsEnabled = true;
            return;
        }

        // Remove source if still present (e.g. manual copy path leaves an empty tree)
        if (Directory.Exists(source))
        {
            try { Directory.Delete(source, true); }
            catch (Exception ex)
            {
                Log($"WARNING: Could not remove original folder: {ex.Message}");
            }
        }

        Log("Creating symbolic link...");

        try
        {
            Directory.CreateSymbolicLink(source, finalDest);
        }
        catch (Exception ex)
        {
            Log($"ERROR creating symlink: {ex.Message}");
            MessageBox.Show(
                $"Files were moved but the symbolic link could not be created:\n{ex.Message}\n\n" +
                "Ensure the app is running as Administrator.",
                "Symlink Failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
            MoveButton.IsEnabled = true;
            return;
        }

        ProgressBar.IsIndeterminate = false;
        ProgressBar.Value = 100;
        ProgressStatus.Text = "Done";
        ProgressPercent.Text = "";

        Log($"Done!  Symlink: {source}  →  {finalDest}");
        MessageBox.Show(
            $"Success!\n\nFolder moved to:\n  {finalDest}\n\nSymbolic link created at:\n  {source}",
            "Complete", MessageBoxButton.OK, MessageBoxImage.Information);

        ProgressPanel.Visibility = Visibility.Collapsed;
        MoveButton.IsEnabled = true;
    }

    private record struct ProgressInfo(int Done, int Total, string CurrentFile, bool Indeterminate);

    // Moves source into dest. Uses fast Directory.Move when possible (same drive, dest absent).
    private static void MoveDirectory(string source, string dest, bool overwrite, IProgress<ProgressInfo> progress)
    {
        if (!Directory.Exists(dest))
        {
            try
            {
                progress.Report(new ProgressInfo(0, 1, "Moving folder...", true));
                Directory.Move(source, dest);
                return;
            }
            catch (IOException)
            {
                // Cross-drive move — fall through to manual copy
            }
        }

        // Manual copy + delete (cross-drive or dest already exists)
        int total = CountFiles(source);
        int[] counter = [0];
        CopyDirectory(source, dest, overwrite, progress, counter, total);
        Directory.Delete(source, true);
    }

    private static void CopyDirectory(string source, string dest, bool overwrite,
        IProgress<ProgressInfo> progress, int[] counter, int total)
    {
        Directory.CreateDirectory(dest);

        foreach (var file in Directory.EnumerateFiles(source))
        {
            var fileName = Path.GetFileName(file);
            var destFile = Path.Combine(dest, fileName);
            progress.Report(new ProgressInfo(counter[0], total, fileName, false));
            if (overwrite || !File.Exists(destFile))
                File.Copy(file, destFile, overwrite);
            counter[0]++;
        }

        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)), overwrite, progress, counter, total);
        }
    }

    private static int CountFiles(string dir)
    {
        int count = Directory.EnumerateFiles(dir).Count();
        foreach (var sub in Directory.EnumerateDirectories(dir))
            count += CountFiles(sub);
        return count;
    }

    private void Log(string message)
    {
        Dispatcher.Invoke(() =>
        {
            LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\n");
            LogBox.ScrollToEnd();
        });
    }
}
