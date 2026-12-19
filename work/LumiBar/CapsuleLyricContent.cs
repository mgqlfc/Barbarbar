using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LumiBar;

internal sealed class CapsuleLyricContent : Grid
{
    private static readonly TimeSpan LineFadeDuration=TimeSpan.FromMilliseconds(150);
    private readonly SolidColorBrush _sung=new(),_pending=new(),_translated=new();
    private readonly LyricPair _first,_second;
    private LyricPair _current;
    private LyricPair? _outgoing;
    private CompositionScopedBatch? _fade;
    private string? _trackKey;
    private long _fadeStarted;
    private (Color Primary,Color Secondary,bool Dark)? _lastPalette;
    private double _reserved;
    private readonly PagePlan _originalPages=new(),_secondaryPages=new();

    internal CapsuleLyricContent(double originalSize,double secondarySize)
    {
        _first=new(this,originalSize,secondarySize);
        _second=new(this,originalSize,secondarySize){Visibility=Visibility.Collapsed};
        _current=_first;
        Children.Add(_first);
        Children.Add(_second);
        Unloaded+=(_,_)=>FinishFade();
    }

    internal void Render(CapsuleLyricFrame frame,Track track,bool animate)
    {
        UpdatePalette(track);
        var speed=double.IsFinite(track.PlaybackRate)&&track.PlaybackRate>0?track.PlaybackRate:1;
        frame=frame with{LineSeconds=frame.LineSeconds/speed,TranslationSeconds=frame.TranslationSeconds/speed,NextSeconds=frame.NextSeconds/speed};
        var (page,originalPageChanged)=PageFrame(frame);
        frame=page;
        var sameTrack=string.Equals(_trackKey,track.Key,StringComparison.Ordinal);
        _trackKey=track.Key;
        if(!sameTrack||!animate)
        {
            if(_outgoing!=null)FinishFade();
        }
        else if(_current.Line>=0&&(_current.Line!=frame.Index||_current.PageIndex!=frame.PageIndex))
        {
            if(frame.TranslationGroup.HasValue&&frame.TranslationGroup==_current.TranslationGroup&&
                frame.Secondary==_current.Secondary)
            {
                // The next sung line shares the same translation surface.
                // Leave its scroll position and opacity intact.
                FinishFade();
                _current.Render(frame,fadeOriginal:true);
            }
            else CrossFade(frame);
            return;
        }
        _current.Render(frame,animate&&sameTrack&&originalPageChanged);
    }

    private CapsuleLyricPage[]? _pairedOriginal,_pairedTranslation;
    private bool _pairable,_inverted;
    private CapsuleLyricPage[]? _clauses;
    private (CapsuleLyricPage[] Original,CapsuleLyricPage[] Translation)? _spacedPair;

