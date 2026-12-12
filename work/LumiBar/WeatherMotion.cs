using System.Diagnostics;
using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path=Microsoft.UI.Xaml.Shapes.Path;

namespace LumiBar;

/// <summary>
/// Frame-driven tabular numeric roll and gentle directional transition helper for WeatherCenterView.
/// Automatically detaches from CompositionTarget.Rendering when idle or cancelled.
/// </summary>
internal sealed class NumericTextAnimator
{
    private sealed class Entry
    {
        public required TextBlock Target;
        public required NumericToken Token;
        public double From;
        public double To;
        public string FinalText="";
        public long Started;
        public double DurationMs;
        public bool SeenLoaded;
    }

    private readonly Dictionary<TextBlock,Entry> _active=[];
    private bool _subscribed;

    internal void Set(TextBlock target,string nextText,bool animate,bool emphasizeSwitch=false,string? previousTextOverride=null,bool allowNudge=true)
    {
        var previousText=previousTextOverride??target.Text;
        if(!animate||string.Equals(previousText,nextText,StringComparison.Ordinal))
        {
            Cancel(target);
            target.Text=nextText;
            if(allowNudge)ResetVisual(target);
            return;
        }

        var nextToken=WeatherCenterModel.TryParseNumeric(nextText);
        if(nextToken is {} targetToken)
        {
            var prevToken=WeatherCenterModel.TryParseNumeric(previousText);
            double from;
            if(prevToken is {} prior&&string.Equals(prior.Suffix,targetToken.Suffix,StringComparison.Ordinal))
            {
                from=prior.Value;
            }
            else if(emphasizeSwitch)
            {
                // Subtle bounded count-in so high-baseline readings (like 1013 hPa) settle gently instead of rolling 240+ units.
                var delta=Math.Min(Math.Abs(targetToken.Value)*0.18,12);
                if(targetToken.Value>=0)from=Math.Max(0,targetToken.Value-delta);
                else from=targetToken.Value+delta;
            }
            else
            {
                Cancel(target);
                target.Text=nextText;
                if(allowNudge&&previousText!=nextText)Nudge(target,verticalOffset:4,durationMs:150);
                return;
            }

            if(Math.Abs(from-targetToken.Value)<1e-6||string.Equals(targetToken.Format(from),nextText,StringComparison.Ordinal))
            {
                Cancel(target);
                target.Text=nextText;
                if(allowNudge&&emphasizeSwitch)Nudge(target,verticalOffset:6,durationMs:200);
                return;
            }

            _active[target]=new Entry
            {
                Target=target,
                Token=targetToken,
                From=from,
                To=targetToken.Value,
                FinalText=nextText,
                Started=Stopwatch.GetTimestamp(),
                DurationMs=emphasizeSwitch?250:115
            };
            target.Text=targetToken.Format(from);
            if(allowNudge&&emphasizeSwitch)Nudge(target,verticalOffset:6,durationMs:210);
            EnsureSubscribed();
            return;
        }

        Cancel(target);
        target.Text=nextText;
        if(allowNudge)Nudge(target,verticalOffset:emphasizeSwitch?6:4,durationMs:emphasizeSwitch?200:140);
    }

    internal void Cancel(TextBlock target)
    {
        _active.Remove(target);
        if(_active.Count==0)Detach();
    }

    internal void CancelMany(IEnumerable<TextBlock> targets)
    {
        foreach(var target in targets)_active.Remove(target);
        if(_active.Count==0)Detach();
    }

    internal void CancelAll()
    {
        foreach(var entry in _active.Values)
            entry.Target.Text=entry.FinalText;
        _active.Clear();
        Detach();
    }

