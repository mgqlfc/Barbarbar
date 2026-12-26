using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace LumiBar;

internal sealed class MarqueeTitle : Grid
{
    private const double Inset=8;
    private const int MaxSweepClips=12;
    private const double MarqueePause=1.8;
    private readonly TextBlock _text;
    private readonly TextBlock? _sweep;
    private TextBlock? _measure;
    private readonly Canvas _source=new();
    private Canvas? _sungGlyphs;
    private LyricHdrLayer? _hdr;
    internal bool HdrVisible=>_hdr?.Visible==true;
    internal float InspectionHdrPeak=>_hdr?.InspectionPeak??0;

    private bool _singing;
    private SurfaceWindow? _hdrWindow;
    internal double NaturalWidth=>_natural;
    internal void UpdateLyricHdr(bool singing,SurfaceWindow? window=null)
    {
        _singing=singing;
        _hdrWindow=singing?window:null;
        var app=App.Instance;
        var host=window??app.MusicCapsule;
        var white=singing&&_active&&_loaded&&app.Prefs.HdrLyricHighlights&&host!=null&&_text.XamlRoot==host.Root.XamlRoot
            ?host.LyricDisplay.White(host):0;
        if(white<=0||_output==null||_layout?.Text!=_text.Text||_sweep?.Foreground is not SolidColorBrush ink)
        {
            _hdr?.Dispose();
            return;
        }
        // Sample the exact clips that already follow the native text layout.
        (_hdr??=new()).Show(_output,_brush!,_mask!,_timing==null?_source:_sungGlyphs!,
            _surface!.SourceSize,Vector2.Zero,ink.Color,white,new((float)_visibleWidth,(float)_source.Height));
    }
    private readonly UISettings _system=new();
    private readonly List<(TextBlock Text,RectangleGeometry Clip)> _overlays=[];
    private readonly List<Interval> _painted=[];
    private readonly Dictionary<int,double> _prefixWidths=[];
    private CompositionPropertySet? _state;
    private CompositionVisualSurface? _surface;
    private CompositionSurfaceBrush? _brush;
    private CompositionLinearGradientBrush? _mask;
    private CompositionMaskBrush? _masked;
    private SpriteVisual? _output;
    private readonly bool _alignToPixels;
    private XamlRoot? _pixelRoot;
    private InsetClip? _viewportClip;
    private bool _enabled=true,_active=true,_queued,_loaded,_running,_scrollPaused;
    private double _reserved,_natural,_visibleWidth,_textHeight;
    private bool _animate;
    private LayoutKey? _layout;
    private SweepFrame? _timing;
    private (int Start,int End)? _geometryKey;
    private GlyphSegment[] _past=[],_word=[];
    private double _offset,_previousEdge;
    internal double LyricSeconds {get;set;}
    private double? _timedTravel;
    private bool _linearTimedTravel;
    private long _lastFollowUpdate,_marqueeStarted;
    private double _marqueeTravel;
    private bool _rightToLeft;

    private readonly record struct SweepFrame(int Start,int End,double Progress,bool Follow);
    private readonly record struct GlyphSegment(double From,double To)
    {
        internal double Width=>Math.Abs(To-From);
    }
    private readonly record struct Interval(double Left,double Right);
    private readonly record struct LayoutKey(string Text,double Width,string? Chinese,string? Western,bool Animate,bool Follow);
    private readonly record struct ScriptRun(Run Run,int Start);

    internal MarqueeTitle(TextBlock text,TextBlock? sweep=null,bool alignToPixels=false)
    {
        _alignToPixels=alignToPixels;
        _text=text;
        _sweep=sweep;
        _text.HorizontalAlignment=HorizontalAlignment.Left;
        _source.Children.Add(text);
        Canvas.SetLeft(text,Inset);
        var staging=new Canvas();
        staging.Children.Add(_source);
        Canvas.SetLeft(_source,-10000);
        Children.Add(staging);
        if(sweep!=null)
        {
            _sungGlyphs=new Canvas{IsHitTestVisible=false};
            _source.Children.Add(_sungGlyphs);
            AddOverlay(sweep);
        }

        SizeChanged+=(_,_)=>Schedule();
        _text.SizeChanged+=(_,_)=>_geometryKey=null;
        _text.RegisterPropertyChangedCallback(TextBlock.TextProperty,(_,_)=>
        {
            if(_layout?.Text==_text.Text)return;
            _geometryKey=null;
            HideOverlays();
            Schedule();
        });
        Loaded+=(_,_)=>
        {
            _loaded=true;
            _system.AnimationsEnabledChanged+=SystemMotionChanged;
            Schedule();
        };
        Unloaded+=(_,_)=>
        {
            _loaded=false;
            StopPixelAlignment();
            _system.AnimationsEnabledChanged-=SystemMotionChanged;
            ResetTravel();
            ReleaseSurface();
        };
    }

