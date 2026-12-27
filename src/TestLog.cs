using System.Collections.Concurrent;
using System.Text;
namespace CODMControllerProbe;

public static class TestLog
{
    private static readonly ConcurrentQueue<string> Pending=new();
    private static readonly object Gate=new();
    private static readonly System.Threading.Timer Writer=new(_=>Flush(),null,Timeout.Infinite,Timeout.Infinite);
    private static int scheduled;
    public static string FilePath {get;}=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CODMControllerProbe","test_log.txt");
    private const int TailLimit=128*1024;
    private const int FileLimit=8*1024*1024;
    private static long _offset=-1;
    private static long generation;
    private static long shownGeneration;
    public static void Add(string line)
    {
        if(UiPreview.Enabled)return;
        Pending.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {line}");
        while(Pending.Count>4096)Pending.TryDequeue(out _);
        if(Interlocked.Exchange(ref scheduled,1)==0)Writer.Change(220,Timeout.Infinite);
    }
    internal static void Flush()
    {
        lock(Gate){
            Interlocked.Exchange(ref scheduled,0);
            if(Pending.IsEmpty)return;
            var batch=new List<string>();
            while(batch.Count<4096&&Pending.TryDequeue(out var line))batch.Add(line);
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                if(File.Exists(FilePath)&&new FileInfo(FilePath).Length>=FileLimit){
                    File.Move(FilePath,FilePath+".previous",true);generation++;
                }
                File.AppendAllLines(FilePath,batch,new UTF8Encoding(false));
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    internal static string ReadNew(string path,ref long cursor,int limit=TailLimit)
    {
        if(!File.Exists(path))return "";
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        long length=file.Length;
        if(cursor==length)return "";
        if(cursor<0||cursor>length)cursor=0;
        long start=Math.Max(cursor,length-limit);file.Position=start;
        using var reader=new StreamReader(file,Encoding.UTF8);
        if(start!=cursor)reader.ReadLine();
        var result=reader.ReadToEnd();cursor=file.Position;return result;
    }
    public static void BeginView(){lock(Gate){_offset=-1;shownGeneration=generation;}}
    public static string Drain()
    {
        if(!Monitor.TryEnter(Gate))return "";
        try{
            if(shownGeneration!=generation){shownGeneration=generation;_offset=-1;}
            return ReadNew(FilePath,ref _offset);
        }catch(IOException){return "";}catch(UnauthorizedAccessException){return "";}
        finally{Monitor.Exit(Gate);}
    }
    public static void ResetFile()
    {
        if(UiPreview.Enabled)return;
        lock(Gate){
            Pending.Clear();
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath,"—— 测试记录开始 ——\r\n");
                File.Delete(FilePath+".previous");_offset=0;
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
