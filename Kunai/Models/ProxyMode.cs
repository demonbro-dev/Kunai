namespace Kunai.Models
{
    /// <summary>
    /// How outbound requests pick their proxy.
    /// Values are persisted, so keep the numbering stable.
    /// </summary>
    public enum ProxyMode
    {
        /// <summary>Direct connection, no proxy at all.</summary>
        None = 0,

        /// <summary>Use whatever WinINet / the OS has configured.</summary>
        System = 1,

        /// <summary>Use the explicit HTTP proxy in <see cref="AppSettings.ProxyAddress"/>.</summary>
        Custom = 2,
    }
}
