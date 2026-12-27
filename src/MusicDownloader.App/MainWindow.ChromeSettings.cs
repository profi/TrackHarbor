using System;
using System.IO;
using System.Security;
using System.Windows;

namespace MusicDownloader.App;

public partial class MainWindow
{
    private void RegisterChrome_Click(object sender, RoutedEventArgs e) =>
        ChangeChromeRegistration(chrome.Register);

    private void UnregisterChrome_Click(object sender, RoutedEventArgs e) =>
        ChangeChromeRegistration(chrome.Unregister);

    private void OpenChromeFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(chrome.ExtensionDirectory))
            Open(chrome.ExtensionDirectory);
        else
            ChromeStatus.Text = "The extension folder is missing. Build the full TrackHarbor package.";
    }

    private void ChangeChromeRegistration(Action action)
    {
        try
        {
            action();
            RefreshChromeStatus();
        }
        catch (FileNotFoundException ex)
        {
            ChromeStatus.Text = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            ChromeStatus.Text = "Could not change the Chrome host registration for this Windows user.";
        }
    }

    private void RefreshChromeStatus()
    {
        if (ChromeStatus == null) return;
        try { ChromeStatus.Text = chrome.Status(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            ChromeStatus.Text = "Could not read the Chrome host registration for this Windows user.";
        }
    }
}
