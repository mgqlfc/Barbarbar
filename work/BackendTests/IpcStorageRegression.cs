using System.Text;
using System.Text.Json;
using LumiBar;

internal static class IpcStorageRegression
{
    internal static async Task Run(Action<bool,string> check)
    {
        var root=Path.Combine(Path.GetTempPath(),"LumiBar-storage-qa-"+Guid.NewGuid().ToString("N"));
        try
        {
            CheckCatalog(root,check);
            CheckLibrary(root,check);
            await CheckAtomicWrites(root,check);
        }
        finally
        {
            if(Directory.Exists(root))
            {
                foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))File.Delete(file);
                foreach(var dir in Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories).OrderByDescending(path=>path.Length))
                    Directory.Delete(dir);
                Directory.Delete(root);
            }
        }
        CheckArguments(check);
        using var stream=new MemoryStream(Encoding.UTF8.GetBytes(new string(' ',StartupPipeReply.MaxChars+1)+"\n"));
        using var reader=new StreamReader(stream);
        var frames=new FrontendPipeServer.RequestFrames(reader,StartupPipeReply.MaxChars);
        var limited=false;
        try{await frames.ReadLine(CancellationToken.None);}
        catch(InvalidDataException){limited=true;}
        check(limited,"Startup control frames reject overlong replies while reading");
    }

    private static void CheckCatalog(string root,Action<bool,string> check)
    {
        var application=Path.Combine(root,"install","app");
        var data=Path.Combine(root,"data");
        var roots=ExternalFrontendCatalog.DiscoveryRoots(application,data,false);
        var developerRoots=ExternalFrontendCatalog.DiscoveryRoots(application,data,true);
        check(roots.SequenceEqual(new[]{Path.Combine(application,"frontends"),Path.Combine(data,"frontends")})&&
            developerRoots.Except(roots).Single()==Path.Combine(root,"work","frontends"),
            "Frontend discovery keeps shipped and local roots, and only adds workspace discovery by opt-in");
        foreach(var id in new[]{"installed","local","protocol","oversized","malformed"})
        {
            var folder=Path.Combine(id=="local"?roots[1]:roots[0],id);
            Directory.CreateDirectory(folder);
            var manifest=JsonSerializer.Serialize(new{kind="external-frontend",id,name=id,
                protocolVersion=id=="protocol"?2:1,entry="unused.exe"});
            var candidate=Path.Combine(folder,"plugin.manifest.json");
            File.WriteAllText(candidate,id switch{"oversized"=>new string(' ',65537),"malformed"=>"[{",_=>manifest},new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(folder,"unused.exe"),"manifest test fixture");
        }
        var found=ExternalFrontendCatalog.Scan(roots);
        check(found.Count==5&&found.Count(item=>item.Error!=null)==3&&
            found.Single(item=>item.Id=="malformed").Error=="插件清单的 JSON 格式有误。"&&
            found.Where(item=>item.Error==null).Select(item=>item.Id).ToHashSet().SetEquals(["installed","local"]),
            "Oversized, malformed and invalid-protocol frontend manifests keep per-entry errors without blocking normal entries");
        var optional=Path.Combine(root,"missing-extensions");
        check(ExternalFrontendCatalog.Scan([optional],requireComplete:true).Count==0,
            "An optional extension directory can be absent on first use");
        File.WriteAllText(optional,"not a directory");
        var blocked=false;
        try{ExternalFrontendCatalog.Scan([optional],requireComplete:true);}
        catch(IOException){blocked=true;}
        check(blocked&&ExternalFrontendCatalog.Scan([optional]).Count==0,
            "A failed settings scan is distinct from an empty directory without changing normal plugin discovery");
    }

    private static void CheckLibrary(string root,Action<bool,string> check)
    {
        var folder=Path.Combine(root,"lyrics");
        var store=new LyricLibraryStore(folder);
        var entry=store.Observe("held","Song","Artist","Album","Desktop",180);
        store.Replace(entry,entry with{Locked=true,Source="手动编辑",Lines=[new(0,"saved lyrics")]});
        store.Observe("healthy","Another song","Artist","Album","Desktop",180);
        var path=Path.Combine(folder,LyricLibraryStore.FileToken(entry.Key)+".json");
        var expected=File.ReadAllBytes(path);
        var reload=new LyricLibraryStore(folder);
        var blocked=false;
        using(var exclusive=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            var snapshot=reload.ReadSnapshot();
            check(!snapshot.Complete&&snapshot.Entries is [{Key:"healthy"}],
                "Partial lyric scans keep available songs and do not qualify for artwork pruning");
            try{reload.Observe(entry.Key,entry.Title,entry.Artist,entry.Album,entry.Player,entry.Duration);}
            catch(IOException){blocked=true;}
            check(blocked&&reload.List().All(item=>item.Key!=entry.Key)&&reload.List().Any(item=>item.Key=="healthy"),
                "A locked lyric record is skipped without blocking unrelated library entries or being overwritten");
        }
        var recovered=reload.ReadSnapshot(retry:true);
        check(recovered.Complete&&recovered.Entries.Length==2,"Retrying a lyric scan clears its warning after unlocking");
        check(File.ReadAllBytes(path).SequenceEqual(expected)&&reload.List().Any(item=>item.Key==entry.Key&&item is {Locked:true,HasLyrics:true}),
            "Releasing a temporary read lock restores the original lyric record and its lock flag");
        var malformed=Path.Combine(folder,LyricLibraryStore.FileToken("malformed")+".json");
        const string damaged="{ incomplete";
        File.WriteAllText(malformed,damaged);
        blocked=false;
        try{reload.Observe("malformed","Song","Artist","Album","Desktop",180);}
        catch(LyricLibraryCorruptException){blocked=true;}
        check(blocked&&File.ReadAllText(malformed)==damaged&&new LyricLibraryStore(folder).List().All(item=>item.Key!="malformed"),
            "Automatic observations preserve malformed lyric files in place for recovery");
        var reopen=new LyricLibraryStore(folder);
        check(!reopen.ReadSnapshot().Complete&&!reopen.ReadSnapshot().Complete,"Cached damaged records keep a visible partial-read warning");
        File.Move(malformed,malformed+".recovery");
        check(reopen.ReadSnapshot(retry:true).Complete,"Explicit retry rechecks the directory after damaged records are moved aside");
        var mismatch=Path.Combine(folder,LyricLibraryStore.FileToken("mismatched")+".json");
        File.Copy(path,mismatch);
        var broken=new LyricLibraryStore(folder);
        var partial=broken.ReadSnapshot();
        check(!partial.Complete&&partial.Entries.Length==2&&partial.Entries.Select(item=>item.Key).ToHashSet().SetEquals([entry.Key,"healthy"])&&
            File.ReadAllBytes(path).SequenceEqual(expected)&&File.ReadAllBytes(mismatch).SequenceEqual(expected),"A valid record under the wrong track key blocks pruning and preserves both files");
        File.Move(mismatch,mismatch+".recovery");
        check(broken.ReadSnapshot(retry:true).Complete,"Recovery after moving a mismatched record clears its read warning");
    }

    private static async Task CheckAtomicWrites(string root,Action<bool,string> check)
    {
        var path=Path.Combine(root,"settings.json");
        await Task.WhenAll(Enumerable.Range(0,16).Select(value=>Task.Run(()=>AtomicStore.Write(path,$$"""{"revision":{{value}}}""",backup:true))));
        using var current=JsonDocument.Parse(File.ReadAllText(path));
        using var previous=JsonDocument.Parse(File.ReadAllText(path+".bak"));
        check(current.RootElement.GetProperty("revision").GetInt32()!=previous.RootElement.GetProperty("revision").GetInt32()&&
            !Directory.EnumerateFiles(root,"*.tmp").Any(),"Concurrent atomic settings writes leave two complete generations and no temporary files");
        var original=File.ReadAllText(path);
        var refused=false;
        try{AtomicStore.Write(path,"other",createOnly:true);}
        catch(IOException){refused=true;}
        check(refused&&File.ReadAllText(path)==original,"Creating an absent record never replaces an existing file");
    }

    private static void CheckArguments(Action<bool,string> check)
    {
        static bool Reject(string text)
        {
            using var document=JsonDocument.Parse(text);
            try{FrontendPortContract.RendererRegistration(document.RootElement);return false;}
            catch(FrontendApiException ex){return ex.Code=="invalid_params";}
        }
        using var legacy=JsonDocument.Parse("""{"capsuleHwnds":{},"preferredSizes":null}""");
        check(Reject("{}")&&Reject("""{"capsuleHwnds":[]}""")&&
            Reject("""{"capsuleHwnds":{},"preferredSizes":{"heightDip":"invalid"}}""")&&
            FrontendPortContract.RendererRegistration(legacy.RootElement).Sizes==new RendererSizes(),
            "Renderer registration rejects malformed window and size parameters while retaining legacy sizing defaults");

        static bool Invalid(string? line)
        {
            try{StartupPipeReply.Accepted(line);return false;}
            catch(InvalidDataException){return true;}
        }
        check(Invalid(null)&&Invalid("""{"id":"wrong","ok":true}""")&&
            Invalid("""{"id":"startup","ok":false}""")&&Invalid("""{"id":"startup","ok":true,"data":{"accepted":1}}""")&&
            StartupPipeReply.Accepted("""{"id":"startup","ok":true,"data":{"protocolVersion":1}}""")&&
            !StartupPipeReply.Accepted("""{"id":"startup","ok":true,"data":{"accepted":false}}"""),
            "Startup reply validation handles a declined shutdown, wrong request IDs and malformed acknowledgments");
    }
}
