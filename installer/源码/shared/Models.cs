using System.Text.Json;

namespace Burrito.Installer;

public static class Product
{
    public static int CompareVersion(System.Version version)=>
        new System.Version(version.Major,version.Minor,Math.Max(0,version.Build),Math.Max(0,version.Revision))
        .CompareTo(new System.Version(Version+".0"));
    public const string Name="CODM 手柄转换器";
    public const string Version="3.6.5",Marker="Burrito.CODM.Install.v1";
    public const string RegistryKey=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\CODMControllerProbe";
    public const string StandardKey=RegistryKey+".Standard";
    public const string Edition="standard";
    public const string RecordName="installation.json",MainName="CODMControllerProbe.exe",UninstallName="CODMControllerProbeUninstaller.exe";
    public static string DefaultRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Burrito","CODMControllerStandard");
    public static readonly string[] PayloadNames=[UninstallName,MainName,"必看 README.TXT","赞赏码.png","修复连接.cmd","components/ViGEmBus_Setup.exe","components/HidHide_1.5.230_x64.exe"];
    public static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
    public static string Shortcut=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),"Programs","CODM 手柄转换器.lnk");
}
public sealed class InstallRecord
{
    public string Marker {get;set;}=Product.Marker;
    public string Version {get;set;}=Product.Version;
    public string Root {get;set;}="";
    public string InstalledAt {get;set;}=DateTimeOffset.Now.ToString("O");
    public Dictionary<string,bool> DriversPreviouslyPresent {get;set;}=new();
    // Old receipts had no channel or reliable evidence of who installed a driver.
    public string Channel {get;set;}="";
    public bool OwnershipRecorded {get;set;}
    public Dictionary<string,string> OwnedDriverProducts {get;set;}=new();
    public bool UninstallPending {get;set;}
    public bool Portable {get;set;}
    public bool ComponentRestartRequired {get;set;}
    public long ComponentPreparedBoot {get;set;}
    public bool RemoveDrivers {get;set;}
    public bool DeleteData {get;set;}
    public List<string> PendingDriverRemovals {get;set;}=[];
    public long PendingBoot {get;set;}
    public List<string> PendingReasons {get;set;}=[];
    public static InstallRecord Load(string path)
    {
        SafeFiles.NoLinks(path);
        if(new FileInfo(path).Length>8*1024*1024)throw new IOException("安装记录异常。请使用完整安装包恢复。");
        InstallRecord r;
        try {
            using var json=JsonDocument.Parse(File.ReadAllText(path));
            if(json.RootElement.ValueKind!=JsonValueKind.Object ||
               !json.RootElement.TryGetProperty(nameof(Marker),out var marker) || marker.ValueKind!=JsonValueKind.String ||
               marker.GetString()!=Product.Marker || !json.RootElement.TryGetProperty(nameof(Version),out _))
                throw new IOException("无法确认安装记录，请选择原版本对应的安装包。");
            r=json.Deserialize<InstallRecord>()??throw new IOException("安装记录无效");
        }catch(JsonException ex){throw new IOException("安装记录损坏，请用同版安装包恢复。",ex);}
        if(r.Marker!=Product.Marker||!System.Version.TryParse(r.Version,out _)||r.Channel is not ("" or Product.Edition))
            throw new IOException("安装记录不属于当前版本，请使用对应的安装包。");
        r.DriversPreviouslyPresent??=new();
        r.OwnedDriverProducts??=new();
        r.PendingReasons??=[];
        r.PendingDriverRemovals??=[];
        r.Root=SafeFiles.ValidateRoot(r.Root);
        if(!Path.GetFullPath(path).Equals(Path.Combine(r.Root,Product.RecordName),StringComparison.OrdinalIgnoreCase))throw new IOException("安装记录位置与安装目录不一致");
        return r;
    }
    public void Save(){SafeFiles.WriteAtomic(Path.Combine(Root,Product.RecordName),JsonSerializer.Serialize(this,Product.Json));}
}
public sealed record Update(int Step,string Text);
public sealed class Outcome
{
    public bool Success {get;set;}
    public bool RestartRequired {get;set;}
    public bool ReadyToLaunch {get;set;}
    public bool FilesInstalled {get;set;}
    public bool HasWarnings {get;set;}
    public bool CheckNeedsApp {get;set;}
    public bool MaintenanceBlocked {get;set;}
    public bool CompleteCleanup {get;set;}
    public string Summary {get;set;}="";
    public List<string> Details {get;set;}=[];
    public List<string> Retained {get;set;}=[];
}
public static class ExitPolicy
{
    public static bool Success(int code)=>code is 0 or 3010 or 1641;
    public static bool Reboot(int code)=>code is 3010 or 1641;
    public static long Boot=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-Environment.TickCount64;
}