    private void SystemMotionChanged(UISettings sender,object args)=>DispatcherQueue.TryEnqueue(Schedule);

    internal void SetEnabled(bool enabled)
    {
        _enabled=enabled;
        Schedule();
    }

    internal static double UnreservedReadableWidth(double available)=>Math.Floor(Math.Max(0,available-2*Inset));

    internal Func<string,double> MeasureLyricPages()
    {
        var measure=PrepareMeasure();
        return value=>
        {
            measure.Text=value;
            measure.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            return measure.DesiredSize.Width;
        };
    }

    private TextBlock PrepareMeasure()
    {
        var measure=_measure??=Ui.Text("",_text.FontSize);
        CopyTypography(measure);
        Typography.Refresh(measure);
        measure.TextTrimming=TextTrimming.None;
        measure.TextWrapping=TextWrapping.NoWrap;
        measure.Width=double.NaN;
        return measure;
    }

    internal void SetActive(bool active)
    {
        if(_active==active)return;
        _active=active;
        if(!active){StopPixelAlignment();_hdr?.Dispose();ResetTravel();}
        else Schedule();
    }

    private void StopPixelAlignment()
    {
        if(_pixelRoot==null)return;
        LayoutUpdated-=OnLayoutUpdated;
        _pixelRoot.Changed-=OnRootChanged;
        _pixelRoot=null;
    }

    private void OnLayoutUpdated(object? sender,object args)=>AlignOutput();
    private void OnRootChanged(XamlRoot sender,XamlRootChangedEventArgs args)=>AlignOutput();

    internal static Vector3 PixelCorrection(Point origin,double scale)
    {
        if(!double.IsFinite(scale)||scale<=0||!double.IsFinite(origin.X)||!double.IsFinite(origin.Y))
            return Vector3.Zero;
        float Snap(double value)=>(float)(Math.Round(value*scale)/scale-value);
        return new(Snap(origin.X),Snap(origin.Y),0);
    }

    private void AlignOutput()
    {
        if(_pixelRoot==null||_output==null||ActualWidth<=0||ActualHeight<=0)return;
        // Snap the viewport and its HDR child together. The brush inside still
        // moves at fractional positions, even when a translation scrolls slowly.
        var origin=TransformToVisual(null).TransformPoint(new(0,0));
        var offset=PixelCorrection(origin,_pixelRoot.RasterizationScale);
        if(_output.Offset!=offset)_output.Offset=offset;
    }

    internal void SetScrollPaused(bool paused)
    {
        if(paused==_scrollPaused)return;
        _scrollPaused=paused;
        if(paused)ResetTravel();
        else _layout=null;
        Schedule();
    }

    internal void SetTimedTravel(double? lineProgress,bool linear=false)
    {
        if(_timedTravel==lineProgress&&_linearTimedTravel==linear)return;
        var modeChanged=_timedTravel.HasValue!=lineProgress.HasValue;
        _timedTravel=lineProgress;
        _linearTimedTravel=linear;
        if(modeChanged){_layout=null;Schedule();}
        else if(_layout?.Text==_text.Text)ApplyTimedTravel();
    }

    internal void SetReserved(double reserved,bool animate)
    {
        if(_reserved==reserved)return;
        _reserved=reserved;
        _visibleWidth=Math.Max(1,ActualWidth-reserved);
        if(_state==null)return;
        if(!animate||!_system.AnimationsEnabled||!_animate)
        {
            _state.StopAnimation("Reserved");
            _state.InsertScalar("Reserved",(float)reserved);
            _layout=null;
            Schedule();
            return;
        }
        var motion=_state.Compositor.CreateScalarKeyFrameAnimation();
        motion.InsertKeyFrame(1,(float)reserved,_state.Compositor.CreateCubicBezierEasingFunction(new(.2f,.8f),new(.2f,1)));
        motion.Duration=TimeSpan.FromMilliseconds(260);
        _state.StartAnimation("Reserved",motion);
        if(_timing is {Follow:true})ApplyKaraoke();
        else if(!_running&&_natural>ActualWidth-reserved+1||_running&&reserved==0&&_natural<=ActualWidth+1)
        {
            _layout=null;
            Schedule();
        }
    }

