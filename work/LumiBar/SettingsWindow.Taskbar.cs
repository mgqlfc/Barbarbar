using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;

namespace LumiBar;

internal sealed partial class SettingsWindow
{
    private sealed record TaskbarReadout(TextBlock Status,TextBlock Details,TextBlock History);
    private TaskbarReadout? _taskbarReadout;
    private string _iconAlignment="";
    private long _nextAlignmentRead;

    private void AddTaskbarReadout()
    {
        static Grid Line(string title,FrameworkElement value)
        {
            var row=new Grid{ColumnSpacing=14};
            row.ColumnDefinitions.Add(new(){Width=new GridLength(60)});
            row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            var label=Ui.Text(title,13);
            label.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            label.VerticalAlignment=VerticalAlignment.Top;
            row.Children.Add(label);
            Grid.SetColumn(value,1);
            row.Children.Add(value);
            return row;
        }

        var live=Ui.Stack(4);
        var status=Ui.Text("",13);
        var details=Ui.Text("",12,.8);
        var history=Ui.Text("",12,.75);
        live.Children.Add(status);
        live.Children.Add(details);
        live.Children.Add(history);
        _page.Children.Add(Line("当前状态",live));
        _taskbarReadout=new(status,details,history);
        _nextAlignmentRead=0;
        UpdateTaskbarLayoutStatus();

        var guide=Ui.Stack(9);
        guide.Children.Add(Line("图标居中",Ui.Text("选左侧，胶囊靠左并避开小组件。选右侧，胶囊靠近系统托盘。",12,.8)));
        guide.Children.Add(Line("图标靠左",Ui.Text("选左侧，优先用应用图标和小组件之间的空位，放不下就靠右。选右侧，受挤压时尽量保留托盘旁的位置。",12,.8)));
        guide.Children.Add(Line("空间不足",Ui.Text("先缩成 Lite，再尝试换边。两侧都放不下时暂时隐藏。",12,.8)));
        _page.Children.Add(guide);
    }

    private static string ReadIconAlignment()
    {
        try
        {
            using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            return key?.GetValue("TaskbarAl") switch
            {
                0=>"图标靠左",1=>"图标居中",
                null when key!=null=>OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)?"图标居中":"图标靠左",
                _=>"图标对齐未知"
            };
        }
        catch(UnauthorizedAccessException){return "图标对齐未知";}
        catch(System.Security.SecurityException){return "图标对齐未知";}
        catch(IOException){return "图标对齐未知";}
    }

    private static string HideReason(TaskbarState state)=>state switch
    {
        TaskbarState.Fullscreen=>"全屏应用覆盖任务栏",
        TaskbarState.AutoHidden=>"任务栏已自动收起",
        TaskbarState.BarHidden=>"系统任务栏不可见",
        TaskbarState.Waiting=>"等待系统预留位置",
        TaskbarState.Unmeasured=>"暂时无法测量空位",
        TaskbarState.NoSpace=>"两侧都放不下 Lite",
        _=>"暂时无法获取任务栏位置"
    };

    internal void UpdateTaskbarLayoutStatus()
    {
        if(_taskbarReadout is not {} view||_selected!="任务栏")return;
        var now=Environment.TickCount64;
        if(now>=_nextAlignmentRead)
        {
            _iconAlignment=ReadIconAlignment();
            _nextAlignmentRead=now+1500;
        }
        var a=App.Instance;
        var p=a.Prefs;
        var slots=a.ActiveSlots;
        var state=a.DisplayState;
        var weather=slots?.WeatherSlot?.Rect;
        var music=slots?.MusicSlot?.Rect;
        var hidden=slots?.State=="hidden";
        var mode=slots?.State=="lite"?"Lite":"完整模式";
        var side=a.ActiveDockLeft?"左侧":"右侧";
        var moved=a.ActiveDockLeft!=(p.TaskbarPosition=="Left");
        // A native reservation is only required for squeezing, not for ordinary placement.
        var placement=state switch
        {
            TaskbarState.Squeezed=>"挤压中，使用系统预留位",
            TaskbarState.Reserved=>"使用系统预留位",
            TaskbarState.Retained=>"沿用上次测量的位置",
            _=>"使用空白区"
        };
        var summary=slots?.State switch
        {
            _ when !p.ShowWeather&&!p.ShowMusic=>"两个胶囊均已关闭",
            "unavailable"=>HideReason(state),
            "hidden"=>"已隐藏 · "+HideReason(state),
            "full" or "lite" when weather==null&&music==null=>!p.ShowWeather?"等待播放音乐":"暂无可显示的胶囊",
            "full" or "lite" when moved=>$"{(a.ActiveDockLeft?"右侧":"左侧")}空间不足，已移至{side} · {mode}",
            "full" or "lite"=>$"胶囊在{side} · {mode}",
            _=>"正在读取任务栏位置"
        };
        var absent=hidden?"已隐藏":slots?.State=="unavailable"?"位置未知":"等待显示";
        var w=!p.ShowWeather?"已关闭":weather is {} wr?$"{wr.Right-wr.Left} px":absent;
        var m=!p.ShowMusic?"已关闭":a.MusicCapsule.Fading?"淡出中":music is {} mr?$"{mr.Right-mr.Left} px":
            a.Track==null?"未检测到播放会话":absent;
        var details=$"天气 {w}  ·  音乐 {m}";
        if(weather!=null||music!=null)details+="  ·  "+placement;
        if(a.ExternalRendererActive)details+="  ·  外置前端";
        var history=!hidden&&a.LastTaskbarHide is {} last?$"上次隐藏  {last.Time:HH:mm:ss}  ·  {HideReason(last.Reason)}":"";
        var status=$"{_iconAlignment}  ·  {summary}";
        if(view.Status.Text!=status)view.Status.Text=status;
        if(view.Details.Text!=details)view.Details.Text=details;
        if(view.History.Text!=history)view.History.Text=history;
        view.History.Visibility=history.Length==0?Visibility.Collapsed:Visibility.Visible;
    }
}
