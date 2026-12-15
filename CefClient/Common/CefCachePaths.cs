
using System;
using System.IO;

namespace CefClient.Common
{
    internal static class CefCachePaths
    {
        public static string RootCachePath { get; set; } = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "User Data");

        public static string GetConsumerRootCachePath(string consumerId)
        {
            if (string.IsNullOrWhiteSpace(consumerId)) throw new ArgumentException("consumer-id 不能为空", nameof(consumerId));
            foreach (var character in consumerId)
                if (!((character >= 'a' && character <= 'z') || (character >= 'A' && character <= 'Z') ||
                    (character >= '0' && character <= '9') || character == '-' || character == '_'))
                    throw new ArgumentException("consumer-id 只能包含字母、数字、连字符和下划线", nameof(consumerId));

            var parent = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory).Parent;
            if (parent == null) throw new InvalidOperationException("无法确定 CefClient 的上级目录");
            return Path.Combine(parent.FullName, "User Data", consumerId);
        }
        public static void SetRuntimeRoot(string path)
        {
            RootCachePath = Path.GetFullPath(path);
            Directory.CreateDirectory(RootCachePath);
        }
        public static string GetBrowserCachePath(int uv)
        {
            return Path.Combine(RootCachePath, $"s{uv}");
        }
    }
}
