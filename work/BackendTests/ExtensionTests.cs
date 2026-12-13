using System.Text.Json;
using LumiBar;

internal static class ExtensionTests
{
    internal static async Task<List<string>> Run()
    {
        var results=new List<string>();void Check(bool value,string name)=>results.Add($"{(value?"PASS":"FAIL")} {name}");
        var atlas=new byte[16*16*4];
        void Alpha(int x,int y,byte value)=>atlas[(y*16+x)*4+3]=value;
        Alpha(0,2,255);Alpha(1,3,255);Alpha(7,0,16);Alpha(3,0,15);
        var artwork=WeatherArtworkGeometry.Measure(atlas,16,16);
        Check(artwork[0]==new WeatherArtworkBounds(0,2,2,4),"Weather artwork bounds ignore almost transparent fringe pixels");
        Check(artwork[0].CenterOffset(4,4,24)==(6d,-6d),"Weather artwork moves its visible centre without changing its size");
        Check(artwork[1].CenterOffset(4,4,24)==(-9d,9d),"Atlas cells measure independently and include the alpha threshold boundary");
        Check(artwork[15].CenterOffset(4,4,22)==(0d,0d),"Empty weather cells keep a finite neutral offset");
        Check(artwork[0].CenterOffset(4,4,68)==(17d,-17d)&&artwork[0].CenterOffset(4,4,22)==(5.5d,-5.5d),"Artwork centring scales consistently for detail and Lite capsule sizes");
        var oddAtlas=new byte[18*18*4];oddAtlas[4*4+3]=255;var oddArtwork=WeatherArtworkGeometry.Measure(oddAtlas,18,18);
        Check(oddArtwork[0].CenterOffset(4.5,4.5,18)==(-8d,7d)&&oddArtwork[1].CenterOffset(4.5,4.5,18)==(8d,7d),"Fractional atlas cells retain both halves of boundary pixels without rounding away artwork");
        try{WeatherArtworkGeometry.Measure(new byte[3],16,16);Check(false,"Incomplete weather atlases fail before reading pixels");}catch(ArgumentException){Check(true,"Incomplete weather atlases fail before reading pixels");}
        Check(WeatherHeaderText.Status("上次更新：11:50")=="上次更新 11:50"&&WeatherHeaderText.Status("上次更新: 11:50")=="上次更新 11:50"&&WeatherHeaderText.Status("上次更新 11:50")=="上次更新 11:50","Weather header separates the update label and time with one space");
        Check(WeatherHeaderText.Status("正在更新天气…")=="正在更新天气…"&&WeatherHeaderText.Status("更新失败 · 保留 11-21 11:50 的天气").StartsWith("更新失败"),"Compact weather metadata preserves loading and failure messages");
        Check(LightFieldGeometry.Overscan(12,-7)==15&&LightFieldGeometry.Overscan(-4,2)==8,"Larger weather motion gets sufficient overscan while capsule padding is preserved");
        Check(LightFieldGeometry.EdgeOpacity(-2,100,334,244,24)==0&&LightFieldGeometry.EdgeOpacity(0,100,334,244,24)==0&&LightFieldGeometry.EdgeOpacity(334,100,334,244,24)==0,"Expanded weather light is transparent at and outside its field edges");
        Check(LightFieldGeometry.EdgeOpacity(12,122,334,244,24)==.5&&LightFieldGeometry.EdgeOpacity(167,122,334,244,24)==1,"Weather edge feather reaches a smooth midpoint and preserves the bright interior");
        Check(LightFieldGeometry.EdgeOpacity(0,0,104,34,0)==1,"Capsule light keeps full edge coverage when weather-panel feathering is enabled elsewhere");
        using var solar=JsonDocument.Parse("""{"sunrise":["2026-11-14T06:42"],"sunset":["2026-11-14T16:57"],"is_day":0}""");
        Check(WeatherClock.DailyTime(solar.RootElement,"sunrise")==new DateTime(2026,11,14,6,42,0),"Sunrise retains city wall-clock time");
        Check(WeatherClock.DailyTime(solar.RootElement,"sunset")?.Kind==DateTimeKind.Unspecified,"Solar time is not silently converted to machine timezone");
        Check(WeatherClock.IsDay(solar.RootElement)==false,"Provider night flag overrides fixed 06-18 assumption");
        using var polar=JsonDocument.Parse("""{"sunrise":[null],"sunset":[],"is_day":1}""");
        Check(WeatherClock.DailyTime(polar.RootElement,"sunrise")==null&&WeatherClock.DailyTime(polar.RootElement,"sunset")==null&&WeatherClock.IsDay(polar.RootElement)==true,"Polar day works without invented sunrise or sunset");
        var feed=new ChangeFeed();var wait=feed.Wait(feed.Version,1000,CancellationToken.None);feed.Publish("media");
        var changed=await wait;Check(changed.Version==1&&changed.Topics.SequenceEqual(["media"])&&!changed.TimedOut,"Pending event wait wakes on media change");
        feed.Publish("weather");feed.Publish("media");var accumulated=await feed.Wait(0,1000,CancellationToken.None);
        Check(accumulated.Topics.Length==2&&!accumulated.ResyncRequired,"Events coalesce topics without losing revisions");
        var idle=await feed.Wait(feed.Version,50,CancellationToken.None);Check(idle.TimedOut&&idle.Topics.Length==0,"Idle long poll returns a heartbeat");
        var restarted=await feed.Wait(999,50,CancellationToken.None);Check(restarted.ResyncRequired,"Client revision from old backend requests resync");
        using(var cancel=new CancellationTokenSource()){var pending=feed.Wait(feed.Version,1000,cancel.Token);cancel.Cancel();try{await pending;Check(false,"Cancelled event wait releases caller");}catch(OperationCanceledException){Check(true,"Cancelled event wait releases caller");}}
        for(var i=0;i<70;i++)feed.Publish("windows");Check((await feed.Wait(0,50,CancellationToken.None)).ResyncRequired,"Event history overflow requests a full refresh");
        var custom=new PlacementPolicy().Calculate(0,240,160,300,8,1,64,80);Check(custom.Lite&&custom.MusicWidth==64&&custom.WeatherWidth==80,"Frontend minimum DIP widths control Lite layout");
        var bar=new ScreenRect(0,1000,1000,1080);var full=new PlacementPolicy().Calculate(200,900,104,238,8,1);var slots=SlotPlanner.Calculate(bar,900,8,34,full,true);
        Check(slots.MusicSlot?.Rect?.Right+8==slots.WeatherSlot?.Rect?.Left&&slots.WeatherSlot?.Rect?.Right==892,"Backend assigns ordered capsule slots with safe gaps");
        Check(slots.MusicSlot?.Rect?.Top==1023&&slots.MusicSlot.Rect.Value.Bottom==1057,"Slots vertically center within taskbar");
        var blocked=SlotPlanner.Calculate(bar,900,8,34,new PlacementPolicy().Calculate(850,900,104,238,8,1),true);
        Check(blocked.State=="reservation-required"&&blocked.MusicSlot==null&&blocked.WeatherSlot==null,"Unavailable reserved space never creates overlapping slot coordinates");
        var hidden=SlotPlanner.Calculate(bar,900,8,34,full,false);Check(hidden.State=="hidden"&&hidden.MusicSlot?.Mode=="hidden","Hidden taskbar yields hidden slots");
        var reservedSnapshot=new ReservationSnapshot("reserved",0,new(500,1000,900,1080),400,42,Environment.TickCount64);
        Check(reservedSnapshot.Compatible&&reservedSnapshot.Reserved,"A fresh acknowledged native slot grants reservation ownership");
        var layerOnly=reservedSnapshot with{Status="layer-only",Error=unchecked((int)0x8000ffff),TaskbarBand=6};
        Check(!layerOnly.Compatible&&!layerOnly.Reserved,"Working window layering never grants an external renderer a stale or unreserved slot");
        var reservationPolicy=new ReservationLayoutPolicy();var nativeBar=new ScreenRect(0,1000,2000,1080);
        var roomy=reservationPolicy.Calculate(nativeBar,500,1700,null,1,104,238,8,true);
        Check(!roomy.Capsules.Lite&&roomy.ReserveDip==366&&!roomy.Elevated,"Verified blank space keeps full capsules in the taskbar during native acknowledgement");
        var room=new ScreenRect(1334,1000,1700,1080);
        var approaching=reservationPolicy.Calculate(nativeBar,1290,1334,room,1,104,238,8,true);
        Check(approaching.Capsules.Lite&&approaching.Capsules.MusicWidth==48&&approaching.Capsules.WeatherWidth==64&&approaching.ReserveDip==136,"Both capsules enter Lite one icon step before native pressure");
        var packed=reservationPolicy.Calculate(nativeBar,1560,1564,new(1564,1000,1700,1080),1,104,238,8,true);
        Check(packed.Capsules.Lite&&!packed.Elevated&&packed.ReserveDip==136,"System overflow keeps both Lite capsules in acknowledged native space");
        var recoveryEdge=reservationPolicy.Calculate(nativeBar,1290,1564,new(1564,1000,1700,1080),1,104,238,8,true);
        Check(recoveryEdge.Capsules.Lite,"Recovery hysteresis prevents full/Lite oscillation near pressure boundary");
        var recovered=reservationPolicy.Calculate(nativeBar,1000,1564,new(1564,1000,1700,1080),1,104,238,8,true);
        Check(!recovered.Capsules.Lite&&!recovered.Elevated,"Recovered measured blank space requests larger reservation without lifting the capsule windows");
        var offline=reservationPolicy.Calculate(nativeBar,1650,1700,null,1,104,238,8,false);
        Check(offline.Elevated&&offline.Capsules.MusicWidth>0&&offline.Capsules.WeatherWidth>0,"Unavailable bridge retains both capsules without drawing over taskbar apps");
        var startPolicy=new ReservationLayoutPolicy();
        var startBaseline=startPolicy.Calculate(nativeBar,500,1700,null,1,104,238,8,false,explorerPid:42);
        var startOpen=startPolicy.Calculate(nativeBar,1900,1900,null,1,104,238,8,false,geometryVerified:false,explorerPid:42);
        Check(!startOpen.Elevated&&!startOpen.Capsules.Lite&&startOpen.Right==startBaseline.Right,"Start menu UIA loss preserves both edges and full mode while the bridge is unavailable");
        var startRecovered=startPolicy.Calculate(nativeBar,500,1700,null,1,104,238,8,false,explorerPid:42);
        Check(!startRecovered.Elevated&&startRecovered.Right==startOpen.Right,"Start menu closure returns to fresh geometry without moving capsules");
        var trayGrowth=startPolicy.Calculate(nativeBar,650,650,null,1,104,238,8,false,geometryVerified:false,explorerPid:42);
        Check(trayGrowth.Capsules.Lite&&trayGrowth.Right==650,"Real tray growth still reduces capacity during a shell transition");
        var replaced=startPolicy.Calculate(nativeBar,1900,1900,null,1,104,238,8,false,geometryVerified:false,explorerPid:43);
        Check(replaced.Elevated,"Explorer restart never reuses another process's measured blank space");
        var resized=startPolicy.Calculate(nativeBar with{Right=2400},1900,1900,null,1,104,238,8,false,geometryVerified:false,explorerPid:42);
        Check(resized.Elevated,"Taskbar geometry change invalidates retained shell-transition measurements");
        var unknown=new ReservationLayoutPolicy().Calculate(nativeBar,1700,1700,null,1,104,238,8,false,geometryVerified:false,explorerPid:42);
        Check(unknown.Elevated,"A shell overlay without a previous measurement does not invent free space");
        var endGrace=startPolicy.Calculate(nativeBar,1900,1900,null,1,104,238,8,false,geometryVerified:false,explorerPid:42);
        Check(!endGrace.Elevated&&!endGrace.Capsules.Lite&&endGrace.Right==1700,"Context menu and search measurement gaps retain the verified layout without a foreground whitelist");
        var centeredBar=new ScreenRect(0,1000,2560,1048);
        var centeredSpace=TaskbarSpace.Measure(centeredBar,new TaskbarItem[]{
            new(new(900,1000,948,1048),false),
            new(new(952,1000,1200,1048),false),
            new(new(2200,1000,2560,1048),true)},true);
        Check(centeredSpace is {LeftZoneStart:0,LeftZoneEnd:900},"Centered taskbar exposes left blank zone before Start cluster");
        var centeredWithWidgets=TaskbarSpace.Measure(centeredBar,new TaskbarItem[]{
            new(new(8,1000,160,1048),false,LeftEdge:true),
            new(new(900,1000,948,1048),false),
            new(new(2200,1000,2560,1048),true)},true);
        Check(centeredWithWidgets is {LeftZoneStart:160,LeftZoneEnd:900},"Centered taskbar with Widgets reserves space after left-edge button");
        var leftAlignedSpace=TaskbarSpace.Measure(centeredBar,new TaskbarItem[]{
            new(new(0,1000,48,1048),false),
            new(new(52,1000,400,1048),false),
            new(new(2200,1000,2560,1048),true)},true);
        Check(leftAlignedSpace is {LeftZoneStart:0,LeftZoneEnd:0},"Left-aligned taskbar reports zero left blank space");
        var leftFull=new PlacementPolicy().Calculate(0,900,104,238,8,1);
        var leftSlots=SlotPlanner.Calculate(centeredBar,0,8,34,leftFull,true,dockLeft:true);
        Check(leftSlots.WeatherSlot?.Rect?.Left==8&&leftSlots.WeatherSlot?.Rect?.Right+8==leftSlots.MusicSlot?.Rect?.Left&&leftSlots.MusicSlot?.Rect?.Right==358,"Left docking places Weather then Music rightward from left anchor");
        var musicOnlyLeft=SlotPlanner.Calculate(centeredBar,160,8,34,new(0,238,false,254,false),true,dockLeft:true);
        Check(musicOnlyLeft.WeatherSlot?.Mode=="hidden"&&musicOnlyLeft.MusicSlot?.Rect?.Left==168,"Left docking anchors Music alone directly after left zone offset");
        var leftPolicy=new ReservationLayoutPolicy();
        var leftRoomy=leftPolicy.CalculateLeft(centeredBar,0,900,1,104,238,8,explorerPid:42);
        Check(!leftRoomy.Elevated&&!leftRoomy.Capsules.Lite&&leftRoomy.ReserveDip==0&&leftRoomy.Right==0,"Left docking on centered taskbar keeps full capsules without right-side reservation");
        var leftTight=leftPolicy.CalculateLeft(centeredBar,0,300,1,104,238,8,explorerPid:42);
        Check(!leftTight.Elevated&&leftTight.Capsules.Lite&&leftTight.ReserveDip==0,"Moderate left space switches to Lite before hitting centered Start button");
        var leftOverlay=leftPolicy.CalculateLeft(centeredBar,0,0,1,104,238,8,geometryVerified:false,explorerPid:42);
        Check(!leftOverlay.Elevated&&leftOverlay.Capsules.Lite&&leftOverlay.Right==0,"Shell overlay preserves verified left layout on the same Explorer instance");
        var leftCramped=new ReservationLayoutPolicy().CalculateLeft(centeredBar,0,0,1,104,238,8,explorerPid:42);
        Check(leftCramped.Elevated&&leftCramped.Capsules.Lite&&leftCramped.ReserveDip==0&&leftCramped.Right==0,"Left-aligned taskbar with no left room signals out-of-space for clean hiding");
        var leftPidChanged=leftPolicy.CalculateLeft(centeredBar,0,0,1,104,238,8,geometryVerified:false,explorerPid:43);
        Check(leftPidChanged.Elevated,"Explorer restart invalidates retained left taskbar geometry");
        var untaggedWidgets=TaskbarSpace.Measure(centeredBar,new TaskbarItem[]{
            new(new(8,1000,160,1048),false),
            new(new(120,1000,152,1048),false),
            new(new(900,1000,948,1048),false),
            new(new(2200,1000,2560,1048),true)},true);
        Check(untaggedWidgets is {LeftZoneStart:160,LeftZoneEnd:900},"Interval gap scan shifts left zone past untagged left Widgets and nested children");
        var rightWidgets=TaskbarSpace.Measure(centeredBar,new TaskbarItem[]{
            new(new(0,1000,91,1048),false),
            new(new(461,1000,753,1048),false),
            new(new(1750,1000,1920,1048),false),
            new(new(2200,1000,2560,1048),true)},true);
        Check(rightWidgets is {LeftZoneStart:753,LeftZoneEnd:1750},"Left-aligned taskbar with right-side Widgets exposes gap between apps and Widgets");
        var squeezePolicy=new ReservationLayoutPolicy();
        var narrowZone=ReservationLayoutPolicy.BlankZone(false,1550,1700,0,800,1);
        var narrowPlan=new PlacementPolicy().Calculate(narrowZone.Left,narrowZone.Right,104,238,8,1);
        var actualDock=new ReservationLayoutPolicy().CalculateResolved(centeredBar,1550,1700,0,800,null,1,104,238,8,false,false);
        var actualZone=ReservationLayoutPolicy.BlankZone(actualDock.DockLeft,1550,1700,0,800,1);
        Check(narrowPlan.RequiresReservation&&narrowZone==(1598,1700)&&actualDock.DockLeft&&actualZone==(0,752),"Hints and host agree on left fallback when 150px on right cannot fit Lite plus icon headroom");
        Check(ReservationLayoutPolicy.BlankZone(false,1680,1700,0,800,1.5)==(1700,1700)&&ReservationLayoutPolicy.BlankZone(true,1680,1700,160,800,1.5)==(160,728),"DPI-scaled blank zones never invert or cover Widgets");
        var leftAlignedSqueezed=squeezePolicy.CalculateResolved(centeredBar,1560,1564,0,0,new(1564,1000,1700,1048),1,104,238,8,true,preferLeft:false,explorerPid:42);
        Check(!leftAlignedSqueezed.DockLeft&&!leftAlignedSqueezed.Elevated&&leftAlignedSqueezed.Capsules.Lite&&leftAlignedSqueezed.ReserveDip==136,"Left-aligned Start Menu with right anchor preserves native squeezing so Lite capsules stay right");
        var fallbackLeft=new ReservationLayoutPolicy().CalculateResolved(centeredBar,1680,1700,0,800,null,1,104,238,8,false,preferLeft:false,explorerPid:42);
        Check(fallbackLeft.DockLeft&&!fallbackLeft.Elevated&&!fallbackLeft.Capsules.Lite&&fallbackLeft.ReserveDip==0&&fallbackLeft.Right==0,"Right anchor with exhausted right space automatically moves to centered left blank zone");
        var fallbackWidgets=new ReservationLayoutPolicy().CalculateResolved(centeredBar,1680,1700,160,800,null,1,104,238,8,false,preferLeft:false,explorerPid:42);
        Check(fallbackWidgets.DockLeft&&!fallbackWidgets.Elevated&&fallbackWidgets.ReserveDip==0&&fallbackWidgets.Right==160,"Right-to-left overflow shifts anchor right past Windows Widgets");
        var bothExhausted=new ReservationLayoutPolicy().CalculateResolved(centeredBar,1680,1700,0,0,null,1,104,238,8,false,preferLeft:false,explorerPid:42);
        Check(leftAlignedSqueezed.DisplayState(true)==TaskbarState.Squeezed&&fallbackLeft.DisplayState(true)==TaskbarState.Blank,"Only a layout that depends on a native reservation reports squeezing");
        Check(bothExhausted.DisplayState(true)==TaskbarState.NoSpace&&bothExhausted.DisplayState(false)==TaskbarState.Unmeasured,"Missing geometry never reports measured space pressure");
        var nativeFull=new ReservationLayoutPolicy().CalculateResolved(centeredBar,600,1700,0,500,new(1300,1000,1700,1048),1,104,238,8,true,false);
        Check(nativeFull.DisplayState(true)==TaskbarState.Reserved&&!nativeFull.Capsules.Lite,"A native slot with ample space does not report squeezing");
        Check(bothExhausted.Elevated&&!bothExhausted.DockLeft,"Exhausting both sides triggers out-of-space hide without leaving right anchor");
        var leftFallbackRight=new ReservationLayoutPolicy().CalculateResolved(centeredBar,750,1900,0,0,null,1,104,238,8,false,preferLeft:true,explorerPid:42);
        Check(!leftFallbackRight.DockLeft&&!leftFallbackRight.Elevated&&!leftFallbackRight.Capsules.Lite&&leftFallbackRight.ReserveDip==0,"Left anchor without left room falls back to open right space without squeezing");
        var leftBothExhausted=new ReservationLayoutPolicy().CalculateResolved(centeredBar,1680,1700,0,0,null,1,104,238,8,false,preferLeft:true,explorerPid:42);
        Check(leftBothExhausted.Elevated&&leftBothExhausted.ReserveDip==0,"Left anchor exhausting both sides hides cleanly without reserving right space");
        var hysteresisPolicy=new ReservationLayoutPolicy();
        var rightSqueezedLite=hysteresisPolicy.CalculateResolved(centeredBar,1560,1564,0,800,new(1564,1000,1700,1048),1,104,238,8,true,preferLeft:false,explorerPid:42);
        var leftRoomyFull=hysteresisPolicy.CalculateResolved(centeredBar,1680,1700,0,800,null,1,104,238,8,false,preferLeft:false,explorerPid:42);
        Check(rightSqueezedLite.Capsules.Lite&&!leftRoomyFull.Capsules.Lite&&leftRoomyFull.DockLeft,"Independent hysteresis prevents right-side Lite state from shrinking roomy left fallback");
        var leftCachePolicy=new ReservationLayoutPolicy();
        var leftPrimary=leftCachePolicy.CalculateResolved(centeredBar,750,1900,0,170,null,1,104,0,8,false,preferLeft:true,explorerPid:42);
        var leftLostFallbackRight=leftCachePolicy.CalculateResolved(centeredBar,1850,1880,0,0,null,1,104,238,8,false,preferLeft:true,geometryVerified:false,explorerPid:42);
        Check(leftPrimary.DockLeft&&!leftLostFallbackRight.DockLeft&&!leftLostFallbackRight.Elevated,"Left mode keeps right-side blank cache fresh when content grows during UIA loss");
        var normalizedLeft=new Preferences{TaskbarPosition="left"};normalizedLeft.Normalize();
        var normalizedInvalid=new Preferences{TaskbarPosition="Center"};normalizedInvalid.Normalize();
        Check(new Preferences().TaskbarPosition=="Right"&&normalizedLeft.TaskbarPosition=="Left"&&normalizedInvalid.TaskbarPosition=="Right","TaskbarPosition defaults to Right and normalizes Left/Right values");
        var contractValid=true;try{FrontendPortContract.ValidateSettings(JsonDocument.Parse("{\"taskbarPosition\":\"Left\"}").RootElement);}catch{contractValid=false;}
        Check(contractValid,"FrontendPortContract allows patching taskbarPosition");
        return results;
    }
}
