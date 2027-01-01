using System.IO;

namespace PCLCS.CAUMC;

public sealed class TaskRecord {
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string State { get; set; } = "running";
    public string Stage { get; set; } = "";
    public double Progress { get; set; }
    public string Error { get; set; } = "";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset Updated { get; set; } = DateTimeOffset.Now;
    public JObject Recipe { get; set; } = new();
    public List<DownloadSpec> Downloads { get; set; } = new();
    internal TaskRecord Copy(bool includeDownloads = true) {
        var copy = (TaskRecord)MemberwiseClone();
        copy.Recipe = (JObject)Recipe.DeepClone();
        copy.Downloads = includeDownloads ? Downloads.ConvertAll(file => file.Copy()) : new();
        return copy;
    }
    public bool NeedsAttention => State is "interrupted" or "paused" or "failed";
}

public sealed class DownloadSpec {
    public string Path { get; set; } = "";
    public string[] Urls { get; set; } = [];
    public long ActualSize { get; set; } = -1;
    public long MinSize { get; set; } = -1;
    public string? Hash { get; set; }
    public bool IsJson { get; set; }
    public bool BrowserHeaders { get; set; }
    internal DownloadSpec Copy() {
        var copy = (DownloadSpec)MemberwiseClone();
        copy.Urls = (string[])Urls.Clone();
        return copy;
    }
    public FileChecker Checker() => new() { ActualSize = ActualSize, MinSize = MinSize, Hash = Hash, IsJson = IsJson };
}

/// <summary>Only data is persisted. Runtime delegates and credentials never enter the journal.</summary>
public sealed class TaskJournal {
    private readonly string path;
    private readonly object gate = new();
    private List<TaskRecord> records = new();
    private bool dirty, recovered;
    private long revision;
    public long Revision { get { lock (gate) return revision; } }
    public bool HasChanges { get { lock (gate) return dirty; } }
    public TaskJournal(string path) {
        this.path = path;
        foreach (var candidate in new[] { path, path + ".bak" }) {
            try {
                if (!File.Exists(candidate)) continue;
                var document = JObject.Parse(File.ReadAllText(candidate));
                if ((int?)document["version"] != 1 || document["tasks"] is not JArray tasks) continue;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var loaded = tasks.ToObject<List<TaskRecord>>() ?? new();
                loaded.RemoveAll(t => t == null || !Guid.TryParseExact(t.Id, "N", out _) || t.Recipe == null || !seen.Add(t.Id));
                foreach (var task in loaded) {
                    task.Downloads ??= new(); task.Name ??= "未命名任务"; task.Kind ??= "任务";
                    task.Downloads.RemoveAll(f => f == null || string.IsNullOrWhiteSpace(f.Path) || f.Urls == null || f.Urls.Length == 0);
                    task.Stage ??= ""; task.Error ??= "";
                    task.Progress = double.IsNaN(task.Progress) || double.IsInfinity(task.Progress) ? 0 : Math.Max(0, Math.Min(1, task.Progress));
                    if (task.State is not ("running" or "paused" or "interrupted" or "failed" or "succeeded" or "canceled")) task.State = "interrupted";
                }
                records = loaded;
                recovered = candidate != path;
                dirty = recovered;
                break;
            } catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or FormatException or InvalidCastException or ArgumentException or OverflowException) { }
        }
        foreach (var task in records.Where(t => t.State == "running")) { task.State = "interrupted"; dirty = true; }
    }
    public List<TaskRecord> Snapshot() { lock (gate) return records.ConvertAll(t => t.Copy()); }
    public List<TaskRecord> Summaries(bool onlyPending = false) {
        lock (gate) {
            var result = new List<TaskRecord>(onlyPending ? 0 : records.Count);
            foreach (var t in records)
                if (!onlyPending || t.State == "running" || t.NeedsAttention) result.Add(t.Copy(false));
            return result;
        }
    }
    public HashSet<string> PendingPaths(string exceptId) {
        lock (gate) return new HashSet<string>(records.Where(t => t.Id != exceptId && (t.State == "running" || t.NeedsAttention))
            .SelectMany(t => t.Downloads).Select(d => d.Path), StringComparer.OrdinalIgnoreCase);
    }
    public TaskRecord? Find(string id) { lock (gate) return records.Find(t => t.Id == id)?.Copy(); }
    public void Put(TaskRecord task) {
        lock (gate) {
            var index = records.FindIndex(t => t.Id == task.Id);
            if (index < 0) records.Add(task.Copy()); else records[index] = task.Copy();
            revision++;
            dirty = true;
        }
    }
    public void Save() {
        lock (gate) {
            if (!dirty) return;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            var text = JsonConvert.SerializeObject(new { version = 1, tasks = records }, Formatting.None);
            var pending = path + ".new";
            using (var stream = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None)) {
                var bytes = Encoding.UTF8.GetBytes(text); stream.Write(bytes, 0, bytes.Length); stream.Flush(true);
            }
            // Never replace a known good backup with the damaged journal it repaired.
            if (File.Exists(path)) File.Replace(pending, path, recovered ? null : path + ".bak");
            else {
                if (!File.Exists(path + ".bak")) File.Copy(pending, path + ".bak");
                File.Move(pending, path);
            }
            dirty = recovered = false;
        }
    }
    public static string StateText(string state) => state switch {
        "running" => "进行中", "interrupted" => "等待恢复", "paused" => "已暂停", "failed" => "失败",
        "succeeded" => "已完成", "canceled" => "已取消", _ => "等待中"
    };
}
