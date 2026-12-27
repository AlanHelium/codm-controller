namespace Burrito.Installer;

// Scope covers only the two known vendor install directories and the literal
// shortcut names. No recursive search, no target resolution, no Start Menu.
internal sealed class DriverDesktopLinks : IDisposable
{
    private readonly List<(string Path,string Target)> missing=[];
    private readonly Action<string> log;
    private DriverDesktopLinks(Action<string> writer){log=writer;}
    internal static DriverDesktopLinks Capture(string driver,Action<string> logger)
    {
        var desktops=new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.CommonDesktopDirectory}
            .Select(folder=>Environment.GetFolderPath(folder)).Where(path=>!string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase);
        return CaptureAt(driver,logger,desktops,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
    }
    internal static DriverDesktopLinks CaptureAt(string driver,Action<string> logger,IEnumerable<string> desktops,string programs)
    {
        var scope=new DriverDesktopLinks(logger);
        if(!Path.IsPathFullyQualified(programs))return scope;
        (string Link,string Relative)[] names=driver switch{
            "HidHide"=>[("HidHide Configuration Client.lnk",@"HidHide\x64\HidHideClient.exe")],
            "ViGEmBus"=>[("ViGEm Bus Driver.lnk",@"ViGEm Bus Driver\ViGEmBusUpdater.exe"),
                         ("ViGEmBusUpdater.lnk",@"ViGEm Bus Driver\ViGEmBusUpdater.exe")],
            _=>[]
        };
        foreach(var desktop in desktops){
            try{
                if(!Directory.Exists(desktop))continue;
                SafeFiles.NoLinks(desktop);
                var existing=Directory.EnumerateFileSystemEntries(desktop).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach(var name in names){
                    if(existing.Contains(name.Link))continue;
                    var expected=Path.Combine(programs,"Nefarius Software Solutions",name.Relative);
                    scope.missing.Add((Path.Combine(desktop,name.Link),expected));
                }
            }catch(Exception e){logger("跳过无法核实的桌面目录："+e.Message);}
        }
        return scope;
    }
    public void Dispose()
    {
        foreach(var entry in missing){
            try{
                if(!File.Exists(entry.Path))continue;
                SafeFiles.NoLinks(entry.Path);
                var link=UnicodeShortcut.Read(entry.Path);
                if(!link.Target.Equals(entry.Target,StringComparison.OrdinalIgnoreCase)||!File.Exists(entry.Target))continue;
                SafeFiles.NoLinks(entry.Target);
                File.Delete(entry.Path);
                log("已移除本次新增的驱动桌面快捷方式："+Path.GetFileName(entry.Path));
            }catch(Exception e){log("桌面快捷方式保留，不影响驱动使用："+e.Message);}
        }
        missing.Clear();
    }
}