    internal static void Nudge(UIElement element,float verticalOffset=6,float horizontalOffset=0,double durationMs=200)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element,true);
        var visual=ElementCompositionPreview.GetElementVisual(element);
        var compositor=visual.Compositor;
        var ease=compositor.CreateCubicBezierEasingFunction(new Vector2(.22f,1f),new Vector2(.36f,1f));
        var duration=TimeSpan.FromMilliseconds(durationMs);

        var fade=compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0,.42f);
        fade.InsertKeyFrame(1,1f,ease);
        fade.Duration=duration;
        visual.StartAnimation("Opacity",fade);

        var shift=compositor.CreateVector3KeyFrameAnimation();
        shift.InsertKeyFrame(0,new Vector3(horizontalOffset,verticalOffset,0));
        shift.InsertKeyFrame(1,Vector3.Zero,ease);
        shift.Duration=duration;
        visual.StartAnimation("Translation",shift);
    }

    private static void ResetVisual(UIElement element)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element,true);
        var visual=ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Translation");
        visual.Opacity=1;
        visual.Properties.InsertVector3("Translation",Vector3.Zero);
    }

    private void EnsureSubscribed()
    {
        if(_subscribed)return;
        _subscribed=true;
        CompositionTarget.Rendering+=OnFrame;
    }

    private void Detach()
    {
        if(!_subscribed)return;
        _subscribed=false;
        CompositionTarget.Rendering-=OnFrame;
    }

    private void OnFrame(object? sender,object e)
    {
        if(_active.Count==0){Detach();return;}
        List<TextBlock>? finished=null;
        foreach(var (target,entry) in _active)
        {
            if(target.IsLoaded)entry.SeenLoaded=true;
            else if(entry.SeenLoaded)
            {
                target.Text=entry.FinalText;
                (finished??=[]).Add(target);
                continue;
            }
            var t=Math.Clamp(Stopwatch.GetElapsedTime(entry.Started).TotalMilliseconds/entry.DurationMs,0,1);
            var ease=1-Math.Pow(1-t,3);
            if(t>=1)
            {
                target.Text=entry.FinalText;
                (finished??=[]).Add(target);
            }
            else
            {
                var current=entry.From+(entry.To-entry.From)*ease;
                target.Text=entry.Token.Format(current);
            }
        }
        if(finished!=null)
        {
            foreach(var item in finished)_active.Remove(item);
            if(_active.Count==0)Detach();
        }
    }
}

