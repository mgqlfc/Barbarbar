namespace LumiBar;

internal readonly record struct ScreenRect(int Left,int Top,int Right,int Bottom);
internal readonly record struct TaskbarItem(ScreenRect Bounds,bool Tray,bool LeftEdge=false);
internal readonly record struct TaskbarSpaceResult(int Left,int Right,int LeftZoneStart=0,int LeftZoneEnd=0);
internal static class TaskbarSpace
{
    internal static bool TryRoundBounds(double left,double top,double right,double bottom,out ScreenRect bounds)
    {
        bounds=default;
        if(!double.IsFinite(left)||!double.IsFinite(top)||!double.IsFinite(right)||!double.IsFinite(bottom)||
           left<int.MinValue||top<int.MinValue||right>int.MaxValue||bottom>int.MaxValue||right<=left||bottom<=top)return false;
        bounds=new((int)Math.Floor(left),(int)Math.Floor(top),(int)Math.Ceiling(right),(int)Math.Ceiling(bottom));
        return true;
    }

    internal static TaskbarSpaceResult? Measure(ScreenRect bar,IReadOnlyList<TaskbarItem> items,bool recognizedFrame)
    {
        if(!recognizedFrame||bar.Right<=bar.Left||bar.Bottom<=bar.Top)return null;
        var visible=items.Where(x=>x.Bounds.Right>x.Bounds.Left&&x.Bounds.Bottom>x.Bounds.Top&&x.Bounds.Right>bar.Left&&x.Bounds.Left<bar.Right&&x.Bounds.Top<bar.Bottom&&x.Bounds.Bottom>bar.Top).ToList();
        var tray=visible.Where(x=>x.Tray).ToList();var buttons=visible.Where(x=>!x.Tray).ToList();
        if(tray.Count==0||buttons.Count==0)return null;
        var right=Math.Clamp(tray.Min(x=>x.Bounds.Left),bar.Left,bar.Right);
        var left=Math.Clamp(buttons.Max(x=>x.Bounds.Right),bar.Left,bar.Right);
        var sorted=buttons.OrderBy(x=>x.Bounds.Left).ToList();
        var bestStart=bar.Left;
        var bestEnd=Math.Clamp(sorted[0].Bounds.Left,bar.Left,right);
        var runningRight=Math.Clamp(sorted[0].Bounds.Right,bar.Left,right);
        var sawLeftEdge=sorted[0].LeftEdge;
        for(var i=1;i<sorted.Count;i++)
        {
            var itemLeft=Math.Clamp(sorted[i].Bounds.Left,bar.Left,right);
            var gapWidth=itemLeft-runningRight;
            if(gapWidth>bestEnd-bestStart&&(gapWidth>=64||sawLeftEdge))
            {
                bestStart=runningRight;
                bestEnd=itemLeft;
            }
            var itemRight=Math.Clamp(sorted[i].Bounds.Right,bar.Left,right);
            if(itemRight>runningRight)
            {
                runningRight=itemRight;
                sawLeftEdge=sorted[i].LeftEdge;
            }
            else sawLeftEdge|=sorted[i].LeftEdge;
        }
        return new(Math.Min(left,right),right,bestStart,Math.Max(bestStart,bestEnd));
    }
}
