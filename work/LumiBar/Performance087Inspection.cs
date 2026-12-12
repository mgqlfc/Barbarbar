using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Dispatching;
namespace LumiBar;

// Runs only with a fresh isolated data root. No Explorer hook, audio capture, network or player requests.
public partial class App
{
    private async Task InspectPerformance087()
    {
        var dir=Path.Combine(Preferences.DataPath,"lyric-library");
        if(Directory.Exists(dir))throw new InvalidOperationException("Use an empty test folder.");
        var samples=new List<object>();
        void Record(object sample)
        {
            samples.Add(sample);
            File.WriteAllText(Path.Combine(Preferences.DataPath,"perf087.json"),JsonSerializer.Serialize(samples));
        }
        Directory.CreateDirectory(dir);
        Prefs.City=null;Prefs.AutoLocateCity=false;Prefs.AutoLyrics=false;Prefs.Animations=true;
        _mediaBusy=true;
        ApplyTheme(true);
        var preview=new CapsulePreviewData();preview.Sync();
        Track=preview.Track! with{Playing=false};
        Forecast=new(18,17,2,50,5,20,20,[],[],DateTime.Now,35,12,18,null);
        MusicWindow.RenderTrack(Track);WeatherCapsule.Refresh();MusicCapsule.Refresh();
        using var process=Process.GetCurrentProcess();
        var ticks=0;
        _timer=DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval=TimeSpan.FromMilliseconds(16);
        _timer.Tick+=Tick;_timer.Tick+=(_,_)=>ticks++;
        _timer.Start();
        async Task Measure(string name)
        {
            await Task.Delay(1100);
            ticks=0;var cpu=process.TotalProcessorTime;var time=Stopwatch.StartNew();
            await Task.Delay(4000);
            Record(new{name,ticks,wallMs=time.ElapsedMilliseconds,cpuMs=(process.TotalProcessorTime-cpu).TotalMilliseconds});
        }
        await Measure("hidden");
        WakeMediaFrames(350);
        await Task.Delay(90);
        Record(new{name="wake",intervalMs=_timer.Interval.TotalMilliseconds});
        WeatherCapsule.KeepOpen=MusicCapsule.KeepOpen=true;
        Native.Place(WeatherCapsule,500,160,190,64);WeatherCapsule.ShowSurface(false,false);
        await Measure("weather");
        Native.Place(MusicCapsule,100,160,396,64);MusicCapsule.ShowSurface(false,false);
        await Measure("paused");
        Track=Track with{Title="A long scrolling song title to compare animation and composition"};
        MusicCapsule.Refresh();
        await Measure("longTitle");
        WeatherCapsule.HideImmediately();MusicCapsule.HideImmediately();
        await Measure("afterHide");
        SettingsWindow.KeepOpen=true;
        SettingsWindow.InspectSettingsPage("关于");SettingsWindow.ShowDesktopSettings();
        await Measure("about");
        _timer.Stop();
        SettingsWindow.HideImmediately();
        Track=null;
        await Task.Run(()=>
        {
            var seed=new LyricLibraryStore(dir);
            var lines=Enumerable.Range(0,60).Select(i=>new LyricLine(i*3,"Test lyric",[new(i*3,i*3+1,"Test "),new(i*3+1,i*3+2,"lyric")],i*3+2,"测试译文")).ToArray();
            for(var i=0;i<500;i++)
            {
                var key="song-"+i;
                var original=seed.Observe(key,$"Song {i:000}","Artist","Album","test",182);
                seed.Replace(original,original with{Lines=lines,Source="本地歌词"});
            }
            var watch=Stopwatch.StartNew();
            var count=Lyrics.Library.List().Length;
            var first=watch.ElapsedMilliseconds;
            watch.Restart();new LyricLibraryStore(dir).List();
            Record(new{name="read",count,firstMs=first,reopenMs=watch.ElapsedMilliseconds});
        });
        _lyricManager=new();
        await _lyricManager.Show(SettingsWindow,false);
        await Task.Delay(700);
        Record(await _lyricManager.BenchmarkFilter());
    }
}
internal sealed partial class LyricLibraryWindow
{
    internal async Task<object> BenchmarkFilter()
    {
        var times=new List<double>();var counts=new List<int>();
        for(int i=0;i<3;i++)
        foreach(var query in new[]{"S","So","Song","Song 2","Song 29",""})
        {
            _ignoreSelection=true;_search.Text=query;_ignoreSelection=false;
            var start=Stopwatch.GetTimestamp();
            ApplyFilter();
            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);counts.Add(_shown.Length);
            await Task.Delay(100);
        }
        var oldRows=_shown;
        var intermediate=0;
        foreach(var text in new[]{"S","So","Song","Song 2","Song 29"})
        {
            _search.Text=text;
            await Task.Delay(15);
            if(!ReferenceEquals(oldRows,_shown)){intermediate++;oldRows=_shown;}
        }
        await Task.Delay(350);
        var burstCount=_shown.Length;
        _search.Text="";
        await Task.Delay(90);
        return new{name="filter",count=_memory.Length,counts,ms=times.Sum(),median=times.Order().ElementAt(times.Count/2),intermediate,burstCount,cleared=_shown.Length};
    }
}
