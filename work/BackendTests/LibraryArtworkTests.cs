using LumiBar;

internal static class LibraryArtworkTests
{
    internal static async Task<List<string>> Run()
    {
        var results=new List<string>();void Check(bool pass,string name)=>results.Add($"{(pass?"PASS":"FAIL")} {name}");
        Check(MediaRules.CanCheckSharedCover(new(213,true,MediaTimelineStatus.Recovered))&&
            MediaRules.CanCheckSharedCover(new(213,true,MediaTimelineStatus.Confirmed))&&
            !MediaRules.CanCheckSharedCover(new(213,false,MediaTimelineStatus.Recovered))&&
            !MediaRules.CanCheckSharedCover(new(213,false,MediaTimelineStatus.Stabilizing))&&
            !MediaRules.CanCheckSharedCover(new(0,true,MediaTimelineStatus.Recovered)),
            "An advancing recovered clock can verify a shared cover without trusting a stale duration");
        var track=new LyricLibraryEntry("a","Song A","Artist","Album","player",180,DateTimeOffset.UtcNow);
        Check(LibraryArtworkCache.Key(track)==LibraryArtworkCache.Key(track with{Key="b",Title="Song B",Player="other",Duration=240}),"Artwork cache shares one album across songs and players");
        Check(LibraryArtworkCache.Key(track)==LibraryArtworkCache.Key(track with{Artist=" artist ",Album="  ALBUM "}),"Artwork album keys normalize harmless case and spacing differences");
        Check(LibraryArtworkCache.Key(track)!=LibraryArtworkCache.Key(track with{Artist="Other artist"})&&
            LibraryArtworkCache.Key(track with{Album=""})!=LibraryArtworkCache.Key(track with{Album="",Key="b"}),"Artwork cache separates artists and album-less recordings");
        var escaped=LibraryArtworkCache.Key(track with{Artist="../../private",Album="a:b|c"});
        Check(escaped.Length==64&&escaped.All(Uri.IsHexDigit),"Artwork metadata cannot escape its cache folder");
        Check(OnlineLyricCatalog.ArtworkMatches(track,"Song A","Artist","Album",180)&&
            !OnlineLyricCatalog.ArtworkMatches(track,"Song A","Artist","Different album",180)&&
            !OnlineLyricCatalog.ArtworkMatches(track,"Song A (Live)","Artist","Album",180)&&
            !OnlineLyricCatalog.ArtworkMatches(track,"Song A","Cover artist","Album",180),"Artwork search rejects different albums, live recordings and cover artists");
        Check(OnlineLyricCatalog.ArtworkMatches(track with{Album=""},"Song A","Artist","Album",181)&&
            !OnlineLyricCatalog.ArtworkMatches(track with{Album=""},"Song A","Artist","Album",210)&&
            !OnlineLyricCatalog.ArtworkMatches(track with{Album="",Duration=0},"Song A","Artist","Album",180),"Album-less artwork requires matching recording duration");
        Check(OnlineLyricCatalog.ArtworkMatches(track,"Song A","Artist","Album",181,requireDuration:true)&&
            !OnlineLyricCatalog.ArtworkMatches(track,"Song A","Artist","Album",185,requireDuration:true)&&
            !OnlineLyricCatalog.ArtworkMatches(track,"Song A","Artist","Album",null,requireDuration:true),
            "Confirming shared live artwork requires the exact recording even when album metadata agrees");
        foreach(var url in new[]{"https://p1.music.126.net/album.jpg","https://y.gtimg.cn/music/photo_new/cover.jpg"})
            Check(OnlineLyricCatalog.TrustedArtworkUri(new Uri(url)),"Known HTTPS artwork CDN accepted: "+url);
        foreach(var url in new[]{"http://p1.music.126.net/album.jpg","https://p1.music.126.net.evil.example/image.jpg",
            "https://evil.example/music.126.net/cover.jpg","https://user:password@y.gtimg.cn/cover.jpg","https://y.gtimg.cn:8443/a.jpg",
            "file:///C:/secret.png","https://127.0.0.1/a.png","https://y.gtimg.cn/a.jpg#fragment"})
            Check(!OnlineLyricCatalog.TrustedArtworkUri(new Uri(url)),"Untrusted artwork URL rejected: "+url);

        var png=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl2l9sAAAAASUVORK5CYII=");
        Check(LibraryArtworkCache.IsValidImage(png),"Small complete PNG artwork accepted");
        Check(!LibraryArtworkCache.IsValidImage("<html>not an album image</html>"u8)&&
            !LibraryArtworkCache.IsValidImage(png.AsSpan(0,png.Length-4))&&!LibraryArtworkCache.IsValidImage(new byte[LibraryArtworkCache.MaxBytes+1]),"HTML, truncated and oversized cover content rejected");
        var huge=png.ToArray();huge[16]=0x7f;
        Check(!LibraryArtworkCache.IsValidImage(huge),"Artwork with excessive decoded dimensions rejected");
        var folder=Path.Combine(AppContext.BaseDirectory,"test-data","artwork-"+Guid.NewGuid().ToString("N"));
        var calls=0;
        var cache=new LibraryArtworkCache(folder,(_,_)=>{Interlocked.Increment(ref calls);return Task.FromResult<byte[]?>(png);});
        await cache.RememberAsync(track,png);
        var offline=await cache.GetAsync(track with{Title="Song B",Key="b"},false);
        Check(offline?.SequenceEqual(png)==true&&calls==0,"Native album cover is available to other tracks without network");
        var reloaded=new LibraryArtworkCache(folder,(_,_)=>throw new InvalidOperationException("Unexpected network"));
        Check((await reloaded.GetAsync(track,false))?.SequenceEqual(png)==true,"Artwork persists across cache instances and offline restarts");
        var timestamp=File.GetLastWriteTimeUtc(Path.Combine(folder,LibraryArtworkCache.Key(track)+".img"));
        await cache.RememberAsync(track,png);
        Check(File.GetLastWriteTimeUtc(Path.Combine(folder,LibraryArtworkCache.Key(track)+".img"))==timestamp,"Repeated native frames do not rewrite identical cover bytes");
        var fetched=track with{Album="Another album"};
        var copies=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>cache.GetAsync(fetched,true)));
        Check(calls==1&&copies.All(bytes=>bytes?.SequenceEqual(png)==true),"Concurrent requests for one album share one completed fetch");
        var missCalls=0;
        var missing=new LibraryArtworkCache(Path.Combine(folder,"missing"),(_,_)=>{missCalls++;throw new HttpRequestException("offline");});
        await missing.GetAsync(track,true);await missing.GetAsync(track,true);
        Check(missCalls==1,"Unavailable artwork is negatively cached to prevent repeated requests");
        await missing.RememberAsync(track,png);
        Check((await missing.GetAsync(track,false))?.SequenceEqual(png)==true,"Native cover immediately replaces a negative cache entry");

        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var racing=new LibraryArtworkCache(Path.Combine(folder,"race"),async(_,ct)=>{started.TrySetResult();return await release.Task.WaitAsync(ct);});
        var waiting=racing.GetAsync(track,true);await started.Task;
        await racing.RememberAsync(track,png);release.SetResult(null);
        Check((await waiting)?.SequenceEqual(png)==true,"Native cover arriving during an online lookup wins over its result");
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        try{await racing.GetAsync(track,true,cancelled.Token);Check(false,"Cancelled artwork requests stop cleanly");}
        catch(OperationCanceledException){Check(true,"Cancelled artwork requests stop cleanly");}
        var active=0;var peak=0;
        var bounded=new LibraryArtworkCache(Path.Combine(folder,"bounded"),async(_,ct)=>
        {
            var concurrent=Interlocked.Increment(ref active);int observed;
            do{observed=Volatile.Read(ref peak);}while(concurrent>observed&&Interlocked.CompareExchange(ref peak,concurrent,observed)!=observed);
            try{await Task.Delay(30,ct);return png;}finally{Interlocked.Decrement(ref active);}
        });
        await Task.WhenAll(Enumerable.Range(0,10).Select(index=>bounded.GetAsync(track with{Album="Album "+index},true)));
        Check(peak==2,"Artwork backfill uses at most two simultaneous provider lookups");
        Check(!Directory.EnumerateFiles(folder,"*.tmp",SearchOption.AllDirectories).Any(),"Artwork writes leave no temporary files behind");
        return results;
    }
}
