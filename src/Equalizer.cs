using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NaPovtore;

// Index 0 is the broadband preamp. The other ten values are octave bands in dB.
// Keep the edited curve independent of factory presets, including after a restart.
internal sealed class EqProfile
{
    internal static readonly string[] Labels = ["PRE", "31", "63", "125", "250", "500", "1K", "2K", "4K", "8K", "16K"];
    internal static readonly (string Name, double[] Gains)[] Factory = [
        ("FLAT",       new double[11]),
        (Surround,     new double[11]),
        ("BASS BOOST", [-6, 5, 5.5, 4, 2, 0, -.5, 0, 0, .5, 1]),
        ("VOCAL",      [-4, -3, -2, -1, -.5, 1, 2, 3.5, 2, 1, 0]),
        ("ROCK",       [-5, 3, 4, 2, -1, -2, 0, 2.5, 4, 3, 1]),
        ("NIGHT",      [-2, -5, -4, -2, -1, 0, 1, 1, 0, -2, -4])
    ];
    internal const string Surround = "SURROUND";
    internal const int DefaultSpace = 60;
    internal const string User = "CUSTOM";
    public string Preset { get; set; } = "FLAT";
    public bool Enabled { get; set; } = true;
    public double[] Custom { get; set; } = new double[11];
    internal double[] Gains => Preset==User ? Custom : Factory.First(x=>x.Name==Preset).Gains;
    public int Space { get; set; } = DefaultSpace;
    internal int ActiveSpace => Enabled && Preset==Surround ? Space : 0;
    internal bool Processing => Enabled && (ActiveSpace>0 || Gains.Any(db=>db!=0));

    internal static EqProfile Read(string file)
    {
        if (!File.Exists(file)) return new();
        var profile=RustCore.ReadEqualizer(File.ReadAllText(file));
        if (profile==null || (profile.Preset!=User && !Factory.Any(x=>x.Name==profile.Preset))) return new();
        return profile;
    }
}

public partial class MainWindow
{
    readonly DispatcherTimer eqSaveTimer=new(){Interval=TimeSpan.FromMilliseconds(450)};
    readonly Slider[] eqSliders=new Slider[11];
    readonly TextBlock[] eqValues=new TextBlock[11];
    EqProfile eq=new();
    bool eqUpdating, eqDirty;
    string EqPath => Path.Combine(folder,"equalizer.json");

    void InitializeEqualizer()
    {
        try { eq=EqProfile.Read(EqPath); }
        catch (Exception ex) when (StorageError(ex)) { eq=new(); }
        eqSaveTimer.Tick+=(_,_)=>SaveEq();
        // Saved audio processing must work before the editor is ever opened.
        SpaceSlider.Value=eq.Space;
        SpaceSlider.ValueChanged+=(_,_)=>{
            eq.Space=(int)SpaceSlider.Value;
            SpaceValue.Text=eq.Space+"%";
            ApplyProcessing();
        };
        widget.SetEqualizer(eq.Processing ? eq.Gains : null,eq.ActiveSpace);
    }

    void CreateEqControls()
    {
        foreach (var name in EqProfile.Factory.Select(p=>p.Name).Append(EqProfile.User))
        {
            var preset=new Button { Content=name, Margin=new Thickness(2,0,2,0), BorderThickness=new Thickness(1),
                FontSize=12, FontWeight=FontWeights.SemiBold };
            preset.SetResourceReference(FontFamilyProperty,"DisplayFace");
            preset.SetResourceReference(BorderBrushProperty,"Line");
            preset.Click+=(_,_)=>{eq.Preset=name; ApplyEq();};
            EqPresets.Children.Add(preset);
        }
        for (int i=0;i<eqSliders.Length;i++) AddFader(i);
        ShowEqValues(eq.Gains);
    }

    void AddFader(int index)
    {
        string label=EqProfile.Labels[index];
        string name=index==0 ? "Предусиление" : label.EndsWith('K') ? label[..^1]+" кГц" : label+" Гц";
        var column=new Grid();
        if (index==0) EqPreamp.Children.Add(column);
        else EqBands.Children.Add(column);
        var slider=eqSliders[index]=new Slider { Style=(Style)EqOverlay.FindResource("EqFader"),
            Margin=new Thickness(0,38,0,38), ToolTip=name+"  ·  Двойной щелчок — 0 дБ" };
        AutomationProperties.SetName(slider,name);
        column.Children.Add(slider);
        TextBlock Caption(VerticalAlignment edge,string text)
        {
            var block=new TextBlock {Text=text, HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=edge, Margin=new Thickness(0,10,0,10), FontSize=13, FontWeight=FontWeights.SemiBold};
            block.SetResourceReference(TextBlock.FontFamilyProperty,"DataFace");
            block.SetResourceReference(TextBlock.ForegroundProperty,"Neutral");
            column.Children.Add(block);
            return block;
        }
        eqValues[index]=Caption(VerticalAlignment.Top,"");
        Caption(VerticalAlignment.Bottom,label);
        slider.PreviewMouseDoubleClick+=(_,e)=>{
            if (e.ChangedButton!=MouseButton.Left) return;
            e.Handled=true;
            slider.Value=0;
        };
        slider.PreviewMouseWheel+=(_,e)=>{
            slider.Value=Math.Clamp(slider.Value+Math.Sign(e.Delta)*.5,-12,12);
            e.Handled=true;
        };
        slider.ValueChanged+=(_,e)=>{
            if (eqUpdating) return;
            if (eq.Preset!=EqProfile.User)
            {
                eq.Custom=(double[])eq.Gains.Clone();
                eq.Preset=EqProfile.User;
            }
            eq.Custom[index]=e.NewValue;
            ApplyEq();
        };
    }

