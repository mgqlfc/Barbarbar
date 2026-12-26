using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.Graphics.Display;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.Graphics.DirectX;
using Windows.UI;

namespace LumiBar;

// Each window follows its own monitor. No display queries or GPU allocations
// are needed while the feature is off.
internal sealed class LyricHdrDisplay
{
    private DisplayInformation? _display;
    private long _nextRead;
    private (bool Hdr,double Paper,double Peak) _limits;
    internal (double Paper,double Peak)? InspectionLimits {get;set;}
    internal float White(SurfaceWindow window)
    {
        var prefs=App.Instance.Prefs;
        if(!prefs.KaraokeHighlight||!prefs.HdrLyricHighlights||window.Root.ActualTheme!=ElementTheme.Dark||
            AccessibilityMode.HighContrast)return 0;
        // Cache monitor information only. A level change is visible on the
        // next draw, even when the monitor query is still within its interval.
        var limits=App.FrontendBackend&&InspectionLimits is {} sample
            ?(Hdr:true,sample.Paper,sample.Peak):MonitorLimits(window);
        return LyricHdrPolicy.White(true,true,false,limits.Hdr,limits.Paper,limits.Peak,prefs.HdrLyricBrightness);
    }

    private (bool Hdr,double Paper,double Peak) MonitorLimits(SurfaceWindow window)
    {
        var now=Environment.TickCount64;
        if(now<_nextRead)return _limits;
        _nextRead=now+1500;
        try
        {
            if(_display==null)
            {
                _display=DisplayInformation.CreateForWindowId(window.AppWindow.Id);
                _display.AdvancedColorInfoChanged+=Changed;
            }
            var info=_display.GetAdvancedColorInfo();
            _limits=(info.CurrentAdvancedColorKind==DisplayAdvancedColorKind.HighDynamicRange,
                info.SdrWhiteLevelInNits,info.MaxLuminanceInNits);
        }
        catch(Exception ex)
        {
            Reset();
            _nextRead=now+30000;
            App.Log("HDR display unavailable",ex);
        }
        return _limits;
    }
    private void Changed(DisplayInformation sender,object args)=>_nextRead=0;
    internal void Reset()
    {
        _nextRead=0;_limits=default;
        if(_display is not {} display)return;
        _display=null;
        try{display.AdvancedColorInfoChanged-=Changed;display.Dispose();}
        catch(Exception ex){App.Log("HDR display closed",ex);}
    }
}

// Only the glyph coverage goes through the ordinary visual surfaces. Apply
// linear FP16 ink at the final compositor output, after scrolling and fading.
internal sealed class LyricHdrLayer : IDisposable
{
    private readonly List<IDisposable> _owned=[];
    private T Own<T>(T item) where T:IDisposable {_owned.Add(item);return item;}
    private SpriteVisual? _parent,_overlay,_coverage;
    private CompositionVisualSurface? _glyphs,_viewport;
    private CompositionDrawingSurface? _ink;
    private CompositionSurfaceBrush? _sample;
    private CompositionPropertySet? _shift;
    private Vector4 _color;
    private Vector2 _origin;
    private long _retry;
    internal bool Visible=>_overlay!=null;
    internal float InspectionPeak=>Visible?Math.Max(_color.X,Math.Max(_color.Y,_color.Z)):0;

    internal void Show(SpriteVisual output,CompositionSurfaceBrush? motion,CompositionLinearGradientBrush? fade,
        FrameworkElement source,Vector2 size,Vector2 origin,Color tint,float white,Vector2 view)
    {

        if(white<=0||size.X<=0||size.Y<=0||view.X<=0||view.Y<=0||
            !float.IsFinite(size.X*size.Y)||size.X*size.Y>2_000_000){Dispose();return;}
        if(Environment.TickCount64<_retry)return;
        try
        {
            if(_parent!=output)
            {
                Dispose();
                var c=output.Compositor;
                var device=CanvasDevice.GetSharedDevice();
                var graphics=Own(CanvasComposition.CreateCompositionGraphicsDevice(c,device));
                _ink=Own(graphics.CreateDrawingSurface(new Windows.Foundation.Size(4,4),
                    DirectXPixelFormat.R16G16B16A16Float,DirectXAlphaMode.Premultiplied));
                var light=Own(c.CreateSurfaceBrush(_ink));
                light.Stretch=CompositionStretch.Fill;
                _glyphs=Own(c.CreateVisualSurface());
                _sample=Own(c.CreateSurfaceBrush(_glyphs));
                _sample.Stretch=CompositionStretch.None;
                _sample.HorizontalAlignmentRatio=0;_sample.VerticalAlignmentRatio=0;
                _origin=origin;
                var mask=_sample;
                if(motion!=null&&fade!=null)
                {
                    _shift=Own(c.CreatePropertySet());
                    var tracking=Own(c.CreateExpressionAnimation("scroll.Offset + shift.Origin"));
                    tracking.SetReferenceParameter("shift",_shift);
                    tracking.SetReferenceParameter("scroll",motion);
                    _shift.InsertVector2("Origin",origin);
                    _sample.StartAnimation("Offset",tracking);
                    var faded=Own(c.CreateMaskBrush());faded.Source=_sample;faded.Mask=fade;
                    _coverage=Own(c.CreateSpriteVisual());_coverage.Brush=faded;
                    _viewport=Own(c.CreateVisualSurface());_viewport.SourceVisual=_coverage;
                    mask=Own(c.CreateSurfaceBrush(_viewport));
                }
                var hdr=Own(c.CreateMaskBrush());hdr.Source=light;hdr.Mask=mask;
                _overlay=Own(c.CreateSpriteVisual());_overlay.Brush=hdr;
                _parent=output;
                output.Children.InsertAtTop(_overlay);
            }
            var color=LyricHdrPolicy.Ink(tint.R,tint.G,tint.B,white);
            if(_color!=color)
            {
                using var drawing=CanvasComposition.CreateDrawingSession(_ink!);
                drawing.Clear(color);
                _color=color;
            }
            var visual=ElementCompositionPreview.GetElementVisual(source);
            if(_glyphs!.SourceVisual!=visual)_glyphs.SourceVisual=visual;
            if(_glyphs.SourceSize!=size)_glyphs.SourceSize=size;
            if(_origin!=origin){_shift!.InsertVector2("Origin",origin);_origin=origin;}
            if(_overlay!.Size!=view)
            {
                if(_coverage!=null){_coverage.Size=view;_viewport!.SourceSize=view;}
                _overlay.Size=view;
            }
        }
        catch(Exception ex)
        {
            Dispose();_retry=Environment.TickCount64+15000;
            App.Log("HDR lyric fallback",ex);
        }
    }

    public void Dispose()
    {
        if(_owned.Count==0)return;
        if(_overlay!=null)_parent?.Children.Remove(_overlay);
        if(_glyphs!=null)_glyphs.SourceVisual=null;
        if(_viewport!=null)_viewport.SourceVisual=null;
        _sample?.StopAnimation("Offset");
        for(var i=_owned.Count-1;i>=0;i--)_owned[i].Dispose();
        _owned.Clear();_parent=_overlay=_coverage=null;_glyphs=_viewport=null;
        _shift=null;_sample=null;_ink=null;_color=default;
    }
}
