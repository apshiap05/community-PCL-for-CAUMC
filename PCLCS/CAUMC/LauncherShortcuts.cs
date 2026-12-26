using System.Reflection;
using System.Runtime.InteropServices;

namespace PCLCS.CAUMC;

public static class LauncherShortcuts {
    private static object Invoke(object item, string name, BindingFlags flags, params object[] arguments) =>
        item.GetType().InvokeMember(name, flags, null, item, arguments)!;
    private static void Release(object? item) {
        if (item is not null && Marshal.IsComObject(item)) Marshal.FinalReleaseComObject(item);
    }
    private static string Target(object shell, string file) {
        object? shortcut = null;
        try {
            shortcut = Invoke(shell, "CreateShortcut", BindingFlags.InvokeMethod, file);
            return (string)Invoke(shortcut, "TargetPath", BindingFlags.GetProperty);
        } finally { Release(shortcut); }
    }
    private static bool SamePath(string first, string second) => !string.IsNullOrWhiteSpace(first) &&
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    public static void Update(string oldExecutable, string newExecutable, string desktopDirectory) {
        if (!File.Exists(newExecutable) || !Directory.Exists(desktopDirectory)) throw new IOException("找不到新版启动器或桌面目录。");
        object? shell = null, shortcut = null;
        var destination = Path.Combine(desktopDirectory, Path.GetFileNameWithoutExtension(newExecutable) + ".lnk");
        var temporary = Path.Combine(desktopDirectory, ".caumc-" + Guid.NewGuid().ToString("N") + ".lnk");
        try {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("Windows 快捷方式服务不可用。"));
            if (File.Exists(destination) && !SamePath(Target(shell!, destination), newExecutable) && !SamePath(Target(shell!, destination), oldExecutable))
                throw new IOException("桌面已有指向其他程序的同名快捷方式，已保留原文件。");
            shortcut = Invoke(shell!, "CreateShortcut", BindingFlags.InvokeMethod, temporary);
            Invoke(shortcut, "TargetPath", BindingFlags.SetProperty, newExecutable);
            Invoke(shortcut, "WorkingDirectory", BindingFlags.SetProperty, Path.GetDirectoryName(newExecutable)!);
            Invoke(shortcut, "IconLocation", BindingFlags.SetProperty, newExecutable + ",0");
            Invoke(shortcut, "Description", BindingFlags.SetProperty, "PCL for CAUMC");
            Invoke(shortcut, "Save", BindingFlags.InvokeMethod);
            Release(shortcut); shortcut = null;
            if (!File.Exists(temporary) || !SamePath(Target(shell!, temporary), newExecutable)) throw new IOException("新版桌面快捷方式创建失败。");
            if (File.Exists(destination)) File.Replace(temporary, destination, null); else File.Move(temporary, destination);
            // Create the working new shortcut before removing links to this installation's old EXE.
            if (!SamePath(oldExecutable, newExecutable)) {
                foreach (var file in Directory.EnumerateFiles(desktopDirectory, "*.lnk")) {
                    if (SamePath(file, destination)) continue;
                    try { if (SamePath(Target(shell!, file), oldExecutable)) File.Delete(file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or TargetInvocationException or ArgumentException) { }
                }
            }
        } finally {
            Release(shortcut); Release(shell);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
