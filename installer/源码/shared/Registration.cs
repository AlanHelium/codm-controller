using Microsoft.Win32;
using System.Diagnostics;

namespace Burrito.Installer;

// Older standard and partner installers used one key and directory. A new
// standard install uses its own slot. An identified standard upgrade keeps its slot.
internal readonly record struct AppSlot(string Key,string Name,string Publisher,string Root,string Version)
{
    internal bool Standard => Publisher=="Burrito" && (Name==Product.Name || Name==Product.Name+"（清理待完成）");
    internal bool At(string root)=>Root.Length>0 && string.Equals(Path.TrimEndingDirectorySeparator(Root),root,StringComparison.OrdinalIgnoreCase);
}
internal static class RegistrationPolicy
{
    internal static string Choose(IEnumerable<AppSlot> entries,string target,bool portable=false)
    {
        string? own=null;
        foreach(var entry in entries){
            if(!entry.At(target)&&(SafeFiles.Within(target,entry.Root)||SafeFiles.Within(entry.Root,target)))
                throw new IOException("请为不同版本选择互不包含的独立目录。");
            if(!entry.Standard){
                if(entry.At(target) || (!portable&&entry.Key==Product.StandardKey))
                    throw new IOException("该位置属于另一版本，请使用对应安装包或选择独立目录。");
                continue;
            }
            if(portable){
                if(entry.At(target))throw new IOException("这是已安装程序所在的目录，请从 Windows 设置卸载。");
                continue;
            }
            if(!entry.At(target)||own!=null)
                throw new IOException("已安装普通版。请使用原安装位置完成升级，原文件未改动。");
            own=entry.Key;
        }
        return own??Product.StandardKey;
    }
    internal static bool LooksStandard(string root)
    {
        try{
            var exe=SafeFiles.Child(root,Product.MainName);
            return File.Exists(exe) && FileVersionInfo.GetVersionInfo(exe).ProductName==Product.Name;
        }catch{return false;}
    }
}

public static partial class WindowsIntegration
{
    private static RegistryKey OpenMachine()=>RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
    private static AppSlot[] Entries()
    {
        using var machine=OpenMachine();
        var list=new List<AppSlot>();
        foreach(string key in new[]{Product.StandardKey,Product.RegistryKey}){
            using var entry=machine.OpenSubKey(key);
            if(entry==null)continue;
            string Read(string property)=>entry.GetValue(property) as string??"";
            string root=Read("InstallLocation");
            if(!Path.IsPathFullyQualified(root))throw new IOException("已有安装位置无效，请先从原版本打开修复工具。");
            list.Add(new(key,Read("DisplayName"),Read("Publisher"),SafeFiles.ValidateRoot(root),Read("DisplayVersion")));
        }
        return list.ToArray();
    }
    public static string ExistingRootOrDefault()
    {
        try{
            foreach(var slot in Entries())
                if(slot.Standard)return slot.Root;
        }catch{} // The installer validates again under the machine maintenance lock.
        return Product.DefaultRoot;
    }
    public static bool OtherInstallationExists(InstallRecord r)
        =>Entries().Any(s=>!s.At(r.Root)||!s.Standard);

    public static void VerifyUninstallTarget(InstallRecord r)
    {
        var entries=Entries();
        RegistrationPolicy.Choose(entries,r.Root,r.Portable);
        if(r.Channel.Length==0 && !RegistrationPolicy.LooksStandard(r.Root)
           && (r.Portable||!entries.Any(e=>e.Standard&&e.At(r.Root))))
            throw new IOException("无法确认该目录是否属于普通版，请从原安装位置运行维护工具。");
    }
    // Recovery of a lost receipt is allowed only at the already registered
    // location with a matching product binary. Assume no driver ownership.
    public static InstallRecord? InspectTarget(string root,Action<string> log)
    {
        var entries=Entries();
        RegistrationPolicy.Choose(entries,root);
        var slot=entries.FirstOrDefault(e=>e.Standard&&e.At(root));
        if(Version.TryParse(slot.Version,out var existing)&&Product.CompareVersion(existing)>0)
            throw new IOException("已安装的版本更高，请使用新版安装包。");
        string file=SafeFiles.Child(root,Product.RecordName);
        if(File.Exists(SafeFiles.Child(root,PortablePackage.Manifest)))throw new IOException("这是免安装目录，请选择独立安装位置。");
        if(File.Exists(file)){
            InstallRecord receipt;
            try{receipt=InstallRecord.Load(file);}
            catch(IOException e) when(e.InnerException is System.Text.Json.JsonException &&
                slot.Standard && Version.TryParse(slot.Version,out _) && RegistrationPolicy.LooksStandard(root))
            {
                log("原安装记录无法读取，已通过系统登记和主程序核对身份。保留原有共享组件。");
                return new InstallRecord{Root=root,Version=slot.Version,Channel=Product.Edition};
            }
            if(receipt.Portable)throw new IOException("不覆盖免安装包，请选择独立安装位置。");
            VerifyUninstallTarget(receipt);
            return receipt;
        }
        if(slot.Standard && RegistrationPolicy.LooksStandard(root) && Version.TryParse(slot.Version,out _)){
            log("已从系统登记和主程序确认原安装位置，将补全安装记录并保留原有共享组件。");
            return new InstallRecord{Root=root,Version=slot.Version,Channel=Product.Edition};
        }
        SafeFiles.CheckInstallTarget(root);
        return null;
    }

