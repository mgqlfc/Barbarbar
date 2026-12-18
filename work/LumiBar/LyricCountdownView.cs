using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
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
    private Canvas? _mask;
    private SpriteVisual? _output;
    private LyricHdrLayer? _hdr;
    internal bool HdrVisible=>_hdr?.Visible==true;
    private Grid First=>(Grid)Children[0];

    // Only the three moving fills contribute alpha. The unfilled track and
    // the adjacent lyric preview stay in the normal SDR layer.
    internal Canvas FilledDots()
    {
        if(_mask!=null)return _mask;
        var staging=new Canvas{Opacity=0,IsHitTestVisible=false};
        _mask=new Canvas{Width=3*Size+2*Spacing,Height=Size,IsHitTestVisible=false};
        for(var i=0;i<_clips.Length;i++)
        {
            var circle=new Ellipse{Width=Size,Height=Size,Fill=Ui.Brush(Colors.White),
                Clip=new RectangleGeometry{Rect=_clips[i].Rect}};
            Canvas.SetLeft(circle,i*(Size+Spacing));
            _mask.Children.Add(circle);
        }
        staging.Children.Add(_mask);
        First.Children.Add(staging);
        return _mask;
    }

    internal void UpdateCapsuleHdr(bool active)
    {
        var host=App.Instance.MusicCapsule;
        var white=active&&IsLoaded&&host!=null&&XamlRoot==host.Root.XamlRoot?host.LyricDisplay.White(host):0;
        if(white<=0){ClearHdr();return;}
        var mask=FilledDots();
        if(_output==null)
        {
            _output=ElementCompositionPreview.GetElementVisual(First).Compositor.CreateSpriteVisual();
            ElementCompositionPreview.SetElementChildVisual(First,_output);
        }
        var size=new Vector2((float)mask.Width,(float)mask.Height);
        var tint=(((Ellipse)First.Children[1]).Fill as SolidColorBrush)?.Color??Colors.White;
        _output.Size=size;
        (_hdr??=new()).Show(_output,null,null,mask,size,Vector2.Zero,tint,white,size);
    }

    internal void ClearHdr()
    {
        _hdr?.Dispose();
        if(_output!=null)
        {
            ElementCompositionPreview.SetElementChildVisual(First,null);
            _output.Dispose();_output=null;
        }
        if(_mask?.Parent is Canvas staging)First.Children.Remove(staging);
        _mask=null;
    }

    internal LyricCountdownView(bool intro,Brush? fill=null,Brush? track=null)
    {
        Unloaded+=(_,_)=>ClearHdr();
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
        for(var i=0;i<_clips.Length;i++)
        {
            var fill=new Rect(0,0,Size*Math.Clamp(progress*3-i,0,1),Size);
            _clips[i].Rect=fill;
            if(_mask!=null)((Ellipse)_mask.Children[i]).Clip.Rect=fill;
        }
    }
}
