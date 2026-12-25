using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace JobAgent.Api;

public interface IDesktopAlerts
{
    void Show(string title, string text);
}

/// <summary>Shows a Windows notification that opens the app when clicked.</summary>
public class WindowsAlerts(IConfiguration settings, ILogger<WindowsAlerts> log) : IDesktopAlerts
{
    private const string AppId = "JobAgent.Personal";

    public void Show(string title, string text)
    {
        try
        {
            // Windows shows notifications only from an app that has registered a name.
            using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppId}")) key.SetValue("DisplayName", "Job Agent");
            var xml = new XmlDocument();
            xml.LoadXml("<toast activationType=\"protocol\"><visual><binding template=\"ToastGeneric\"><text/><text/></binding></visual></toast>");
            xml.DocumentElement.SetAttribute("launch", AppAddress.Of(settings));
            var lines = xml.GetElementsByTagName("text");
            lines[0].InnerText = title;
            lines[1].InnerText = text;
            ToastNotificationManager.CreateToastNotifier(AppId).Show(new ToastNotification(xml));
        }
        catch (Exception ex)
        {
            // A missing notification must never stop the job check.
            log.LogWarning("Notification failed: {ErrorType}", ex.GetType().Name);
        }
    }
}

public static class AppAddress
{
    public static string Of(IConfiguration settings) => (settings["Urls"] ?? "http://localhost:5210").Split(';')[0];
}

/// <summary>Starts the app hidden when the user signs in to Windows. It is off until the user turns it on.</summary>
public class AutoStart(IHostEnvironment host, string keyPath = AutoStart.RunKey)
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string BackgroundSwitch = "--background";
    private const string Name = "JobAgent";

    public string Command => $"\"{Environment.ProcessPath}\" --contentRoot \"{host.ContentRootPath.TrimEnd('\\')}\" {BackgroundSwitch}";

    public bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath);
            return key?.GetValue(Name) is not null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(keyPath);
            if (value) key.SetValue(Name, Command);
            else key.DeleteValue(Name, throwOnMissingValue: false);
        }
    }

    /// <summary>Closes the console window that Windows opens for the app at sign-in.</summary>
    public static void HideWindow() => FreeConsole();

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();
}
