using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace LumiBar;

internal static partial class Ui
{
    internal static bool MotionEnabled=>App.Instance.Prefs.Animations&&SystemAnimationsEnabled&&!AccessibilityMode.HighContrast;

    // A short transition for in-place content changes. Never animate the parent
    // scroll offset, the keyboard focus target, or the outgoing page.
    internal static void RevealContent(FrameworkElement content,bool animate,int direction=0)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(content,true);
        var visual=ElementCompositionPreview.GetElementVisual(content);
        visual.StopAnimation("Translation");visual.StopAnimation("Opacity");
        visual.Properties.InsertVector3("Translation",Vector3.Zero);
        visual.Opacity=1;
        if(!animate||!MotionEnabled)return;
        var compositor=visual.Compositor;
        using var ease=compositor.CreateCubicBezierEasingFunction(new(.2f,.8f),new(.3f,1));
        using var shift=compositor.CreateVector3KeyFrameAnimation();
        shift.InsertKeyFrame(0,direction==0?new Vector3(0,6,0):new Vector3(Math.Sign(direction)*9,0,0));
        shift.InsertKeyFrame(1,Vector3.Zero,ease);
        shift.Duration=TimeSpan.FromMilliseconds(185);
        using var fade=compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0,.56f);fade.InsertKeyFrame(1,1,ease);
        fade.Duration=TimeSpan.FromMilliseconds(145);
        visual.StartAnimation("Translation",shift);
        visual.StartAnimation("Opacity",fade);
    }

    // WinUI automatically transfers keyboard focus when an action is disabled.
    // Do not take it back if the user has already moved to another control.
    internal static Action SuspendButtons(params Button[] actions)
    {
        var origin=actions.FirstOrDefault(b=>b.FocusState==FocusState.Keyboard);
        foreach(var button in actions)button.IsEnabled=false;
        if(origin?.XamlRoot is not {} root)return static()=>{};
        var displaced=Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root);
        return ()=>
        {
            if(origin.IsLoaded&&origin.IsEnabled&&origin.XamlRoot==root&&
                ReferenceEquals(displaced,Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root)))
                origin.Focus(FocusState.Keyboard);
        };
    }

    internal static Grid ArtworkHost(Image image)
    {
        var frame=new Grid{Background=Brush(ColorHelper.FromArgb(25,128,138,156))};
        var note=Icon("\uE8D6",Math.Clamp(image.Width*.44,14,26));
        note.Opacity=AccessibilityMode.HighContrast?1:.72;
        note.HorizontalAlignment=HorizontalAlignment.Center;note.VerticalAlignment=VerticalAlignment.Center;
        note.Tag="cover-placeholder";
        AutomationProperties.SetAccessibilityView(note,AccessibilityView.Raw);
        frame.Children.Add(note);frame.Children.Add(image);
        image.RegisterPropertyChangedCallback(Image.SourceProperty,(sender,_)=>
        {
            var current=(Image)sender;
            note.Visibility=current.Source==null?Visibility.Visible:Visibility.Collapsed;
            if(current.Source!=null&&current.IsLoaded&&MotionEnabled)FadeInImage(current);
        });
        return frame;
    }

    private static void FadeInImage(Image image)
    {
        var visual=ElementCompositionPreview.GetElementVisual(image);
        using var fade=visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0,.45f);fade.InsertKeyFrame(1,1);
        fade.Duration=TimeSpan.FromMilliseconds(145);
        visual.StartAnimation("Opacity",fade);
    }

    internal static TextBlock StatusText(string message,double size=13)
    {
        var text=Text(message,size,AccessibilityMode.HighContrast?1:.82);
        AutomationProperties.SetLiveSetting(text,AutomationLiveSetting.Polite);
        return text;
    }

    internal static StackPanel StateMessage(string glyph,string title,string? detail=null)
    {
        var panel=Stack(8);
        panel.HorizontalAlignment=HorizontalAlignment.Center;
        panel.VerticalAlignment=VerticalAlignment.Center;
        var icon=Icon(glyph,23);
        icon.HorizontalAlignment=HorizontalAlignment.Center;
        if(!AccessibilityMode.HighContrast)icon.Foreground=AccentBrush();
        AutomationProperties.SetAccessibilityView(icon,AccessibilityView.Raw);
        var heading=StatusText(title,17);
        heading.TextAlignment=TextAlignment.Center;heading.Opacity=1;
        heading.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        panel.Children.Add(icon);panel.Children.Add(heading);
        if(!string.IsNullOrWhiteSpace(detail))
        {
            var hint=Text(detail,13,AccessibilityMode.HighContrast?1:.78);
            hint.TextAlignment=TextAlignment.Center;
            panel.Children.Add(hint);
        }
        return panel;
    }

    // Use the text color of the current glass surface. A fixed tint would
    // disappear on one of the themes. These strips never represent real data.
    internal static Border Placeholder(double width,double height,double strength=1)
    {
        var shape=new Border
        {
            Width=width,Height=height,CornerRadius=new CornerRadius(Math.Min(9,height/2)),
            HorizontalAlignment=double.IsNaN(width)?HorizontalAlignment.Stretch:HorizontalAlignment.Left,
            VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false,Opacity=strength
        };
        void Colorize()=>shape.Background=AccessibilityMode.HighContrast?null:
            Brush(shape.ActualTheme==ElementTheme.Dark?ColorHelper.FromArgb(46,255,255,255):ColorHelper.FromArgb(37,40,56,76));
        shape.ActualThemeChanged+=(_,_)=>Colorize();
        Colorize();
        return shape;
    }

    // Bounded, compositor-only feedback. Never dim the status text or retry actions.
    internal static void PulsePreview(FrameworkElement placeholder)
    {
        if(!MotionEnabled)return;
        var visual=ElementCompositionPreview.GetElementVisual(placeholder);
        using var pulse=visual.Compositor.CreateScalarKeyFrameAnimation();
        pulse.InsertKeyFrame(0,1);pulse.InsertKeyFrame(.5f,.62f);pulse.InsertKeyFrame(1,1);
        pulse.Duration=TimeSpan.FromMilliseconds(1460);pulse.IterationCount=3;
        visual.StartAnimation("Opacity",pulse);
    }

    internal static Grid PlaceholderRow(double primary,double secondary,bool trailing=false)
    {
        var row=new Grid{ColumnSpacing=12,IsHitTestVisible=false,MinHeight=36};
        row.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var labels=Stack(7);
        labels.VerticalAlignment=VerticalAlignment.Center;
        labels.Children.Add(Placeholder(primary,10));
        labels.Children.Add(Placeholder(secondary,8,.68));
        row.Children.Add(labels);
        if(trailing)
        {
            var score=Placeholder(45,32,.66);
            Grid.SetColumn(score,1);row.Children.Add(score);
        }
        return row;
    }

    internal static StackPanel PlaceholderLines(params double[] widths)
    {
        var lines=Stack(14);
        lines.IsHitTestVisible=false;
        foreach(var width in widths)lines.Children.Add(Placeholder(width,10));
        return lines;
    }
}
