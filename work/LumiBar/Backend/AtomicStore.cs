using System.Text;
using System.Text.Json;

namespace LumiBar;

internal static class AtomicStore
{
    private static readonly object[] CommitLocks=Enumerable.Range(0,64).Select(_=>new object()).ToArray();

    public static void Write(string path, string text, bool backup = false, bool createOnly = false,bool retrySharing=true)
    {
        path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            lock(CommitLocks[StringComparer.OrdinalIgnoreCase.GetHashCode(path)&(CommitLocks.Length-1)])
            {
                if(createOnly)File.Move(temporary,path);
                else Commit(temporary,path,backup?path+".bak":null,retrySharing);
            }
        }
        finally { RemoveTemporary(temporary); }
    }

    private static void Commit(string temporary,string path,string? backup,bool retrySharing)
    {
        for(var retry=0;;retry++)
        {
            if(!File.Exists(path))
            {
                try{File.Move(temporary,path);return;}
                catch(IOException) when(retry<4&&File.Exists(path)){continue;}
            }
            try{File.Replace(temporary,path,backup,true);return;}
            catch(FileNotFoundException) when(retry<4){}
            catch(IOException ex) when(retrySharing&&retry<4&&(ex.HResult&0xffff) is 32 or 33){Thread.Sleep(15*(retry+1));}
        }
    }

    internal static void RemoveTemporary(string temporary)
    {
        try{File.Delete(temporary);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
    }

    public static T? Read<T>(string path,bool includeBackup=true) where T : class
    {
        foreach (var candidate in includeBackup ? new[] { path,path+".bak" } : new[] { path })
        {
            try
            {
                if (!File.Exists(candidate) || new FileInfo(candidate).Length > 8 * 1024 * 1024) continue;
                var result = JsonSerializer.Deserialize<T>(File.ReadAllText(candidate));
                if (result != null) return result;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return null;
    }
}
