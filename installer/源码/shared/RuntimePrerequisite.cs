using Microsoft.Win32;
using System.Security.Cryptography;
using System.Net.Http;

namespace Burrito.Installer;

// Minimum checked by HidHide 1.5.230's x64 AI_AppSearchEx. Never uninstall
// this shared runtime. Health checks and normal upgrades never fetch it.
internal static class RuntimePrerequisite
{
    internal const string Name="Microsoft Visual C++ x64";
    internal const string Advice="请联网重试，或先手动安装微软 Visual C++ x64 运行库。下载地址可复制。";
    const string FileName="VC_redist.x64.exe";
    const string Digest="CC0FF0EB1DC3F5188AE6300FAEF32BF5BEEBA4BDD6E8E445A9184072096B713B";
    const string Url="https://download.visualstudio.microsoft.com/download/pr/ced55bd0-7b56-4221-832d-ba87f2f40e8c/"+Digest+"/"+FileName;
    const int Size=25635768;
    static readonly Version Minimum=new(14,30,30704);
    internal static bool Sufficient(string? value)=>Version.TryParse(value?.Trim().TrimStart('v','V'),out var v)&&v>=Minimum;
    internal static bool ClientOS()
    {
        using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
        return (key?.GetValue("ProductType") as string) is not ("ServerNT" or "LanmanNT");
    }
    static bool Ready()
    {
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var key=machine.OpenSubKey(@"SOFTWARE\Microsoft\DevDiv\VC\Servicing\14.0\RuntimeMinimum");
        return Sufficient(key?.GetValue("Version") as string);
    }
    internal static bool Verified(Stream file)=>file.Length==Size&&Convert.ToHexString(SHA256.HashData(file))==Digest;
    static async Task Obtain(string root,string dest,Action<string> log)
    {
        foreach(var dir in new[]{AppContext.BaseDirectory,root}.Distinct(StringComparer.OrdinalIgnoreCase)){
            if(!Path.IsPathFullyQualified(dir)||dir.StartsWith(@"\\",StringComparison.Ordinal))continue;
            string local=Path.Combine(dir,FileName);
            if(!File.Exists(local))continue;
            SafeFiles.NoLinks(local);
            using var source=File.OpenRead(local);
            if(!Verified(source)){log("旁边的运行库文件版本或校验值不匹配，已跳过。");continue;}
            log("已验证本地微软运行库。");
            source.Position=0;
            using var target=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            await source.CopyToAsync(target);
            return;
        }
        log("正在从微软下载 Visual C++ x64 运行库（约 25 MB）");
        using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false});
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        using var reply=await client.GetAsync(Url,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        reply.EnsureSuccessStatusCode();
        if(reply.Content.Headers.ContentLength is long length&&length!=Size)throw new IOException("微软运行库大小与预期不符。");
        using var input=await reply.Content.ReadAsStreamAsync(timeout.Token);
        using var file=new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        byte[] buffer=new byte[81920];
        int n,total=0;
        while((n=await input.ReadAsync(buffer.AsMemory(),timeout.Token))!=0){
            total+=n;
            if(total>Size)throw new IOException("运行库下载内容超出预期。");
            await file.WriteAsync(buffer.AsMemory(0,n),timeout.Token);
        }
    }
    internal static async Task Ensure(string root,Action<string> log)
    {
        if(Ready())return;
        string folder=Directory.CreateTempSubdirectory("Burrito-VC-").FullName;
        string exe=Path.Combine(folder,FileName);
        try{
            SafeFiles.NoLinks(folder);
            await Obtain(root,exe,log);
            SafeFiles.NoLinks(exe);
            using var locked=File.OpenRead(exe);
            if(!Verified(locked))throw new IOException("运行库完整性检查失败，未执行。");
            log("正在准备 Microsoft Visual C++ x64 运行库，不会自动重启");
            int code=await WindowsIntegration.Run(exe,["/install","/quiet","/norestart"],log);
            if(!Ready())throw new IOException($"运行库未就绪（{code}），请检查微软运行库安装记录。");
            log("Microsoft Visual C++ x64 运行库已就绪");
        }
        finally{
            try{SafeFiles.NoLinks(folder);File.Delete(exe);Directory.Delete(folder,false);}catch(Exception ex){log("未能移除临时运行库副本："+ex.Message);}
        }
    }
}
