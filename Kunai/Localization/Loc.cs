using Microsoft.Windows.ApplicationModel.Resources;

namespace Kunai.Localization
{
    /// <summary>
    /// Thin wrapper over MRT Core. XAML resolves <c>x:Uid</c> automatically; this is for the
    /// strings that are produced in code (status hints, mission states, combo box items).
    /// </summary>
    public static class Loc
    {
        private static readonly ResourceLoader? Loader = TryCreateLoader();

        /// <summary>Returns the localized string, or the key itself when no resource is found.</summary>
        public static string Get(string key)
        {
            if (Loader is null)
            {
                return key;
            }

            try
            {
                var value = Loader.GetString(key);
                return string.IsNullOrEmpty(value) ? key : value;
            }
            catch (Exception)
            {
                return key;
            }
        }

        public static string Format(string key, params object?[] arguments) =>
            string.Format(Get(key), arguments);

        private static ResourceLoader? TryCreateLoader()
        {
            try
            {
                // Fails outside a packaged / PRI-enabled process, which is fine: callers fall
                // back to the key so a missing resource is obvious rather than silent.
                return new ResourceLoader();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
