

namespace SharedCommunication
{

    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;

    public static class CefStartupStorageCleaner
    {
        // 需要删除的目录
        private static readonly HashSet<string> DeleteDirectories =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
            "blob_storage",
            "Code Cache",
            "Local Storage",
            "Network",
            "Session Storage",
            "WebStorage",
            "IndexedDB",
            "Service Worker",
            "File System",
            "databases",
            "SharedStorage",
            "Storage"
            };

        // 需要保留的缓存目录
        private static readonly HashSet<string> KeepDirectories =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
            "Cache",
            "GPUCache",
            "DawnCache"
            };

        // 需要删除的固定文件
        private static readonly HashSet<string> DeleteFiles =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
            "Visited Links",
            "CURRENT",
            "LOCK",
            "LOG",
            "LOG.old"
            };

        /// <summary>
        /// 清理指定 UV CachePath。
        /// 只处理该目录的直接子项，不扫描其他 UV。
        /// 返回删除结果。
        ///
        /// 注意：
        /// 必须在 CEF 完全释放该 CachePath 后执行。
        /// </summary>
        public static CleanupResult CleanDirectory(string cachePath)
        {
            string path = ValidatePath(cachePath);

            var result = new CleanupResult();

            if (!Directory.Exists(path))
                return result;

            if (IsReparsePoint(path))
            {
                result.Errors.Add("CachePath is a reparse point: " + path);
                return result;
            }

            CleanSingleDirectory(path, result);

            return result;
        }

        /// <summary>
        /// 递归扫描缓存根目录，清理所有 UV 缓存目录。
        ///
        /// 保留 Cache/GPUCache/DawnCache。
        /// 避免进入目录链接。
        /// </summary>
        public static CleanupResult CleanAll(string rootCachePath)
        {
            string root = ValidatePath(rootCachePath);

            var result = new CleanupResult();

            if (!Directory.Exists(root))
                return result;

            if (IsReparsePoint(root))
            {
                result.Errors.Add("Root is a reparse point: " + root);
                return result;
            }

            var pending = new Stack<string>();
            pending.Push(root);

            while (pending.Count > 0)
            {
                string current = pending.Pop();

                if (IsReparsePoint(current))
                {
                    result.Errors.Add(
                        "Skipped reparse point: " + current);
                    continue;
                }

                string[] directories;

                try
                {
                    directories = Directory.GetDirectories(
                        current,
                        "*",
                        SearchOption.TopDirectoryOnly);
                }
                catch (Exception ex)
                {
                    result.Errors.Add(
                        "Scan failed: " + current + " - " + ex.Message);
                    continue;
                }

                // 在当前层发现的待删除目录直接删除；
                // 其他目录继续向下遍历。
                foreach (string directory in directories)
                {
                    string name = Path.GetFileName(directory);

                    if (KeepDirectories.Contains(name))
                        continue;

                    if (DeleteDirectories.Contains(name))
                    {
                        DeleteDirectoryInternal(directory, result);
                        continue;
                    }

                    try
                    {
                        if (IsReparsePoint(directory))
                        {
                            result.Errors.Add(
                                "Skipped reparse point: " + directory);
                            continue;
                        }

                        pending.Push(directory);
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add(
                            directory + " - " + ex.Message);
                    }
                }

                // 删除当前层匹配的文件
                CleanFiles(current, result);
            }

            return result;
        }

        private static void CleanSingleDirectory(
            string path,
            CleanupResult result)
        {
            string[] directories;

            try
            {
                directories = Directory.GetDirectories(
                    path,
                    "*",
                    SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex)
            {
                result.Errors.Add(
                    "Scan directory failed: " + path +
                    " - " + ex.Message);
                return;
            }

            foreach (string directory in directories)
            {
                string name = Path.GetFileName(directory);

                if (KeepDirectories.Contains(name))
                    continue;

                if (!DeleteDirectories.Contains(name))
                    continue;

                DeleteDirectoryInternal(directory, result);
            }

            CleanFiles(path, result);
        }

        private static void CleanFiles(
            string path,
            CleanupResult result)
        {
            string[] files;

            try
            {
                files = Directory.GetFiles(
                    path,
                    "*",
                    SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex)
            {
                result.Errors.Add(
                    "Scan files failed: " + path +
                    " - " + ex.Message);
                return;
            }

            foreach (string file in files)
            {
                string name = Path.GetFileName(file);

                if (!ShouldDeleteFile(name))
                    continue;

                try
                {
                    if (IsReparsePoint(file))
                    {
                        result.Errors.Add(
                            "Skipped file reparse point: " + file);
                        continue;
                    }

                    File.Delete(file);
                    result.DeletedFiles++;
                }
                catch (Exception ex)
                {
                    result.Errors.Add(
                        "Delete file failed: " + file +
                        " - " + ex.Message);
                }
            }
        }

        private static bool ShouldDeleteFile(string name)
        {
            if (DeleteFiles.Contains(name))
                return true;

            if (name.StartsWith(
                "MANIFEST-",
                StringComparison.OrdinalIgnoreCase))
                return true;

            if (name.EndsWith(
                ".ldb",
                StringComparison.OrdinalIgnoreCase))
                return true;

            if (name.EndsWith(
                ".sst",
                StringComparison.OrdinalIgnoreCase))
                return true;

            // 000003.log / 000004.log 等 LevelDB 文件
            if (name.EndsWith(
                ".log",
                StringComparison.OrdinalIgnoreCase))
            {
                string number = name.Substring(
                    0, name.Length - 4);

                if (number.Length > 0 &&
                    number.All(c => c >= '0' && c <= '9'))
                {
                    return true;
                }
            }

            return false;
        }

        private static void DeleteDirectoryInternal(
            string directory,
            CleanupResult result)
        {
            try
            {
                if (!Directory.Exists(directory))
                    return;

                if (IsReparsePoint(directory))
                {
                    result.Errors.Add(
                        "Skipped reparse point: " + directory);
                    return;
                }

                // 避免递归进入子目录链接
                // 不直接对未知链接结构执行递归删除
                if (ContainsReparsePoint(directory))
                {
                    result.Errors.Add(
                        "Directory contains reparse points: " +
                        directory);
                    return;
                }

                Directory.Delete(directory, true);
                result.DeletedDirectories++;
            }
            catch (Exception ex)
            {
                result.Errors.Add(
                    "Delete directory failed: " +
                    directory + " - " + ex.Message);
            }
        }

        private static bool ContainsReparsePoint(string directory)
        {
            var pending = new Stack<string>();
            pending.Push(directory);

            while (pending.Count > 0)
            {
                string current = pending.Pop();

                if (IsReparsePoint(current))
                    return true;

                foreach (string entry in Directory.GetFileSystemEntries(
                    current, "*", SearchOption.TopDirectoryOnly))
                {
                    if (IsReparsePoint(entry))
                        return true;

                    if (Directory.Exists(entry))
                        pending.Push(entry);
                }
            }

            return false;
        }

        private static bool IsReparsePoint(string path)
        {
            return (File.GetAttributes(path) &
                    FileAttributes.ReparsePoint) != 0;
        }

        private static string ValidatePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentNullException("path");

            string fullPath = Path.GetFullPath(path);

            // 禁止对磁盘根目录执行清理
            string driveRoot = Path.GetPathRoot(fullPath);

            if (string.Equals(
                fullPath.TrimEnd('\\', '/'),
                driveRoot.TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Cannot clean drive root: " + fullPath);
            }

            return fullPath;
        }
    }

    public sealed class CleanupResult
    {
        public int DeletedDirectories { get; set; }

        public int DeletedFiles { get; set; }

        public List<string> Errors { get; private set; }

        public CleanupResult()
        {
            Errors = new List<string>();
        }

        public bool Success
        {
            get { return Errors.Count == 0; }
        }
    }

}
