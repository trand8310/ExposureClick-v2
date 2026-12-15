using System;
using System.IO;

namespace MainClient.Common;

internal static class ClientPaths
{
    // WPF 入口程序集是 DLL，快捷方式与自动重启需要同目录的应用宿主。
    public static string ExecutablePath => Path.Combine(AppContext.BaseDirectory, typeof(ClientPaths).Assembly.GetName().Name + ".exe");
}
