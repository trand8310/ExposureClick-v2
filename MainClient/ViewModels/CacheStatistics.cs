using MainClient.Services;
using SharedCommunication;
using System;
using System.Linq;

namespace MainClient.ViewModels;

internal sealed class CacheStatistics
{
    internal sealed record Row(long Hits, long Misses, long Bytes)
    {
        public long Requests => Hits + Misses;
        public double Percent => Requests == 0 ? 0 : Hits * 100.0 / Requests;
        public string Rate => Requests == 0 ? "—" : $"{Percent:F1}%";
        public string Volume => FormatBytes(Bytes);
    }

    public string Status { get; }
    public bool Running { get; }
    public string Storage { get; }
    public string StorageDetails { get; }
    public Row Total { get; }
    public Row[] Rows { get; }

    internal CacheStatistics(CacheState state)
    {
        Running = state.Port > 0;
        Status = Running ? $"{state.Status}   127.0.0.1:{state.Port}" : state.Status;
        var report = state.Report;
        Storage = report == null ? "" : $"{report.Files:N0} 个文件   ·   {FormatBytes(report.Used)} / 1 GiB";
        if (report?.Buffer is { } buffer)
        {
            Storage += $"   ·   内存 {FormatBytes(buffer.Bytes + report.SessionBytes)}   ·   待写 {buffer.Pending:N0} 项";
            if (buffer.Failures + buffer.Skipped > 0) Storage += $"   ·   未落盘 {buffer.Failures + buffer.Skipped:N0} 次";
            StorageDetails = $"公开资源内存 {FormatBytes(buffer.Bytes)}，Cookie 专用内存 {FormatBytes(report.SessionBytes)}\n" +
                $"公开资源命中　内存 {buffer.MemoryHits:N0} 次，磁盘 {buffer.DiskHits:N0} 次\n" +
                $"待写入 {buffer.Pending:N0} 项，队列满跳过 {buffer.Skipped:N0} 次，写盘失败 {buffer.Failures:N0} 次";
        }
        else if (report?.SessionBytes > 0) Storage += $"   ·   内存 {FormatBytes(report.SessionBytes)}";
        Rows = Enum.GetValues<CacheKind>().Select(kind =>
        {
            var counts = report?.Types[(int)kind] ?? new CacheCounts(0, 0, 0);
            return new Row(counts.Hits, counts.Misses, counts.Bytes);
        }).ToArray();
        Total = new Row(Rows.Sum(r => r.Hits), Rows.Sum(r => r.Misses), Rows.Sum(r => r.Bytes));
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:F1} KiB",
        < 1024 * 1024 * 1024 => $"{bytes / 1048576d:F1} MiB",
        _ => $"{bytes / 1073741824d:F2} GiB"
    };
}
