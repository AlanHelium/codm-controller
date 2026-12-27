namespace Burrito.Installer;

public static class SafeFiles
{
    public static bool Within(string path,string root)=>Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public static string ValidateRoot(string input)
    {
        if(string.IsNullOrWhiteSpace(input)||!Path.IsPathFullyQualified(input)||input.StartsWith("\\\\")||input.StartsWith("\\?"))throw new IOException("请选择本机磁盘上的完整安装路径");
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if(full.Length<4||full.Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full)!),StringComparison.OrdinalIgnoreCase))throw new IOException("不能直接安装到磁盘根目录");
        foreach(string special in new[]{Environment.GetFolderPath(Environment.SpecialFolder.Windows),Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)})
        {
            if(full.Equals(Path.TrimEndingDirectorySeparator(special),StringComparison.OrdinalIgnoreCase))throw new IOException("请为软件选择独立子文件夹，不能使用系统或个人目录本身");
        }
        if(Within(full,Environment.GetFolderPath(Environment.SpecialFolder.Windows)))throw new IOException("不能安装到 Windows 系统目录");
        NoLinks(full);return full;
    }
    public static void NoLinks(string path)
    {
        string? at=Path.GetFullPath(path);
        while(!string.IsNullOrEmpty(at))
        {
            try{if((File.GetAttributes(at)&FileAttributes.ReparsePoint)!=0)throw new IOException("路径包含链接或重解析点，已停止："+at);}
            catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
            at=Path.GetDirectoryName(at);
        }
    }
    public static string Child(string root,string relative)
    {
        if(Path.IsPathRooted(relative)||relative.Split('/','\\').Any(p=>string.IsNullOrEmpty(p)||p.EndsWith('.')||p.EndsWith(' ')||p.IndexOfAny(Path.GetInvalidFileNameChars())>=0))throw new IOException("文件清单路径越界");
        string full=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!Within(full,root))throw new IOException("文件清单路径越界");NoLinks(full);return full;
    }
    public static void CheckInstallTarget(string root)
    {
        ValidateRoot(root);
        if(Directory.Exists(root)&&Directory.EnumerateFileSystemEntries(root).Any())
        {if(!File.Exists(Path.Combine(root,Product.RecordName)))throw new IOException("这个目录已有其他文件，请选择空的独立子文件夹");_ = InstallRecord.Load(Path.Combine(root,Product.RecordName));}
    }
    public static void WriteAtomic(string path,string text)
    {
        NoLinks(path);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temp,text,new System.Text.UTF8Encoding(true));File.Move(temp,path,true);}finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public static void DeleteOwnedTree(string target,string expected)
    {
        string full=Path.GetFullPath(target);
        if(!full.Equals(Path.GetFullPath(expected),StringComparison.OrdinalIgnoreCase))throw new IOException("清理目标与允许目录不一致");
        NoLinks(full);if(!Directory.Exists(full))return;
        var directories=new List<string>();var files=new List<string>();var queue=new Queue<string>();queue.Enqueue(full);
        while(queue.Count>0)
        {
            string dir=queue.Dequeue();NoLinks(dir);if(dir!=full&&!Within(dir,full))throw new IOException("清理目录越界");directories.Add(dir);
            foreach(string f in Directory.EnumerateFiles(dir)){NoLinks(f);if(!Within(f,full))throw new IOException("清理文件越界");files.Add(f);}
            foreach(string d in Directory.EnumerateDirectories(dir))queue.Enqueue(d);
        }
        foreach(string f in files)File.Delete(f);
        foreach(string d in directories.AsEnumerable().Reverse())Directory.Delete(d,false);
        if(Directory.Exists(full))throw new IOException("目录仍存在："+full);
    }
    internal static void DeleteInstalledFile(string path)
    {
        UpgradeTransaction.Retry(Path.GetFileName(path),()=>{
            NoLinks(path);
            File.Delete(path);
        });
    }
    public static List<string> RemoveInstalledFiles(string root,bool keepRecovery,List<string>? preserved=null,Action? unregister=null)
    {
        var record=InstallRecord.Load(Child(root,Product.RecordName));
        var blocked=new List<string>();
        var extras=record.Portable?new[]{PortablePackage.Manifest,"准备组件.cmd","清理卸载.cmd"}:Array.Empty<string>();
        var files=Product.PayloadNames.Where(n=>n!=Product.UninstallName&&!n.StartsWith("components/"))
            .Concat(["install.log","ViGEmBus-install.log","HidHide-install.log","repair-files.json"])
            .Concat(extras).Where(n=>!keepRecovery||n!="repair-files.json").ToArray();
        var packages=Product.PayloadNames.Where(n=>n.StartsWith("components/")).Select(n=>Child(root,n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string components=Child(root,"components"),helper=Child(root,Product.UninstallName);
        foreach(string name in files)
        {
            string path=Child(root,name);
            try{DeleteInstalledFile(path);}catch(DirectoryNotFoundException){}catch(Exception ex){blocked.Add(name+"："+ex.Message);}
        }
        if(keepRecovery||blocked.Count!=0)return blocked;
        blocked.AddRange(LocalRecovery.Remove(root));
        if(blocked.Count!=0)return blocked;
        var expected=new HashSet<string>(new[]{Product.RecordName,Product.UninstallName,"components"}.Select(n=>Child(root,n)),StringComparer.OrdinalIgnoreCase);
        var unrelated=Directory.EnumerateFileSystemEntries(root).Where(p=>!expected.Contains(p)).ToList();
        if(Directory.Exists(components))unrelated.AddRange(Directory.EnumerateFileSystemEntries(components).Where(p=>!packages.Contains(p)));
        if(unrelated.Count!=0)
        {
            var notes=unrelated.Select(p=>"已保留非安装清单项目："+Path.GetRelativePath(root,p));
            if(preserved==null){blocked.AddRange(notes);return blocked;}
            preserved.AddRange(notes);
        }
        foreach(string path in packages)if(File.Exists(path))DeleteInstalledFile(path);
        RemoveIfEmpty(components);
        // Keep the official recovery entry and receipt until every preceding
        // deletion has succeeded. Unexpected files are never deleted recursively.
        unregister?.Invoke();
        DeleteInstalledFile(helper);
        DeleteInstalledFile(Child(root,Product.RecordName));
        try{RemoveIfEmpty(root);}
        catch(IOException) when(preserved!=null){preserved.Add("安装文件已移除，目录仍被占用："+root);}
        catch(UnauthorizedAccessException) when(preserved!=null){preserved.Add("安装文件已移除，目录由系统保留："+root);}
        return blocked;
    }
    private static void RemoveIfEmpty(string folder)
    {
        NoLinks(folder);
        if(Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder,false);
    }
    public static void RemoveUserData(List<string> preserved)
    {
        foreach(var location in new[]{Environment.SpecialFolder.ApplicationData,Environment.SpecialFolder.LocalApplicationData})
        {
            string parent=Environment.GetFolderPath(location);
            if(string.IsNullOrWhiteSpace(parent)||!Path.IsPathFullyQualified(parent))throw new IOException("无法确认当前用户的配置目录");
            RemoveKnownData(Child(parent,"CODMControllerProbe"),location==Environment.SpecialFolder.ApplicationData,preserved);
        }
    }
    internal static void RemoveKnownData(string root,bool roaming,List<string> preserved)
    {
        NoLinks(root);
        if(!Directory.Exists(root))return;
        if(!string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(root)),"CODMControllerProbe",StringComparison.OrdinalIgnoreCase))
            throw new IOException("无法确认用户数据目录");
        void Remove(string relative)
        {
            string file=Child(root,relative);
            if(File.Exists(file))File.Delete(file);
        }
        if(roaming)
        {
            string library=Child(root,"voice-library.json");
            if(File.Exists(library)&&new FileInfo(library).Length<=4*1024*1024)
            {
                try{
                    using var json=System.Text.Json.JsonDocument.Parse(File.ReadAllText(library));
                    if(json.RootElement.ValueKind==System.Text.Json.JsonValueKind.Object && json.RootElement.TryGetProperty("Clips",out var clips)
                       && clips.ValueKind==System.Text.Json.JsonValueKind.Array)
                    foreach(var clip in clips.EnumerateArray())
                    {
                        if(clip.ValueKind!=System.Text.Json.JsonValueKind.Object||!clip.TryGetProperty("File",out var f)||f.ValueKind!=System.Text.Json.JsonValueKind.String)continue;
                        string leaf=f.GetString()!;
                        if(leaf.IndexOfAny(Path.GetInvalidFileNameChars())<0 && Path.GetFileName(leaf)==leaf &&
                           new[]{".wav",".mp3",".ogg",".m4a"}.Contains(Path.GetExtension(leaf),StringComparer.OrdinalIgnoreCase))
                            Remove("voice/"+leaf);
                    }
                }catch(System.Text.Json.JsonException){/* Keep unidentifiable audio copies. */}
            }
            foreach(string name in new[]{"settings.json","settings.json.bak","settings.json.damaged","voice-library.json"})Remove(name);
            RemoveIfEmpty(Child(root,"voice"));
        }
        else
        {
            foreach(string name in new[]{"crash.log","test_log.txt","sony_diag.log","maintenance/connection-repair-last.json","maintenance/HidHide-orphan-cleanup.log"})Remove(name);
            foreach(var package in Drivers.Packages)Remove("drivers/"+package.File);
            string logs=Child(root,"maintenance/driver-logs");
            if(Directory.Exists(logs))
            foreach(string path in Directory.EnumerateFiles(logs))
            {
                string name=Path.GetFileName(path);
                if(System.Text.RegularExpressions.Regex.IsMatch(name,@"^(?:ViGEmBus|HidHide)-\d{8}-\d{6}-\d{3}-[a-f0-9]{32}\.log(?:-bundle\.log)?$"))
                    Remove("maintenance/driver-logs/"+name);
            }
            string maintenance=Child(root,"maintenance");
            if(Directory.Exists(maintenance))
            foreach(string folder in Directory.EnumerateDirectories(maintenance,"isolation-*").ToArray())
            {
                string name=Path.GetFileName(folder);
                if(!System.Text.RegularExpressions.Regex.IsMatch(name,@"^isolation-[a-f0-9]{32}$"))continue;
                foreach(string report in new[]{"before.json","outside-access.json","converter-access.json"})Remove("maintenance/"+name+"/"+report);
                RemoveIfEmpty(folder);
            }
            RemoveIfEmpty(logs);RemoveIfEmpty(maintenance);RemoveIfEmpty(Child(root,"drivers"));
        }
        RemoveIfEmpty(root);
        if(Directory.Exists(root))preserved.Add("保留未确认归属的文件或未完成的恢复记录："+root);
    }
}