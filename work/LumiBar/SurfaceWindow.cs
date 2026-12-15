using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI;

namespace LumiBar;
internal class SurfaceWindow : Window
{
    internal Grid Root=new();internal Grid Body=new();internal Grid LightHost=new(){IsHitTestVisible=false};internal bool IsOpen=>_lifetime.IsOpen;internal bool KeepOpen;
    private readonly bool _capsule;private readonly SurfaceLifetime _lifetime=new();private int _activationRevision;
    private bool _yieldedTopmost;
    private (string? Chinese,string? Western)? _fontSelection;
    internal long VisibilityRevision=>_lifetime.Revision;
    internal bool CanDismiss(long revision)=>!IsDesktopHost&&_lifetime.CanDismiss(revision)&&!KeepOpen;
    internal bool HasLightDismissPopup()=>Root.XamlRoot is {} root&&
        VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup=>popup.IsOpen&&popup.IsLightDismissEnabled);
    private readonly ContentControl _fontHost=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
    private Grid _visualRoot=null!;
    // The settings shell keeps the shared theme/data integration but owns a
    // normal desktop HWND, not a light-dismiss taskbar flyout.
    internal virtual bool IsDesktopHost=>false;
    internal DesktopGlassMaterial? DesktopGlass { get; }
    internal void RefreshGlass()
    {
        if (DesktopGlass is { } glass)
            glass.Refresh(Root.ActualTheme, App.Instance.Prefs.GlassOpacity, AccentTheme.Color(AccentTheme.Current.Middle));
        else
            (SystemBackdrop as GlassBackdrop)?.Refresh();
    }
    internal void SetSurfaceTheme(ElementTheme theme)
    {
        if (IsDesktopHost) _fontHost.RequestedTheme = theme;
        Root.RequestedTheme = theme;
        RefreshGlass();
    }
    internal LyricHdrDisplay LyricDisplay {get;}=new();
    internal event Action<bool>? SurfaceVisibilityChanged;
    protected virtual int ExitDurationMs=>180;
    protected virtual bool ShouldDismissOnEscape()=>true;
    private Grid CreateVisualRoot(bool capsule)
    {
        if(capsule||IsDesktopHost)return Root;
        var outer=new Grid{Background=Ui.Brush(Colors.Transparent)};
        outer.Children.Add(new PopupShadow());
        Root.Margin=new Thickness(PopupShadow.Gutter);Ui.ClipRounded(Root,12);outer.Children.Add(Root);return outer;
    }
    public SurfaceWindow(string title,bool capsule=false)
    {
        Closed+=(_,_)=>LyricDisplay.Reset();
        SurfaceVisibilityChanged+=open=>{if(!open)LyricDisplay.Reset();};
        _capsule=capsule;Title=title;KeepOpen=false;Root.Background=Ui.Brush(Colors.Transparent);Root.Children.Add(LightHost);Root.Children.Add(Body);_fontHost.Content=_visualRoot=CreateVisualRoot(capsule);Content=_fontHost;ApplyFont();
        if (IsDesktopHost)
        {
            DesktopGlass = new();
            DesktopGlass.Attach(Root);
            SystemBackdrop = new DesktopAcrylicBackdrop();
            Root.ActualThemeChanged += (_,_) => RefreshGlass();
        }
        else SystemBackdrop = new GlassBackdrop(Root,capsule);
        if(capsule){Body.Margin=LightHost.Margin=new Thickness(CapsuleGeometry.Gutter,0,CapsuleGeometry.Gutter,0);Body.Height=LightHost.Height=CapsuleGeometry.Height;Body.VerticalAlignment=LightHost.VerticalAlignment=VerticalAlignment.Center;Body.UseLayoutRounding=LightHost.UseLayoutRounding=false;Ui.ClipRounded(Body,(float)CapsuleGeometry.Radius);Ui.ClipRounded(LightHost,(float)CapsuleGeometry.Radius);}
        Root.ActualThemeChanged+=(_,_)=>Native.RefreshChrome(this);Native.Configure(this,capsule); if(!capsule && Environment.GetCommandLineArgs().Contains("--preview")){AppWindow.IsShownInSwitchers=true;var h=WinRT.Interop.WindowNative.GetWindowHandle(this);Native.SetWindowLong(h,-20,(nint)((long)Native.GetWindowLong(h,-20)&~0x80L));}
        if (!IsDesktopHost)
        {
            var dither=new GlassDither();
            if(capsule){dither.Margin=new Thickness(CapsuleGeometry.Gutter,0,CapsuleGeometry.Gutter,0);dither.Height=CapsuleGeometry.Height;dither.VerticalAlignment=VerticalAlignment.Center;dither.UseLayoutRounding=false;dither.Opacity=.18;Ui.ClipRounded(dither,17);}
            Root.Children.Insert(1,dither);
        }
        AppWindow.Closing+=(_,e)=>{if(!App.Instance.Exiting){e.Cancel=true;if(this is SettingsWindow&&!App.Instance.Prefs.CloseToTray)App.Instance.Quit();else HideSurface();}};
        if(!capsule)
        {
            Activated+=async(_,e)=>
            {
                try
                {
                    if(App.Instance.Exiting||IsDesktopHost)return;
                    var activation=++_activationRevision;
                    if(e.WindowActivationState!=WindowActivationState.Deactivated)
                    {
                        if(IsOpen&&Native.ForegroundWithin(this))RestoreYieldedTopmost();
                        return;
                    }
                    if(!IsOpen||HasLightDismissPopup()||this is SettingsWindow&&App.Instance.TrayIconUnderPointer)return;
                    var revision=VisibilityRevision;
                    await Task.Delay(80);
                    if(App.Instance.Exiting||activation!=_activationRevision||!CanDismiss(revision)||
                       Native.ForegroundWithin(this)||this is SettingsWindow&&
                       (App.Instance.LyricLibraryIsForeground||App.Instance.TrayIconUnderPointer))return;
                    App.Trace("surface",$"Deactivate {Title} revision={revision}");
                    HideSurface();
                }
                catch(Exception ex){App.Log("surface-activation",ex);}
            };
            Root.KeyDown+=(_,e)=>
            {
                if(IsDesktopHost||e.Key!=Windows.System.VirtualKey.Escape||HasLightDismissPopup()||!ShouldDismissOnEscape())return;
                e.Handled=true;
                HideSurface();
            };
        }
    }
    internal void YieldTopmost()
    {
        if(!IsDesktopHost&&!_capsule&&!_yieldedTopmost)_yieldedTopmost=Native.SetTopmost(this,false);
    }
    private void RestoreYieldedTopmost()
    {
        if(_yieldedTopmost&&Native.SetTopmost(this,true))_yieldedTopmost=false;
    }
    internal void ActivateSurface()
    {
        if(IsDesktopHost)Native.RestoreMinimized(this);
        Activate();
        if(Native.ForegroundWithin(this))RestoreYieldedTopmost();
    }
    internal void ShowSurface(bool activate=true,bool animateEnter=true,bool fromPreview=false)
    {
        _lifetime.Show();
        var visual=Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(_visualRoot);
        visual.StopAnimation("Opacity");visual.Opacity=1;
        (SystemBackdrop as GlassBackdrop)?.Show();
        if(activate)ActivateSurface();
        Native.Show(this);Native.RefreshChrome(this);
        SurfaceVisibilityChanged?.Invoke(true);
        Ui.Enter(Body,!IsDesktopHost&&animateEnter&&App.Instance.Prefs.Animations&&Ui.SystemAnimationsEnabled,fromPreview);
        if(!_capsule)App.Trace("surface",$"Show {Title} revision={VisibilityRevision}");
    }
    internal void HideImmediately()
    {
        if(!IsOpen&&!Native.IsWindowVisible(WinRT.Interop.WindowNative.GetWindowHandle(this)))return;
        CompleteHide(_lifetime.Close());
    }
    internal async void HideSurface()
    {
        if(!IsOpen)return;
        var revision=_lifetime.Close();
        if(!_capsule)App.Trace("surface",$"Hide start {Title} revision={revision}");
        try
        {
            if(IsDesktopHost||_capsule||App.Instance.Exiting||!App.Instance.Prefs.Animations||!Ui.SystemAnimationsEnabled)return;
            var duration=Environment.GetCommandLineArgs().Contains("--inspect-slow-fade")?3000:ExitDurationMs;
            using var deadline=new CancellationTokenSource(duration+400);
            var visual=Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(_visualRoot);
            var finished=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var fade=visual.Compositor.CreateScalarKeyFrameAnimation();fade.InsertKeyFrame(1,0);
            fade.Duration=TimeSpan.FromMilliseconds(duration);fade.StopBehavior=Microsoft.UI.Composition.AnimationStopBehavior.SetToFinalValue;
            using var batch=visual.Compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
            batch.Completed+=(_,_)=>finished.TrySetResult(true);
            try{visual.StartAnimation("Opacity",fade);}
            finally{batch.End();}
            var backdrop=(SystemBackdrop as GlassBackdrop)?.FadeOut(duration,deadline.Token)??Task.CompletedTask;
            await Task.WhenAll(finished.Task.WaitAsync(deadline.Token),backdrop);
        }
        catch(OperationCanceledException){App.Trace("surface",$"Fade deadline {Title} revision={revision}");}
        catch(Exception ex){App.Log("surface-fade",ex);}
        finally{CompleteHide(revision);}
    }
    private void CompleteHide(long revision)
    {
        if(!_lifetime.CanFinishClose(revision))return;
        try{Native.Hide(this);}
        catch(Exception ex){App.Log("surface-hide",ex);}
        if(!_lifetime.CanFinishClose(revision))return;
        try
        {
            var visual=Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(_visualRoot);
            visual.StopAnimation("Opacity");
            visual.Opacity=0;
        }
        catch(Exception ex){App.Log("surface-reset",ex);}
        if(!_capsule)App.Trace("surface",$"Hide complete {Title} revision={revision}");
        // Reset background motion after the HWND hides to avoid the final-frame jump.
        try{SurfaceVisibilityChanged?.Invoke(false);}
        catch(Exception ex){App.Log("surface-hide-notify",ex);}
    }
    internal bool ApplyFont()
    {
        var prefs=App.Instance.Prefs;
        var selection=(prefs.ChineseFontFamily,prefs.WesternFontFamily);
        if(_fontSelection==selection)return false;
        _fontSelection=selection;
        _fontHost.FontFamily=Typography.Default;
        Typography.Refresh(Root);
        return true;
    }
}


