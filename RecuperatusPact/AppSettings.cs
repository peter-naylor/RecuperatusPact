namespace RecuperatusPact
{
    /// <summary>
    /// General application settings, bound from the "App" section
    /// of appsettings.json.
    /// </summary>
    public class AppSettings
    {
        /// <summary>
        /// Absolute base URL of the application, e.g. https://recuperatus.com
        /// Used by background workers to build links inside outbound emails.
        /// </summary>
        public string BaseUrl { get; set; } = "https://recuperatus.com";
    }
}