    private (CapsuleLyricFrame Page,bool OriginalChanged) PageFrame(CapsuleLyricFrame frame)
    {
        // The incoming layer can be collapsed until the next layout pass.
        // Both layers share one stable viewport, even during a fade or a countdown.
        var canScroll=App.Instance.Prefs.Animations&&Ui.SystemAnimationsEnabled;
        var width=MarqueeTitle.UnreservedReadableWidth(ActualWidth-(canScroll?0:_reserved));
        var (original,sameOriginalPlan)=_originalPages.Get(width,frame.Original,_current.OriginalRow,frame.LineSeconds,false,frame.Pauses,frame.WordClock,canScroll);
        CapsuleLyricPage[] translated=[];
        var clauseTiming=false;
        var spaced=false;
        var pivot=0d;
        if(frame.IsTranslation)
        {
            translated=_secondaryPages.Get(width,frame.Secondary,_current.SecondaryRow,frame.TranslationSeconds,true,null,null,canScroll).Pages;
            if(!ReferenceEquals(_pairedOriginal,original)||!ReferenceEquals(_pairedTranslation,translated))
            {
                _pairedOriginal=original;_pairedTranslation=translated;
                _pairable=CapsuleLyricPages.CanPair(original,translated);
                _inverted=translated.Length>1&&CapsuleLyricPages.ConflictingOrder(frame.Original,frame.Secondary);
                _spacedPair=_inverted||_originalPages.Fits&&_secondaryPages.Fits||width<=0?null:
                    CapsuleLyricPages.JapaneseSpacePair(frame.Original,frame.Secondary,frame.LineSeconds);
                _clauses=_originalPages.Fits||_inverted||_pairable?null:
                    CapsuleLyricPages.SubjectPair(frame.Original,frame.Secondary,translated);
                if(!canScroll)
                {
                    if(_spacedPair is {} plan&&(!_originalPages.CanFit(plan.Original,_current.OriginalRow,width)||
                        !_secondaryPages.CanFit(plan.Translation,_current.SecondaryRow,width)))_spacedPair=null;
                    if(_clauses!=null&&!_originalPages.CanFit(_clauses,_current.OriginalRow,width))_clauses=null;
                }
            }
            if(!frame.SharedTranslation&&_spacedPair is {} pair&&
                CapsuleLyricPages.Readable(pair.Original,frame.Original.Length,frame.LineSeconds,frame.WordClock))
            {
                (original,translated)=pair;
                spaced=true;
            }
            else if(!frame.SharedTranslation&&_clauses is {} clauses)
            {
                pivot=frame.ClauseProgress??clauses[1].Start/(double)frame.Original.Length;
                if(pivot*frame.LineSeconds>=.36&&(1-pivot)*frame.LineSeconds>=.36*(translated.Length-1))
                {
                    original=clauses;
                    clauseTiming=true;
                }
            }
        }
        var cursor=frame.Sweep is {} word
            ?word.Start+(word.End-word.Start)*word.Fraction
            :frame.LineProgress*frame.Original.Length;
        // A completed word can end exactly on the next boundary before its first note.
        var lookup=frame.Sweep is {Fraction:>=1} sung&&sung.End>sung.Start?Math.BitDecrement(cursor):cursor;
        var index=CapsuleLyricPages.IndexAt(original,lookup);
        var page=original[index];
        var pageEnd=index+1<original.Length?original[index+1].Start:frame.Original.Length;
        var pageFraction=CapsuleLyricPages.Position(pageEnd,frame.Original.Length,frame.WordClock)-
            CapsuleLyricPages.Position(page.Start,frame.Original.Length,frame.WordClock);
        var local=original.Length==1?frame.LineProgress:Math.Clamp((cursor-page.Start)/Math.Max(1,page.Text.Length),0,1);
        var second=frame.Secondary;
        var progress=frame.TranslationProgress;
        var seconds=frame.TranslationSeconds;
        var paired=false;
        if(!frame.IsTranslation)
        {
            // Preview exactly the phrase that will move to the top row.
            second=index+1<original.Length?original[index+1].Text:
                _secondaryPages.Get(width,second,_current.OriginalRow,frame.NextSeconds,false,frame.NextPauses,frame.NextWordClock,canScroll).Pages[0].Text;
        }
        else if(translated.Length>1&&(!_inverted||!canScroll))
        {
            paired=spaced||(!frame.SharedTranslation&&_pairable&&!_inverted)||clauseTiming;
            var partIndex=index;
            if(!paired||clauseTiming&&index>0)
            {
                // An extra translated phrase keeps its own reading time *inside*
                // the current source clause, even if the singer sustains a word.
                var start=clauseTiming?translated[1].Start:0;
                var elapsed=clauseTiming?Math.Clamp((frame.LineProgress-pivot)/(1-pivot),0,1):progress??frame.LineProgress;
                var head=start+elapsed*(second.Length-start);
                partIndex=CapsuleLyricPages.IndexAt(translated,head);
                progress=Math.Clamp((head-translated[partIndex].Start)/Math.Max(1,translated[partIndex].Text.Length),0,1);
            }
            else progress=local;
            var part=translated[partIndex];
            seconds*=part.Text.Length/(double)second.Length;
            second=part.Text;
        }
        var changedWithinPair=frame.IsTranslation&&frame.Index==_current.Line&&!frame.Countdown.HasValue;
        return (frame with
        {
            Original=page.Text,Secondary=second,Sweep=frame.Sweep is {} sweep?page.Project(sweep):null,
            LineProgress=local,TranslationProgress=progress,TranslationSeconds=seconds,
            LineSeconds=frame.LineSeconds*Math.Clamp(pageFraction,0,1),
            PageIndex=frame.IsTranslation&&!paired?0:index
        },changedWithinPair&&sameOriginalPlan&&page.Text!=_current.Original);
    }

