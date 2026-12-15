using Kunai.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kunai.Views
{
    /// <summary>
    /// Asks for the custom proxy's sign-in. The fields start at the saved values and are written
    /// back only when the user confirms, so closing the dialog leaves the saved sign-in alone.
    /// </summary>
    internal static class ProxyCredentialsPrompt
    {
        public static async Task<(bool Confirmed, string Username, string Password)> ShowAsync(
            XamlRoot xamlRoot,
            string username,
            string password)
        {
            var usernameBox = new TextBox
            {
                Header = Loc.Get("ProxyLogin_Username"),
                PlaceholderText = Loc.Get("ProxyLogin_UsernamePlaceholder"),
                Text = username,
            };

            var passwordBox = new PasswordBox
            {
                Header = Loc.Get("ProxyLogin_Password"),
                PlaceholderText = Loc.Get("ProxyLogin_PasswordPlaceholder"),
                Password = password,
            };

            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock
            {
                Text = Loc.Get("ProxyLogin_Body"),
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(usernameBox);
            content.Children.Add(passwordBox);

            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = Loc.Get("ProxyLogin_Title"),
                PrimaryButtonText = Loc.Get("ProxyLogin_Confirm"),
                CloseButtonText = Loc.Get("NewDialog_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                Content = content,
            };

            var result = await dialog.ShowAsync();
            return (result == ContentDialogResult.Primary, usernameBox.Text ?? string.Empty, passwordBox.Password ?? string.Empty);
        }
    }
}
