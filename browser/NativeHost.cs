using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

#if !BUNDLED
[assembly: System.Reflection.AssemblyVersion("1.0.4.0")]
#endif

// Built by the Windows .NET Framework compiler so the browser doesn't need a .NET SDK.
internal static class NativeHost
{
    private const string Extension = "chrome-extension://phdbcghlejcoenoobgjimaaalimhocna/";
    private const int MaxMessageBytes = 32 * 1024;

    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] != Extension)
            return 1;

        bool accepted = false;
        bool unavailable = false;
        try
        {
            using (var input = new BinaryReader(Console.OpenStandardInput()))
            {
                int size = input.ReadInt32();
                if (size > 0 && size <= MaxMessageBytes)
                {
                    byte[] request = input.ReadBytes(size);
                    if (request.Length == size)
                    {
                        var transfer = Task.Run(() => Forward(request));
                        unavailable = !transfer.Wait(10000);
                        accepted = !unavailable && transfer.Result;
                    }
                }
            }
        }
        catch (Exception)
        {
            unavailable = true;
            // No diagnostic payloads on stdout; only framed JSON is valid here.
        }

        using (var output = new BinaryWriter(Console.OpenStandardOutput()))
        {
            byte[] response = Encoding.UTF8.GetBytes(unavailable
                ? "{\"accepted\":false,\"error\":\"unavailable\"}"
                : accepted ? "{\"accepted\":true}" : "{\"accepted\":false}");
            output.Write(response.Length);
            output.Write(response);
        }
        return 0;
    }

    private static bool Forward(byte[] request)
    {
        string marker = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "channel.txt");
        Guid channel = Guid.ParseExact(File.ReadAllText(marker), "N");
        using (var pipe = new NamedPipeClientStream(".", "Kunai.Browser." + channel.ToString("N"),
            PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification))
        {
            try
            {
                pipe.Connect(300);
            }
            catch (TimeoutException)
            {
                // Only the package identity enters the command line, never a signed URL.
                Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    Arguments = @"shell:AppsFolder\Skarledd.Kunai_t05qxqj0r0xz2!App",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                pipe.Connect(7500);
            }
            var prefix = BitConverter.GetBytes(request.Length);
            pipe.Write(prefix, 0, prefix.Length);
            pipe.Write(request, 0, request.Length);
            return pipe.ReadByte() == 1;
        }
    }
}