/// <summary>
/// Uniform 24x24 vector icons for life index cards and 10-day astronomy cards (solar arc, moon phase, micro-icons).
/// </summary>
internal static class WeatherAstronomyVisuals
{
    internal static UIElement MiniIcon(string pathData,Color color,double size=12,double strokeThickness=1.7)
    {
        var path=Ui.SymbolPath(pathData);
        path.StrokeThickness=strokeThickness;
        path.StrokeStartLineCap=path.StrokeEndLineCap=PenLineCap.Round;
        path.StrokeLineJoin=PenLineJoin.Round;
        path.Stroke=Ui.Brush(color);
        var canvas=new Canvas{Width=24,Height=24,IsHitTestVisible=false};
        canvas.Children.Add(path);
        return new Viewbox{Child=canvas,Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
    }

    internal static UIElement SunriseIcon(bool dark)=>MiniIcon(
        "M3,18 L21,18 M6,18 A6,6 0 0 1 18,18 M12,4 L12,10 M9,7 L12,4 L15,7",
        dark?ColorHelper.FromArgb(255,251,191,36):ColorHelper.FromArgb(255,217,119,6));

    internal static UIElement SunsetIcon(bool dark)=>MiniIcon(
        "M3,18 L21,18 M6,18 A6,6 0 0 1 18,18 M12,4 L12,10 M9,7 L12,10 L15,7",
        dark?ColorHelper.FromArgb(255,251,146,60):ColorHelper.FromArgb(255,234,88,12));

    internal static UIElement DaylightIcon(bool dark)=>MiniIcon(
        "M12,7 A5,5 0 1 1 11.99,7 M12,2 L12,4 M12,20 L12,22 M2,12 L4,12 M20,12 L22,12 M5,5 L6.5,6.5 M17.5,17.5 L19,19 M19,5 L17.5,6.5 M6.5,17.5 L5,19",
        dark?ColorHelper.FromArgb(255,253,224,71):ColorHelper.FromArgb(255,202,138,4));

    internal static UIElement MoonriseIcon(bool dark)=>MiniIcon(
        "M3,18 L21,18 M14.5,11 A4.5,4.5 0 1 1 10,6.5 A3.8,3.8 0 0 0 14.5,11 M18.5,5 L18.5,11 M16,7.5 L18.5,5 L21,7.5",
        dark?ColorHelper.FromArgb(255,165,180,252):ColorHelper.FromArgb(255,99,102,241));

    internal static UIElement MoonsetIcon(bool dark)=>MiniIcon(
        "M3,18 L21,18 M14.5,11 A4.5,4.5 0 1 1 10,6.5 A3.8,3.8 0 0 0 14.5,11 M18.5,5 L18.5,11 M16,8.5 L18.5,11 L21,8.5",
        dark?ColorHelper.FromArgb(255,148,163,184):ColorHelper.FromArgb(255,100,116,139));

    internal static UIElement DaytimeIcon(bool dark)=>DaylightIcon(dark);

    internal static UIElement NighttimeIcon(bool dark)=>MiniIcon(
        "M19,12 A7,7 0 1 1 12,5 A5.5,5.5 0 0 0 19,12",
        dark?ColorHelper.FromArgb(255,165,180,252):ColorHelper.FromArgb(255,99,102,241));

    /// <summary>
    /// Crisp 24x24 vector icon for each QWeather life index type (1..16) with Chinese name keyword fallback.
    /// </summary>
    internal static UIElement LifeIndexIcon(string? type,string? name,Color color,double size=13)
    {
        var key=(type??"").Trim();
        var title=name??"";
        var data=key switch
        {
            "1" => "M3,13 L7,13 L9.5,7 L13.5,17 L16,11 L18,13 L21,13", // 运动：心率/活力脉冲
            "2" => "M4,15 L5.5,10 L18.5,10 L20,15 L20,18 L4,18 Z M7,18 L7,20 M17,18 L17,20 M12,3 C10.5,5 10.5,6.8 12,7 C13.5,6.8 13.5,5 12,3", // 洗车：车+水滴
            "3" => "M8,4 L4,7 L6,10 L8,9 L8,20 L16,20 L16,9 L18,10 L20,7 L16,4 L14,6 L10,6 Z", // 穿衣：上衣
            "4" => "M3,12 C6,7.5 12.5,7.5 16.5,12 C12.5,16.5 6,16.5 3,12 Z M16.5,12 L21,8.5 L21,15.5 Z M7.5,11.5 L7.6,11.5", // 钓鱼：鱼
            "5" => "M12,7.5 A4.5,4.5 0 1 1 11.99,7.5 M12,2.5 L12,4.5 M12,19.5 L12,21.5 M2.5,12 L4.5,12 M19.5,12 L21.5,12 M5.3,5.3 L6.8,6.8 M17.2,17.2 L18.7,18.7 M18.7,5.3 L17.2,6.8 M6.8,17.2 L5.3,18.7", // 紫外线：太阳
            "6" => "M12,3 A7,7 0 0 0 5,10 C5,15.2 12,21 12,21 C12,21 19,15.2 19,10 A7,7 0 0 0 12,3 Z M12,7.5 A2.5,2.5 0 1 1 11.99,7.5", // 旅游：地标
            "7" => "M12,12 M12,4 C13.8,4 15,5.5 15,7.2 C15,9 12,11 12,11 C12,11 9,9 9,7.2 C9,5.5 10.2,4 12,4 M12,20 C13.8,20 15,18.5 15,16.8 C15,15 12,13 12,13 C12,13 9,15 9,16.8 C9,18.5 10.2,20 12,20 M4,12 C4,10.2 5.5,9 7.2,9 C9,9 11,12 11,12 C11,12 9,15 7.2,15 C5.5,15 4,13.8 4,12 M20,12 C20,10.2 18.5,9 16.8,9 C15,9 13,12 13,12 C13,12 15,15 16.8,15 C18.5,15 20,13.8 20,12", // 过敏：花瓣/花粉
            "8" => "M12,3.5 A8.5,8.5 0 1 1 11.99,3.5 M9,10 L9,10.5 M15,10 L15,10.5 M8.5,14.5 C9.5,16.2 14.5,16.2 15.5,14.5", // 舒适度：笑脸
            "9" => "M12,3 L19,6 L19,12 C19,16.5 15.8,19.8 12,21 C8.2,19.8 5,16.5 5,12 L5,6 Z M12,8.5 L12,15.5 M8.5,12 L15.5,12", // 感冒：防护盾+十字
            "10" => "M3,8 L14,8 C17,8 17,4.5 14.5,4.5 M3,12.5 L18,12.5 C21,12.5 21,16 18.5,16 M3,17 L12,17", // 空气污染扩散：气流风
            "11" => "M12,3 L12,21 M3,12 L21,12 M5.6,5.6 L18.4,18.4 M18.4,5.6 L5.6,18.4 M9.5,5 L12,7.5 L14.5,5 M9.5,19 L12,16.5 L14.5,19", // 空调：雪花温控
            "12" => "M2.5,11 L21.5,11 M3.5,11 C3.5,15.2 5.5,16.5 7.5,16.5 C9.5,16.5 11,14.8 11,11 M13,11 C13,14.8 14.5,16.5 16.5,16.5 C18.5,16.5 20.5,15.2 20.5,11", // 太阳镜
            "13" => "M12,3 L14.2,9.8 L21,12 L14.2,14.2 L12,21 L9.8,14.2 L3,12 L9.8,9.8 Z", // 化妆：星芒美妆
            "14" => "M12,6 A2,2 0 1 1 13.8,8 L12,9.5 L4,15.5 L20,15.5 L12,9.5 M6,15.5 L6,19.5 L18,19.5 L18,15.5", // 晾晒：衣架
            "15" => "M7,4 L4,20 M17,4 L20,20 M12,5 L12,8 M12,11 L12,14 M12,17 L12,20", // 交通：道路
            "16" => "M4,13 A8,8 0 0 1 20,13 Z M12,5 L12,3 M12,13 L12,19 C12,20.5 10.5,21 9.5,20", // 防晒：遮阳伞
            _ => title.Contains("运动")?"M3,13 L7,13 L9.5,7 L13.5,17 L16,11 L18,13 L21,13"
               : title.Contains("洗车")?"M4,15 L5.5,10 L18.5,10 L20,15 L20,18 L4,18 Z M7,18 L7,20 M17,18 L17,20"
               : title.Contains("穿衣")?"M8,4 L4,7 L6,10 L8,9 L8,20 L16,20 L16,9 L18,10 L20,7 L16,4 L14,6 L10,6 Z"
               : title.Contains("紫外")?"M12,7.5 A4.5,4.5 0 1 1 11.99,7.5 M12,2.5 L12,4.5 M12,19.5 L12,21.5 M2.5,12 L4.5,12 M19.5,12 L21.5,12"
               : title.Contains("感冒")?"M12,3 L19,6 L19,12 C19,16.5 15.8,19.8 12,21 C8.2,19.8 5,16.5 5,12 L5,6 Z M12,8.5 L12,15.5 M8.5,12 L15.5,12"
               : title.Contains("空气")?"M3,8 L14,8 C17,8 17,4.5 14.5,4.5 M3,12.5 L18,12.5 C21,12.5 21,16 18.5,16 M3,17 L12,17"
               : title.Contains("空调")?"M12,3 L12,21 M3,12 L21,12 M5.6,5.6 L18.4,18.4 M18.4,5.6 L5.6,18.4"
               : title.Contains("太阳镜")?"M2.5,11 L21.5,11 M3.5,11 C3.5,15.2 5.5,16.5 7.5,16.5 C9.5,16.5 11,14.8 11,11 M13,11 C13,14.8 14.5,16.5 16.5,16.5 C18.5,16.5 20.5,15.2 20.5,11"
               : title.Contains("防晒")?"M4,13 A8,8 0 0 1 20,13 Z M12,5 L12,3 M12,13 L12,19 C12,20.5 10.5,21 9.5,20"
               : "M12,3.5 A8.5,8.5 0 1 1 11.99,3.5 M12,8 L12,12.5 M12,16 L12,16.2"
        };
        return MiniIcon(data,color,size,strokeThickness:1.75);
    }

    internal static FrameworkElement SolarArc(DateTimeOffset? sunrise,DateTimeOffset? sunset,DateTimeOffset? currentIfToday,bool dark)
    {
        var canvas=new Canvas{Height=50,HorizontalAlignment=HorizontalAlignment.Stretch,IsHitTestVisible=false};
        void Render()
        {
            canvas.Children.Clear();
            var width=canvas.ActualWidth;
            if(width<40)return;
            const double padX=8,horizonY=43,arcTop=11;
            var left=padX;
            var right=width-padX;
            var span=right-left;

            var horizonColor=dark?ColorHelper.FromArgb(46,255,255,255):ColorHelper.FromArgb(36,0,0,0);
            canvas.Children.Add(new Line
            {
                X1=0,X2=width,Y1=horizonY,Y2=horizonY,
                Stroke=Ui.Brush(horizonColor),StrokeThickness=1,StrokeDashArray=[2.5,2.5]
            });

            var position=currentIfToday is {} at&&sunrise is {} start&&sunset is {} finish&&finish>start
                ?Math.Clamp((at-start).TotalSeconds/(finish-start).TotalSeconds,0,1):0;
            PathGeometry Arc()
            {
                var curve=new PathFigure{StartPoint=new(left,horizonY),IsFilled=true};
                curve.Segments.Add(new QuadraticBezierSegment{Point1=new(width/2,2*arcTop-horizonY),Point2=new(right,horizonY)});
                return new PathGeometry{Figures={curve}};
            }
            var fillBrush=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(0,1)};
            fillBrush.GradientStops.Add(new GradientStop{Color=ColorHelper.FromArgb(dark?(byte)55:(byte)47,255,187,51),Offset=0});
            fillBrush.GradientStops.Add(new GradientStop{Color=ColorHelper.FromArgb(0,255,187,51),Offset=1});
            var riseColor=ColorHelper.FromArgb(255,255,174,39);
            var setColor=ColorHelper.FromArgb(255,255,126,62);
            var arcGradient=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,0)};
            arcGradient.GradientStops.Add(new GradientStop{Color=riseColor,Offset=0});
            arcGradient.GradientStops.Add(new GradientStop{Color=ColorHelper.FromArgb(255,255,213,108),Offset=.5});
            arcGradient.GradientStops.Add(new GradientStop{Color=setColor,Offset=1});
            canvas.Children.Add(new Path{Data=Arc(),Fill=fillBrush});
            canvas.Children.Add(new Path{Data=Arc(),Stroke=arcGradient,StrokeThickness=1.4,Opacity=.68});
            if(position>0)
                canvas.Children.Add(new Path{Data=Arc(),Stroke=arcGradient,StrokeThickness=2,
                    Clip=new RectangleGeometry{Rect=new Rect(0,0,left+span*position,canvas.Height)}});

