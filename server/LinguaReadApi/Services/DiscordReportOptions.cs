namespace LinguaReadApi.Services
{
    public class DiscordReportOptions
    {
        public bool Enabled { get; set; } = false;
        public bool DryRun { get; set; } = false;
        public int PollIntervalMinutes { get; set; } = 30;
        public string[] AllowedReportRelayHosts { get; set; } = [];
    }
}
