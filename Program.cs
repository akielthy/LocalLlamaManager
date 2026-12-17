namespace LocalLlamaManager;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var server = new LocalServer();
        if (args is ["--start-server"])
        {
            try { server.Start(); }
            catch { Environment.ExitCode = 1; }
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new ManagerWindow(server));
    }
}
