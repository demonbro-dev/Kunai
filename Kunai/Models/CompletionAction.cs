namespace Kunai.Models
{
    /// <summary>
    /// What happens once every mission of the current batch has finished successfully.
    /// The order matches the choices in the settings drop-down.
    /// </summary>
    public enum CompletionAction
    {
        None = 0,
        OpenFolder = 1,
        Sleep = 2,
        Shutdown = 3,
        Exit = 4,
    }
}
