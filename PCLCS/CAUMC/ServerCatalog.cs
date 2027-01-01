using System.Globalization;

namespace PCLCS.CAUMC;

/// <summary>Only these typed fields are actionable. Unknown fields are data, never launcher arguments.</summary>
public sealed class CommunityServer {
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string Game { get; set; } = "";
    public string Loader { get; set; } = "原版";
    public string LoaderVersion { get; set; } = "";
    public string Compatible { get; set; } = "";
    public string Login { get; set; } = "任意";
    public string Description { get; set; } = "";
    public string Season { get; set; } = "";
    public string Guide { get; set; } = "";
    public string Resource { get; set; } = "";
    public string ResourceName { get; set; } = "";
    public string Revision { get; set; } = "";
    public string Issue { get; set; } = "";
    public bool FullPack { get; set; }
    public bool Maintenance { get; set; }
    public Dictionary<string,string> Extensions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    [JsonIgnore] public bool RequiresCau => Login == "CAU";
    [JsonIgnore] public bool HasResource => Resource.Length > 0;
    [JsonIgnore] public bool CanInstall => Issue.Length == 0 && (FullPack ? HasResource : Game.Length > 0);
    [JsonIgnore] public string Key => Address.ToLowerInvariant();
    [JsonIgnore] public string RevisionKey => string.Join("|", FullPack ? "pack" : "game", Resource, Revision, Game, Loader, LoaderVersion);
    [JsonIgnore] public string EnvironmentName => FullPack && Game == "" ? "整合包" :
        string.Join(" · ", new[] { Game, Game.Length == 0 ? "" : (Loader + " " + LoaderVersion).Trim() }.Where(s => s.Length > 0));

    public bool Accepts(string game, string loader, string loaderVersion) {
        if (Game.Length > 0 && !string.Equals(Game,game,StringComparison.OrdinalIgnoreCase)) return false;
        if (Game == "" && (FullPack || Loader == "原版")) return true;
        if (string.Equals(Loader,loader,StringComparison.OrdinalIgnoreCase))
            return LoaderVersion == "" || LoaderVersion == loaderVersion;
        return Compatible.Split(',').Any(x => x == "任意" || string.Equals(x,loader,StringComparison.OrdinalIgnoreCase));
    }
}

public static class ServerCatalog {
    public static readonly Uri Source = new("https://doc.caumc.cn/?post=8");
    private static readonly Dictionary<string,string> Names = new(StringComparer.OrdinalIgnoreCase);
    static ServerCatalog() {
        void Aliases(string key, params string[] names) {
            Names[key] = key;
            foreach (var name in names) Names[name] = key;
        }
        Aliases("地址", "连接地址", "服务器地址", "服务器ip", "域名", "IP", "address", "host");
        Aliases("版本", "游戏版本", "MC版本", "Minecraft版本", "version", "minecraft");
        Aliases("加载器", "模组加载器", "Mod加载器", "loader");
        Aliases("兼容", "兼容加载器", "额外兼容", "兼容性", "compatible");
        Aliases("登录", "登录要求", "登录方式", "登陆", "登陆方式", "认证", "login", "auth");
        Aliases("模组包", "必备模组", "模组", "Mod包", "Mods", "mods包", "mod");
        Aliases("整合包", "完整整合包", "整合包下载", "客户端整合包", "modpack", "pack");
        Aliases("资源版本", "资源版本号", "整合包版本", "包版本", "资源修订", "revision", "resourceversion");
        Aliases("指南", "说明", "查看说明", "查看指南", "教程", "使用指南", "服务器指南", "guide");
        Aliases("简介", "描述", "介绍", "服务器简介", "description");
        Aliases("赛季", "当前赛季", "season");
        Aliases("维护", "维护中", "maintenance");
    }

    private static string Trim(string text) => Regex.Replace(text.Normalize(NormalizationForm.FormKC), @"[\u200B\uFEFF]", "").Trim();
    private static string Field(string raw) {
        var key = Regex.Replace(Trim(raw), @"[\s_\-•·]+", "");
        return Names.TryGetValue(key, out var canonical) ? canonical : key;
    }
    private static string Text(ArticleNode n) => n.Text + string.Concat(n.Children.Select(Text));
    private static IEnumerable<ArticleNode> Walk(IEnumerable<ArticleNode> nodes) {
        foreach (var node in nodes) {
            yield return node;
            foreach (var child in Walk(node.Children)) yield return child;
        }
    }
    private static IEnumerable<ArticleNode> Lines(IEnumerable<ArticleNode> nodes) {
        foreach (var node in nodes) {
            if (node.Kind == "heading") yield return node;
            else if (node.Kind is "item" or "paragraph" or "row" or "link" or "text") {
                var line = new ArticleNode { Kind="line" };
                if (node.Kind is "link" or "text") line.Children.Add(node);
                else foreach(var c in node.Children) {
                    if(c.Kind == "break") { yield return line; line = new() { Kind="line" }; continue; }
                    if(c.Kind == "cell" && line.Children.Count == 1) line.Children.Add(new() { Text = ":" });
                    line.Children.Add(c);
                }
                if (line.Children.Count > 0) yield return line;
            } else if (node.Kind is "group" or "list" or "orderedlist" or "table" or "quote")
                foreach (var line in Lines(node.Children)) yield return line;
        }
    }