    private sealed class PagePlan
    {
        private (string Text,double Width,string? Chinese,string? Western,double Seconds,bool Translation,int[]? Pauses,CapsuleWordClock? Clock,bool CanScroll)? _key;
        private CapsuleLyricPage[] _pages=[];
        private static Windows.Data.Text.WordsSegmenter? _words;
        private static IReadOnlySet<int>? Boundaries(string text)
        {
            try
            {
                _words??=new Windows.Data.Text.WordsSegmenter("zh-Hans");
                return _words.GetTokens(text).Select(t=>(int)t.SourceTextSegment.StartPosition).ToHashSet();
            }
            catch(Exception ex) when(ex is ArgumentException or System.Runtime.InteropServices.COMException or TypeLoadException)
            {return null;}
        }

        internal bool Fits{get;private set;}
        internal bool CanFit(CapsuleLyricPage[] pages,MarqueeTitle row,double width)
        {
            var measure=row.MeasureLyricPages();
            return pages.All(page=>measure(page.Text)<=width);
        }
        internal (CapsuleLyricPage[] Pages,bool Reused) Get(double width,string text,MarqueeTitle row,double seconds,bool translation,int[]? pauses,CapsuleWordClock? clock,bool canScroll)
        {
            var prefs=App.Instance.Prefs;
            if(width<=0&&_key is {} prior)width=prior.Width;
            var key=(text,width,prefs.ChineseFontFamily,prefs.WesternFontFamily,seconds,translation,pauses,clock,canScroll);
            if(key==_key)return (_pages,true);
            var measure=row.MeasureLyricPages();
            Fits=width>0&&measure(text)<=width;
            _pages=CapsuleLyricPages.ForDisplay(text,width,seconds,translation,measure,pauses,Boundaries,clock,canScroll);
            _key=key;
            return (_pages,false);
        }
    }

    private void CrossFade(CapsuleLyricFrame frame)
    {
        var previous=_current;
        var next=ReferenceEquals(previous,_first)?_second:_first;
        var reuseIncoming=false;
        var reversing=ReferenceEquals(next,_outgoing)&&next.Line==frame.Index&&next.PageIndex==frame.PageIndex&&
            next.Original==frame.Original;
        if(!reversing&&_outgoing!=null&&Stopwatch.GetElapsedTime(_fadeStarted)<LineFadeDuration/2)
        {
            // When scrubbing again before the new pair has come into view,
            // retain the older, still more legible pair as the outgoing layer.
            next=previous;
            previous=_outgoing;
            reuseIncoming=true;
        }

        var cancelled=_fade;
        _fade=null;
        cancelled?.Dispose();
        _outgoing=previous;
        _current=next;
        _fadeStarted=Stopwatch.GetTimestamp();
        if(frame.Index==previous.Line+1&&previous.TranslationGroup.HasValue)
            previous.CompleteTranslation();
        next.Render(frame);
        next.SetActive(true);
        previous.SetAccessible(false);
        next.SetAccessible(true);
        Canvas.SetZIndex(previous,0);
        Canvas.SetZIndex(next,1);
        if(!reversing&&!reuseIncoming)Ui.Fade(next,0,false);
        next.Visibility=Visibility.Visible;

        var incoming=ElementCompositionPreview.GetElementVisual(next);
        var outgoing=ElementCompositionPreview.GetElementVisual(previous);
        var compositor=incoming.Compositor;
        var batch=_fade=compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed+=(_,_)=>
        {
            if(ReferenceEquals(_fade,batch))FinishFade();
        };
        try
        {
            Fade(outgoing,0);
            Fade(incoming,1);
        }
        finally{batch.End();}

        void Fade(Visual layer,float target)
        {
            using var animation=compositor.CreateScalarKeyFrameAnimation();
            animation.Duration=LineFadeDuration;
            animation.StopBehavior=AnimationStopBehavior.LeaveCurrentValue;
            animation.InsertKeyFrame(1,target,compositor.CreateLinearEasingFunction());
            layer.StartAnimation("Opacity",animation);
        }
    }

    private void FinishFade()
    {
        var batch=_fade;
        _fade=null;
        batch?.Dispose();
        if(_outgoing is not {} outgoing)return;
        _outgoing=null;
        Ui.Fade(_current,1,false);
        Ui.Fade(outgoing,0,false);
        outgoing.Visibility=Visibility.Collapsed;
        outgoing.SetActive(false);
    }

    internal void SetActive(bool active)
    {
        if(!active){FinishFade();_trackKey=null;}
        _current.SetActive(active);
    }

