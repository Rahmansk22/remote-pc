namespace RemotePc.Agent.Services;

public static class SystemStatusFormatter
{
    public static string FormatBattery(int? batteryPercent) =>
        batteryPercent is >= 0 and <= 100
            ? $"{batteryPercent.Value}%"
            : "Not available";
}
