using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace NaPovtore;

public partial class MainWindow
{
    bool covered;
    internal bool VisualsSuspended => covered || WindowState==WindowState.Minimized;
    readonly DispatcherTimer coverageCheck=new(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(1)};

    [StructLayout(LayoutKind.Sequential)]
    struct Bounds { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint window,int index);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint window,int attribute,out Bounds bounds,int size);

    // A fullscreen game or maximized browser often hides the entire player
    // without minimizing it. Never freeze a visible second-monitor window.
    static bool BehindWindow(nint player,nint foreground)
    {
        const int ExtendedFrameBounds=9, ExStyle=-20, Transparent=0x20, Layered=0x80000;
        if (foreground==0 || foreground==player || (GetWindowLongW(foreground,ExStyle)&(Transparent|Layered))!=0) return false;
        return DwmGetWindowAttribute(player,ExtendedFrameBounds,out var a,16)==0 &&
               DwmGetWindowAttribute(foreground,ExtendedFrameBounds,out var b,16)==0 &&
               a.Right>a.Left && a.Bottom>a.Top && b.Left<=a.Left && b.Top<=a.Top && b.Right>=a.Right && b.Bottom>=a.Bottom;
    }

    void CheckCoverage()
    {
        // Off-screen test windows supply coverage explicitly. The user's
        // foreground application must not affect headless render tests.
        bool watch=!testing && !closed && IsVisible && !IsActive && !Topmost && WindowState!=WindowState.Minimized;
        coverageCheck.IsEnabled=watch;
        SetCovered(watch && BehindWindow(new WindowInteropHelper(this).Handle,GetForegroundWindow()));
    }

    internal void SetCovered(bool value)
    {
        if (value==covered || closed) return;
        covered=value;
        widget.UpdateVisibility();
        UpdateMotion();
        UpdateLyrics();
        UpdateClock();
    }
    internal double Speed { get; private set; }=1;
    static string FormatSpeed(double speed) => speed.ToString("0.##",CultureInfo.InvariantCulture)+"×";

    void InitializeWindowControls()
    {
        coverageCheck.Tick+=(_,_)=>CheckCoverage();
        Activated+=(_,_)=>CheckCoverage();
        Deactivated+=(_,_)=>CheckCoverage();
        StateChanged+=(_,_)=>CheckCoverage();
        Closed+=(_,_)=>coverageCheck.Stop();
        TitleBar.SizeChanged+=(_,e)=>SizeHeader(e.NewSize.Width);
        SizeHeader(Width);
        StateChanged+=(_,_)=>{
            bool full=WindowState==WindowState.Maximized;
            MaxSymbol.Data=Geometry.Parse(full ? "M1,4 H10 V13 H1 Z M4,4 V1 H13 V10 H10" : "M1,1 H12 V12 H1 Z");
            MaxButton.SetResourceReference(ToolTipProperty,full ? "RestoreTip" : "MaximizeTip");
            WindowFrame.Margin=full ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        };
        Root.SizeChanged+=(_,_)=>{if(SpeedPicker.IsVisible) PositionSpeed();};
        Deactivated+=(_,_)=>{if(SpeedPicker.IsVisible) SpeedPicker.Visibility=Visibility.Collapsed;};
    }

    void SizeHeader(double width)
    {
        HeaderTabs.Width=Math.Clamp(width-490,304,400);
        TitleBar.Resources["TopToolWidth"]=Math.Round(Math.Clamp((width-724)/4,42,62));
    }

    void CloseHeaderPopups()
    {
        if (LyricPage.IsVisible) HideLyrics();
        if (EqOverlay.IsVisible) HideEq();
        if (ThemePicker.IsVisible) HideThemes();
        if (SpeedPicker.IsVisible) HideSpeed();
    }

    void MinimizeWindow(object sender,RoutedEventArgs args) => SystemCommands.MinimizeWindow(this);
    void CloseWindow(object sender,RoutedEventArgs args) => Close();
    void ResizeWindow(object sender,RoutedEventArgs args)
    {
        if (WindowState==WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    void PositionSpeed()
    {
        var anchor=SpeedButton.TranslatePoint(new Point(SpeedButton.ActualWidth*.5,0), Root);
        SpeedPanel.Margin=new Thickness(Math.Clamp(anchor.X-SpeedPanel.Width*.5,8,Root.ActualWidth-SpeedPanel.Width-18),0,0,Math.Max(0,Root.ActualHeight-anchor.Y+9));
    }
    void ToggleSpeed(object sender, RoutedEventArgs args)
    {
        if (SpeedPicker.IsVisible) { HideSpeed(); return; }
        if (SpeedChoices.Children.Count==0)
        {
            foreach (var rate in new[]{.5,.75,.9,1,1.1,1.25,1.5,1.75,2})
            {
                var button=new Button { Tag=rate, Content=FormatSpeed(rate), Height=35, Margin=new Thickness(2) };
                button.SetResourceReference(FontFamilyProperty,"DataFace");
                button.Click+=(_,_)=>{ HideSpeed(); SetSpeed(rate); };
                SpeedChoices.Children.Add(button);
            }
        }
        SpeedPicker.Visibility=Visibility.Visible;
        PositionSpeed();
        foreach(Button button in SpeedChoices.Children)
        {
            bool selected=(double)button.Tag==Speed;
            button.Background=Paint(selected ? "Accent" : "Raised");
            button.Foreground=Paint(selected ? "PlayInk" : "Text");
            if (selected) button.Focus();
        }
        Reveal(SpeedPanel);
    }

    void DismissSpeed(object sender,MouseButtonEventArgs e) { e.Handled=true; HideSpeed(); }
    void HideSpeed()
    {
        SpeedPicker.Visibility=Visibility.Collapsed;
        SpeedButton.Focus();
    }

    void SetSpeed(double speed)
    {
        try { source?.SetSpeed(speed); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException)
        {
            Notify(eva ? "再生速度を変更できません" : "Для этого файла изменение скорости недоступно.");
            return;
        }
        Speed=speed;
        widget.SetSpeed(speed);
        PublishPosition();
        SpeedValue.Text=FormatSpeed(speed);
        SpeedValue.Visibility=speed==1 ? Visibility.Collapsed : Visibility.Visible;
    }
}
