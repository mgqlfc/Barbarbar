using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace LumiBar;
/// <summary>One shared column grid aligns temperature readings, curve nodes and hourly conditions.</summary>
internal sealed class HourlyForecastView : StackPanel
{
    private const double PlotHeight=71;
    private readonly Canvas _chart=new(){Height=PlotHeight,HorizontalAlignment=HorizontalAlignment.Stretch,IsHitTestVisible=false};
    private readonly HourForecast[] _hours;
    internal HourlyForecastView(IReadOnlyList<HourForecast> hours)
    {
        Spacing=5;
        var finite=hours.Where(h=>h!=null&&double.IsFinite(h.Temperature)).ToArray();
        var count=Math.Min(8,finite.Length);
        _hours=Enumerable.Range(0,count).Select(i=>finite[count==1?0:(int)Math.Round(i*(finite.Length-1d)/(count-1))]).ToArray();
        Children.Add(_chart);var row=new Grid();
        foreach(var h in _hours){
            var index=row.ColumnDefinitions.Count;row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            var cell=Ui.Stack(3);cell.HorizontalAlignment=HorizontalAlignment.Center;
            cell.Children.Add(new WeatherGlyph(h.Code,h.IsDay,26){HorizontalAlignment=HorizontalAlignment.Center});
            var time=Ui.Tabular(Ui.Text(h.IsObservation?"现在":h.Time.ToString("HH:mm"),11,.8));time.TextWrapping=TextWrapping.NoWrap;time.HorizontalAlignment=HorizontalAlignment.Center;cell.Children.Add(time);
            Grid.SetColumn(cell,index);row.Children.Add(cell);
        }
        Children.Add(row);_chart.SizeChanged+=(_,_)=>Draw();ActualThemeChanged+=(_,_)=>Draw();
    }
    private void Draw()
    {
        _chart.Children.Clear();if(_hours.Length==0||_chart.ActualWidth<=0)return;
        var dark=ActualTheme==ElementTheme.Dark;
        var low=_hours.Min(h=>h.Temperature);
        var high=_hours.Max(h=>h.Temperature);
        var span=Math.Max(3,high-low);
        var middle=low+(high-low)/2;
        var column=_chart.ActualWidth/_hours.Length;
        var points=_hours.Select((h,i)=>new Point(column*(i+.5),44-(h.Temperature-middle)/span*30)).ToArray();
        double Ratio(int i)=>TemperaturePalette.Position(_hours[i].Temperature,low,high);
        if(points.Length>1)
        {
            var area=new PathFigure{StartPoint=points[0],IsClosed=true,IsFilled=true};
            var line=new PathFigure{StartPoint=points[0],IsFilled=false};
            var ramp=new LinearGradientBrush{StartPoint=new(0,.5),EndPoint=new(1,.5)};
            ramp.GradientStops.Add(new GradientStop{Color=TemperaturePalette.At(Ratio(0)),Offset=0});
            for(var i=1;i<points.Length;i++)
            {
                area.Segments.Add(new LineSegment{Point=points[i]});
                line.Segments.Add(new LineSegment{Point=points[i]});
                foreach(var stop in TemperaturePalette.Stops(Ratio(i-1),Ratio(i)).Skip(1))
                {
                    ramp.GradientStops.Add(new GradientStop
                    {
                        Color=stop.Color,Offset=(i-1+stop.Offset)/(points.Length-1)
                    });
                }
            }
            area.Segments.Add(new LineSegment{Point=new(points[^1].X,PlotHeight)});
            area.Segments.Add(new LineSegment{Point=new(points[0].X,PlotHeight)});
            _chart.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data=new PathGeometry{Figures={area}},
                Fill=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(0,1),GradientStops=
                    {new GradientStop{Color=TemperaturePalette.At(.5,33),Offset=0},new GradientStop{Color=TemperaturePalette.At(.5,0),Offset=1}}}
            });
            _chart.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Data=new PathGeometry{Figures={line}},Stroke=high==low?Ui.Brush(TemperaturePalette.At(.5)):ramp,
                StrokeThickness=1.8,StrokeLineJoin=PenLineJoin.Round
            });
        }
        for(var i=0;i<points.Length;i++){
            var p=points[i];var temperatureRatio=Ratio(i);
            var pointColor=Ui.Brush(TemperaturePalette.At(temperatureRatio));
            var dot=new Ellipse{Width=5,Height=5,Fill=_hours[i].IsObservation?pointColor:Ui.Brush(dark?ColorHelper.FromArgb(255,35,53,62):ColorHelper.FromArgb(255,237,248,249)),Stroke=pointColor,StrokeThickness=1.4};Canvas.SetLeft(dot,p.X-2.5);Canvas.SetTop(dot,p.Y-2.5);_chart.Children.Add(dot);
            var label=Ui.Tabular(Ui.Text(App.Instance.Temperature(_hours[i].Temperature),12));
            label.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            label.TextWrapping=TextWrapping.NoWrap;
            label.TextAlignment=TextAlignment.Center;
            label.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            var box=new Viewbox
            {
                Child=label,Width=Math.Max(1,Math.Min(label.DesiredSize.Width,column-1)),Height=19,
                Stretch=Stretch.Uniform,Tag="hourly-temperature"
            };
            Canvas.SetLeft(box,p.X-box.Width/2);Canvas.SetTop(box,p.Y-25);
            _chart.Children.Add(box);
        }
    }
}