    public static string NormalizeAddress(string input) {
        string address = Trim(input).TrimEnd('/').ToLowerInvariant();
        var match = Regex.Match(address, @"^(?<host>[\p{L}\p{N}.-]+)(?::(?<port>\d{1,5}))?$", RegexOptions.CultureInvariant);
        if (!match.Success || address.Length > 259) return "";
        var host = match.Groups["host"].Value.TrimEnd('.');
        try { host = new IdnMapping().GetAscii(host); } catch (ArgumentException) { return ""; }
        if (host.Length > 253 || !host.Contains(".") || host.Split('.').Any(x => x.Length is 0 or > 63 || x[0]=='-' || x.EndsWith("-"))) return "";
        if (IPAddress.TryParse(host, out var ip)) {
            var b = ip.GetAddressBytes();
            if (b.Length != 4 || b[0] is 0 or 10 or 127 or >=224 ||
                (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] is >=16 and <=31) ||
                (b[0] == 192 && b[1] == 168)) return "";
            host = ip.ToString();
        }
        if (!match.Groups["port"].Success) return host;
        if (!int.TryParse(match.Groups["port"].Value, out var port) || port is <1 or >65535) return "";
        return port == 25565 ? host : host + ":" + port;
    }

    public static string Https(string url) {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || !u.IsDefaultPort ||
            u.UserInfo.Length != 0 || u.IsLoopback || NormalizeAddress(u.IdnHost) == "" || url.Length > 2048) return "";
        var path = Uri.UnescapeDataString(u.AbsolutePath).Trim('/');
        if (path is "暂无" or "待定" or "无" or "null" || (path == "" && u.Query == "")) return "";
        return new UriBuilder(u) { Fragment="" }.Uri.AbsoluteUri;
    }
    private static string LoaderName(string label) => label.ToLowerInvariant() switch {
        "原版" or "vanilla" or "无" => "原版", "fabric" => "Fabric", "forge" => "Forge",
        "neoforge" => "NeoForge", "任意" or "全部" or "不限" or "any" or "*" => "任意", _ => ""
    };

    public static List<CommunityServer> Read(ArticleSnapshot article) {
        if (article.Source != Source.AbsoluteUri) throw new InvalidDataException("服务器清单来源不匹配。");
        var list = new List<CommunityServer>();
        var lines = Lines(article.Nodes).ToList();
        // The site uses an H1 article title and H2 server names. Other editors may
        // use a different heading depth or put a domain and name on separate lines.
        var level = lines.Where(n => n.Kind == "heading" && n.Level >= 2)
            .Select(n => n.Level).DefaultIfEmpty(1).Min();
        CommunityServer? s = null;
        var fields = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        void Finish() {
            if (s == null || s.Address == "" || string.IsNullOrWhiteSpace(s.Name)) return;
            if (s.Game == "" && !s.FullPack && s.HasResource) s.Issue = "还需填写游戏版本";
            if (s.Loader is "Forge" or "NeoForge" && s.LoaderVersion == "" && !s.FullPack) s.Issue = "需要指定加载器版本";
            if (s.ResourceName.Length == 0 && s.HasResource) s.ResourceName = s.FullPack ? "整合包" : "模组包";
            if (!list.Any(x => x.Key == s.Key) && list.Count < 64) list.Add(s);
        }
        void Start(string name) {
            Finish(); fields.Clear();
            var title = Trim(name);
            s = new() { Name = title.Length > 64 ? title.Substring(0,64) : title };
            // The original page joined a domain and a Chinese title without a separator.
            var old = Regex.Match(title, @"^([a-zA-Z0-9.-]+\.[A-Za-z]{2,}(?::\d{1,5})?)(?:\s+|(?=[\u4e00-\u9fff]))(.+)$");
            if (old.Success && NormalizeAddress(old.Groups[1].Value) is string addr && addr != "") {
                s.Address = addr; s.Name = old.Groups[2].Value.Trim();
            }
        }
        foreach(var line in lines) {
            string text = Trim(Text(line));
            if (text.Length == 0 || text.Length > 4096) continue;
            if (line.Kind == "heading") {
                if (line.Level == level) Start(text);
                continue;
            }
            if (Regex.IsMatch(text, @"^[A-Za-z0-9.-]+\.[A-Za-z]{2,}(?::\d{1,5})?\s*[\u4e00-\u9fff]")) {
                Start(text);
                continue;
            }
            if (s == null) continue;
            var links = Walk(line.Children).Where(n => n.Kind == "link").ToList();
            var parts = Regex.Match(text, @"^([^:：=]{1,24})\s*[:：=]\s*(.*)$");
            string key = Field(parts.Success ? parts.Groups[1].Value : text);
            string value = parts.Success ? Trim(parts.Groups[2].Value) : "";
            if (!parts.Success) {
                var shorthand = Regex.Match(text, @"^(Fabric|Forge|NeoForge|原版)\s*(\d+\.\d+(?:\.\d+)?)(?:\s+|$)", RegexOptions.IgnoreCase);
                if (shorthand.Success) {
                    s.Loader = LoaderName(shorthand.Groups[1].Value); s.Game = shorthand.Groups[2].Value;
                    if (text.EndsWith("原版")) { s.Compatible = s.Loader; s.Loader = "原版"; }
                }
                var shortKey = Regex.Match(text, @"(?:^|\s)(整合包|模组包|Mod包|指南|查看说明|查看指南|教程)\s*", RegexOptions.IgnoreCase);
                if (shortKey.Success) key = Field(shortKey.Groups[1].Value);
            }
            var link = links.FirstOrDefault();
            if (key is "模组包" or "整合包" or "指南") {
                value = Https(link?.Url ?? value);
                if (key == "指南") { if (value != "") s.Guide = value; continue; }
                if (value == "" || links.Count > 1 || (s.HasResource && s.FullPack != (key == "整合包"))) {
                    s.Issue = "下载地址需要确认"; continue;
                }
            }
            if (value.Length == 0) continue;
            if (fields.TryGetValue(key, out var previous) && previous != value && Names.ContainsKey(key)) {
                s.Issue = key + "有多项不同配置"; continue;
            }
            fields[key] = value;
            switch(key) {
                case "地址": s.Address = NormalizeAddress(value); break;
                case "版本":
                    var version = Regex.Match(value, @"^(?:(?:Minecraft|MC|Java)\s*)?(\d{1,4}(?:\.\d{1,4}){1,3}(?:-(?:pre|rc)\d+)?)$",RegexOptions.IgnoreCase);
                    if (version.Success) s.Game = version.Groups[1].Value; else s.Issue = "游戏版本未识别";
                    break;
                case "加载器":
                    var loader = Regex.Match(value, @"^([A-Za-z]+|原版|无)(?:\s*[- ]?\s*(\d[\w.+-]*))?$");
                    var kind = LoaderName(loader.Groups[1].Value);
                    if (kind is "" or "任意") s.Issue = "加载器未识别";
                    else { s.Loader = kind; s.LoaderVersion = loader.Groups[2].Value; }
                    break;
                case "兼容": s.Compatible = string.Join(",",Regex.Split(value, @"[,，、/|或\s]+").Select(LoaderName).Where(v=>v!="")); break;
                case "登录":
                    var login = Field(value).ToLowerInvariant();
                    if (login is "cau" or "caumc" or "皮肤站" or "cau皮肤站" or "caumc皮肤站" or "外置登录") s.Login = "CAU";
                    else if (login is "任意" or "不限" or "全部" or "any" or "自由" or "均可") s.Login = "任意";
                    else { s.Login = "未知"; s.Issue = "登录方式未识别"; }
                    break;
                case "模组包": case "整合包":
                    s.FullPack = key == "整合包"; s.Resource = value; s.ResourceName = link == null ? "" : Trim(Text(link)); break;
                case "资源版本": s.Revision = value; break;
                case "简介": s.Description = value; break;
                case "赛季": s.Season = value; break;
                case "维护": s.Maintenance = Regex.IsMatch(value,"^(是|维护中|开启|true|yes|1)$",RegexOptions.IgnoreCase); break;
                default: s.Extensions[key] = value; break;
            }
        }
        Finish();
        if (list.Count == 0) throw new InvalidDataException("清单中没有可用的服务器地址。");
        return list;
    }
}
