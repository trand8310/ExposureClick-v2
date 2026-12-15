namespace MainClient.Services
{
    internal static class RuntimeOptions
    {
        internal static int Read(string name, int fallback, int maximum)
        {
            int value;
            return int.TryParse(System.Configuration.ConfigurationManager.AppSettings[name], out value) && value > 0 && value <= maximum ? value : fallback;
        }
    }
}
