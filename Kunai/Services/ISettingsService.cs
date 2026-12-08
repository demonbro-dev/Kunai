using Kunai.Models;

namespace Kunai.Services
{
    /// <summary>
    /// Persists <see cref="AppSettings"/>. Placeholder: values live in memory only.
    /// </summary>
    public interface ISettingsService
    {
        /// <summary>The live settings instance. Mutate the properties, then call SaveAsync.</summary>
        AppSettings Current { get; }

        /// <summary>Raised after a save so services can react without a restart.</summary>
        event EventHandler<AppSettings>? Changed;

        Task LoadAsync(CancellationToken cancellationToken = default);

        Task SaveAsync(CancellationToken cancellationToken = default);
    }
}
