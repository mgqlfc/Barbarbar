using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace LumiBar;

internal sealed partial class SettingsWindow
{
    internal const int DesktopInitialWidth=900,DesktopInitialHeight=610;
    internal const int DesktopMinimumWidth=760,DesktopMinimumHeight=520;
    internal override bool IsDesktopHost=>true;
    private bool _desktopChromeInitialized,_desktopPositioned;
    private FrameworkElement? _desktopDragRegion;
    private Thickness _desktopDragMargin;
    private XamlRoot? _desktopXamlRoot;

    // Called by the shell after creating its non-interactive title strip.
    // Content/title geometry is in DIP; AppWindow and presenter limits are px.
    internal void InitializeDesktopChrome(UIElement dragRegion)
    {
        if(_desktopChromeInitialized)return;
        _desktopChromeInitialized=true;
        Title=Brand.SettingsTitle;
        if(AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar=true;
            SetTitleBar(dragRegion);
            _desktopDragRegion=dragRegion as FrameworkElement;
            _desktopDragMargin=_desktopDragRegion?.Margin??new Thickness(0);
        }
        Root.Loaded+=DesktopRootLoaded;
        Root.ActualThemeChanged+=(_,_)=>RefreshDesktopTitleBar();
        AppWindow.Changed+=(_,args)=>
        {
            if(args.DidPositionChange||args.DidSizeChange||args.DidPresenterChange)
                RefreshDesktopGeometry();
        };
        Closed+=(_,_)=>
        {
            if(_desktopXamlRoot!=null)_desktopXamlRoot.Changed-=DesktopXamlRootChanged;
            _desktopXamlRoot=null;
        };
        RefreshDesktopGeometry();
        RefreshDesktopTitleBar();
    }

    private void DesktopRootLoaded(object sender,RoutedEventArgs args)
    {
        var next=Root.XamlRoot;
        if(!ReferenceEquals(next,_desktopXamlRoot))
        {
            if(_desktopXamlRoot!=null)_desktopXamlRoot.Changed-=DesktopXamlRootChanged;
            _desktopXamlRoot=next;
            if(next!=null)next.Changed+=DesktopXamlRootChanged;
        }
        RefreshDesktopGeometry();
    }

    private void DesktopXamlRootChanged(XamlRoot sender,XamlRootChangedEventArgs args)=>RefreshDesktopGeometry();
    private double DesktopScale=>Math.Max(.75,Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))/96d);

    private void RefreshDesktopGeometry()
    {
        var scale=DesktopScale;
        var work=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary).WorkArea;
        if(AppWindow.Presenter is OverlappedPresenter presenter)
        {
            var width=Math.Max(1,Math.Min(work.Width,(int)Math.Round(DesktopMinimumWidth*scale)));
            var height=Math.Max(1,Math.Min(work.Height,(int)Math.Round(DesktopMinimumHeight*scale)));
            if(presenter.PreferredMinimumWidth!=width)presenter.PreferredMinimumWidth=width;
            if(presenter.PreferredMinimumHeight!=height)presenter.PreferredMinimumHeight=height;
        }
        if(_desktopDragRegion is {} drag)
        {
            // RightInset is a physical-pixel measurement. Keep native caption
            // buttons outside the title's hit region at every monitor scale.
            var inset=Math.Max(0,AppWindow.TitleBar.RightInset/scale);
            var desired=new Thickness(_desktopDragMargin.Left,_desktopDragMargin.Top,
                _desktopDragMargin.Right+inset,_desktopDragMargin.Bottom);
            if(!drag.Margin.Equals(desired))drag.Margin=desired;
            var height=Math.Max(44,AppWindow.TitleBar.Height/scale);
            if(Math.Abs(drag.MinHeight-height)>.1)drag.MinHeight=height;
        }
    }

    private void RefreshDesktopTitleBar()
    {
        Native.RefreshChrome(this);
        if(!AppWindowTitleBar.IsCustomizationSupported())return;
        var dark=Root.ActualTheme==ElementTheme.Dark;
        var bar=AppWindow.TitleBar;
        bar.BackgroundColor=bar.InactiveBackgroundColor=Colors.Transparent;
        bar.ButtonBackgroundColor=bar.ButtonInactiveBackgroundColor=Colors.Transparent;
        bar.ForegroundColor=bar.ButtonForegroundColor=dark?Colors.White:Colors.Black;
        bar.ButtonInactiveForegroundColor=dark?ColorHelper.FromArgb(255,167,169,181):ColorHelper.FromArgb(255,104,105,114);
        bar.ButtonHoverBackgroundColor=dark?ColorHelper.FromArgb(32,255,255,255):ColorHelper.FromArgb(20,0,0,0);
        bar.ButtonPressedBackgroundColor=dark?ColorHelper.FromArgb(48,255,255,255):ColorHelper.FromArgb(32,0,0,0);
    }

    internal void ShowDesktopSettings()
    {
        Native.RestoreMinimized(this);
        RefreshDesktopGeometry();
        FitDesktopBounds();
        if(IsOpen){ActivateSurface();return;}
        ShowSurface(animateEnter:false);
    }

    private void FitDesktopBounds()
    {
        if(AppWindow.Presenter is OverlappedPresenter {State:OverlappedPresenterState.Maximized})return;
        var work=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary).WorkArea;
        if(work.Width<=0||work.Height<=0)return;
        var scale=DesktopScale;
        var size=AppWindow.Size;
        var position=AppWindow.Position;
        var minWidth=Math.Min(work.Width,(int)Math.Round(DesktopMinimumWidth*scale));
        var minHeight=Math.Min(work.Height,(int)Math.Round(DesktopMinimumHeight*scale));
        var width=Math.Clamp(_desktopPositioned?size.Width:(int)Math.Round(DesktopInitialWidth*scale),minWidth,work.Width);
        var height=Math.Clamp(_desktopPositioned?size.Height:(int)Math.Round(DesktopInitialHeight*scale),minHeight,work.Height);
        var x=_desktopPositioned?Math.Clamp(position.X,work.X,work.X+work.Width-width):work.X+(work.Width-width)/2;
        var y=_desktopPositioned?Math.Clamp(position.Y,work.Y,work.Y+work.Height-height):work.Y+(work.Height-height)/2;
        _desktopPositioned=true;
        if(position.X!=x||position.Y!=y||size.Width!=width||size.Height!=height)
            AppWindow.MoveAndResize(new RectInt32(x,y,width,height));
    }
}
