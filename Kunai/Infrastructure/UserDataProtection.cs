using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace Kunai.Infrastructure
{
    internal static class UserDataProtection
    {
        internal static async Task<string> ProtectAsync(string text)
        {
            var data = CryptographicBuffer.ConvertStringToBinary(text, BinaryStringEncoding.Utf8);
            var provider = new DataProtectionProvider("LOCAL=user");
            return CryptographicBuffer.EncodeToBase64String(await provider.ProtectAsync(data));
        }

        internal static async Task<string> RestoreAsync(string protectedText)
        {
            var data = CryptographicBuffer.DecodeFromBase64String(protectedText);
            var buffer = await new DataProtectionProvider().UnprotectAsync(data);
            return CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, buffer);
        }
    }
}
