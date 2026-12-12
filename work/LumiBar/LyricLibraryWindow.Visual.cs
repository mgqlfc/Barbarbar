using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace LumiBar;

internal sealed partial class LyricLibraryWindow
{
    private static DataTemplate? _songTemplate,_lineTemplate,_candidateTemplate,_wordTimeTemplate;
    private static ItemsPanelTemplate? _horizontalWordsPanel;

    private static T LoadLibraryTemplate<T>(string name,string markup) where T:class
    {
        var inspection=Environment.GetCommandLineArgs().Contains("--inspect-library-qa");
        if(inspection)App.Trace("library-template",$"loading {name}");
        var template=(T)XamlReader.Load(markup);
        if(inspection)App.Trace("library-template",$"loaded {name}");
        return template;
    }

    private static void StyleLibraryList(ListView list,bool showSelectionIndicator=true)
    {
        // Match the native hover and keyboard focus outlines. Keep the system colors in high contrast.
        list.Resources["ListViewItemCornerRadius"]=new CornerRadius(9);
        var colors=new ResourceDictionary();
        list.Resources.ThemeDictionaries["Default"]=colors;
        list.Resources.ThemeDictionaries["HighContrast"]=new ResourceDictionary();
        colors["ListViewItemSelectionIndicatorBrush"]=showSelectionIndicator?Ui.AccentBrush():Ui.Brush(Microsoft.UI.Colors.Transparent);
        colors["ListViewItemBackgroundSelected"]=Ui.AccentBrush(27);
        colors["ListViewItemBackgroundSelectedPointerOver"]=Ui.AccentBrush(40);
        colors["ListViewItemBackgroundSelectedPressed"]=Ui.AccentBrush(49);
        list.FontFamily=Typography.Default;
        var style=new Style(typeof(ListViewItem)){BasedOn=(Style)Application.Current.Resources["DefaultListViewItemStyle"]};
        style.Setters.Add(new Setter(Control.CornerRadiusProperty,new CornerRadius(9)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
        list.ItemContainerStyle=style;
        list.ContainerContentChanging+=AlignLibraryNumerals;
    }

    private static void AlignLibraryNumerals(ListViewBase _,ContainerContentChangingEventArgs args)
    {
        if(args.InRecycleQueue)return;
        if(args.ItemContainer?.ContentTemplateRoot is DependencyObject root)
            Visit(root);
        else if(args.Phase==0)
            args.RegisterUpdateCallback(AlignLibraryNumerals);

        static void Visit(DependencyObject node)
        {
            if(node is FrameworkElement {Name:"SongArtwork"} cover&&cover.Tag is not true)
            {
                cover.Tag=true;
                Ui.ClipRounded(cover,7);
            }
            if(node is TextBlock block&&Equals(block.Tag,"library-tabular"))
            {
                Ui.Tabular(block);
                return;
            }
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                Visit(VisualTreeHelper.GetChild(node,i));
        }
    }

    private static DataTemplate SongTemplate()=>_songTemplate??=LoadLibraryTemplate<DataTemplate>(nameof(SongTemplate),"""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Grid Padding="2,5" ColumnSpacing="8" RowSpacing="2" MinHeight="50" AutomationProperties.Name="{Binding AccessibleName}"
                ToolTipService.ToolTip="{Binding AccessibleName}">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="28"/>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>
                <Grid.RowDefinitions>
                    <RowDefinition Height="*"/>
                    <RowDefinition Height="*"/>
                </Grid.RowDefinitions>
                <Grid x:Name="SongArtwork" Grid.RowSpan="2" Width="28" Height="28" VerticalAlignment="Center" AutomationProperties.Name="{Binding StateName}">
                    <Border CornerRadius="8" Background="{ThemeResource ControlFillColorSecondaryBrush}"/>
                    <Border CornerRadius="8" Background="{Binding StateFill}"/>
                    <FontIcon FontFamily="Segoe Fluent Icons" Glyph="{Binding Glyph}" FontSize="12" Visibility="{Binding GlyphVisibility}"/>
                    <Image Source="{Binding ArtworkSource}" Stretch="UniformToFill"/>
                    <Border Background="#7A000000" Visibility="{Binding PlaybackVisibility}">
                        <FontIcon FontFamily="Segoe Fluent Icons" Glyph="{Binding Glyph}" FontSize="13" Foreground="White"/>
                    </Border>
                </Grid>
                <Grid Grid.Column="1" Grid.ColumnSpan="2" ColumnSpacing="5">
                    <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                    <TextBlock Text="{Binding Title}" FontSize="13" FontWeight="SemiBold"
                        VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
                    <Border Grid.Column="1" Visibility="{Binding TranslationBadgeVisibility}" Background="{Binding TranslationBadgeFill}"
                        AutomationProperties.Name="有译文" ToolTipService.ToolTip="有译文" CornerRadius="8" Padding="6,3"
                        HorizontalAlignment="Right" VerticalAlignment="Center">
                        <TextBlock Text="译文" FontSize="11"/>
                    </Border>
                </Grid>
                <TextBlock Grid.Row="1" Grid.Column="1" Text="{Binding Artist}" FontSize="12" VerticalAlignment="Center"
                    Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextTrimming="CharacterEllipsis"/>
                <Grid Grid.Row="1" Grid.Column="2" VerticalAlignment="Center" HorizontalAlignment="Right" MaxWidth="94">
                    <Border CornerRadius="10" Background="{ThemeResource ControlFillColorSecondaryBrush}"/>
                    <Border CornerRadius="10" Background="{Binding BadgeFill}" Padding="7,3">
                        <TextBlock Text="{Binding Source}" FontSize="11" TextTrimming="CharacterEllipsis"/>
                    </Border>
                </Grid>
            </Grid>
        </DataTemplate>
        """);

    private static DataTemplate LineTemplate()=>_lineTemplate??=LoadLibraryTemplate<DataTemplate>(nameof(LineTemplate),"""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Grid Padding="5,3" MinHeight="40" AutomationProperties.Name="{Binding AccessibleName}"
                ToolTipService.ToolTip="{Binding AccessibleName}">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="2"/>
                    <ColumnDefinition Width="Auto"/>
                    <ColumnDefinition Width="*"/>
                </Grid.ColumnDefinitions>
                <Border Grid.ColumnSpan="3" CornerRadius="8" Background="{Binding ActiveBackground}" IsHitTestVisible="False"/>
                <Border Width="2" Margin="0,7,0,7" CornerRadius="1"
                    Visibility="{Binding ActiveVisibility}" Background="{ThemeResource AccentTextFillColorPrimaryBrush}" IsHitTestVisible="False"/>
                <TextBlock Grid.Column="1" Text="{Binding Timestamp}" Visibility="{Binding TimestampVisibility}"
                    Tag="library-tabular" FontSize="12" MinWidth="48" Margin="10,8,12,0"
                    Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
                <StackPanel Grid.Column="2" Spacing="3" Padding="0,6,10,6">
                    <Grid>
                        <TextBlock Text="{Binding Text}" FontSize="14" TextWrapping="Wrap"
                            Visibility="{Binding PlainTextVisibility}"/>
                        <ContentPresenter Content="{Binding KaraokeContent}" HorizontalContentAlignment="Stretch"/>
                    </Grid>
                    <TextBlock Text="{Binding Translation}" Visibility="{Binding TranslationVisibility}"
                        FontSize="12" TextWrapping="Wrap" Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
                </StackPanel>
            </Grid>
        </DataTemplate>
        """);

    private static DataTemplate CandidateTemplate()=>_candidateTemplate??=LoadLibraryTemplate<DataTemplate>(nameof(CandidateTemplate),"""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Grid Padding="6,5" MinHeight="50" ColumnSpacing="12" AutomationProperties.Name="{Binding AccessibleName}"
                ToolTipService.ToolTip="{Binding AccessibleName}">
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="76"/>
                </Grid.ColumnDefinitions>
                <StackPanel Spacing="4" VerticalAlignment="Center">
                    <TextBlock Text="{Binding Title}" FontSize="14" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
                    <Grid ColumnSpacing="7">
                        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                        <TextBlock Text="{Binding Subtitle}" FontSize="11" TextTrimming="CharacterEllipsis"
                            VerticalAlignment="Center" Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
                        <StackPanel Grid.Column="1" Orientation="Horizontal" Spacing="5">
                            <Border CornerRadius="8" Padding="6,2" Background="{Binding BadgeFill}">
                                <TextBlock Text="{Binding Format}" FontSize="11"/>
                            </Border>
                            <Border CornerRadius="8" Padding="6,3" Background="{Binding TranslationBadgeFill}"
                                Visibility="{Binding TranslationBadgeVisibility}" AutomationProperties.Name="有译文" ToolTipService.ToolTip="有译文">
                                <TextBlock Text="译文" FontSize="11"/>
                            </Border>
                        </StackPanel>
                    </Grid>
                </StackPanel>
                <Border Grid.Column="1" CornerRadius="10" Padding="5,4" VerticalAlignment="Center"
                    Background="{ThemeResource ControlFillColorSecondaryBrush}">
                    <StackPanel HorizontalAlignment="Center">
                        <TextBlock Text="{Binding Primary}" FontSize="{Binding PrimarySize}" FontWeight="SemiBold" HorizontalAlignment="Center"
                            Tag="library-tabular" Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}"/>
                        <TextBlock Text="{Binding Secondary}" FontSize="11" HorizontalAlignment="Center"
                            Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
                    </StackPanel>
                </Border>
            </Grid>
        </DataTemplate>
        """);

    private static ItemsPanelTemplate HorizontalWordTimePanel()=>_horizontalWordsPanel??=LoadLibraryTemplate<ItemsPanelTemplate>(nameof(HorizontalWordTimePanel),"""
        <ItemsPanelTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <ItemsStackPanel Orientation="Horizontal"/>
        </ItemsPanelTemplate>
        """);

    private static DataTemplate WordTimeTemplate()=>_wordTimeTemplate??=LoadLibraryTemplate<DataTemplate>(nameof(WordTimeTemplate),"""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <Border CornerRadius="10" Padding="8,5" Margin="2,0" VerticalAlignment="Center"
                Background="{ThemeResource ControlFillColorSecondaryBrush}"
                AutomationProperties.Name="{Binding AccessibleName}" ToolTipService.ToolTip="{Binding AccessibleName}">
                <StackPanel Orientation="Horizontal" Spacing="7" VerticalAlignment="Center">
                    <TextBlock Text="{Binding Word}" FontSize="12" MaxWidth="112" TextTrimming="CharacterEllipsis"/>
                    <TextBlock Text="{Binding Time}" FontSize="10" Tag="library-tabular"
                        VerticalAlignment="Center" Foreground="{ThemeResource TextFillColorSecondaryBrush}"/>
                </StackPanel>
            </Border>
        </DataTemplate>
        """);

    private static ScrollViewer? FindLibraryScroller(DependencyObject node)
    {
        if(node is ScrollViewer scroll)return scroll;
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
        {
            var result=FindLibraryScroller(VisualTreeHelper.GetChild(node,i));
            if(result!=null)return result;
        }
        return null;
    }

    private static void AttachWordWheel(ListView list)
    {
        list.AddHandler(UIElement.PointerWheelChangedEvent,new PointerEventHandler((_,args)=>
        {
            var point=args.GetCurrentPoint(list);
            if(point.Properties.IsHorizontalMouseWheel||FindLibraryScroller(list) is not {ScrollableWidth:>0} scroll)
                return;
            var target=Math.Clamp(scroll.HorizontalOffset-point.Properties.MouseWheelDelta*.65,0,scroll.ScrollableWidth);
            if(target!=scroll.HorizontalOffset)
                args.Handled=scroll.ChangeView(target,null,null,true);
        }),true);
    }

    private static Border TrackTile(out Image image,Windows.UI.Color? accent=null)
    {
        var host=new Grid();
        var fill=accent is {} color
            ?new LinearGradientBrush
            {
                StartPoint=new(0,0),EndPoint=new(1,1),
                GradientStops=
                {
                    new GradientStop{Color=Microsoft.UI.ColorHelper.FromArgb(126,color.R,color.G,color.B)},
                    new GradientStop{Color=Microsoft.UI.ColorHelper.FromArgb(34,color.R,color.G,color.B),Offset=1}
                }
            }
            :Ui.AccentBrush(66);
        host.Children.Add(Ui.Icon("\uE8D6",22));
        image=new Image{Stretch=Stretch.UniformToFill};
        host.Children.Add(image);
        var tile=new Border{Width=64,Height=64,CornerRadius=new CornerRadius(12),
            VerticalAlignment=VerticalAlignment.Top,Background=fill,Child=host};
        Ui.ClipRounded(tile,12);
        return tile;
    }

    private async Task ReadArtwork(Border tile,Image image,byte[] artwork)
    {
        try
        {
            var source=await AlbumArtwork.Load(artwork,128);
            if(ReferenceEquals(_artworkSlot?.Content,tile))image.Source=source;
        }
        catch(Exception ex){App.Log("lyric library artwork",ex);}
    }

    private async Task ReadSavedArtwork(Border tile,Image image,LyricLibraryEntry entry)
    {
        try
        {
            var bytes=await Task.Run(()=>Service.Artwork.GetAsync(entry,false,_songArtworkLifetime.Token));
            if(bytes==null)return;
            var source=await AlbumArtwork.Load(bytes,128);
            if(IsOpen&&_entry?.Key==entry.Key&&ReferenceEquals(_artworkSlot?.Content,tile))image.Source=source;
        }
        catch(OperationCanceledException){}
        catch(Exception ex){App.Log("lyric library saved artwork",ex);}
    }

    private Button TimingButton(string glyph,string description,double delta,string key)
    {
        var button=new Button{Content=glyph,Width=32,Height=32,Padding=new Thickness(0),FontFamily=Typography.Default,
            CornerRadius=new CornerRadius(8)};
        ToolTipService.SetToolTip(button,description);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,description);
        if(!AccessibilityMode.HighContrast)
        {
            button.Background=Ui.Brush(Microsoft.UI.Colors.Transparent);
            button.BorderThickness=new Thickness(0);
            Ui.SoftAccentHover(button);
        }
        Ui.PressFeedback(button);
        button.Click+=(_,_)=>{if(!OperationInProgress&&!_locating&&!_selecting&&_entry?.Key==key)Owner.SetLyricsOffset(Owner.CurrentLyricsOffset+delta,key);};
        return button;
    }

    private sealed class LineRow(string timestamp,string text,string? translation=null,string? translationSource=null,
        LyricLine? timedLine=null):INotifyPropertyChanged
    {
        private bool? _wordTimingUsable;
        private double? _karaokePosition;

        public KaraokeLyricLine? KaraokeContent{get;private set;}
        public Visibility PlainTextVisibility=>KaraokeContent==null?Visibility.Visible:Visibility.Collapsed;
        public string Timestamp=>timestamp;
        internal string? LineId=>timedLine?.LineId;
        public Visibility TimestampVisibility=>timestamp.Length==0?Visibility.Collapsed:Visibility.Visible;
        public string Text=>text;
        public string? Translation=>translation;
        public Visibility TranslationVisibility=>string.IsNullOrWhiteSpace(Translation)?Visibility.Collapsed:Visibility.Visible;
        public string AccessibleName=>string.Join(" ",new[]{Timestamp,Text,Translation,
            !string.IsNullOrWhiteSpace(Translation)&&!string.IsNullOrWhiteSpace(translationSource)?translationSource:null}
            .Where(part=>!string.IsNullOrWhiteSpace(part)));
        public Brush? ActiveBackground{get;private set;}
        public Visibility ActiveVisibility{get;private set;}=Visibility.Collapsed;
        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetKaraoke(double? seconds,SolidColorBrush ink)
        {
            if(seconds is not {} position||!double.IsFinite(position))
            {
                if(KaraokeContent==null)return;
                KaraokeContent.SetPosition(null);
                KaraokeContent=null;
                _karaokePosition=null;
                NotifyKaraokeContent();
                return;
            }
            if(KaraokeContent==null)
            {
                _wordTimingUsable??=CanDisplayWordTiming();
                if(_wordTimingUsable!=true)return;
                KaraokeContent=new(timedLine!.Words!,14,ink){Tag="library-karaoke"};
                NotifyKaraokeContent();
            }
            if(_karaokePosition==position)return;
            _karaokePosition=position;
            KaraokeContent.SetPosition(position);
        }

        public void RefreshKaraokeAppearance()
        {
            if(KaraokeContent is not {} karaoke)return;
            karaoke.ApplyFonts();
            karaoke.SetPosition(_karaokePosition);
        }

        private bool CanDisplayWordTiming()
        {
            if(timedLine?.Words is not {Count:>0} words||!LyricMatchScore.HasWordTiming(timedLine)||
                !string.Equals(string.Concat(words.Select(word=>word.Text)),text,StringComparison.Ordinal))return false;
            double previous=double.NegativeInfinity;
            foreach(var word in words)
            {
                if(!double.IsFinite(word.Start)||!double.IsFinite(word.End)||word.End<=word.Start)continue;
                if(word.Start<previous)return false;
                previous=word.Start;
            }
            return true;
        }

        private void NotifyKaraokeContent()
        {
            PropertyChanged?.Invoke(this,new(nameof(KaraokeContent)));
            PropertyChanged?.Invoke(this,new(nameof(PlainTextVisibility)));
        }

        public void SetActive(Brush? brush)
        {
            ActiveBackground=brush;
            ActiveVisibility=brush!=null?Visibility.Visible:Visibility.Collapsed;
            PropertyChanged?.Invoke(this,new(nameof(ActiveBackground)));
            PropertyChanged?.Invoke(this,new(nameof(ActiveVisibility)));
        }
    }

    private sealed record WordTimeRow(string Word,string Time,double Seconds)
    {
        public string AccessibleName=>$"{Word} · {Time}";
    }

    private static Brush LyricBadgeFill(string label)
    {
        if(label=="已删除")return Ui.Brush(Microsoft.UI.ColorHelper.FromArgb(32,217,79,110));
        var colors=label=="缺词"?(0xE4C144u,0xD8B54Du):
            label.Contains("逐字",StringComparison.Ordinal)?(0x3DB88Au,0x80CAA1u):
            label.Contains("逐行",StringComparison.Ordinal)?(0x5D99E2u,0x9784DEu):
            label=="纯音乐"?(0xE99D57u,0xE08596u):
            label=="译文"?(0x58BBD9u,0x86CCDFu):(0x9B9EAAu,0xBCBFCBu);
        return new LinearGradientBrush
        {
            StartPoint=new(0,0),EndPoint=new(1,1),
            GradientStops=
            {
                new GradientStop{Color=AccentTheme.Color(colors.Item1,38)},
                new GradientStop{Offset=1,Color=AccentTheme.Color(colors.Item2,29)}
            }
        };
    }

    private sealed record CandidateRow(string Score,string Grade,string Title,string Subtitle,string Format,bool HasTranslation)
    {
        public string Primary=>Grade=="已标错"?Grade:Score;
        public double PrimarySize=>Grade=="已标错"?12:16;
        public string Secondary=>Grade=="已标错"?Score:Grade;
        public Brush BadgeFill=>LyricBadgeFill(Format);
        public Brush TranslationBadgeFill=>LyricBadgeFill("译文");
        public Visibility TranslationBadgeVisibility=>HasTranslation?Visibility.Visible:Visibility.Collapsed;
        public string AccessibleName=>string.Join(" · ",new[]{Score,Grade,Title,Subtitle,Format,HasTranslation?"有译文":""}
            .Where(part=>part.Length>0));
    }
}
