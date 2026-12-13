namespace LumiBar;

internal enum TaskbarState
{
    Blank, Reserved, Squeezed, Retained, Fullscreen, AutoHidden, BarHidden, Waiting, Unavailable, Unmeasured, NoSpace
}
internal readonly record struct ReservationPlan(CapsulePlacement Capsules,double ReserveDip,bool Elevated,int Right,bool DockLeft=false,bool OwnsSpace=false)
{
    internal TaskbarState DisplayState(bool measured)
    {
        if(Elevated)return measured?TaskbarState.NoSpace:TaskbarState.Unmeasured;
        if(OwnsSpace)return Capsules.RequiresReservation?TaskbarState.Squeezed:TaskbarState.Reserved;
        return measured?TaskbarState.Blank:TaskbarState.Retained;
    }
}
internal sealed class ReservationLayoutPolicy
{
    // Keep one app-icon step clear on the edge facing the application buttons.
    internal static int Headroom(double scale)=>(int)Math.Ceiling(48*scale);
    internal static (int Left,int Right) BlankZone(bool dockLeft,int appsRight,int trayLeft,int leftStart,int leftEnd,double scale)
        =>dockLeft?(leftStart,Math.Max(leftStart,leftEnd-Headroom(scale))):(Math.Min(trayLeft,appsRight+Headroom(scale)),trayLeft);
    private readonly PlacementPolicy _placement=new(),_leftPlacement=new();
    private ScreenRect? _measuredBar,_leftMeasuredBar;private double _measuredScale,_leftMeasuredScale;private int _appsRight,_nativeRight,_leftZoneStart,_leftZoneEnd;private uint _explorerPid,_leftExplorerPid;
    internal ReservationPlan CalculateResolved(ScreenRect bar,int appsRight,int nativeRight,int leftZoneStart,int leftZoneEnd,ScreenRect? reserved,double scale,int weatherWidth,int musicWidth,int gap,bool compatible,bool preferLeft,double weatherMinDip=64,double musicMinDip=48,bool geometryVerified=true,uint explorerPid=0)
    {
        if(preferLeft)
        {
            var leftPlan=CalculateLeft(bar,leftZoneStart,leftZoneEnd,scale,weatherWidth,musicWidth,gap,weatherMinDip,musicMinDip,geometryVerified,explorerPid);
            if(!leftPlan.Elevated)
            {
                if(geometryVerified){_measuredBar=bar;_measuredScale=scale;_appsRight=appsRight;_nativeRight=nativeRight;_explorerPid=explorerPid;}
                return leftPlan;
            }
            var rightBlank=Calculate(bar,appsRight,nativeRight,null,scale,weatherWidth,musicWidth,gap,false,weatherMinDip,musicMinDip,geometryVerified,explorerPid);
            return!rightBlank.Elevated?rightBlank with{ReserveDip=0}:leftPlan;
        }
        var rightPlan=Calculate(bar,appsRight,nativeRight,reserved,scale,weatherWidth,musicWidth,gap,compatible,weatherMinDip,musicMinDip,geometryVerified,explorerPid);
        if(!rightPlan.Elevated)
        {
            if(geometryVerified){_leftMeasuredBar=bar;_leftMeasuredScale=scale;_leftZoneStart=leftZoneStart;_leftZoneEnd=leftZoneEnd;_leftExplorerPid=explorerPid;}
            return rightPlan;
        }
        var fallbackLeft=CalculateLeft(bar,leftZoneStart,leftZoneEnd,scale,weatherWidth,musicWidth,gap,weatherMinDip,musicMinDip,geometryVerified,explorerPid);
        return!fallbackLeft.Elevated?fallbackLeft:rightPlan;
    }
    internal ReservationPlan CalculateLeft(ScreenRect bar,int leftZoneStart,int leftZoneEnd,double scale,int weatherWidth,int musicWidth,int gap,double weatherMinDip=64,double musicMinDip=48,bool geometryVerified=true,uint explorerPid=0)
    {
        scale=double.IsFinite(scale)&&scale>0?scale:1;
        var headroom=Headroom(scale);
        var retained=false;
        if(geometryVerified){_leftMeasuredBar=bar;_leftMeasuredScale=scale;_leftZoneStart=leftZoneStart;_leftZoneEnd=leftZoneEnd;_leftExplorerPid=explorerPid;}
        else if(_leftMeasuredBar is {} previous&&TaskbarGeometry.SameHorizontal(previous,bar)&&_leftMeasuredScale==scale&&_leftExplorerPid==explorerPid){
            leftZoneStart=_leftZoneStart;
            leftZoneEnd=_leftZoneEnd;
            retained=true;
        }
        var anchor=geometryVerified||retained?leftZoneStart:bar.Left;
        var rightLimit=geometryVerified||retained?Math.Max(anchor,leftZoneEnd-headroom):anchor;
        var layout=_leftPlacement.Calculate(anchor,rightLimit,weatherWidth,musicWidth,gap,scale,musicMinDip:musicMinDip,weatherMinDip:weatherMinDip);
        var blankFits=(geometryVerified||retained)&&!layout.RequiresReservation;
        return new(layout,0,!blankFits,blankFits?anchor:bar.Left,DockLeft:true);
    }
    internal ReservationPlan Calculate(ScreenRect bar,int appsRight,int nativeRight,ScreenRect? reserved,double scale,int weatherWidth,int musicWidth,int gap,bool compatible,double weatherMinDip=64,double musicMinDip=48,bool geometryVerified=true,uint explorerPid=0)
    {
        scale=double.IsFinite(scale)&&scale>0?scale:1;
        // Keep one app-icon step ahead of pressure so Lite happens before Windows compresses icons.
        var headroom=Headroom(scale);
        var retained=false;
        if(geometryVerified){_measuredBar=bar;_measuredScale=scale;_appsRight=appsRight;_nativeRight=nativeRight;_explorerPid=explorerPid;}
        else if(_measuredBar is {} previous&&TaskbarGeometry.SameHorizontal(previous,bar)&&_measuredScale==scale&&_explorerPid==explorerPid){
            appsRight=_appsRight;
            nativeRight=Math.Min(nativeRight,_nativeRight);retained=true;
        }
        else if(compatible&&reserved is {} owned){
            // The shell still owns this area even when UIA peers disappear.
            // At startup retain only the capacity verified by the native slot.
            appsRight=owned.Left-headroom;
        }
        var right=reserved?.Right??nativeRight;
        var layout=_placement.Calculate(appsRight+headroom,right,weatherWidth,musicWidth,gap,scale,musicMinDip:musicMinDip,weatherMinDip:weatherMinDip);
        // Native layout owns the promised area, even after Windows switches to overflow.
        var required=layout.RequiredWidth;
        var ownsSpace=compatible&&reserved is {} slot&&slot.Right-slot.Left>=required-2;
        // A reconnect is not space pressure. Use the verified blank area while
        // the native reservation is negotiating, provided neither pill overlaps apps.
        // Losing a measurement is not evidence of pressure. Preserve both
        // known edges for the same taskbar, independent of foreground process
        // names: Start, context menus, search and UIA delays share this path.
        // A shrinking native tray still reduces capacity immediately; only a
        // fresh measurement can expand the retained area or replace its edges.
        var blankFits=(geometryVerified||retained)&&!layout.RequiresReservation;
        return new(layout,required/scale,!ownsSpace&&!blankFits,right,OwnsSpace:ownsSpace);
    }
}
