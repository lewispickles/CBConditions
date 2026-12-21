using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace WidgetMaster;

/// <summary>Windows (toast) notifications.</summary>
public static class Notifier
{
    /// <summary>Identity notifications appear under. The installer puts the same id on the Start menu shortcut.</summary>
    public const string AppId = "lewispickles.WidgetMaster";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    static bool _registered;

    static void Register()
    {
        if (_registered) return;
        SetCurrentProcessExplicitAppUserModelID(AppId);
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppId);
        key.SetValue("DisplayName", "Widget Master");
        _registered = true;
    }

    /// <summary>Returns false if Windows wouldn't take it (for example notifications are turned off).</summary>
    public static bool Show(string title, string text, string? imagePath, string tag)
    {
        try
        {
            Register();
            var image = imagePath == null ? "" : $"<image placement=\"appLogoOverride\" src=\"{SecurityElement.Escape(new Uri(imagePath).AbsoluteUri)}\"/>";
            var xml = new XmlDocument();
            xml.LoadXml($"<toast><visual><binding template=\"ToastGeneric\"><text>{SecurityElement.Escape(title)}</text>" +
                        $"<text>{SecurityElement.Escape(text)}</text>{image}</binding></visual></toast>");
            var notifier = ToastNotificationManager.CreateToastNotifier(AppId);
            notifier.Show(new ToastNotification(xml) { Tag = tag, Group = "bins" });
            return notifier.Setting == NotificationSetting.Enabled;
        }
        catch { return false; }
    }

    public static void Remove(string tag)
    {
        try { ToastNotificationManager.History.Remove(tag, "bins", AppId); } catch { }
    }
}
