using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace LumiBar;

// A new instance belongs to each host. The taskbar host retains its HWND,
// atmosphere and PopupToggle; settings only reuses this native content tree.
internal sealed class WeatherCapsuleVisual
{
    private readonly WeatherGlyph _glyph=new(size:26);
    private readonly TextBlock _temperature=Ui.Text("",15),_rainValue=Ui.Text("",11,.85);
    private readonly StackPanel _row=Ui.Row(4),_rainGroup=Ui.Row(2);
    private readonly Viewbox _art=new(){Width=24,Height=24};
    private readonly FontIcon _stateIcon=Ui.Icon("\uE81D",15);
    private Forecast? _forecast;
    private bool _showingStatus;
    private bool _lite;
    internal Button View {get;}
    internal WeatherCapsuleVisual()
    {
        _row.HorizontalAlignment=HorizontalAlignment.Center;_row.VerticalAlignment=VerticalAlignment.Center;_row.Height=28;
        _temperature.TextWrapping=_rainValue.TextWrapping=TextWrapping.NoWrap;
        _temperature.Height=20;_temperature.LineHeight=20;_temperature.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
        _rainValue.Height=16;_rainValue.LineHeight=16;_rainValue.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
        _art.Child=_glyph;_row.Children.Add(_art);
        _stateIcon.Visibility=Visibility.Collapsed;
        _stateIcon.VerticalAlignment=VerticalAlignment.Center;
        _row.Children.Add(_stateIcon);_row.Children.Add(_temperature);
        _rainGroup.Margin=new Thickness(4,0,0,0);_rainGroup.Children.Add(new WeatherGlyph(61,true,14));_rainGroup.Children.Add(_rainValue);_row.Children.Add(_rainGroup);
        _temperature.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        View=new(){Content=_row,Padding=new Thickness(3,0,3,0),BorderThickness=new Thickness(0),Background=Ui.Brush(Colors.Transparent),CornerRadius=new CornerRadius(CapsuleGeometry.Radius),HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,Height=34,MinHeight=0,HorizontalAlignment=HorizontalAlignment.Stretch};
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(View,"天气详情");
    }
    internal void Refresh(Forecast? forecast)
    {
        _forecast=forecast;
        _art.Visibility=forecast==null?Visibility.Collapsed:Visibility.Visible;
        _rainGroup.Visibility=forecast==null||_lite?Visibility.Collapsed:Visibility.Visible;
        if(forecast==null){ShowStatus();return;}
        if(_showingStatus)
        {
            _showingStatus=false;_stateIcon.Visibility=Visibility.Collapsed;
            _temperature.FontSize=15;
            AutomationProperties.SetName(View,"天气详情");
        }
        _glyph.Update(forecast.Code,forecast.IsDay);
        _temperature.Text=App.Instance.Temperature(forecast.Temperature);
        _rainValue.Text=forecast.Rain is {} probability?$"{probability:0}%":"—";
    }
    private void ShowStatus()
    {
        var app=App.Instance;
        var (icon,full,lite,name)=app.Prefs.City==null?
            app.LocationBusy?("\uE81D","正在定位","定位中","天气 · 正在定位城市"):
            ("\uE81D","选择城市","选城市","天气 · 选择城市"):
            app.WeatherUpdating?("\uE72C","正在更新","更新中","天气 · 正在更新"):
            ("\uE7BA","更新失败","未更新","天气更新失败，打开详情后可重试");
        _showingStatus=true;
        _stateIcon.Glyph=icon;
        _stateIcon.Visibility=_lite?Visibility.Collapsed:Visibility.Visible;
        _temperature.FontSize=13;
        _temperature.Text=_lite?lite:full;
        AutomationProperties.SetName(View,name);
    }
    internal void SetLite(bool lite)
    {
        _lite=lite;_rainGroup.Visibility=lite||_forecast==null?Visibility.Collapsed:Visibility.Visible;
        _art.Width=_art.Height=lite?22:24;_row.Spacing=lite?3:4;
        if(_showingStatus)ShowStatus();
    }
    internal double PreferredWidth(bool lite)
    {
        if(_forecast==null)return lite?64:104;
        _temperature.Measure(new Windows.Foundation.Size(double.PositiveInfinity,28));
        _rainValue.Measure(new Windows.Foundation.Size(double.PositiveInfinity,28));
        var width=(lite?22+3:24+4)+_temperature.DesiredSize.Width+12;
        if(!lite)width+=4+4+14+2+_rainValue.DesiredSize.Width;
        return Math.Max(lite?64:104,Math.Ceiling(width));
    }
}
