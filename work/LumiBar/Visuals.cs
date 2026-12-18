using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LumiBar;
internal static class Ui
{
    private static readonly Windows.UI.ViewManagement.UISettings SystemUi=new();
    internal static bool SystemAnimationsEnabled=>SystemUi.AnimationsEnabled;
    public static readonly Color Teal=Color.FromArgb(255,38,151,158);
    public static LinearGradientBrush AccentBrush(byte alpha=255)=>AccentTheme.Brush(alpha);
    public static SolidColorBrush Brush(Color c)=>new(c);
    public static TextBlock Text(string text,double size=14,double opacity=1){var block=new TextBlock{Text=text,FontSize=size,Opacity=opacity,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};Typography.Attach(block);return block;}
    public static FontIcon Icon(string glyph,double size=18)=>new(){Glyph=glyph,FontSize=size,FontFamily=new FontFamily("Segoe Fluent Icons")};
    internal static void SelectionState(Button button,bool selected)
    {
        button.Background=selected?AccentBrush(60):Brush(Colors.Transparent);
        foreach(var (key,alpha) in new[]{("ButtonBackgroundPointerOver",selected?(byte)78:(byte)23),("ButtonBackgroundPressed",selected?(byte)94:(byte)34)})
        {
            var colors=AccentTheme.Create(AccentTheme.Current,alpha);if(!selected)foreach(var stop in colors.GradientStops)stop.Color=Color.FromArgb(alpha,145,154,180);
            if(button.Resources.TryGetValue(key,out var resource)&&resource is LinearGradientBrush brush)
            {for(var i=0;i<brush.GradientStops.Count;i++)brush.GradientStops[i].Color=colors.GradientStops[i].Color;if(selected)AccentTheme.Track(brush,alpha);else AccentTheme.Untrack(brush);}
            else {button.Resources[key]=colors;if(selected)AccentTheme.Track(colors,alpha);}
        }
    }
    internal static void SoftAccentHover(Button button)
    {
        if(AccessibilityMode.HighContrast)return;
        button.Resources["ButtonBackgroundPointerOver"]=AccentBrush(24);button.Resources["ButtonBackgroundPressed"]=AccentBrush(38);
    }
    internal static LinearGradientBrush CoverBrush(byte alpha,ElementTheme theme)
    {
        var track=App.Instance.Track;
        // Small control fills need pigment; the luminous glass palette is too
        // close to white once a low-opacity hover fill is composited over it.
        Color Soft(Color sample){var (r,g,b)=AlbumLightColor.Soften(sample.R,sample.G,sample.B,false,App.Instance.Prefs.CoverSaturation);return Color.FromArgb(alpha,r,g,b);}
        return new(){StartPoint=new(0,0),EndPoint=new(1,1),GradientStops={new GradientStop{Offset=0,Color=Soft(track?.Accent??Color.FromArgb(255,137,153,217))},new GradientStop{Offset=1,Color=Soft(track?.SecondaryAccent??track?.Accent??Color.FromArgb(255,166,148,221))}}};
    }
    internal static void CoverButtonHover(Button button)
    {
        foreach(var (key,alpha) in new[]{("ButtonBackgroundPointerOver",(byte)52),("ButtonBackgroundPressed",(byte)80)})
        {
            var next=CoverBrush(alpha,button.ActualTheme);
            if(button.Resources.TryGetValue(key,out var resource)&&resource is LinearGradientBrush current)
            {
                AccentTheme.Untrack(current);var from=next.GradientStops[0].Color;var to=next.GradientStops[1].Color;
                foreach(var stop in current.GradientStops){var t=stop.Offset;stop.Color=Color.FromArgb(alpha,(byte)(from.R+(to.R-from.R)*t),(byte)(from.G+(to.G-from.G)*t),(byte)(from.B+(to.B-from.B)*t));}
            }
            else button.Resources[key]=next;
        }
    }
    public static Button IconButton(string glyph,string label,RoutedEventHandler click)
    {
        var b=new Button{Content=Icon(glyph),Width=38,Height=38,Padding=new Thickness(0),Background=Brush(Colors.Transparent),BorderThickness=new Thickness(0),CornerRadius=new CornerRadius(10)};
        ToolTipService.SetToolTip(b,label);Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b,label);b.Click+=click;CommandFeedback(b);return b;
    }
    public static StackPanel Stack(double gap=10)=>new(){Spacing=gap};
    public static StackPanel Row(double gap=10)=>new(){Orientation=Orientation.Horizontal,Spacing=gap,VerticalAlignment=VerticalAlignment.Center};
    internal static TextBlock Tabular(TextBlock block)
    {
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(block,FontNumeralAlignment.Tabular);
        return block;
    }
    internal static Border Hairline(bool vertical=false)
    {
        var line=vertical
            ?new Border{Width=1,VerticalAlignment=VerticalAlignment.Stretch}
            :new Border{Height=1,HorizontalAlignment=HorizontalAlignment.Stretch};
        void Update()=>line.Background=Brush(line.ActualTheme==ElementTheme.Dark?
            ColorHelper.FromArgb(30,255,255,255):ColorHelper.FromArgb(24,0,0,0));
        line.ActualThemeChanged+=(_,_)=>Update();
        line.Loaded+=(_,_)=>Update();
        Update();
        return line;
    }
    internal static Border DataCard(UIElement child,double padding=12,double radius=12)
    {
        var panel=new Border{Child=child,Padding=new Thickness(padding),CornerRadius=new CornerRadius(radius),BorderThickness=new Thickness(1)};
        void Update()
        {
            var dark=panel.ActualTheme==ElementTheme.Dark;
            panel.Background=Brush(dark?ColorHelper.FromArgb(18,255,255,255):ColorHelper.FromArgb(140,255,255,255));
            panel.BorderBrush=Brush(dark?ColorHelper.FromArgb(26,255,255,255):ColorHelper.FromArgb(24,0,0,0));
        }
        panel.ActualThemeChanged+=(_,_)=>Update();
        panel.Loaded+=(_,_)=>Update();
        Update();
        return panel;
    }
    internal static Border SoftPanel(UIElement child,double padding)
    {
        var panel=new Border{Child=child,Padding=new Thickness(padding),CornerRadius=new CornerRadius(14)};
        void Update()=>panel.Background=Brush(panel.ActualTheme==ElementTheme.Dark?
            ColorHelper.FromArgb(175,30,36,49):ColorHelper.FromArgb(151,249,251,254));
        panel.ActualThemeChanged+=(_,_)=>Update();
        Update();
        return panel;
    }
    public static void Fade(UIElement element,double opacity,bool animate=true,double seconds=.3)
    {
        var visual=ElementCompositionPreview.GetElementVisual(element);
        if(!animate){visual.StopAnimation("Opacity");visual.Opacity=(float)opacity;return;}
        var anim=visual.Compositor.CreateScalarKeyFrameAnimation();anim.InsertKeyFrame(1,(float)opacity);anim.Duration=TimeSpan.FromSeconds(seconds);visual.StartAnimation("Opacity",anim);
    }
    public static void Enter(UIElement element,bool animate,bool fromPreview=false)
    {
        // WinUI creates the Translation property only after this opt-in. Even
        // StopAnimation validates its name; calling it first throws E_INVALIDARG
        // on the first non-animated reveal (including taskbar auto-hide).
        ElementCompositionPreview.SetIsTranslationEnabled(element,true);
        var v=ElementCompositionPreview.GetElementVisual(element);
        v.StopAnimation("Scale");v.Scale=Vector3.One;
        v.Opacity=1;
        if(!animate){v.StopAnimation("Opacity");v.StopAnimation("Translation");v.Opacity=1;v.Properties.InsertVector3("Translation",Vector3.Zero);return;}
        var c=v.Compositor;var ease=c.CreateCubicBezierEasingFunction(new Vector2(.16f,1),new Vector2(.3f,1));
        var fade=c.CreateScalarKeyFrameAnimation();fade.InsertKeyFrame(0,fromPreview?.48f:.15f);fade.InsertKeyFrame(1,1,ease);
        fade.Duration=TimeSpan.FromMilliseconds(fromPreview?220:300);v.StartAnimation("Opacity",fade);
        var shift=c.CreateVector3KeyFrameAnimation();shift.InsertKeyFrame(0,new Vector3(0,fromPreview?7:14,0));shift.InsertKeyFrame(1,Vector3.Zero,ease);
        shift.Duration=TimeSpan.FromMilliseconds(fromPreview?260:380);v.StartAnimation("Translation",shift);
        if(fromPreview&&element is FrameworkElement frame&&frame.ActualHeight>0)
        {
            v.CenterPoint=new Vector3((float)frame.ActualWidth/2,(float)frame.ActualHeight,0);
            var expand=c.CreateVector3KeyFrameAnimation();
            expand.InsertKeyFrame(0,new Vector3(.985f,.985f,1));expand.InsertKeyFrame(1,Vector3.One,ease);
            expand.Duration=shift.Duration;
            v.StartAnimation("Scale",expand);
        }
    }
    internal static void CommandFeedback(Button button)
    {
        SoftAccentHover(button);
        PressFeedback(button);
    }

    // Follow the actual ButtonBase state. It also handles Space, capture loss,
    // cancellation and dragging out of the button without invoking the action.
    public static void PressFeedback(ButtonBase button)
    {
        button.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty,static (sender,_)=>
        {
            var current=(ButtonBase)sender;
            ApplyPress(current,current.IsPressed);
        });
        button.IsEnabledChanged+=static (sender,_)=>
        {
            if(sender is ButtonBase {IsEnabled:false} current)ApplyPress(current,false);
        };
    }

    internal static void ApplyPress(ButtonBase button,bool pressed)
    {
        if(!button.IsLoaded)return;
        if(button.IsEnabled&&!AccessibilityMode.HighContrast&&App.Instance.Prefs.Animations&&SystemAnimationsEnabled)
            Scale(button,pressed ? .97f : 1);
        else
        {
            var visual=ElementCompositionPreview.GetElementVisual(button);
            visual.StopAnimation("Scale");
            visual.Scale=Vector3.One;
        }
    }
    private static void Scale(FrameworkElement e,float scale){var v=ElementCompositionPreview.GetElementVisual(e);v.CenterPoint=new Vector3((float)e.ActualWidth/2,(float)e.ActualHeight/2,0);var a=v.Compositor.CreateVector3KeyFrameAnimation();a.InsertKeyFrame(1,new Vector3(scale,scale,1));a.Duration=TimeSpan.FromMilliseconds(140);v.StartAnimation("Scale",a);}
    public static Button More(params (string text,RoutedEventHandler click)[] actions){var menu=new MenuFlyout();foreach(var (text,click) in actions){var item=new MenuFlyoutItem{Text=text};item.Click+=click;menu.Items.Add(item);}var b=IconButton("\uE712","更多",(_,_)=>{});b.Flyout=menu;return b;}
    public static void ClipRounded(FrameworkElement element,float radius)
    {
        Microsoft.UI.Composition.CompositionRoundedRectangleGeometry? geometry=null;
        Microsoft.UI.Composition.CompositionGeometricClip? clip=null;
        void Update()
        {
            if(!element.IsLoaded)return;
            if(geometry==null)
            {
                var visual=ElementCompositionPreview.GetElementVisual(element);
                geometry=visual.Compositor.CreateRoundedRectangleGeometry();
                geometry.CornerRadius=new Vector2(radius);
                visual.Clip=clip=visual.Compositor.CreateGeometricClip(geometry);
            }
            geometry.Size=new Vector2((float)element.ActualWidth,(float)element.ActualHeight);
        }
        element.Loaded+=(_,_)=>Update();
        element.SizeChanged+=(_,_)=>Update();
        element.Unloaded+=(_,_)=>
        {
            if(clip==null)return;
            ElementCompositionPreview.GetElementVisual(element).Clip=null;
            clip.Dispose();geometry?.Dispose();
            clip=null;geometry=null;
        };
    }

    internal const string WaterDropGeometry="M12,2.5 C8.5,7.5 5,11 5,14.5 A7,7 0 0 0 19,14.5 C19,11 15.5,7.5 12,2.5 Z";
    private static readonly Dictionary<string,DataTemplate> SymbolTemplates=new(StringComparer.Ordinal);
    internal static Microsoft.UI.Xaml.Shapes.Path SymbolPath(string data)
    {
        if(!SymbolTemplates.TryGetValue(data,out var template))
        {
            // The template can be reused; each Path needs its own WinUI geometry.
            template=(DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                $"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Path Data='{data}'/></DataTemplate>");
            SymbolTemplates.Add(data,template);
        }
        return (Microsoft.UI.Xaml.Shapes.Path)template.LoadContent();
    }
    public static string Time(double sec)=>$"{(int)sec/60}:{(int)sec%60:00}";
}
