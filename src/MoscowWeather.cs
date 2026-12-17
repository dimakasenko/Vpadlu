using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Navigation;
using System.Windows.Threading;

namespace NaPovtore;

internal static class MoscowWeather
{
    // Fixed city centre. Neither the device location nor player data is sent.
    const string Place="latitude=55.7558&longitude=37.6173&timeformat=unixtime&timezone=Europe%2FMoscow";
    const string Current="https://api.open-meteo.com/v1/forecast?"+Place+"&current=temperature_2m,weather_code&forecast_days=1";
    const string Ensemble="https://ensemble-api.open-meteo.com/v1/ensemble?"+Place+"&models=icon_seamless&hourly=rain,snowfall&forecast_hours=3";
    static readonly HttpClient Client=new() { Timeout=TimeSpan.FromSeconds(10), MaxResponseContentBufferSize=128*1024 };
    internal record Conditions(int Degrees,string Description,DateTimeOffset Time);
    internal record Chances(int Snow,int Rain,DateTimeOffset Until);
    internal static DateTimeOffset EndOfHour(DateTimeOffset now) =>
        DateTimeOffset.FromUnixTimeSeconds((now.ToUnixTimeSeconds()/3600+1)*3600).ToOffset(TimeSpan.FromHours(3));

    internal static Conditions? ParseCurrent(byte[] data,DateTimeOffset now)
    {
        if (RustCore.Weather(data,now,false) is not {} report) return null;
        var measured=DateTimeOffset.FromUnixTimeSeconds(report.Time).ToOffset(TimeSpan.FromHours(3));
        string description=report.Second switch
        {
                0 or 1 => "晴れ", 2 or 3 => "曇り", 45 or 48 => "霧",
                >=51 and <=55 => "霧雨", 56 or 57 or 66 or 67 => "着氷性雨",
                61 or 63 or 80 or 81 => "雨", 65 or 82 => "大雨",
                71 or 73 or 77 or 85 => "雪", 75 or 86 => "大雪",
                >=95 and <=99 => "雷雨", _ => ""
        };
        return new(report.First,description,measured);
    }

    internal static Chances? ParseChances(byte[] data,DateTimeOffset now)
    {
        if (RustCore.Weather(data,now,true) is not {} report) return null;
        return new(report.First,report.Second,DateTimeOffset.FromUnixTimeSeconds(report.Time).ToOffset(TimeSpan.FromHours(3)));
    }

    static async Task<T?> Fetch<T>(string url,Func<byte[],DateTimeOffset,T?> parse,CancellationToken token) where T:class
    {
        try
        {
            byte[] data=await Client.GetByteArrayAsync(url,token).ConfigureAwait(false);
            return parse(data,DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
            InvalidOperationException or KeyNotFoundException or ArgumentOutOfRangeException) { return null; }
    }

    internal static async Task<(Conditions? Now, Chances? Forecast)> Read(CancellationToken token)
    {
        var current=Fetch(Current,ParseCurrent,token);
        var odds=Fetch(Ensemble,ParseChances,token);
        await Task.WhenAll(current,odds).ConfigureAwait(false);
        return (await current,await odds);
    }
}

public partial class MainWindow
{
    readonly DispatcherTimer weatherTimer=new(DispatcherPriority.Background);
    readonly CancellationTokenSource weatherStop=new();
    DateTimeOffset nextWeather;
    bool weatherBusy;

    internal void InitializeWeather()
    {
        weatherTimer.Tick+=(_,_)=>ScheduleWeather();
        WeatherCell.IsVisibleChanged+=(_,_)=>ScheduleWeather();
        StateChanged+=(_,_)=>ScheduleWeather();
        Activated+=(_,_)=>ScheduleWeather();
        Closed+=(_,_)=>{weatherTimer.Stop();weatherStop.Cancel();weatherStop.Dispose();};
        ScheduleWeather();
    }

    async void ScheduleWeather()
    {
        weatherTimer.Stop();
        if (closed || weatherBusy || !WeatherCell.IsVisible || WindowState==WindowState.Minimized) return;
        if (DateTimeOffset.UtcNow>=nextWeather)
        {
            weatherBusy=true;
            var result=await MoscowWeather.Read(weatherStop.Token);
            weatherBusy=false;
            if (closed) return;
            ShowWeather(result.Now,result.Forecast);
        }
        if (WeatherCell.IsVisible && WindowState!=WindowState.Minimized)
        {
            weatherTimer.Interval=TimeSpan.FromSeconds(Math.Max(1,(nextWeather-DateTimeOffset.UtcNow).TotalSeconds));
            weatherTimer.Start();
        }
    }

    internal void ShowWeather(MoscowWeather.Conditions? current,MoscowWeather.Chances? forecast)
    {
        var now=DateTimeOffset.UtcNow;
        nextWeather=MoscowWeather.EndOfHour(now).AddSeconds(2);
        if ((current==null || forecast==null) && nextWeather>now.AddMinutes(5)) nextWeather=now.AddMinutes(5);
        MoscowTemperature.Text=current==null ? "—°C" : $"{current.Degrees:+0;-0;0}°C";
        MoscowCondition.Text=current?.Description ?? "";
        WeatherCell.ToolTip=current==null ? "Москва · погода недоступна" : $"Москва · {current.Time:HH:mm} МСК · Open-Meteo";
        SnowChance.Text=forecast==null ? "—%" : $"{forecast.Snow}%";
        RainChance.Text=forecast==null ? "—%" : $"{forecast.Rain}%";
        RainCell.ToolTip=SnowCell.ToolTip=forecast==null ? "Москва · прогноз недоступен" :
            $"Москва · {forecast.Until.AddHours(-1):HH:mm}–{forecast.Until:HH:mm} МСК\nСнег {forecast.Snow}%   /   Дождь {forecast.Rain}%\nОценка по прогнозам ICON · Open-Meteo";
    }

    void OpenWeatherSource(object sender,RequestNavigateEventArgs args)
    {
        args.Handled=true;
        try { Process.Start(new ProcessStartInfo("https://open-meteo.com/"){UseShellExecute=true}); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
