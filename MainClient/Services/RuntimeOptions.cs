namespace MainClient.Services
{
    internal static class RuntimeOptions
    {
        internal const int DefaultMaxActivePages = 500;
        internal const int MaxPagesPerProcess = 20;

        internal static int Read(string name, int fallback, int maximum)
        {
            int value;
            return int.TryParse(System.Configuration.ConfigurationManager.AppSettings[name], out value) && value > 0 && value <= maximum ? value : fallback;
        }
    }
}