    internal void SetReserved(double reserved,bool animate)
    {
        _reserved=reserved;
        _first.SetReserved(reserved,animate);
        _second.SetReserved(reserved,animate);
    }

    internal void RefreshLayout()
    {
        _first.RefreshLayout();
        _second.RefreshLayout();
    }

    private sealed class LyricPair : StackPanel
    {
        private readonly CapsuleLyricContent _owner;
        private readonly TextBlock _original,_secondary;
        private readonly MarqueeTitle _originalMarquee,_secondaryMarquee;
        private readonly LyricCountdownView _countdown;

        internal int Line{get;private set;}=-1;
        internal int PageIndex{get;private set;}
        internal int? TranslationGroup{get;private set;}
        internal string Original=>_original.Text;
        internal string Secondary=>_secondary.Text;
        internal MarqueeTitle OriginalRow=>_originalMarquee;
        internal MarqueeTitle SecondaryRow=>_secondaryMarquee;

        internal LyricPair(CapsuleLyricContent owner,double originalSize,double secondarySize)
        {
            _owner=owner;Tag="capsule-lyric-pair";
            _original=Ui.Text("",originalSize);
            _original.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            _original.LineHeight=originalSize+3;
            _original.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
            _original.TextWrapping=TextWrapping.NoWrap;_original.Foreground=owner._pending;_original.Tag="capsule-original";
            var sweep=Ui.Text("",originalSize);
            sweep.FontWeight=_original.FontWeight;sweep.TextWrapping=TextWrapping.NoWrap;sweep.Foreground=owner._sung;
            _originalMarquee=new(_original,sweep,alignToPixels:true);
            _originalMarquee.SetScrollPaused(true);
            _countdown=new(false,owner._sung,owner._pending)
            {
                Tag="capsule-countdown",Visibility=Visibility.Collapsed,Height=12,
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0)
            };
            var first=new Grid();
            first.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            first.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            first.Children.Add(_countdown);
            Grid.SetColumn(_originalMarquee,1);first.Children.Add(_originalMarquee);
            Children.Add(first);

            _secondary=Ui.Text("",secondarySize);
            _secondary.LineHeight=secondarySize+3;
            _secondary.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
            _secondary.Tag="capsule-secondary";_secondary.TextWrapping=TextWrapping.NoWrap;
            _secondary.Foreground=owner._pending;
            _secondaryMarquee=new(_secondary,alignToPixels:true);
            _secondaryMarquee.SetScrollPaused(true);
            Children.Add(_secondaryMarquee);
        }

