namespace Kunai.Models
{
    /// <summary>
    /// Where the task search box lives. The order matches the choices in the settings drop-down.
    /// </summary>
    public enum SearchBoxPlacement
    {
        /// <summary>In the toolbar of the task pages, next to the buttons (the original spot).</summary>
        InPage = 0,

        /// <summary>Centred in the window's title bar, shared by the task pages.</summary>
        TitleBar = 1,
    }
}
