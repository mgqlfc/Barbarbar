namespace LumiBar;

// Use the city's local evening for each date. Truncated phase angle from
// Meeus, Astronomical Algorithms ch. 48. Units are degrees and days.
internal readonly record struct DailyMoon(double Illumination,bool Waxing,string Name)
{
    internal string Trend=>Name is "新月" or "满月"?Name:Waxing?"渐盈":"渐亏";

    internal static DailyMoon ForDate(DateTime date,TimeZoneInfo? zone)
    {
        var evening=DateTime.SpecifyKind(date.Date.AddHours(20),DateTimeKind.Unspecified);
        return At(new DateTimeOffset(evening,zone?.GetUtcOffset(evening)??TimeSpan.Zero));
    }

    internal static DailyMoon At(DateTimeOffset instant)
    {
        static double Sin(double degrees)=>Math.Sin(degrees*Math.PI/180);
        var days=(instant-DateTimeOffset.UnixEpoch).TotalDays-10957.5; // J2000.0
        var d=297.8501921+12.19074912*days;
        var solar=357.5291092+.98560028*days;
        var lunar=134.9633964+13.06499295*days;
        var phase=180-d-6.289*Sin(lunar)+2.1*Sin(solar)-1.274*Sin(2*d-lunar)
            -.658*Sin(2*d)-.214*Sin(2*lunar)-.110*Sin(d);
        var angle=((180-phase)%360+360)%360;
        var fraction=(1+Math.Cos(phase*Math.PI/180))/2;
        var name=angle switch
        {
            <6 or >=354=>"新月", <84=>"蛾眉月", <96=>"上弦月", <174=>"盈凸月",
            <186=>"满月", <264=>"亏凸月", <276=>"下弦月", _=>"残月"
        };
        return new(fraction,angle<180,name);
    }
}