    internal void SetKaraoke(int startUtf16,int endUtf16,double wordProgress,bool follow=true)
    {
        if(_sweep==null)return;
        var length=_text.Text.Length;
        var start=Math.Clamp(startUtf16,0,length);
        var end=Math.Clamp(endUtf16,start,length);
        var oldFollow=_timing is {Follow:true};
        _timing=new(start,end,double.IsFinite(wordProgress)?Math.Clamp(wordProgress,0,1):0,follow);
        if(oldFollow!=follow)Schedule();
        else if(_layout?.Text==_text.Text)ApplyKaraoke();
    }

    internal void ClearKaraoke()
    {
        if(_timing==null)return;
        var follow=_timing.Value.Follow;
        _timing=null;
        _geometryKey=null;
        HideOverlays();
        if(follow){_layout=null;Schedule();}
    }

    private void Schedule()
    {
        if(_queued)return;
        _queued=DispatcherQueue.TryEnqueue(()=>{_queued=false;Update();});
    }

    private void ResetTravel()
    {
        _running=false;
        _marqueeStarted=0;
        _offset=0;
        _lastFollowUpdate=0;
        if(_state!=null)
        {
            _state.StopAnimation("Progress");
            _state.InsertScalar("Progress",0);
            _state.InsertScalar("Follow",0);
        }
        _geometryKey=null;
        _layout=null;
        _prefixWidths.Clear();
        HideOverlays();
    }

    private void Build()
    {
        if(_output!=null)return;
        var visual=ElementCompositionPreview.GetElementVisual(this);
        var compositor=visual.Compositor;
        _state=compositor.CreatePropertySet();
        _state.InsertScalar("Progress",0);
        _state.InsertScalar("Follow",0);
        _state.InsertScalar("Reserved",(float)_reserved);
        _state.InsertScalar("Width",1);
        _state.InsertScalar("Height",1);
        _state.InsertScalar("Natural",1);

        _surface=compositor.CreateVisualSurface();
        _surface.SourceVisual=ElementCompositionPreview.GetElementVisual(_source);
        _brush=compositor.CreateSurfaceBrush(_surface);
        _brush.Stretch=CompositionStretch.None;
        _brush.HorizontalAlignmentRatio=0;
        _brush.VerticalAlignmentRatio=0;
        var offset=compositor.CreateExpressionAnimation(
            "Vector2(-Min(Max(0,p.Natural-Max(1,p.Width-p.Reserved)),p.Follow+p.Progress*Max(0,p.Natural-Max(1,p.Width-p.Reserved))),0)");
        offset.SetReferenceParameter("p",_state);
        _brush.StartAnimation("Offset",offset);

        _mask=compositor.CreateLinearGradientBrush();
        _mask.StartPoint=new(0,0);
        _mask.EndPoint=new(1,0);
        _mask.ColorStops.Add(compositor.CreateColorGradientStop(0,Colors.Transparent));
        _mask.ColorStops.Add(compositor.CreateColorGradientStop(.05f,Colors.White));
        _mask.ColorStops.Add(compositor.CreateColorGradientStop(.95f,Colors.White));
        _mask.ColorStops.Add(compositor.CreateColorGradientStop(1,Colors.Transparent));
        _masked=compositor.CreateMaskBrush();
        _masked.Source=_brush;
        _masked.Mask=_mask;
        _output=compositor.CreateSpriteVisual();
        _output.Brush=_masked;
        var size=compositor.CreateExpressionAnimation("Vector2(Max(1,p.Width-p.Reserved),p.Height)");
        size.SetReferenceParameter("p",_state);
        _output.StartAnimation("Size",size);
        ElementCompositionPreview.SetElementChildVisual(this,_output);
        visual.Clip=_viewportClip=compositor.CreateInsetClip();
    }

