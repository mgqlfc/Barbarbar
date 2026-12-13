using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace LumiBar;

internal sealed class LyricCountdownView : StackPanel
{
    private const double Size=5;
    private readonly RectangleGeometry[] _clips=new RectangleGeometry[3];
    private double _progress=-1;

    internal LyricCountdownView(bool intro,Brush? fill=null,Brush? track=null)
    {
        Orientation=Orientation.Horizontal;Spacing=5;Height=22;Opacity=0;IsHitTestVisible=false;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this,intro?"前奏倒计时":"间奏倒计时");
        var circles=new Ellipse[_clips.Length];
        for(var i=0;i<_clips.Length;i++)
        {
            var dot=new Grid{Width=Size,Height=Size,VerticalAlignment=VerticalAlignment.Center};
            dot.Children.Add(new Ellipse{Fill=track??Ui.Brush(ColorHelper.FromArgb(72,128,128,fill==null?(byte)128:(byte)142))});
            _clips[i]=new RectangleGeometry();
            circles[i]=new Ellipse{Fill=fill??Ui.Brush(ActualTheme==ElementTheme.Dark?Colors.White:Colors.Black),Clip=_clips[i]};
            dot.Children.Add(circles[i]);
            Children.Add(dot);
        }
        if(fill==null)ActualThemeChanged+=(_,_)=>
        {
            var ink=Ui.Brush(ActualTheme==ElementTheme.Dark?Colors.White:Colors.Black);
            foreach(var dot in circles)dot.Fill=ink;
        };
    }

    internal void SetProgress(double progress)
    {
        Opacity=1;
        if(Math.Abs(progress-_progress)<.001)return;
        _progress=progress;
        for(var i=0;i<_clips.Length;i++)_clips[i].Rect=new Rect(0,0,Size*Math.Clamp(progress*3-i,0,1),Size);
    }
}