        internal void Render(CapsuleLyricFrame frame,bool fadeOriginal=false)
        {
            var translateOnly=frame.IsTranslation&&Line==frame.Index&&_secondary.Text!=frame.Secondary&&
                !frame.Countdown.HasValue&&App.Instance.Prefs.Animations&&Ui.SystemAnimationsEnabled;
            Line=frame.Index;
            PageIndex=frame.PageIndex;
            TranslationGroup=frame.TranslationGroup;
            RenderRow(_original,_originalMarquee,frame.Original,fadeOriginal);
            RenderRow(_secondary,_secondaryMarquee,frame.Secondary,translateOnly);
            var secondInk=frame.IsTranslation?_owner._translated:_owner._pending;
            if(!ReferenceEquals(_secondary.Foreground,secondInk))_secondary.Foreground=secondInk;
            var waiting=frame.Countdown.HasValue;
            _originalMarquee.LyricSeconds=frame.LineSeconds;
            _secondaryMarquee.LyricSeconds=frame.IsTranslation?frame.TranslationSeconds:0;
            _originalMarquee.SetScrollPaused(waiting);
            // A preview stays at its opening words until it becomes the sung row.
            _secondaryMarquee.SetScrollPaused(waiting||!frame.IsTranslation);
            var karaoke=App.Instance.Prefs.KaraokeHighlight;
            _originalMarquee.SetTimedTravel(!waiting&&(!karaoke||frame.Sweep==null)?frame.LineProgress:null);
            _secondaryMarquee.SetTimedTravel(
                !waiting&&frame.IsTranslation?frame.TranslationProgress??frame.LineProgress:null,linear:true);
            var dots=waiting?Visibility.Visible:Visibility.Collapsed;
            if(_countdown.Visibility!=dots)_countdown.Visibility=dots;
            if(frame.Countdown is {} progress)
            {
                var label=frame.IsIntro?"前奏倒计时":"间奏倒计时";
                if(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(_countdown)!=label)
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_countdown,label);
                _countdown.SetProgress(progress);
            }
            if(karaoke&&frame.Sweep is {} sweep)
            {
                if(!ReferenceEquals(_original.Foreground,_owner._pending))_original.Foreground=_owner._pending;
                _originalMarquee.SetKaraoke(sweep.Start,sweep.End,sweep.Fraction,follow:!waiting);
            }
            else
            {
                if(!ReferenceEquals(_original.Foreground,_owner._sung))_original.Foreground=_owner._sung;
                _originalMarquee.ClearKaraoke();
            }
            _countdown.UpdateCapsuleHdr(karaoke&&waiting);
            _originalMarquee.UpdateLyricHdr(karaoke&&!waiting&&!frame.IsIntro);
        }

        internal void CompleteTranslation()=>_secondaryMarquee.SetTimedTravel(1,linear:true);

        private static void RenderRow(TextBlock label,MarqueeTitle row,string text,bool fade)
        {
            if(label.Text==text)return;
            label.Text=text;
            Ui.Fade(row,fade?.45:1,false);
            if(fade)Ui.Fade(row,1,true,.13);
        }

        internal void SetActive(bool active)
        {
            if(!active)_countdown.ClearHdr();
            _originalMarquee.SetActive(active);_secondaryMarquee.SetActive(active);
        }

        internal void SetAccessible(bool accessible)
        {
            var view=accessible?AccessibilityView.Content:AccessibilityView.Raw;
            AutomationProperties.SetAccessibilityView(_original,view);
            AutomationProperties.SetAccessibilityView(_secondary,view);
            AutomationProperties.SetAccessibilityView(_countdown,view);
        }

        internal void SetReserved(double reserved,bool animate)
        {
            _originalMarquee.SetReserved(reserved,animate);_secondaryMarquee.SetReserved(reserved,animate);
        }

        internal void RefreshLayout()
        {
            _originalMarquee.SetEnabled(true);_secondaryMarquee.SetEnabled(true);
        }
    }

    internal Brush SungInk=>_sung;
    internal Brush PendingInk=>_pending;
    internal Brush DotInk=>_sung;
    internal Brush DotPendingInk=>_pending;

    internal void UpdatePalette(Track track)
    {
        var primary=track.Accent;
        var secondary=track.SecondaryAccent??Color.FromArgb(255,166,148,221);
        var dark=ActualTheme==ElementTheme.Dark;
        if(_lastPalette==(primary,secondary,dark))return;
        _lastPalette=(primary,secondary,dark);
        var neutral=dark?Colors.White:Color.FromArgb(255,18,28,41);
        static double Luma(Color value)=>.2126*value.R+.7152*value.G+.0722*value.B;
        _sung.Color=Ink(primary,neutral,dark?.92:.94,dark?238:0);
        // Keep the next line and unsung glyphs on the same opaque ink, with
        // a small contrast step between them and the sung part of the line.
        var pendingNeutral=dark?neutral:Color.FromArgb(255,75,82,94);
        _pending.Color=Ink(primary,pendingNeutral,dark?.58:.90,dark?182:0);
        if(dark)
        {
            var limit=Luma(_sung.Color)-40;
            var brightness=Luma(_pending.Color);
            if(brightness>limit)_pending.Color=Blend(_pending.Color,Colors.Black,1-Math.Clamp(limit/brightness,0,1));
        }
        _translated.Color=Ink(secondary,neutral,dark?.79:.82,dark?200:0);
    }

    private static Color Ink(Color sample,Color neutral,double neutralShare,double minimumBrightness)
    {
        var color=Blend(sample,neutral,neutralShare);
        // Saturated blue and red can still look dark after the first tint.
        var brightness=.2126*color.R+.7152*color.G+.0722*color.B;
        return brightness<minimumBrightness
            ?Blend(color,neutral,(minimumBrightness-brightness)/(255-brightness))
            :color;
    }

    private static Color Blend(Color first,Color next,double fraction)
    {
        byte Channel(byte from,byte to)=>(byte)Math.Round(from+(to-from)*fraction);
        return Color.FromArgb(255,Channel(first.R,next.R),Channel(first.G,next.G),Channel(first.B,next.B));
    }
}