    private void ReleaseSurface()
    {
        if(_output==null)return;
        _hdr?.Dispose();
        ElementCompositionPreview.SetElementChildVisual(this,null);
        ElementCompositionPreview.GetElementVisual(this).Clip=null;
        _output.StopAnimation("Size");
        _brush!.StopAnimation("Offset");
        _output.Brush=null;
        _masked!.Source=null;
        _masked.Mask=null;
        _surface!.SourceVisual=null;
        _output.Dispose();
        _masked.Dispose();
        _mask!.Dispose();
        _brush.Dispose();
        _surface.Dispose();
        _state!.Dispose();
        _viewportClip?.Dispose();
        _output=null;_masked=null;_mask=null;_brush=null;_surface=null;_state=null;_viewportClip=null;
    }

    private void Update()
    {
        if(!_loaded||!_active||ActualWidth<1){ResetTravel();return;}
        Build();
        if(_alignToPixels&&_pixelRoot==null&&XamlRoot is {} root)
        {
            _pixelRoot=root;
            root.Changed+=OnRootChanged;
            LayoutUpdated+=OnLayoutUpdated;
            AlignOutput();
        }
        var prefs=App.Instance.Prefs;
        var animate=_enabled&&prefs.Animations&&_system.AnimationsEnabled;
        var follow=_timing is {Follow:true};
        var key=new LayoutKey(_text.Text,ActualWidth,prefs.ChineseFontFamily,prefs.WesternFontFamily,animate,follow);
        if(key==_layout)return;
        var sameMovingText=_layout is {} previous&&previous.Text==key.Text&&follow&&animate&&_animate;
        var preserveFollow=sameMovingText&&_layout is {Follow:true};
        var takeOverMarquee=sameMovingText&&_running;
        var preservedOffset=takeOverMarquee?CurrentMarqueeOffset():_offset;
        var preservedUpdate=takeOverMarquee?Stopwatch.GetTimestamp():_lastFollowUpdate;
        ResetTravel();
        if(preserveFollow||takeOverMarquee){_offset=preservedOffset;_lastFollowUpdate=preservedUpdate;}
        _layout=key;
        _animate=animate;

        _text.Width=double.NaN;
        _text.TextTrimming=TextTrimming.None;
        _text.InvalidateMeasure();
        _text.Measure(new(double.PositiveInfinity,double.PositiveInfinity));
        _natural=Math.Ceiling(_text.DesiredSize.Width)+2*Inset;
        _textHeight=_text.DesiredSize.Height;
        if(double.IsFinite(_textHeight)&&_textHeight>0)Height=_textHeight;
        _visibleWidth=Math.Max(1,ActualWidth-_reserved);
        _text.Width=animate?_natural-2*Inset:Math.Max(1,_visibleWidth-2*Inset);
        _text.TextTrimming=animate?TextTrimming.None:TextTrimming.CharacterEllipsis;
        _source.Width=animate?_natural:ActualWidth;
        _source.Height=Math.Max(1,_textHeight);
        if(_sungGlyphs!=null){_sungGlyphs.Width=_source.Width;_sungGlyphs.Height=_source.Height;}
        _surface!.SourceSize=new((float)_source.Width,(float)_source.Height);
        _state!.InsertScalar("Width",(float)ActualWidth);
        _state.InsertScalar("Height",(float)_source.Height);
        _state.InsertScalar("Natural",(float)_natural);
        foreach(var (copy,_) in _overlays)SyncOverlay(copy);

        ApplyKaraoke();
        if(_singing)UpdateLyricHdr(true,_hdrWindow);
        var overflow=_natural-_visibleWidth;
        if(!animate||_scrollPaused||follow||overflow<=1)return;
        if(_timedTravel.HasValue){ApplyTimedTravel();return;}
        StartMarquee(overflow);
    }

    private void ApplyTimedTravel()
    {
        if(!_active||!_animate||_scrollPaused||_natural<=Math.Max(1,ActualWidth-_reserved)+1||
            _timedTravel is not {} position)return;
        var overflow=_natural-_visibleWidth;
        var p=LyricViewport.Travel(position,overflow,LyricSeconds,_linearTimedTravel);
        _state?.InsertScalar("Progress",(float)p);
    }

