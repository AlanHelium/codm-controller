using System.Security.Cryptography;
using System.Text;

namespace Burrito.Installer;

// Transactions own only named files. Backups sit inside the installation so
// File.Replace can save the previous file on the same volume in one operation.
public sealed class UpgradeTransaction : IDisposable
{
    sealed record Change(string Target, string? Backup, string? Written);
    readonly string root, backup;
    readonly Action<string> log;
    readonly Dictionary<string,Change> saved = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> created = [];
    bool committed, disposed, failed;

    public UpgradeTransaction(string target, Action<string> logger)
    {
        root=SafeFiles.ValidateRoot(target);
        log=logger;
        backup=SafeFiles.Child(root,".burrito-rollback-"+Guid.NewGuid().ToString("N"));
    }

    static string Digest(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128*1024,FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // Real-time file scanning can hold a freshly written executable beyond
    // one second. Only retry transient file-access errors, never hash conflicts.
    internal static void Retry(string name, Action write)
    {
        for(int i=0;;i++)
        {
            try {write();return;}
            catch(Exception e) when((e is IOException or UnauthorizedAccessException) &&
                (e.HResult & 0xffff) is 5 or 32 or 33 or 1224)
            {
                if(i>=8)throw new IOException("文件被占用或没有写入权限，请关闭相关程序并重试："+name,e);
                Thread.Sleep(120*(i+1));
            }
        }
    }

    void MakeParent(string path)
    {
        string parent=Path.GetDirectoryName(path)!;
        SafeFiles.NoLinks(parent);
        if(!Directory.Exists(parent))
        {
            var missing=new Stack<string>();
            for(string? p=parent;p!=null&&SafeFiles.Within(p,root)&&!Directory.Exists(p);p=Path.GetDirectoryName(p))
                missing.Push(p);
            while(missing.TryPop(out var folder))
            {
                Directory.CreateDirectory(folder);
                SafeFiles.NoLinks(folder);
                created.Add(folder);
            }
        }
    }

    void EnsureOpen()
    {
        if(committed||disposed||failed)throw new InvalidOperationException("文件事务已结束或正在回退");
    }

    // Retained for callers which perform their own atomic writes. New callers
    // use WriteText so rollback can distinguish changes from other processes.
    public void Capture(string relative)
    {
        EnsureOpen();
        string target=SafeFiles.Child(root,relative);
        if(saved.ContainsKey(target))return;
        if(Directory.Exists(target))throw new IOException("目标已是文件夹："+relative);
        string? prior=null;
        if(File.Exists(target))
        {
            prior=SafeFiles.Child(backup,relative);
            MakeParent(prior);
            Retry(relative,()=>File.Copy(target,prior,false));
        }
        saved[target]=new(target,prior,null);
    }

    public void WriteText(string relative,string text)
    {
        byte[] bytes=[.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)];
        var hash=Convert.ToHexString(SHA256.HashData(bytes));
        Write(relative,hash,bytes.LongLength,path=>{
            using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            file.Write(bytes);
        });
    }

    public void Replace(string source,string relative,string? expected=null)
    {
        EnsureOpen();
        try
        {
            SafeFiles.NoLinks(source);
            Write(relative,expected,new FileInfo(source).Length,path=>File.Copy(source,path,false));
        }
        catch{failed=true;throw;}
    }

