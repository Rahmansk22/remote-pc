namespace RemotePc.Agent;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var startMinimized = args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
        Application.Run(new MainForm(startMinimized));
    }
}