            void Dot(double x,double y,double d,Color color)
            {
                var dot=new Ellipse{Width=d,Height=d,Fill=Ui.Brush(color)};
                Canvas.SetLeft(dot,x-d/2);Canvas.SetTop(dot,y-d/2);canvas.Children.Add(dot);
            }
            Dot(left,horizonY,5,riseColor);
            Dot(right,horizonY,5,setColor);

            if(currentIfToday is {} now&&sunrise is {} rise&&sunset is {} set&&set>rise&&now>=rise&&now<=set)
            {
                var p=position;
                var sx=left+span*p;
                var sy=horizonY-4*(horizonY-arcTop)*p*(1-p);
                var corona=new RadialGradientBrush{GradientStops=
                {
                    new GradientStop{Color=ColorHelper.FromArgb(dark?(byte)160:(byte)135,255,181,53),Offset=0},
                    new GradientStop{Color=ColorHelper.FromArgb(dark?(byte)108:(byte)90,255,181,53),Offset=.32},
                    new GradientStop{Color=ColorHelper.FromArgb(0,255,181,53),Offset=1}
                }};
                var halo=new Ellipse{Width=20,Height=20,Fill=corona};
                Canvas.SetLeft(halo,sx-10);Canvas.SetTop(halo,sy-10);canvas.Children.Add(halo);
                var marker=new Ellipse
                {
                    Width=8,Height=8,
                    Fill=Ui.Brush(ColorHelper.FromArgb(255,255,249,223)),
                    Stroke=Ui.Brush(dark?ColorHelper.FromArgb(255,255,198,91):ColorHelper.FromArgb(255,208,117,30)),
                    StrokeThickness=.75
                };
                Canvas.SetLeft(marker,sx-4);Canvas.SetTop(marker,sy-4);canvas.Children.Add(marker);
            }
        }
        canvas.SizeChanged+=(_,_)=>Render();
        canvas.Loaded+=(_,_)=>Render();
        return canvas;
    }

    internal static FrameworkElement MoonPhaseDisc(DailyMoon info,bool dark,double diameter=44)
    {
        var canvas=new Canvas{Width=diameter,Height=diameter,IsHitTestVisible=false,Tag="daily-moon"};
        var cx=diameter/2;
        var cy=cx;
        var r=cx-1;
        var rimColor=dark?ColorHelper.FromArgb(118,178,207,255):ColorHelper.FromArgb(145,77,106,151);
        var shadow=new RadialGradientBrush{Center=new(.4,.28),GradientOrigin=new(.4,.28),RadiusX=.78,RadiusY=.78};
        shadow.GradientStops.Add(new(){Offset=0,Color=ColorHelper.FromArgb(255,82,102,139)});
        shadow.GradientStops.Add(new(){Offset=1,Color=ColorHelper.FromArgb(255,31,47,77)});
        var lit=new RadialGradientBrush{Center=new(.62,.30),GradientOrigin=new(.62,.30),RadiusX=.73,RadiusY=.73};
        lit.GradientStops.Add(new(){Offset=0,Color=ColorHelper.FromArgb(255,255,253,243)});
        lit.GradientStops.Add(new(){Offset=.57,Color=ColorHelper.FromArgb(255,231,238,249)});
        lit.GradientStops.Add(new(){Offset=1,Color=ColorHelper.FromArgb(255,149,170,204)});
        void Circle(double x,double y,double size,Brush brush)
        {
            var circle=new Ellipse{Width=size,Height=size,Fill=brush};
            Canvas.SetLeft(circle,x-size/2);Canvas.SetTop(circle,y-size/2);
            canvas.Children.Add(circle);
        }
        Circle(cx,cy,2*r,shadow);

        if(info.Illumination>=.99999)
        {
            Circle(cx,cy,2*r,lit);
        }
        else if(info.Illumination>.00001)
        {
            var top=new Point(cx,cy-r);
            var bottom=new Point(cx,cy+r);
            var fig=new PathFigure{StartPoint=top,IsClosed=true,IsFilled=true};
            fig.Segments.Add(new ArcSegment
            {
                Point=bottom,
                Size=new Size(r,r),
                IsLargeArc=false,
                SweepDirection=info.Waxing?SweepDirection.Clockwise:SweepDirection.Counterclockwise
            });
            var rx=r*Math.Abs(1-2*info.Illumination);
            if(rx<.01)
            {
                fig.Segments.Add(new LineSegment{Point=top});
            }
            else
            {
                var gibbous=info.Illumination>0.5;
                var terminatorClockwise=info.Waxing?gibbous:!gibbous;
                fig.Segments.Add(new ArcSegment
                {
                    Point=top,
                    Size=new Size(rx,r),
                    IsLargeArc=false,
                    SweepDirection=terminatorClockwise?SweepDirection.Clockwise:SweepDirection.Counterclockwise
                });
            }
            var geo=new PathGeometry();geo.Figures.Add(fig);
            canvas.Children.Add(new Path{Data=geo,Fill=lit});
        }

        var texture=Ui.Brush(ColorHelper.FromArgb(29,80,98,128));
        foreach(var (x,y,d) in new[]{(.32,.47,.17),(.48,.22,.09),(.67,.31,.16),(.78,.49,.07),
            (.61,.63,.12),(.41,.76,.18),(.27,.61,.07),(.37,.34,.06)})
            Circle(x*diameter,y*diameter,d*diameter,texture);
        var rim=new Ellipse{Width=r*2,Height=r*2,Stroke=Ui.Brush(rimColor),StrokeThickness=.75};
        Canvas.SetLeft(rim,cx-r);Canvas.SetTop(rim,cy-r);canvas.Children.Add(rim);
        return canvas;
    }
}