    void Write(string relative,string? expected,long? length,Action<string> prepare)
    {
        EnsureOpen();
        string target=SafeFiles.Child(root,relative);
        string temp=target+".update-"+Guid.NewGuid().ToString("N");
        try
        {
            if(Directory.Exists(target))throw new IOException("目标已是文件夹："+relative);
            bool exists=File.Exists(target);
            var previous=saved.GetValueOrDefault(target);
            if(exists && (previous?.Written!=null || (expected!=null && new FileInfo(target).Length==length)))
            {
                string current="";
                Retry(relative,()=>current=Digest(target));
                if(previous?.Written!=null && previous.Written!=current)throw new IOException("更新期间文件已更改："+relative);
                if(current.Equals(expected,StringComparison.OrdinalIgnoreCase))return;
            }
            MakeParent(target);
            Retry(relative,()=>prepare(temp));
            string hash="";Retry(relative,()=>hash=Digest(temp));
            if(expected!=null&&!hash.Equals(expected,StringComparison.OrdinalIgnoreCase))
                throw new IOException("写入校验失败："+relative);
            string? prior=previous?.Backup;
            if(previous==null && exists)
            {
                prior=SafeFiles.Child(backup,relative);
                MakeParent(prior);
                try
                {
                    Retry(relative,()=>{
                        SafeFiles.NoLinks(target);
                        SafeFiles.NoLinks(prior);
                        // Never overwrite a backup if a filesystem error moved
                        // the original before returning an error.
                        if(File.Exists(prior))throw new IOException("已暂存原文件，停止替换："+relative);
                        try {File.Replace(temp,target,prior);}
                        catch(IOException ex) when((ex.HResult & 0xffff) is 1 or 50 && !File.Exists(prior))
                        {
                            // Filesystems without ReplaceFile support.
                            File.Copy(target,prior,false);
                            File.Move(temp,target,true);
                        }
                    });
                }
                catch
                {
                    if(File.Exists(prior))saved[target]=new(target,prior,hash);
                    throw;
                }
            }
            else
            {
                // A file created by someone else after our absence check is
                // never overwritten, even if setup retries a locked target.
                Retry(relative,()=>{SafeFiles.NoLinks(target);File.Move(temp,target,exists);});
            }
            saved[target]=new(target,prior,hash);
        }
        catch{failed=true;throw;}
        finally
        {
            if(File.Exists(temp))try {SafeFiles.DeleteInstalledFile(temp);}
                catch(Exception e){Log("临时文件仍被占用："+e.Message);}
        }
    }

    void Log(string text){try{log(text);}catch{/* Diagnostics must not interrupt rollback. */}}

    void Prune(bool rollback)
    {
        foreach(string folder in created.AsEnumerable().Reverse())
        {
            if(!rollback && folder!=backup && !SafeFiles.Within(folder,backup))continue;
            try
            {
                SafeFiles.NoLinks(folder);
                if(Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder,false);
            }
            catch(Exception ex){Log("目录已保留："+ex.Message);}
        }
    }

    public void Commit()
    {
        EnsureOpen();
        committed=true;
        foreach(var change in saved.Values)
        {
            if(change.Backup==null)continue;
            try { SafeFiles.DeleteInstalledFile(change.Backup); }
            catch(Exception ex){Log("更新已完成，旧文件备份暂时保留："+ex.Message);}
        }
        Prune(false);
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(committed)return;
        bool okay=true;
        foreach(var change in saved.Values.Reverse())
        {
            try
            {
                string file=change.Target;
                SafeFiles.NoLinks(file);
                if(change.Backup!=null)SafeFiles.NoLinks(change.Backup);
                Retry(Path.GetFileName(file),()=>{
                    SafeFiles.NoLinks(file);
                    bool exists=File.Exists(file);
                    if(exists && change.Written!=null && Digest(file)!=change.Written)
                    {
                        if(change.Backup!=null&&Digest(file)==Digest(change.Backup))
                        {File.Delete(change.Backup);return;}
                        throw new IOException("检测到外部修改，保留当前文件");
                    }
                    if(change.Backup!=null)
                    {
                        SafeFiles.NoLinks(change.Backup);
                        File.Move(change.Backup,file,exists);
                    }
                    else if(exists)File.Delete(file);
                });
            }
            catch(Exception ex){okay=false;Log("旧文件恢复未完成："+Path.GetFileName(change.Target)+"，"+ex.Message);}
        }
        Prune(true);
        Log(okay?"本次文件更新已回退，原有配置未改动":
            Directory.Exists(backup)?"部分原文件待恢复，已保留备份："+backup:"部分文件已变更或仍被占用，请检查详细记录后重试");
    }
}