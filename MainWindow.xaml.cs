using Microsoft.Win32;
using System.IO;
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
            SourcePath.Text = dialog.FolderName;
    }

    private void BrowseDestination_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select destination parent folder" };
        if (dialog.ShowDialog() == true)
            DestinationPath.Text = dialog.FolderName;
    }

    private void Path_TextChanged(object sender, TextChangedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        if (!TryResolvePaths(out var source, out var finalDest))
        {
            PreviewPanel.Visibility = Visibility.Collapsed;
            return;
        }

        PreviewMoveTo.Text = finalDest;
        PreviewSymlink.Text = $"{source}  →  {finalDest}";
        PreviewPanel.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Normalizes the two input boxes into an absolute source folder and the final
    /// destination path (destination parent + source folder name).
    /// </summary>
    private bool TryResolvePaths(out string source, out string finalDest)
    {
        source = finalDest = "";
        var rawSource = SourcePath.Text.Trim();
        var rawDestParent = DestinationPath.Text.Trim();
        if (rawSource.Length == 0 || rawDestParent.Length == 0)
            return false;

        try
        {
            source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawSource));
            var destParent = Path.GetFullPath(rawDestParent);
            var folderName = Path.GetFileName(source);
            if (folderName.Length == 0) // drive root
                return false;
            finalDest = Path.Combine(destParent, folderName);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private async void MoveAndLink_Click(object sender, RoutedEventArgs e)
    {
        if (!TryResolvePaths(out var source, out var finalDest))
        {
            ShowError("Please select a valid source folder and destination.", "Missing Input", MessageBoxImage.Warning);
            return;
        }

        var destParent = Path.GetDirectoryName(finalDest)!;

        if (!Directory.Exists(source))
        {
            ShowError("Source folder does not exist.");
            return;
        }

        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
        {
            MessageBox.Show("The source folder is already a symbolic link — nothing to do.", "Already a Symlink",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!Directory.Exists(destParent))
        {
            ShowError("Destination parent folder does not exist.");
            return;
        }

        if (source.Equals(finalDest, StringComparison.OrdinalIgnoreCase))
        {
            ShowError("Source and destination are the same folder.");
            return;
        }

        if (IsSubPathOf(finalDest, source))
        {
            ShowError("The destination cannot be inside the source folder.");
            return;
        }

        bool overwrite = false;

        if (Directory.Exists(finalDest) && Directory.EnumerateFileSystemEntries(finalDest).Any())
        {
            var result = MessageBox.Show(
                $"The destination already exists and is not empty:\n{finalDest}\n\n" +
                "• Yes  — Merge (keep the destination's copy of any file that exists in both)\n" +
                "• No   — Replace (overwrite with the source's copy)\n" +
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
                Log($"[{info.Done + 1}/{info.Total}] {info.Status}");
            }
            else
            {
                ProgressPercent.Text = "";
            }
            ProgressStatus.Text = info.Status;
        });

        try
        {
            await Task.Run(() => MoveDirectory(source, finalDest, overwrite, progress));
        }
        catch (Exception ex)
        {
            Log($"ERROR during move: {ex.Message}");
            ShowError($"Failed to move folder:\n{ex.Message}", "Move Failed");
            FinishOperation();
            return;
        }

        Log("Creating symbolic link...");

        try
        {
            Directory.CreateSymbolicLink(source, finalDest);
        }
        catch (Exception ex)
        {
            Log($"ERROR creating symlink: {ex.Message}");
            ShowError(
                $"Files were moved to:\n  {finalDest}\n\nbut the symbolic link could not be created:\n{ex.Message}\n\n" +
                "Ensure the app is running as Administrator.",
                "Symlink Failed");
            FinishOperation();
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

        FinishOperation();
    }

    private void FinishOperation()
    {
        ProgressPanel.Visibility = Visibility.Collapsed;
        MoveButton.IsEnabled = true;
    }

    private static void ShowError(string message, string title = "Error", MessageBoxImage icon = MessageBoxImage.Error) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, icon);

    private static bool IsSubPathOf(string path, string parent)
    {
        var prefix = Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private record struct ProgressInfo(int Done, int Total, string Status, bool Indeterminate);

    /// <summary>
    /// Moves <paramref name="source"/> to <paramref name="dest"/>. Uses a fast Directory.Move when
    /// possible (same volume, dest absent); otherwise copies then deletes. The source is only deleted
    /// if every file copied successfully, so a failed move never loses data.
    /// </summary>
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
                // Cross-volume move — fall through to copy + delete
            }
        }

        int total = CountFiles(source);
        int done = 0;
        var failures = new List<string>();
        CopyDirectory(source, dest, overwrite, progress, ref done, total, failures);

        if (failures.Count > 0)
        {
            var shown = string.Join("\n", failures.Take(10));
            var more = failures.Count > 10 ? $"\n...and {failures.Count - 10} more" : "";
            throw new IOException(
                $"{failures.Count} file(s) could not be copied. The original folder was left untouched " +
                $"(files already copied remain at the destination).\n\n{shown}{more}");
        }

        progress.Report(new ProgressInfo(total, total, "Removing original folder...", true));
        try
        {
            DeleteDirectory(source);
        }
        catch (Exception ex)
        {
            throw new IOException(
                $"All files were copied to the destination, but the original folder could not be fully removed, " +
                $"so the symbolic link was not created.\n\n{ex.Message}", ex);
        }
    }

    private static void CopyDirectory(string source, string dest, bool overwrite,
        IProgress<ProgressInfo> progress, ref int done, int total, List<string> failures)
    {
        Directory.CreateDirectory(dest);

        foreach (var file in Directory.EnumerateFiles(source))
        {
            var fileName = Path.GetFileName(file);
            var destFile = Path.Combine(dest, fileName);
            progress.Report(new ProgressInfo(done, total, fileName, false));
            try
            {
                if (overwrite || !File.Exists(destFile))
                    File.Copy(file, destFile, overwrite);
            }
            catch (Exception ex)
            {
                failures.Add($"{file}: {ex.Message}");
            }
            done++;
        }

        foreach (var dir in Directory.EnumerateDirectories(source))
            CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)), overwrite, progress, ref done, total, failures);
    }

    /// <summary>Recursively deletes a directory, clearing read-only attributes that would otherwise block it.</summary>
    private static void DeleteDirectory(string dir)
    {
        // Don't descend into junctions/symlinks — we must not touch files outside the tree being deleted.
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(dir, "*", options))
        {
            var attrs = File.GetAttributes(file);
            if (attrs.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
        }
        Directory.Delete(dir, true);
    }

    private static int CountFiles(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length;

    private void Log(string message)
    {
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\n");
        LogBox.ScrollToEnd();
    }
}
