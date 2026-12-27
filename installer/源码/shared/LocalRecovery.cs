namespace Burrito.Installer;

public static class LocalRecovery
{
    public const string RepairExe="修复工具.exe",UninstallExe="卸载程序.exe";

    internal static IEnumerable<(PortableFile File, string Origin)> Entries(IEnumerable<PortableFile> files)
    {
        var items=files.ToList();
        foreach(var f in items.Where(f=>!f.Name.StartsWith("components/",StringComparison.Ordinal)))
            yield return (new("recovery/"+f.Name,f.Hash),f.Name);
        var helper=items.Single(f=>f.Name==Product.UninstallName);
        foreach(var alias in new[]{RepairExe,UninstallExe})yield return (new(alias,helper.Hash),helper.Name);
    }

    public static void Install(string source,string root,IEnumerable<PortableFile> files,UpgradeTransaction? transaction=null)
    {
        using var local=transaction==null?new UpgradeTransaction(root,_=>{}):null;
        var write=transaction??local!;
        foreach(var (file,origin) in Entries(files))
            write.Replace(SafeFiles.Child(source,origin),file.Name,file.Hash);
        local?.Commit();
    }

    public static List<string> Remove(string root)
    {
        var retained=new List<string>();
        foreach(var name in new[]{RepairExe,UninstallExe}.Concat(Product.PayloadNames.Where(n=>!n.StartsWith("components/")).Select(n=>"recovery/"+n)))
        {string file=SafeFiles.Child(root,name);try{if(File.Exists(file))SafeFiles.DeleteInstalledFile(file);}catch(Exception ex){retained.Add(name+"："+ex.Message);}}
        string folder=SafeFiles.Child(root,"recovery");
        if(Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder,false);
        return retained;
    }
}
