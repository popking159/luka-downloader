using System.Diagnostics;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using LukaDownloader.Core.Models;
using Microsoft.Win32;

namespace LukaDownloader.App.Services;

public static class WindowsIntegrationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunName = "LukaDownloader";

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    public static void SetAutostart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;
            if (enable)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe))
                    key.SetValue(AppRunName, $"\"{exe}\" --minimized");
            }
            else
            {
                key.DeleteValue(AppRunName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry write failures in restricted environments
        }
    }

    public static void OpenFile(string fullPath)
    {
        if (!File.Exists(fullPath)) return;
        Process.Start(new ProcessStartInfo
        {
            FileName = fullPath,
            UseShellExecute = true
        });
    }

    public static void OpenContainingFolder(string fullPath)
    {
        if (File.Exists(fullPath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{fullPath}\"",
                UseShellExecute = true
            });
            return;
        }

        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
    }

    public static void OpenFolder(string path)
    {
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
    }

    public static void OpenUrl(string url)
    {
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
    }

    public static string? PickFolder(string? initialPath = null, string? description = null)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = description ?? "Select folder",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };
        if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
            dialog.SelectedPath = initialPath;

        return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
            ? dialog.SelectedPath
            : null;
    }

    public static void PlayCompletionSound()
    {
        try
        {
            SystemSounds.Asterisk.Play();
        }
        catch
        {
            // Ignore audio device errors
        }
    }

    public static void ExecutePostDownloadAction(PostDownloadAction action, Action requestExit)
    {
        switch (action)
        {
            case PostDownloadAction.Exit:
                requestExit();
                break;
            case PostDownloadAction.Sleep:
                SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
                break;
            case PostDownloadAction.Hibernate:
                SetSuspendState(hibernate: true, forceCritical: false, disableWakeEvent: false);
                break;
            case PostDownloadAction.Shutdown:
                Process.Start(new ProcessStartInfo
                {
                    FileName = "shutdown.exe",
                    Arguments = "/s /t 15 /c \"Luka Downloader completed all queued downloads.\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                break;
        }
    }
}
