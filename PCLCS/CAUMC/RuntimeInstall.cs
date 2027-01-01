namespace PCLCS.CAUMC;

/// <summary>Never download into an active JVM. Promote a checked folder on the same volume.</summary>
public sealed class RuntimeInstall {
    private readonly string destination;
    public string Staging { get; }
    public RuntimeInstall(string runtime, string component) {
        if(!Regex.IsMatch(component,@"^[a-zA-Z0-9._-]+$") || component is "." or "..") throw new InvalidDataException("未知的 Java 组件。");
        destination=Path.Combine(runtime,component);
        var parent=Directory.GetParent(runtime.TrimEnd('\\','/'))!.FullName;
        Staging=Path.Combine(parent,".caumc-java-"+Guid.NewGuid().ToString("N"))+"\\";
    }
    public string Activate(int major,CancellationToken token) {
        var java=new Java(Path.Combine(Staging,"bin"));
        if(!java.CheckAsync(token).GetAwaiter().GetResult() || java.Version?.Major!=major)
            throw new InvalidDataException("下载的 Java 未通过运行检查，请重试或在设置中选择本地 Java。");
        return Promote(token);
    }
    public string Promote(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        // A different release of the same component may still be in use or explicitly pinned.
        var target=Directory.Exists(destination) ? destination+"-"+Guid.NewGuid().ToString("N").Substring(0,8) : destination;
        Directory.Move(Staging.TrimEnd('\\'),target);
        return target;
    }
    public void Cancel() {
        try { if(Directory.Exists(Staging)) Directory.Delete(Staging,true); }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException) { Logger.Warn(ex,"Java 临时目录仍被占用"); }
    }
}