    private void StartMarquee(double overflow)
    {
        const double pause=MarqueePause;
        var travel=Math.Max(1,overflow/22);
        var duration=2*(pause+travel);
        var compositor=_state!.Compositor;
        var motion=compositor.CreateScalarKeyFrameAnimation();
        var ease=compositor.CreateCubicBezierEasingFunction(new(.25f,.12f),new(.75f,.88f));
        motion.InsertKeyFrame(0,0);
        motion.InsertKeyFrame((float)(pause/duration),0);
        motion.InsertKeyFrame((float)((pause+travel)/duration),1,ease);
        motion.InsertKeyFrame((float)((2*pause+travel)/duration),1);
        motion.InsertKeyFrame(1,0,ease);
        motion.Duration=TimeSpan.FromSeconds(duration);
        motion.IterationBehavior=AnimationIterationBehavior.Forever;
        _state.StartAnimation("Progress",motion);
        _marqueeStarted=Stopwatch.GetTimestamp();
        _marqueeTravel=travel;
        _running=true;
    }

    private double CurrentMarqueeOffset()
    {
        // Continue from the old marquee position when a lyric file arrives
        // during the intro. This matches the existing timed ease-out-and-back.
        var span=MarqueePause+_marqueeTravel;
        var phase=Stopwatch.GetElapsedTime(_marqueeStarted).TotalSeconds%(2*span);
        var progress=Math.Clamp(((phase%span)-MarqueePause)/_marqueeTravel,0,1);
        if(progress is >0 and <1)
        {
            static double Bezier(double t,double a,double b)
            {
                var u=1-t;
                return 3*u*u*t*a+3*u*t*t*b+t*t*t;
            }

            double low=0,high=1;
            for(var i=0;i<14;i++)
            {
                var t=(low+high)/2;
                if(Bezier(t,.25,.75)<progress)low=t;else high=t;
            }
            progress=Bezier((low+high)/2,.12,.88);
        }
        if(phase>=span)progress=1-progress;
        return Math.Max(0,_natural-_visibleWidth)*progress;
    }

    private void ApplyKaraoke()
    {
        if(_timing is not {} frame||!_loaded||!_active||_state==null||_text.ActualHeight<1)return;
        if(_geometryKey!=(frame.Start,frame.End))
        {
            if(!ReadNativeGlyphs(frame))ReadMeasuredGlyphs(frame);
            _geometryKey=(frame.Start,frame.End);
        }

        _painted.Clear();
        foreach(var part in _past)Paint(part.From,part.To);
        double wordWidth=0;
        foreach(var part in _word)wordWidth+=part.Width;
        var left=wordWidth*frame.Progress;
        var edge=_word.Length>0?_word[0].From:_past.Length>0?_past[^1].To:_rightToLeft?_natural-2*Inset:0;
        foreach(var part in _word)
        {
            if(left<=0)break;
            var amount=Math.Min(left,part.Width);
            edge=part.From+Math.CopySign(amount,part.To-part.From);
            Paint(part.From,edge);
            left-=amount;
        }

        ShowIntervals();
        if(frame.Follow&&_animate&&!_scrollPaused)Follow(edge+Inset);
    }

