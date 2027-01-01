using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PCLCS.CAUMC;

/// <summary>A separate, owned cache survives native loader cancellation and temporary-file cleanup.</summary>
public sealed class DownloadCheckpoint {
    public static Func<HttpClient, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Sender { get; set; }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, uint inputSize, IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);
    private sealed class Metadata {
        public string Target = "";
        public long Length;
        public string Validator = "";
        public string Hash = "";
        public List<long[]> Ranges = new(); // Half-open byte ranges, merged before persistence.
    }
    private readonly object gate = new();
    private readonly string dataPath, metaPath;
    private Metadata meta;
    private bool dirty;
    private FileStream? writer;
    public bool NeedsFlush { get { lock (gate) return dirty || writer != null; } }
    private DownloadCheckpoint(string root, string target) {
        Directory.CreateDirectory(root);
        using var sha = SHA256.Create();
        var key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(target).ToUpperInvariant()))).Replace("-", "");
        dataPath = System.IO.Path.Combine(root, key + ".part"); metaPath = dataPath + ".json";
        try { meta = File.Exists(metaPath) ? JsonConvert.DeserializeObject<Metadata>(File.ReadAllText(metaPath)) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or JsonException or OverflowException) { meta = new(); }
        if (!string.Equals(meta.Target, target, StringComparison.OrdinalIgnoreCase)) meta = new() { Target = target };
        meta.Hash ??= ""; meta.Validator ??= "";
        var actualLength = File.Exists(dataPath) ? new FileInfo(dataPath).Length : 0;
        meta.Ranges = Merge((meta.Ranges ?? new()).Where(r => r is { Length: 2 } && r[0] >= 0 && r[0] < r[1] && r[1] <= actualLength && r[1] <= meta.Length));
    }
    public static DownloadCheckpoint Open(string root, string target) => new(root, target);
    public long SavedBytes { get { lock (gate) return meta.Ranges.Sum(r => r[1] - r[0]); } }
    public void Begin(long length, string? validator, string? hash) {
        lock (gate) {
            // An expected content hash also identifies a file across mirror URLs.
            var same = meta.Length == length && length > 0 &&
                (!string.IsNullOrEmpty(hash) ? string.Equals(meta.Hash, hash, StringComparison.OrdinalIgnoreCase) :
                !string.IsNullOrEmpty(validator) && meta.Validator == validator);
            if (!same) {
                CloseWriter();
                meta.Ranges.Clear();
                // Invalidate persisted ranges before reusing the same path for a new revision.
                File.Delete(metaPath);
                File.Delete(dataPath);
            }
            meta.Length = length; meta.Validator = validator ?? ""; meta.Hash = hash ?? ""; dirty = true;
        }
    }
    public void Write(long offset, byte[] bytes, int count) {
        lock (gate) {
            if (meta.Length <= 0 || offset < 0 || count <= 0 || count > bytes.Length || offset > meta.Length - count) return;
            if (writer == null) {
                writer = new FileStream(dataPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 4096, FileOptions.RandomAccess);
                if (writer.Length == 0 && Environment.OSVersion.Platform == PlatformID.Win32NT)
                    DeviceIoControl(writer.SafeFileHandle, 0x900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero); // FSCTL_SET_SPARSE
            }
            if (writer.Position != offset) writer.Position = offset;
            writer.Write(bytes, 0, count);
            // Keep ranges sorted and disjoint. Adjacent network buffers extend the same range in place.
            long end = offset + count;
            int i = 0;
            while (i < meta.Ranges.Count && meta.Ranges[i][1] < offset) i++;
            if (i == meta.Ranges.Count || meta.Ranges[i][0] > end) meta.Ranges.Insert(i, [offset, end]);
            else {
                var current = meta.Ranges[i];
                current[0] = Math.Min(current[0], offset);
                current[1] = Math.Max(current[1], end);
                while (i + 1 < meta.Ranges.Count && meta.Ranges[i + 1][0] <= current[1]) {
                    current[1] = Math.Max(current[1], meta.Ranges[i + 1][1]);
                    meta.Ranges.RemoveAt(i + 1);
                }
            }
            dirty = true;
        }
    }
    private void CloseWriter() {
        var stream = writer;
        writer = null;
        stream?.Dispose();
    }
    public void Flush() {
        lock (gate) {
            CloseWriter();
            if (!dirty) return;
            File.WriteAllText(metaPath + ".new", JsonConvert.SerializeObject(meta));
            if (File.Exists(metaPath)) File.Replace(metaPath + ".new", metaPath, null); else File.Move(metaPath + ".new", metaPath);
            dirty = false;
        }
    }
    private static List<long[]> Merge(IEnumerable<long[]> ranges) {
        var result = new List<long[]>();
        foreach (var r in ranges.OrderBy(r => r[0])) {
            if (result.Count == 0 || result[result.Count - 1][1] < r[0]) result.Add([r[0], r[1]]);
            else result[result.Count - 1][1] = Math.Max(result[result.Count - 1][1], r[1]);
        }
        return result;
    }
    public static string Validator(HttpResponseMessage response) =>
        response.Headers.ETag is { IsWeak: false } etag ? etag.ToString() :
        response.Content.Headers.LastModified?.ToString("R") ?? "";

    // Preparation runs only after the user chooses Resume. Normal scheduling stays in PCL.
    // False means no usable checkpoint: let the native loader download and validate normally.
    public async Task<bool> RestoreAsync(HttpClient http, DownloadSpec spec, CancellationToken token, Action<double>? progress = null) {
        token.ThrowIfCancellationRequested();
        if (spec.Checker().Check(spec.Path) == null) return true;
        Flush();
        lock (gate) {
            if (meta.Length <= 0 || meta.Ranges.Count == 0 || (meta.Hash.Length == 0 && meta.Validator.Length == 0)) return false;
            if (spec.ActualSize > 0 && meta.Length != spec.ActualSize) return false;
            if (meta.Hash.Length > 0 && !string.Equals(meta.Hash, spec.Hash, StringComparison.OrdinalIgnoreCase)) return false;
        }
        Exception? last = null;
        var buffer = new byte[65536];
        var unavailable = new HashSet<string>(StringComparer.Ordinal);
        var noRange = false;
        for (var attempt = 0; attempt < 3; attempt++) foreach (var url in spec.Urls) {
            token.ThrowIfCancellationRequested();
            if (unavailable.Contains(url)) continue;
            try {
                List<long[]> gaps; long length; string validator;
                lock (gate) {
                    length = meta.Length; validator = meta.Validator;
                    gaps = new(); long next = 0;
                    foreach (var range in meta.Ranges) { if (range[0] > next) gaps.Add([next, range[0]]); next = range[1]; }
                    if (next < length) gaps.Add([next, length]);
                }
                foreach (var gap in gaps) {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.Range = new RangeHeaderValue(gap[0], gap[1] - 1);
                    if (validator.Length > 0) request.Headers.TryAddWithoutValidation("If-Range", validator);
                    if (spec.BrowserHeaders) { request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0"); request.Headers.Referrer = new Uri(url); }
                    using var response = await (Sender?.Invoke(http, request, timeout.Token) ?? http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)).ConfigureAwait(false);
                    if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.RequestedRangeNotSatisfiable) {
                        unavailable.Add(url); noRange = true;
                        throw new IOException("下载源不支持此断点，尝试其他来源。");
                    }
                    if ((int)response.StatusCode == 429 || response.StatusCode == HttpStatusCode.ServiceUnavailable && response.Headers.RetryAfter != null)
                        unavailable.Add(url);
                    response.EnsureSuccessStatusCode();
                    var range = response.Content.Headers.ContentRange;
                    if (response.StatusCode != HttpStatusCode.PartialContent || range?.From != gap[0] || range.To != gap[1] - 1 || range.Length != length ||
                        !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                        (meta.Hash.Length == 0 && Validator(response) != validator)) {
                        unavailable.Add(url); noRange = true;
                        throw new IOException("下载源返回的文件与断点不一致。");
                    }
                    using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    using var registration = timeout.Token.Register(input.Dispose);
                    long offset = gap[0];
                    while (offset < gap[1]) {
                        timeout.CancelAfter(TimeSpan.FromSeconds(30));
                        var read = await input.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, gap[1] - offset), timeout.Token).ConfigureAwait(false);
                        if (read == 0) throw new EndOfStreamException("下载连接提前结束");
                        Write(offset, buffer, read); offset += read; progress?.Invoke((double)SavedBytes / length);
                    }
                    Flush();
                }
                token.ThrowIfCancellationRequested();
                if (new FileInfo(dataPath).Length != length || spec.Checker().Check(dataPath) != null) {
                    Begin(-1, "", ""); Flush(); return false;
                }
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(spec.Path)!);
                var pending = spec.Path + "." + Guid.NewGuid().ToString("N") + ".part";
                try {
                    File.Copy(dataPath, pending);
                    token.ThrowIfCancellationRequested();
                    if (File.Exists(spec.Path)) File.Replace(pending, spec.Path, null);
                    else File.Move(pending, spec.Path);
                } finally { File.Delete(pending); }
                return true;
            } catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException) {
                Flush(); token.ThrowIfCancellationRequested(); last = ex;
            }
        }
        if (noRange) { Begin(-1, "", ""); Flush(); return false; }
        throw new IOException("恢复下载失败，已保留进度。", last);
    }
    public void Delete() {
        lock (gate) {
            CloseWriter();
            File.Delete(dataPath); File.Delete(metaPath); File.Delete(metaPath + ".new");
            meta.Ranges.Clear(); meta.Length = 0; dirty = false;
        }
    }
}
