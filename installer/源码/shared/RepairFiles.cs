using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
namespace Burrito.Installer;

// Only restore the exact product payload. Personal configuration is never reset.
public static class RepairFiles
{
    public const string Manifest="repair-files.json";
    public static List<PortableFile> Read(string root)
    {
        string file=SafeFiles.Child(root,Manifest);
        if(!File.Exists(file))return [];
        if(new FileInfo(file).Length>65536)throw new IOException("修复清单异常，请重新解压完整修复包");
        List<PortableFile>? files;
        try{files=JsonSerializer.Deserialize<List<PortableFile>>(File.ReadAllText(file));}
        catch(JsonException ex){throw new IOException("修复清单损坏，请用同版安装包覆盖安装",ex);}
        if(files==null||files.Count!=Product.PayloadNames.Length||
           files.Any(f=>f==null||f.Name==null||f.Hash==null||f.Hash.Length!=64||!f.Hash.All(Uri.IsHexDigit))||
           !files.Select(f=>f.Name).ToHashSet(StringComparer.Ordinal).SetEquals(Product.PayloadNames))
            throw new IOException("程序修复清单不匹配，请重新解压完整修复包");
        return files;
    }
    static bool Matches(string path,string hash)
    {
        if(!File.Exists(path))return false;
        using var read=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(read)).Equals(hash,StringComparison.OrdinalIgnoreCase);
    }

    static IEnumerable<(PortableFile File,string Origin)> Inventory(List<PortableFile> files)
        =>files.Select(f=>(File:f,Origin:f.Name)).Concat(LocalRecovery.Entries(files));

    static List<PortableFile> Resolve(string source,InstallRecord record)
    {
        var files=Read(source);
        if(files.Count==0&&!Path.GetFullPath(source).Equals(Path.GetFullPath(record.Root),StringComparison.OrdinalIgnoreCase))
            files=Read(record.Root);
        return files;
    }

    public static List<PortableFile> Inspect(string source,InstallRecord? record,Action<string> log)
    {
        if(record==null){log("未找到已登记的程序目录，仅检查共享组件；不会猜测或覆盖其他文件夹");return [];}
        if(!Version.TryParse(record.Version,out var installed))throw new IOException("无法确认安装版本，请使用新版安装包覆盖安装");
        if(Product.CompareVersion(installed)>0)
        {log("已安装程序版本较新，本工具不覆盖程序文件");return [];}
        var files=Resolve(source,record);
        if(files.Count==0){log("旧版没有程序文件清单；可修复组件，程序损坏请使用最新版完整修复包");return [];}
        var damaged=Inventory(files).Select(x=>x.File).Where(f=>!Matches(SafeFiles.Child(record.Root,f.Name),f.Hash)).ToList();
        foreach(var f in damaged)log("程序文件缺失或不匹配："+f.Name);
        return damaged;
    }

    static IEnumerable<string> Candidates(string origin)
    {
        yield return origin;
        if(!origin.StartsWith("components/",StringComparison.Ordinal))yield return "recovery/"+origin;
        if(origin==Product.UninstallName){yield return LocalRecovery.RepairExe;yield return LocalRecovery.UninstallExe;}
    }

    public static bool Restore(string source,InstallRecord record,List<PortableFile> damaged,Action<string> log)
    {
        if(damaged.Count==0)return true;
        if(!Version.TryParse(record.Version,out var installed)||Product.CompareVersion(installed)>0)
            throw new IOException("无法用旧工具覆盖现有版本，请下载同版或更新版本");
        var manifest=Resolve(source,record);
        if(manifest.Count==0)return false;
        var inventory=Inventory(manifest).ToDictionary(x=>x.File.Name,StringComparer.Ordinal);
        var copies=new List<(PortableFile File,string Source)>();
        var sources=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var file in damaged)
        {
            if(!inventory.TryGetValue(file.Name,out var entry) ||
               !entry.File.Hash.Equals(file.Hash,StringComparison.OrdinalIgnoreCase))
                throw new IOException("恢复清单与文件不符："+file.Name);
            if(!sources.TryGetValue(entry.Origin,out var from))
            {
                from=new[]{source,record.Root}.Distinct(StringComparer.OrdinalIgnoreCase)
                    .SelectMany(folder=>Candidates(entry.Origin).Select(p=>SafeFiles.Child(folder,p)))
                    .FirstOrDefault(path=>Matches(path,file.Hash));
                if(from==null)
                {
                    log("恢复源缺失或校验失败："+entry.Origin+"。请使用同版完整修复包或重新解压，原文件未改动。");
                    return false;
                }
                sources[entry.Origin]=from;
            }
            copies.Add((file,from));
        }
        using var transaction=new UpgradeTransaction(record.Root,log);
        foreach(var copy in copies)transaction.Replace(copy.Source,copy.File.Name,copy.File.Hash);
        if(copies.Any(c=>!Matches(SafeFiles.Child(record.Root,c.File.Name),c.File.Hash)))throw new IOException("修复后校验失败");
        // A standalone tool can fall back to the installed manifest. In that
        // case a repair must not advertise the newer tool's version as installed.
        var main=FileVersionInfo.GetVersionInfo(SafeFiles.Child(record.Root,Product.MainName));
        if(main.ProductName!=Product.Name || (main.ProductVersion!=Product.Version && main.ProductVersion!=record.Version))
            throw new IOException("修复包与程序版本不匹配，请使用对应的完整安装包");
        string content=JsonSerializer.Serialize(manifest,Product.Json);
        transaction.WriteText(Manifest,content);
        if(record.Portable)transaction.WriteText(PortablePackage.Manifest,content);
        var before=record.Version;
        try
        {
            record.Version=main.ProductVersion;
            transaction.WriteText(Product.RecordName,JsonSerializer.Serialize(record,Product.Json));
            if(!record.Portable)WindowsIntegration.Register(record);
            transaction.Commit();
        }
        catch{record.Version=before;throw;}
        foreach(var item in copies)log("已恢复并校验："+item.File.Name);
        return true;
    }
}