    public static void Register(InstallRecord r)=>WriteRegistration(r,false);

    private static void WriteRegistration(InstallRecord r,bool pending)
    {
        if(r.Portable)throw new IOException("免安装包不能写入系统卸载入口。");
        string key=RegistrationPolicy.Choose(Entries(),r.Root);
        var values=new Dictionary<string,object>{
            ["DisplayName"]=Product.Name+(pending?"（清理待完成）":""),
            ["DisplayVersion"]=r.Version,["Publisher"]="Burrito",["InstallLocation"]=r.Root,
            ["UninstallString"]="\""+Path.Combine(r.Root,Product.UninstallName)+"\"",
            ["DisplayIcon"]=Path.Combine(r.Root,pending?Product.UninstallName:Product.MainName),
            ["NoModify"]=1,["NoRepair"]=1
        };
        if(!pending){
            long bytes=0;
            foreach(var name in Product.PayloadNames){
                var file=new FileInfo(SafeFiles.Child(r.Root,name));
                bytes+=file.Length;
                if(!name.StartsWith("components/"))bytes+=file.Length;
                if(name==Product.UninstallName)bytes+=2*file.Length;
            }
            values["EstimatedSize"]=checked((int)(bytes/1024));
        }
        using var machine=OpenMachine();
        using var old=machine.OpenSubKey(key);
        var previous=new Dictionary<string,(object Value,RegistryValueKind Kind)>();
        if(old!=null)
            foreach(string name in values.Keys)
                if(old.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is {} v)
                    previous[name]=(v,old.GetValueKind(name));
        using var entry=machine.CreateSubKey(key);
        try{
            foreach(var pair in values)entry.SetValue(pair.Key,pair.Value);
            foreach(var pair in values)if(!Equals(entry.GetValue(pair.Key),pair.Value))throw new IOException("系统卸载入口未能写入。");
        }catch{
            if(old==null){entry.Close();machine.DeleteSubKey(key,false);}
            else foreach(string name in values.Keys){
                if(previous.TryGetValue(name,out var value))entry.SetValue(name,value.Value,value.Kind);
                else entry.DeleteValue(name,false);
            }
            throw;
        }
    }
    private static bool IsOurs(string link,string root)
    {
        if(!File.Exists(link))return false;
        var target=UnicodeShortcut.Read(link).Target;
        return new[]{Product.MainName,Product.UninstallName}.Any(n=>Path.Combine(root,n).Equals(target,StringComparison.OrdinalIgnoreCase));
    }
    private static string[] AppLinks()=>[Product.Shortcut,Path.Combine(Path.GetDirectoryName(Product.Shortcut)!,"CODM 手柄转换器（普通版）.lnk")];
    public static string? RegisterShortcut(string root,string file)
    {
        try{
            var links=AppLinks();
            var choice=links.FirstOrDefault(p=>IsOurs(p,root))??links.FirstOrDefault(p=>!File.Exists(p));
            if(choice==null)return "开始菜单已有同名快捷方式，请从安装目录打开程序。";
            return UnicodeShortcut.TryCreate(root,file,choice);
        }catch(Exception e){return "开始菜单入口未更新："+e.Message;}
    }
    public static void Unregister(InstallRecord r)
    {
        VerifyUninstallTarget(r);
        CancelCleanup(r);
        if(r.Portable)return;
        foreach(string link in AppLinks())if(IsOurs(link,r.Root))File.Delete(link);
        using var machine=OpenMachine();
        var matched=Entries().SingleOrDefault(e=>e.At(r.Root)&&e.Standard);
        if(matched.Standard)machine.DeleteSubKey(matched.Key,false);
    }

    private static string CleanupName(InstallRecord r)=>"CODMControllerProbeCleanup-"+
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(r.Root.ToUpperInvariant())))[..12];
    private static string ResumeCommand(InstallRecord r)=>"\""+Path.Combine(r.Root,Product.UninstallName)+"\" --resume";
    private const string RunOncePath=@"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";
    public static void CancelCleanup(InstallRecord r)
    {
        using var machine=OpenMachine();
        using var key=machine.OpenSubKey(RunOncePath,true);
        foreach(string name in new[]{CleanupName(r),"CODMControllerProbeCleanup"})
            if(key?.GetValue(name) is string command&&command.Equals(ResumeCommand(r),StringComparison.OrdinalIgnoreCase))
                key.DeleteValue(name,false);
    }
    public static string? ResumeAfterReboot(InstallRecord r)
    {
        VerifyUninstallTarget(r);
        using var machine=OpenMachine();
        using var key=machine.CreateSubKey(RunOncePath);
        key.SetValue(CleanupName(r),ResumeCommand(r));
        return RecoveryRegistration(r);
    }
    public static string? RecoveryRegistration(InstallRecord r)
    {
        if(r.Portable)return null;
        WriteRegistration(r,true);
        return RegisterShortcut(r.Root,Product.UninstallName);
    }
}