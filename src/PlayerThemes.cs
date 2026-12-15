using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NaPovtore;

public partial class MainWindow
{
    enum PlayerTheme { EvaOriginal, Modern, Mono }
    PlayerTheme theme=PlayerTheme.EvaOriginal;
    bool modern => theme==PlayerTheme.Modern;
    bool original => theme==PlayerTheme.EvaOriginal;
    bool eva => theme is PlayerTheme.EvaOriginal or PlayerTheme.Modern or PlayerTheme.Mono;
    readonly int[] glowLevels=[50,50,50];
    Color monoColor=Color.FromRgb(250,250,250);
    Color previewColor;
    // Independent values in PlayerTheme order. Old profiles have only the theme and HEX lines.
    static int DefaultGrain(PlayerTheme style) => style==PlayerTheme.EvaOriginal ? 0 : 50;
    readonly int[] grainLevels=Enum.GetValues<PlayerTheme>().Select(DefaultGrain).ToArray();
    string SettingsFile => Path.Combine(folder,"appearance.txt");
    static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    internal static bool TryHex(string text,out Color color)
    {
        color=default;
        string hex=text.Trim();
        if (hex.StartsWith('#')) hex=hex[1..];
        if (hex.Length==3) hex=$"{hex[0]}{hex[0]}{hex[1]}{hex[1]}{hex[2]}{hex[2]}";
        if (hex.Length!=6 || !uint.TryParse(hex,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out uint rgb)) return false;
        color=Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
        return true;
    }

    void ReadAppearance()
    {
        try
        {
            var settings=File.ReadAllLines(SettingsFile);
            theme=settings.FirstOrDefault() switch {
                "Classic" or "Modern" => PlayerTheme.Modern,
                "Mono" => PlayerTheme.Mono,
                _ => PlayerTheme.EvaOriginal
            };
            if (settings.Length>1 && TryHex(settings[1],out var saved)) monoColor=saved;
            void ReadLevels(int line,int[] target)
            {
                if (line>=settings.Length) return;
                var levels=settings[line].Split(',');
                for (int i=0;i<Math.Min(levels.Length,target.Length);i++)
                    if (int.TryParse(levels[i],out int amount) && amount is >=0 and <=100) target[i]=amount;
            }
            ReadLevels(2,grainLevels);
            ReadLevels(3,glowLevels);
        }
        catch (Exception ex) when (StorageError(ex)) { }
        previewColor=monoColor;
    }