    private bool ReadNativeGlyphs(SweepFrame frame)
    {
        var text=_text.Text;
        if(_layout?.Text!=text)return false;
        if(text.Length==0){_past=[];_word=[];return true;}
        var runs=new List<ScriptRun>();
        var index=0;
        foreach(var inline in _text.Inlines)
        {
            if(inline is not Run run)continue;
            runs.Add(new(run,index));
            index+=run.Text.Length;
        }
        var mixedDirection=text.AsSpan().IndexOfAnyInRange('\u0590','\u08FF')>=0;
        if(!TryRect(0,LogicalDirection.Forward,out var first)||!TryRect(text.Length,LogicalDirection.Backward,out var last))return false;
        _rightToLeft=first.Left>last.Left;
        if(!ReadRange(0,frame.Start,out _past)||!ReadRange(frame.Start,frame.End,out _word))return false;
        return true;

        bool ReadRange(int from,int to,out GlyphSegment[] result)
        {
            result=[];
            if(to<=from)return true;
            if(!mixedDirection||to-from>320)
            {
                if(!TrySegment(from,to,out var segment)||segment.Width<.01)return false;
                result=[segment];
                return true;
            }

            // Resolve disjoint visual positions for mixed bidi text. Merge
            // neighboring graphemes before allocating overlays on the UI.
            var parts=new List<GlyphSegment>();
            var boundaries=StringInfo.ParseCombiningCharacters(text[from..to]);
            for(var i=0;i<boundaries.Length;i++)
            {
                if(!TrySegment(from+boundaries[i],i+1<boundaries.Length?from+boundaries[i+1]:to,out var part))continue;
                if(part.Width<.01)continue;
                if(parts.Count>0&&Math.Abs(parts[^1].To-part.From)<1.2&&Math.Sign(parts[^1].To-parts[^1].From)==Math.Sign(part.To-part.From))
                    parts[^1]=parts[^1] with {To=part.To};
                else parts.Add(part);
            }
            result=parts.ToArray();
            return result.Length>0;
        }

        bool TryRect(int offset,LogicalDirection direction,out Rect rect)
        {
            foreach(var run in runs)
            {
                var inner=offset-run.Start;
                if(inner<0||inner>run.Run.Text.Length)continue;
                if(direction==LogicalDirection.Forward&&inner==run.Run.Text.Length&&offset!=text.Length)continue;
                if(direction==LogicalDirection.Backward&&inner==0&&offset>0)continue;
                var pointer=inner==0?run.Run.ContentStart:inner==run.Run.Text.Length?run.Run.ContentEnd:
                    run.Run.ContentStart.GetPositionAtOffset(inner,direction);
                rect=pointer?.GetCharacterRect(direction)??Rect.Empty;
                return LocalRect(rect);
            }
            var fallback=offset==0?_text.ContentStart:offset==text.Length?_text.ContentEnd:
                _text.ContentStart.GetPositionAtOffset(offset,direction);
            rect=fallback?.GetCharacterRect(direction)??Rect.Empty;
            return LocalRect(rect);
        }

        bool LocalRect(Rect rect)=>!rect.IsEmpty&&double.IsFinite(rect.X)&&
            rect.Left>=-2&&rect.Right<=_text.Width+2;

        bool TrySegment(int from,int to,out GlyphSegment segment)
        {
            if(!TryRect(from,LogicalDirection.Forward,out var a)||!TryRect(to,LogicalDirection.Backward,out var b))
            {segment=default;return false;}
            var rtl=a.Left>b.Left||_rightToLeft&&Math.Abs(a.Left-b.Left)<.01;
            segment=rtl?new(a.Right,b.Left):new(a.Left,b.Right);
            return true;
        }
    }

    private void ReadMeasuredGlyphs(SweepFrame frame)
    {
        // A VisualSurface keeps its source far offscreen. WinUI may omit the
        // caret rectangles for that layout. Measure the same native fonts to
        // locate each boundary while the rendered glyphs remain one full line.
        var text=_text.Text;
        var measure=_prefixWidths.Count==0?PrepareMeasure():_measure!;
        var width=Math.Max(0,_natural-2*Inset);
        var firstLetter=text.FirstOrDefault(char.IsLetter);
        _rightToLeft=_text.FlowDirection==FlowDirection.RightToLeft||firstLetter is >= '\u0590' and <= '\u08FF';
        var start=Boundary(frame.Start);
        var end=Boundary(frame.End);
        var origin=_rightToLeft?width:0;
        _past=frame.Start>0?[new(origin,start)]:[];
        _word=frame.End>frame.Start?[new(start,end)]:[];

        double Boundary(int index)
        {
            var prefix=PrefixWidth(index);
            return _rightToLeft?width-prefix:prefix;
        }

        double PrefixWidth(int index)
        {
            if(index==0)return 0;
            if(index==text.Length)return width;
            if(_prefixWidths.TryGetValue(index,out var cached))return cached;
            var prefix=text[..index];
            var result=char.IsWhiteSpace(prefix[^1])?Measure(prefix+"|")-Measure("|"):Measure(prefix);
            return _prefixWidths[index]=Math.Clamp(result,0,width);
        }

        double Measure(string value)
        {
            measure.Text=value;
            measure.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            return measure.DesiredSize.Width;
        }
    }

    private void Paint(double from,double to)
    {
        var left=Math.Max(0,Math.Min(from,to));
        var right=Math.Min(_text.Width,Math.Max(from,to));
        if(right-left>.02)_painted.Add(new(left,right));
    }

