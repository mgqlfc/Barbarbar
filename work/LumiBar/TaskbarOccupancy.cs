using System.Windows.Automation;
using System.Diagnostics;

namespace LumiBar;

/// <summary>UIA calls stay off the UI and motion threads; stale geometry is never advertised as free.</summary>
internal sealed class TaskbarOccupancy : IDisposable
{
    private sealed record Snapshot(nint Handle,Native.Rect Bar,TaskbarSpaceResult Space,long At,DateTimeOffset MeasuredAt);
    private Snapshot? _snapshot;
    private volatile bool _stop;
    private readonly Thread _thread;
    internal event Action? Changed;
    public TaskbarOccupancy(){_thread=new Thread(Run){IsBackground=true,Name="LumiBar taskbar occupancy"};_thread.SetApartmentState(ApartmentState.MTA);_thread.Start();}
    internal bool TrySpace(nint handle,Native.Rect bar,out TaskbarSpaceResult space,out DateTimeOffset? measuredAt)
    {
        var s=Volatile.Read(ref _snapshot);space=default;measuredAt=null;
        if(s==null||s.Handle!=handle||!s.Bar.Equals(bar)||Stopwatch.GetElapsedTime(s.At).TotalMilliseconds>=ReservationSnapshot.FreshnessMs)return false;
        space=s.Space;measuredAt=s.MeasuredAt;return true;
    }
    internal void Invalidate(){if(Interlocked.Exchange(ref _snapshot,null)!=null)SignalChanged();}
    private void SignalChanged()
    {
        try{Changed?.Invoke();}
        catch(Exception ex){App.Log("taskbar-occupancy-notify",ex);}
    }
    private void Run()
    {
        long logAfter=0;
        while(!_stop)
        {
            try
            {
                var taskbar=Native.FindWindow("Shell_TrayWnd",null);
                if(taskbar!=0&&Native.GetWindowRect(taskbar,out var bounds))
                {
                    // Windows 11 keeps a legacy MSTaskListWClass HWND whose bounds can end
                    // before the real app buttons. Read the actual XAML peers from Shell_TrayWnd.
                    var root=AutomationElement.FromHandle(taskbar);
                    var cache=new CacheRequest();cache.Add(AutomationElement.BoundingRectangleProperty);cache.Add(AutomationElement.IsOffscreenProperty);cache.Add(AutomationElement.ClassNameProperty);cache.Add(AutomationElement.AutomationIdProperty);
                    AutomationElementCollection items;
                    using(cache.Activate())items=root.FindAll(TreeScope.Descendants,new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem),new PropertyCondition(AutomationElement.ClassNameProperty,"Taskbar.TaskbarFrameAutomationPeer")));
                    var frame=false;var visible=new List<TaskbarItem>();
                    foreach(AutomationElement item in items)
                    {
                        var current=item.Cached;var r=current.BoundingRectangle;
                        var className=current.ClassName??"";
                        var automationId=current.AutomationId??"";
                        if(current.IsOffscreen||r.IsEmpty||r.Width<=0||r.Height<=0)continue;
                        if(className=="Taskbar.TaskbarFrameAutomationPeer"){frame=true;continue;}
                        if(!TaskbarSpace.TryRoundBounds(r.Left,r.Top,r.Right,r.Bottom,out var itemBounds))
                        {
                            continue;
                        }
                        if(className.StartsWith("Taskbar.TaskListButton",StringComparison.Ordinal))frame=true;
                        visible.Add(new(itemBounds,className.StartsWith("SystemTray.",StringComparison.Ordinal),automationId.Contains("Widgets",StringComparison.OrdinalIgnoreCase)||className.Contains("Widgets",StringComparison.OrdinalIgnoreCase)));
                    }
                    var measured=TaskbarSpace.Measure(new(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom),visible,frame);
                    if(!_stop&&measured is {} space&&Native.GetWindowRect(taskbar,out var after)&&after.Equals(bounds)){
                        var previous=Volatile.Read(ref _snapshot);Volatile.Write(ref _snapshot,new(taskbar,bounds,space,Stopwatch.GetTimestamp(),DateTimeOffset.UtcNow));
                        if(previous==null||previous.Handle!=taskbar||!previous.Bar.Equals(bounds)||previous.Space!=space)SignalChanged();
                    }
                    // A transient peer disappearing must not erase the last bounded snapshot.
                    // TrySpace expires it, and validates the HWND and the complete rectangle.
                }
                else Invalidate();
            }
            catch(Exception ex)
            {
                var now=Environment.TickCount64;
                if(!_stop&&now>=logAfter)
                {
                    App.Log("taskbar-occupancy",ex);
                    logAfter=now+5000;
                }
            }
            Thread.Sleep(400);
        }
    }
    public void Dispose(){_stop=true;Invalidate();}
}