    void ApplyEq()
    {
        ShowEqValues(eq.Gains);
        if (EqOverlay.IsVisible) PaintEq();
        ApplyProcessing();
    }

    void ApplyProcessing()
    {
        source?.SetSpace(eq.ActiveSpace);
        widget.SetEqualizer(eq.Processing ? eq.Gains : null,eq.ActiveSpace);
        UpdateEqStatus();
        eqDirty=true;
        eqSaveTimer.Stop();
        eqSaveTimer.Start();
    }

    void ShowEqValues(double[] gains)
    {
        eqUpdating=true;
        for (int i=0;i<gains.Length;i++)
        {
            if (eqValues[i].Tag is double shown && shown==gains[i] && eqSliders[i].Value==shown) continue;
            eqSliders[i].Value=gains[i];
            eqValues[i].Text=gains[i].ToString("+0.#;-0.#;0",CultureInfo.InvariantCulture);
            eqValues[i].Tag=gains[i];
        }
        eqUpdating=false;
    }

    void PaintEq()
    {
        foreach (Button b in EqPresets.Children)
        {
            bool selected=(string)b.Content==eq.Preset;
            b.Background=Paint(selected ? "Accent" : "Raised");
            b.Foreground=Paint(selected ? "PlayInk" : "Neutral");
            b.BorderBrush=Paint(selected ? "Accent" : "SoftLine");
        }
        var gains=eq.Gains;
        for (int i=0;i<gains.Length;i++)
            eqValues[i].Foreground=Paint(gains[i]==0 ? "Quiet" : "Accent");
        EqPower.Content=eq.Enabled ? "●  ON" : "○  OFF";
        EqPower.Background=Paint(eq.Enabled ? "Accent" : "Raised");
        EqPower.Foreground=Paint(eq.Enabled ? "PlayInk" : "Text");
        EqPower.BorderBrush=Paint(eq.Enabled ? "Accent" : "Line");
        bool spatial=eq.Preset==EqProfile.Surround;
        EqSpace.Visibility=spatial ? Visibility.Visible : Visibility.Collapsed;
        EqHint.Visibility=spatial ? Visibility.Collapsed : Visibility.Visible;
        EqReset.ToolTip=spatial ? "Сбросить SPACE до 60%" : "Сбросить пользовательскую настройку до 0 дБ";
        SpaceValue.Text=eq.Space+"%";
        EqBoard.Opacity=EqSpace.Opacity=eq.Enabled ? 1 : .58;
        EqGraph.Set(gains,Paint("Accent"),Paint("SoftLine"),Paint("Line"));
        EqMeter.Ink=Paint("Positive");
    }

    void UpdateEqStatus()
    {
        bool local=current?.FilePath!=null;
        bool spatial=eq.ActiveSpace>0 && source?.SupportsSurround==true;
        EqButton.Foreground=Paint((local ? spatial : eq.Processing && !widget.EqUnavailable) ? "Accent" : "Quiet");
        if (!EqOverlay.IsVisible) return;
        EqSource.Text=local ? "LOCAL  /  FX" : "SOUNDCLOUD  /  EQ";
        EqStatus.Text=local ? spatial ? "LIVE" : eq.ActiveSpace>0 && source!=null ? "FX UNAVAILABLE" : "BYPASS" :
            !eq.Enabled ? "BYPASS" : !eq.Processing ? "FLAT" : widget.EqUnavailable ? "EQ UNAVAILABLE" :
            !widget.Playing ? "STANDBY" : widget.EqActive ? "LIVE" : "SYNC";
        EqStatus.Foreground=Paint(EqStatus.Text switch { "LIVE"=>"Positive", "EQ UNAVAILABLE" or "FX UNAVAILABLE"=>"Alert", _=>"Quiet" });
    }

    void ResetSpace(object sender,MouseButtonEventArgs e)
    {
        if (e.ChangedButton!=MouseButton.Left) return;
        SpaceSlider.Value=EqProfile.DefaultSpace;
        e.Handled=true;
    }

    void SwitchEq(object sender,RoutedEventArgs e) { eq.Enabled=!eq.Enabled; ApplyEq(); }
    void ResetEq(object sender,RoutedEventArgs e)
    {
        if (eq.Preset==EqProfile.Surround) { SpaceSlider.Value=EqProfile.DefaultSpace; return; }
        eq.Preset=EqProfile.User;
        Array.Clear(eq.Custom);
        ApplyEq();
    }
    void ToggleEqualizer(object sender,RoutedEventArgs e)
    {
        if (EqOverlay.IsVisible) { HideEq(); return; }
        CloseHeaderPopups();
        if (EqPresets.Children.Count==0) CreateEqControls();
        EqOverlay.Visibility=Visibility.Visible;
        EqMeter.Show(null);
        PaintEq();
        UpdateEqStatus();
        UpdateMotion();
        EqPower.Focus();
        Reveal(EqPanel);
    }
    void DismissEq(object sender,MouseButtonEventArgs e) { e.Handled=true; HideEq(); }
    void HideEq()
    {
        EqOverlay.Visibility=Visibility.Collapsed;
        SaveEq();
        UpdateMotion();
        EqButton.Focus();
    }
    void SaveEq()
    {
        eqSaveTimer.Stop();
        if (!eqDirty) return;
        try
        {
            RustCore.SaveJson(EqPath,eq);
            eqDirty=false;
        }
        catch (Exception ex) when (StorageError(ex))
        {
            if (!closed) Notify("Не удалось сохранить настройки эквалайзера.");
        }
    }
}