    void SaveAppearance()
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllLines(SettingsFile,[theme.ToString(),Hex(monoColor),string.Join(",",grainLevels),string.Join(",",glowLevels)]);
        }
        catch (Exception ex) when (StorageError(ex)) { Notify("Не удалось сохранить оформление."); }
    }

    void UpdateGrainMotion() =>
        TerminalFx.AnimateGrain(GrainOffset,GrainSlider.Value>0 && IsVisible && Motion);

    void ApplyGrain()
    {
        double amount=GrainSlider.Value;
        GrainValue.Text=$"{amount:0}%";
        Film.Opacity=amount/100;
        Film.Visibility=amount>0 ? Visibility.Visible : Visibility.Collapsed;
        FilmLayer.Visibility=original && amount==0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateGrainMotion();
    }

    void ChangeGrain(object sender,RoutedPropertyChangedEventArgs<double> e) => ApplyGrain();
    void StepFx(object sender,MouseWheelEventArgs e)
    {
        var slider=(Slider)sender;
        slider.Value=Math.Clamp(slider.Value+Math.Sign(e.Delta),0,100);
        e.Handled=true;
    }
    void ResetFx(object sender,MouseButtonEventArgs e)
    {
        if (e.ChangedButton!=MouseButton.Left) return;
        ((Slider)sender).Value=sender==GlowSlider ? 50 : DefaultGrain(theme);
        e.Handled=true;
    }
    bool CommitFx()
    {
        int level=(int)GrainSlider.Value;
        int glow=(int)GlowSlider.Value;
        if (grainLevels[(int)theme]==level && glowLevels[(int)theme]==glow) return false;
        grainLevels[(int)theme]=level;
        glowLevels[(int)theme]=glow;
        return true;
    }

    // Keep the requested colour exact. Choose the backing surface by contrast,
    // so both black and white remain usable accents.
    static void SetMonoBrushes(ResourceDictionary palette,Color accent)
    {
        static double Linear(byte channel)
        {
            double c=channel/255d;
            return c<=.04045 ? c/12.92 : Math.Pow((c+.055)/1.055,2.4);
        }
        double luminance=.2126*Linear(accent.R)+.7152*Linear(accent.G)+.0722*Linear(accent.B);
        bool dark=luminance>=.179;
        Color paper=dark ? Color.FromRgb(9,9,9) : Color.FromRgb(250,250,250);
        Color ink=dark ? Color.FromRgb(250,250,250) : Color.FromRgb(10,10,10);
        Color Tone(double amount,Color? target=null)
        {
            var c=target??ink;
            byte Mix(byte start,byte end)=>(byte)Math.Round(start+(end-start)*amount);
            return Color.FromRgb(Mix(paper.R,c.R),Mix(paper.G,c.G),Mix(paper.B,c.B));
        }
        void Set(Color value,params string[] keys)
        {
            var brush=new SolidColorBrush(value);
            brush.Freeze();
            foreach (var key in keys) palette[key]=brush;
        }
        Set(accent,"Accent","Highlighted","Positive","NavActive","LogoInk","Liked","SourceActive","RouteEdge","Packet","HubText","SeriesMid","ClockDigits","ClockText","ClockFrame","ClockEdge","AccentRule","Alert");
        Set(paper,"PlayInk","NavText","Ground","SourceInk","SourceActiveInk","ClockPanel","ClockWell","HubBase");
        Set(ink,"Text","Status","SourceEdge","SourcePress");
        Set(Tone(.9),"ButtonText");
        Set(Tone(.8),"Neutral","SourceFill","LevelInk","SeriesEnd");
        Set(Tone(.71),"Quiet");
        Set(Tone(.59),"Faint");
        Set(Tone(.024),"Surface","Dock","Panel");
        Set(Tone(.047),"Raised","Field");
        Set(Tone(.16),"SoftLine","Divider","RouteDark");
        Set(Tone(.26),"Line","Trough","Stroke");
        Set(Tone(.11,accent),"Tile","OnRepeat","Notice","Choice");
        Set(Tone(.17,accent),"Selected","Pressed","ClockDim");
        Set(Tone(.08,accent),"OnHover");
        Set(Color.FromArgb(25,ink.R,ink.G,ink.B),"HoverTint","SoftTint");
    }

    static DrawingBrush Stripes(Brush brush,double pitch)
    {
        var shape=Geometry.Parse($"M-6,{pitch} L0,{pitch} {pitch},0 {pitch-6},0 Z M{pitch-6},{pitch} L{pitch},{pitch} {pitch*2},0 {pitch*2-6},0 Z");
        var tile=new DrawingBrush(new GeometryDrawing(brush,null,shape)) {
            TileMode=TileMode.Tile, ViewportUnits=BrushMappingMode.Absolute, ViewboxUnits=BrushMappingMode.Absolute,
            Viewport=new Rect(0,0,pitch,pitch),Viewbox=new Rect(0,0,pitch,pitch)
        };
        tile.Freeze();
        return tile;
    }

    void ChangeGlow(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if (ThemePicker.IsVisible && Resources.MergedDictionaries[0].Contains("LabelInk")) ApplyGlow();
    }

    void ApplyGlow()
    {
        var palette=Resources.MergedDictionaries[0];
        double power=GlowSlider.Value/50;
        GlowValue.Text=$"{GlowSlider.Value:0}%";
        System.Windows.Media.Effects.DropShadowEffect? Glow(Brush brush,double radius,double opacity) =>
            power==0 ? null : TerminalFx.Glow(brush,radius*(.65+.35*power),Math.Min(1,opacity*power));
        var lit=(SolidColorBrush)Paint("ClockDigits");
        var bloom=original || power==0 ? null : new TerminalFx.Bloom(lit.Color,power);
        foreach (var clock in new[]{Digital,BigClock}) clock.SetInk(lit,Paint("ClockDim"),bloom);
        BeatAlarm.Effect=original ? null : Glow(lit,11,.8);
        var accent=Paint("Accent");
        PlayButton.Effect=Glow(accent,26,.8);
        palette["TrackGlow"]=Glow(accent,11,.72);
        palette["ThumbGlow"]=Glow(accent,10,.63);
        SeekBar.Resources["TrackGlow"]=Glow(accent,13,.92);
        SeekBar.Resources["ThumbGlow"]=Glow(accent,12,.85);
        palette["HeartGlow"]=Glow(Paint("Liked"),9,.62);
        palette["ProgressGlow"]=Glow(Paint("Positive"),10,.58);
        palette["LevelGlow"]=Glow(Paint("LevelInk"),10,.58);
        palette["ActiveGlow"]=Glow(modern ? Paint("ButtonText") : accent,10,.36);
        var soft=Glow(Paint("Text"),8,.34);
        MoscowTemperature.Effect=RainChance.Effect=SnowChance.Effect=ProgressValue.Effect=soft;
        ReadGain.Effect=Glow(accent,9,.44);
        SpeakerIcon.Effect=EvaSpeed.Effect=Glow(Paint("LabelInk"),8,.33);
        PulseTop.Effect=PulseLeft.Effect=PulseRight.Effect=original ? null : Glow(Paint("Packet"),12,.95);
        palette["LyricGlow"]=Glow(accent,12,.54);
    }

    void StyleInstruments()
    {
        var palette=Resources.MergedDictionaries[0];
        palette["LabelInk"]=Paint(modern ? "ButtonText" : "Accent");
        palette["NoteOpacity"]=modern ? .68 : 1d;
        palette["CardRim"]=new Thickness(modern ? 0 : 1);
        palette["CardRule"]=new Thickness(0,0,0,modern ? 0 : 1);
        palette["ClockRim"]=modern ? new Thickness(0,1,0,0) : new Thickness(1,8,1,1);
        palette["ClockRimBrush"]=Paint(modern ? "ClockBeam" : "ClockFrame");
        palette["SourceStroke"]=modern ? 1d : 2.5;
        palette["Hatch"]=Stripes(Paint(modern ? "Quiet" : "Accent"),10);
        palette["AlarmHatch"]=Stripes(Paint("ClockFrame"),13);
        ApplyGlow();
        foreach (var scope in new[]{FullScope,LargeScope,Meters,Traces})
            scope.SetPalette(original,modern,Paint,(FontFamily)FindResource("DataFace"));
        UpdateMotion();
    }

    void LoadPalette()
    {
        var palette=new ResourceDictionary {
            Source=new Uri($"/Vpadlu;component/Themes/{theme}.xaml",UriKind.Relative)
        };
        if (theme==PlayerTheme.Mono) SetMonoBrushes(palette,previewColor);
        var dictionaries=Resources.MergedDictionaries;
        if (dictionaries.Count==0) dictionaries.Add(palette);
        else dictionaries[0]=palette;
        EvaCheck.Visibility=original ? Visibility.Visible : Visibility.Hidden;
        ModernCheck.Visibility=theme==PlayerTheme.Modern ? Visibility.Visible : Visibility.Hidden;
        MonoCheck.Visibility=theme==PlayerTheme.Mono ? Visibility.Visible : Visibility.Hidden;
        MonoEditor.Visibility=theme==PlayerTheme.Mono ? Visibility.Visible : Visibility.Collapsed;
        Film.Background=TerminalFx.Grain;
        Vignette.Visibility=original ? Visibility.Collapsed : Visibility.Visible;
        GrainSlider.Value=grainLevels[(int)theme];
        GlowSlider.Value=glowLevels[(int)theme];
        ApplyGrain();
        StyleInstruments();
    }

    void ToggleThemePicker(object sender,RoutedEventArgs e)
    {
        if (EqOverlay.IsVisible) HideEq();
        if (SpeedPicker.IsVisible) HideSpeed();
        if (ThemePicker.IsVisible) { HideThemes(); return; }
        previewColor=monoColor;
        MonoHex.Text=Hex(monoColor);
        MonoSwatch.Background=new SolidColorBrush(monoColor);
        ThemePicker.Visibility=Visibility.Visible;
        (original ? EvaTheme : theme==PlayerTheme.Mono ? MonoTheme : ModernTheme).Focus();
        Reveal(ThemePicker);
    }

    void HideThemes(bool cancel=false)
    {
        if (cancel)
        {
            GrainSlider.Value=grainLevels[(int)theme];
            GlowSlider.Value=glowLevels[(int)theme];
        }
        bool changed=CommitFx();
        if (theme==PlayerTheme.Mono && previewColor!=monoColor)
        {
            if (cancel || !TryHex(MonoHex.Text,out _)) PreviewMono(monoColor);
            else { monoColor=previewColor; changed=true; }
        }
        if (changed) SaveAppearance();
        ThemePicker.Visibility=Visibility.Collapsed;
        ThemeButton.Focus();
    }

    void DismissThemePicker(object sender,MouseButtonEventArgs e) { e.Handled=true; HideThemes(); }

    void SelectTheme(object sender,RoutedEventArgs e)
    {
        if (sender is not Button {Tag:string tag} || !Enum.TryParse(tag,out PlayerTheme selected)) return;
        if (theme==PlayerTheme.Mono && TryHex(MonoHex.Text,out var color)) monoColor=color;
        CommitFx();
        theme=selected;
        previewColor=monoColor;
        LoadPalette();
        SaveAppearance();
        RefreshTheme();
        if (theme!=PlayerTheme.Mono) { HideThemes(); return; }
        MonoHex.Text=Hex(monoColor);
        MonoHex.Focus();
        MonoHex.SelectAll();
    }

    void PreviewMono(Color color)
    {
        if (previewColor==color) return;
        previewColor=color;
        SetMonoBrushes(Resources.MergedDictionaries[0],color);
        StyleInstruments();
        SetNav();
        UpdateButtons();
        RefreshVolumeColor();
    }

    void EditHex(object sender,TextChangedEventArgs e)
    {
        if (MonoApply==null) return;
        bool valid=TryHex(MonoHex.Text,out var color);
        MonoApply.IsEnabled=valid;
        HexHelp.SetResourceReference(TextBlock.FontFamilyProperty,"DataFace");
        HexHelp.Text=valid ? "ENTER  決定      ESC  取消" : "HEX  3桁・6桁   例  #00DDAA";
        HexHelp.SetResourceReference(TextBlock.ForegroundProperty,valid ? "Quiet" : "Alert");
        if (!valid) return;
        MonoSwatch.Background=new SolidColorBrush(color);
        if (theme==PlayerTheme.Mono && ThemePicker.IsVisible) PreviewMono(color);
    }

    void CommitHex(object sender,RoutedEventArgs e)
    {
        if (TryHex(MonoHex.Text,out var color))
        {
            PreviewMono(color);
            HideThemes();
        }
    }

    void HexKey(object sender,KeyEventArgs e)
    {
        if (e.Key!=Key.Enter) return;
        e.Handled=true;
        CommitHex(sender,e);
    }
}
