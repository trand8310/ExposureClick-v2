using MainClient.Common;
using System;
using System.Diagnostics;

namespace MainClient.Services;

internal static class DesktopService
{
    public static void OpenStartup()
    {
        CommonHelper.CreateShortcut("曝光点击");
        OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup));
    }

    public static void OpenFolder(string path)
    {
        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
