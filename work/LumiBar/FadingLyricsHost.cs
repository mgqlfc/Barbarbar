using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
namespace LumiBar;

// Sample the lyric content rather than painting an opaque fade over the glass.
// The original ScrollViewer still owns layout, accessibility and wheel/touch input.
internal sealed class FadingLyricsHost:Grid
{
    private const int FadeSamples=6;
    private const double FadeEdgeOpacity=.48;
    private const double EdgeSoftening=.12;
    private const double FadeEdgeWidth=7;
    private readonly ScrollViewer _scroll;
    private LyricHdrLayer? _hdr;
    internal bool HdrVisible=>_hdr?.Visible==true;
    internal float InspectionHdrPeak=>_hdr?.InspectionPeak??0;
    internal void ClearHdr()=>_hdr?.Dispose();
    internal void Highlight(FrameworkElement? glyphs,float white)
    {
        if(glyphs==null||!glyphs.IsLoaded||white<=0||_output==null||_scroll.Content is not UIElement source)
        {ClearHdr();return;}
        var at=glyphs.TransformToVisual(source).TransformPoint(new());
        (_hdr??=new()).Show(_output,_brush!,_mask!,glyphs,new((float)glyphs.ActualWidth,(float)glyphs.ActualHeight),
            new System.Numerics.Vector2((float)at.X,(float)at.Y)-_surface!.SourceOffset,Colors.White,white,_output.Size);
    }
    private CompositionVisualSurface? _surface;
    private SpriteVisual? _output;
    private CompositionSurfaceBrush? _brush;
    private CompositionLinearGradientBrush? _mask;
    private double _focusTop=double.NaN,_focusHeight=double.NaN;
    private double? _followTarget;
    private double _from,_to,_duration;
    private long _started;
    internal FadingLyricsHost(ScrollViewer scroll)
    {
        _scroll=scroll;Children.Add(scroll);VerticalAlignment=VerticalAlignment.Top;Margin=new Thickness(0,12,0,0);
        Loaded+=(_,_)=>Refresh();SizeChanged+=(_,_)=>Refresh();
        Unloaded+=(_,_)=>ClearHdr();
        scroll.ViewChanged+=(_,_)=>Refresh();
    }
    internal void SetFontSize(double size)
    {
        var layout=LyricLayout.ForFont(size);
        Height=layout.ViewportHeight;Margin=new Thickness(0,12-layout.TopExtension,0,0);
    }
    internal void ResetScroll(){_focusTop=_focusHeight=double.NaN;_followTarget=null;_duration=0;_brush?.StopAnimation("Offset");_scroll.ChangeView(null,0,null,true);Refresh();}
    internal void SetFocusSpan(double top,double height){_focusTop=top;_focusHeight=height;UpdateFadeMask();}
    private void UpdateFadeMask()
    {
        if(_mask==null||ActualHeight<=0)return;
        var stops=LyricFade.ForFocus(ActualHeight,_focusTop,_focusHeight);
        var edge=FadeEdgeWidth/ActualHeight;
        var upperEdge=Math.Min(edge,stops.UpperClear/3);
        var lowerEdge=1-Math.Min(edge,(1-stops.LowerClear)/3);
        for(var i=0;i<FadeSamples;i++)
        {
            var t=i/(FadeSamples-1d);
            _mask.ColorStops[1+i].Offset=(float)(upperEdge+(stops.UpperClear-upperEdge)*t);
            _mask.ColorStops[1+FadeSamples+i].Offset=(float)(stops.LowerClear+(lowerEdge-stops.LowerClear)*t);
        }
    }
    private double DisplayOffset(){var t=_duration<=0?1:Math.Clamp((Environment.TickCount64-_started)/_duration,0,1);return _from+(_to-_from)*(t*t*(3-2*t));}
    internal bool ScrollTo(double target,bool animate)
    {
        if(_surface==null||_brush==null)return _scroll.ChangeView(null,target,null,true);
        var current=_followTarget.HasValue?DisplayOffset():_scroll.VerticalOffset;
        animate&=Ui.MotionEnabled&&Math.Abs(target-current)<ActualHeight*2;
        _followTarget=target;_from=current;_to=target;_started=Environment.TickCount64;_duration=animate?680:0;
        var captureStart=animate?Math.Min(current,target):target;
        _surface.SourceOffset=new(0,(float)captureStart);
        _surface.SourceSize=new((float)ActualWidth,(float)(ActualHeight+(animate?Math.Abs(target-current):0)));
        _brush.StopAnimation("Offset");_brush.Offset=new(0,(float)(captureStart-current));
        if(animate)
        {
            var c=_brush.Compositor;var ease=c.CreateCubicBezierEasingFunction(new(1f/3,0),new(2f/3,1));
            var motion=c.CreateVector2KeyFrameAnimation();motion.InsertKeyFrame(1,new(0,(float)(captureStart-target)),ease);
            motion.Duration=TimeSpan.FromMilliseconds(_duration);motion.StopBehavior=AnimationStopBehavior.SetToFinalValue;
            _brush.StartAnimation("Offset",motion);
        }
        else _brush.Offset=new(0,0);
        // Logical scrolling remains native; only the sampled visual glides on
        // the compositor. Wheel/touch changes cancel this follow animation.
        return _scroll.ChangeView(null,target,null,true)||Math.Abs(_scroll.VerticalOffset-target)<1;
    }
    private void Refresh()
    {
        if(ActualWidth<1||ActualHeight<1||_scroll.Content is not UIElement source)return;
        if(_output==null)
        {
            var c=ElementCompositionPreview.GetElementVisual(this).Compositor;
            _surface=c.CreateVisualSurface();_surface.SourceVisual=ElementCompositionPreview.GetElementVisual(source);
            var brush=_brush=c.CreateSurfaceBrush(_surface);brush.Stretch=CompositionStretch.None;
            brush.HorizontalAlignmentRatio=brush.VerticalAlignmentRatio=0;
            var mask=_mask=c.CreateLinearGradientBrush();mask.StartPoint=new(0,0);mask.EndPoint=new(0,1);
            // Reserve full transparency for the last few pixels where glyphs
            // can cross the clipping edge. Keep the rest of the line readable.
            mask.ColorStops.Add(c.CreateColorGradientStop(0,ColorHelper.FromArgb(0,255,255,255)));
            for(var i=0;i<FadeSamples;i++)
                mask.ColorStops.Add(c.CreateColorGradientStop(0,FadeColor(i/(FadeSamples-1d))));
            for(var i=0;i<FadeSamples;i++)
                mask.ColorStops.Add(c.CreateColorGradientStop(1,FadeColor(1-i/(FadeSamples-1d))));
            mask.ColorStops.Add(c.CreateColorGradientStop(1,ColorHelper.FromArgb(0,255,255,255)));
            var masked=c.CreateMaskBrush();masked.Source=brush;masked.Mask=mask;
            _output=c.CreateSpriteVisual();_output.Brush=masked;
            ElementCompositionPreview.SetElementChildVisual(this,_output);
            // The sampled source excludes the ScrollViewer ancestor's opacity.
            ElementCompositionPreview.GetElementVisual(_scroll).Opacity=0;
        }
        var size=new System.Numerics.Vector2((float)ActualWidth,(float)ActualHeight);
        if(!_followTarget.HasValue||Math.Abs(_scroll.VerticalOffset-_followTarget.Value)>1||_output.Size!=size)
        {
            _followTarget=null;_duration=0;_brush!.StopAnimation("Offset");_brush.Offset=new(0,0);
            _surface!.SourceOffset=new(0,(float)_scroll.VerticalOffset);_surface.SourceSize=size;
        }
        _output.Size=size;
        UpdateFadeMask();
    }

    private static Windows.UI.Color FadeColor(double t)
    {
        // Reduce contrast most at the edge without dimming the clear center.
        var edgeDistance=Math.Max(0,1-2*t);
        var opacity=FadeEdgeOpacity+(1-FadeEdgeOpacity)*t*t*(3-2*t)-EdgeSoftening*edgeDistance*edgeDistance;
        return ColorHelper.FromArgb((byte)Math.Round(255*opacity),255,255,255);
    }
}


