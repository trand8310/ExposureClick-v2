using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MainClient.TaskManagement
{
    // A restart token names exactly one handoff; ordinary launches never scan for files.
    internal sealed class RestartHandoff
    {
        private readonly object gate = new object();
        private readonly string path;
        private JArray entries;
        private RestartHandoff(string path, JArray entries) { this.path = path; this.entries = entries; }
        private static string PathFor(string token)
        {
            Guid id;
            if (!Guid.TryParseExact(token, "N", out id)) throw new ArgumentException("Invalid restart handoff token");
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "restart-handoff-" + id.ToString("N") + ".json");
        }
        private static DateTime Hour(DateTime value) { return new DateTime(value.Year, value.Month, value.Day, value.Hour, 0, 0, value.Kind); }
        public static JObject Tag(JToken task, DateTime received)
        {
            var copy = (JObject)task.DeepClone();
            copy["__restart_hour"] = Hour(received).ToString("o");
            copy["__restart_id"] = Guid.NewGuid().ToString("N");
            return copy;
        }
        public static bool IsCurrentHour(JToken task, DateTime now)
        {
            DateTime hour;
            return DateTime.TryParse((string)task["__restart_hour"], null, System.Globalization.DateTimeStyles.RoundtripKind, out hour) && Hour(now) == Hour(hour);
        }
        public static RestartHandoff Create(string token, JToken[] items)
        {
            var result = new RestartHandoff(PathFor(token), new JArray(items.Select(x => x.DeepClone())));
            result.Save();
            return result;
        }
        public static RestartHandoff Load(string token)
        {
            var path = PathFor(token);
            return new RestartHandoff(path, JArray.Parse(File.ReadAllText(path)));
        }
        public JToken[] Snapshot() { lock (gate) return entries.Select(x => x.DeepClone()).ToArray(); }
        public void Complete(JToken item)
        {
            lock (gate)
            {
                var id = (string)item["__restart_id"];
                var entry = entries.FirstOrDefault(x => (string)x["__restart_id"] == id);
                if (entry == null) return;
                entry.Remove();
                Save();
            }
        }
        private void Save()
        {
            var temp = path + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(entries.ToString(Formatting.None)); writer.Flush(); stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        public void Discard() { lock (gate) File.Delete(path); }
        public void DeleteIfEmpty() { lock (gate) { if (entries.Count == 0 && File.Exists(path)) File.Delete(path); } }
    }
}
