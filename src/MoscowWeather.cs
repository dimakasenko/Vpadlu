using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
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

    internal static Conditions? ParseCurrent(JsonElement root,DateTimeOffset now)
    {
        if (!root.TryGetProperty("current",out var data) ||
            !data.TryGetProperty("time",out var stamp) || !stamp.TryGetInt64(out long time) ||
            !data.TryGetProperty("temperature_2m",out var temp) || temp.ValueKind!=JsonValueKind.Number ||
            !temp.TryGetDouble(out double degrees) || degrees is < -80 or > 65) return null;
        var measured=DateTimeOffset.FromUnixTimeSeconds(time).ToOffset(TimeSpan.FromHours(3));
        if (measured<now.AddMinutes(-90) || measured>now.AddMinutes(15)) return null;
        string description=data.TryGetProperty("weather_code",out var code) && code.ValueKind==JsonValueKind.Number && code.TryGetInt32(out int wmo)
            ? wmo switch
            {
                0 or 1 => "晴れ", 2 or 3 => "曇り", 45 or 48 => "霧",
                >=51 and <=55 => "霧雨", 56 or 57 or 66 or 67 => "着氷性雨",
                61 or 63 or 80 or 81 => "雨", 65 or 82 => "大雨",
                71 or 73 or 77 or 85 => "雪", 75 or 86 => "大雪",
                >=95 and <=99 => "雷雨", _ => ""
            } : "";
        return new((int)Math.Round(degrees,MidpointRounding.AwayFromZero),description,measured);
    }

    internal static Chances? ParseChances(JsonElement root,DateTimeOffset now)
    {
        // Accumulations are labelled by the END of the preceding hour.
        var until=EndOfHour(now);
        var hourly=root.GetProperty("hourly");
        int index=Array.FindIndex(hourly.GetProperty("time").Deserialize<long[]>() ?? [],
            t=>t==until.ToUnixTimeSeconds());
        if (index<0) return null;
        int valid=0,snow=0,rain=0;
        foreach (var column in hourly.EnumerateObject())
        {
            if (column.Name!="rain" && !column.Name.StartsWith("rain_member",StringComparison.Ordinal)) continue;
            if (!hourly.TryGetProperty("snowfall"+column.Name[4..],out var flakes)) continue;
            static decimal? Amount(JsonElement values,int i) =>
                values.ValueKind==JsonValueKind.Array && i<values.GetArrayLength() &&
                values[i].ValueKind==JsonValueKind.Number && values[i].TryGetDecimal(out var n) && n>=0 ? n : null;
            if (Amount(column.Value,index) is not decimal mm || Amount(flakes,index) is not decimal cm) continue;
            valid++;
            // Count each type separately. Mixed precipitation can contribute to both.
            if (mm>=.1m) rain++;
            if (cm>=.07m) snow++;
        }
        int Percent(int hits) => (int)Math.Round(hits*100d/valid,MidpointRounding.AwayFromZero);
        return valid>=20 ? new(Percent(snow),Percent(rain),until) : null;
    }

    static async Task<T?> Fetch<T>(string url,Func<JsonElement,DateTimeOffset,T?> parse,CancellationToken token) where T:class
    {
        try
        {
            byte[] data=await Client.GetByteArrayAsync(url,token).ConfigureAwait(false);
            using var doc=JsonDocument.Parse(data);
            return parse(doc.RootElement,DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or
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
