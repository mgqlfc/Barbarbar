using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LumiBar;

// Notes sit outside both the marquee and its HDR mask. Long titles keep all
// available space, including when the playback buttons slide into view.
internal sealed class SongTitleRow:Grid
{
    private const double NoteSpace=14;
    private readonly TextBlock _title,_left,_right;
    private readonly MarqueeTitle _marquee;
    private bool _active;
    private double _noteOffset=-1;
    internal SongTitleRow(TextBlock title,MarqueeTitle marquee)
    {
        _title=title;_marquee=marquee;
        Children.Add(marquee);
        TextBlock Note()
        {
            var note=Ui.Text("♪",Math.Min(14,title.FontSize),.78);
            note.Visibility=Visibility.Collapsed;
            note.IsHitTestVisible=false;
            note.HorizontalAlignment=HorizontalAlignment.Left;
            note.VerticalAlignment=VerticalAlignment.Center;
            AutomationProperties.SetAccessibilityView(note,AccessibilityView.Raw);
            Children.Add(note);
            return note;
        }
        _left=Note();_right=Note();
    }
    internal bool NotesVisible=>_noteOffset>=0;
    internal static double? WithoutLyrics(Track track,bool matching)=>CapsuleLyricTimeline.SongProgress(
        track.LivePosition,track.Duration,track.TimelineVerified,matching,
        track.Kind==PlaybackKind.Video||track.BrowserSite==BrowserMediaSite.Video);

    internal void Update(double? progress,Brush pending,SurfaceWindow? host=null,double reserved=0)
    {
        if(progress is {} value&&App.Instance.Prefs.KaraokeHighlight&&!string.IsNullOrWhiteSpace(_title.Text))
        {
            _active=true;
            if(!ReferenceEquals(_title.Foreground,pending))_title.Foreground=pending;
            _marquee.SetKaraoke(0,_title.Text.Length,value);
            _marquee.UpdateLyricHdr(true,host);
            var width=_marquee.NaturalWidth;
            var show=width>16&&width+2*NoteSpace<=ActualWidth-reserved;
            SetNotes(show?width+NoteSpace:-1);
        }
        else Clear();
    }

    internal void Clear()
    {
        if(!_active)return;
        _active=false;
        _marquee.UpdateLyricHdr(false);
        _marquee.ClearKaraoke();
        _title.ClearValue(TextBlock.ForegroundProperty);
        SetNotes(-1);
    }

    private void SetNotes(double offset)
    {
        if(_noteOffset==offset)return;
        _noteOffset=offset;
        _left.Visibility=_right.Visibility=NotesVisible?Visibility.Visible:Visibility.Collapsed;
        _marquee.Margin=new Thickness(NotesVisible?NoteSpace:0,0,0,0);
        _left.Margin=new Thickness(7,0,0,0);
        _right.Margin=new Thickness(Math.Max(0,offset),0,0,0);
    }
}