    private void ShowIntervals()
    {
        _painted.Sort(static (a,b)=>a.Left.CompareTo(b.Left));
        var shown=0;
        for(var i=0;i<_painted.Count&&shown<MaxSweepClips;i++)
        {
            var interval=_painted[i];
            while(i+1<_painted.Count&&_painted[i+1].Left<=interval.Right+.02)
                interval=interval with {Right=Math.Max(interval.Right,_painted[++i].Right)};
            var (copy,clip)=Overlay(shown++);
            clip.Rect=new Rect(interval.Left,0,interval.Right-interval.Left,Math.Max(1,_textHeight));
            copy.Opacity=1;
        }
        HideOverlays(shown);
    }

    private void Follow(double edge)
    {
        var visible=Math.Max(1,ActualWidth-_reserved);
        var target=Math.Clamp(edge-visible*(_rightToLeft?.35:.65),0,Math.Max(0,_natural-visible));
        var now=Stopwatch.GetTimestamp();
        if(_lastFollowUpdate==0)_offset=target;
        else
        {
            var elapsed=Math.Clamp(Stopwatch.GetElapsedTime(_lastFollowUpdate,now).TotalSeconds,0,.12);
            var delta=(target-_offset)*(1-Math.Exp(-elapsed/.105));
            if(LyricSeconds>0)
            {
                var reverse=_rightToLeft?target-_offset:_offset-target;
                var limit=Math.Max(LyricViewport.SpeedLimit,(_natural-visible)/LyricSeconds)*elapsed;
                var seekPastViewport=Math.Abs(edge-_previousEdge)>visible*.4&&
                    (edge-_offset>visible||edge<_offset);
                delta=seekPastViewport||reverse>3||Math.Abs(target-_offset)>visible*.72?target-_offset:Math.Clamp(delta,-limit,limit);
            }
            _offset+=delta;
            if(Math.Abs(target-_offset)<.025)_offset=target;
        }
        // Soft follow may lag through a fast run of syllables. Keep the sung
        // edge inside the readable area even when the speed limit would hide it.
        if(LyricSeconds>0)
            _offset=LyricViewport.KeepVisible(_offset,edge,_natural,visible,_rightToLeft);
        _previousEdge=edge;
        _lastFollowUpdate=now;
        _state!.InsertScalar("Follow",(float)_offset);
    }

    private (TextBlock Text,RectangleGeometry Clip) Overlay(int index)
    {
        if(index<_overlays.Count)return _overlays[index];
        var copy=Ui.Text("",_text.FontSize);
        AddOverlay(copy);
        SyncOverlay(copy);
        return _overlays[index];
    }

    private void AddOverlay(TextBlock copy)
    {
        var clip=new RectangleGeometry{Rect=new Rect(0,0,0,0)};
        copy.Clip=clip;
        copy.Opacity=0;
        copy.IsHitTestVisible=false;
        copy.HorizontalAlignment=HorizontalAlignment.Left;
        AutomationProperties.SetAccessibilityView(copy,AccessibilityView.Raw);
        _overlays.Add((copy,clip));
        _sungGlyphs!.Children.Add(copy);
        Canvas.SetLeft(copy,Inset);
    }

    private void SyncOverlay(TextBlock copy)
    {
        CopyTypography(copy);
        copy.TextWrapping=_text.TextWrapping;
        copy.TextTrimming=_text.TextTrimming;
        copy.Width=_text.Width;
        if(copy.Text!=_text.Text)copy.Text=_text.Text;
        if(copy!=_sweep)copy.Foreground=_sweep?.Foreground;
        Typography.Refresh(copy);
    }

    private void CopyTypography(TextBlock copy)
    {
        copy.FontSize=_text.FontSize;
        copy.FontWeight=_text.FontWeight;
        copy.FontStyle=_text.FontStyle;
        copy.FontStretch=_text.FontStretch;
        copy.CharacterSpacing=_text.CharacterSpacing;
        copy.FlowDirection=_text.FlowDirection;
        copy.LineHeight=_text.LineHeight;
        copy.LineStackingStrategy=_text.LineStackingStrategy;
    }

    private void HideOverlays(int start=0)
    {
        for(var i=start;i<_overlays.Count;i++)_overlays[i].Text.Opacity=0;
    }
}
