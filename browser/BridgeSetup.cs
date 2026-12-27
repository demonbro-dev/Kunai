using Microsoft.Win32;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;

// Built with the Windows .NET Framework compiler and invoked only by an explicit settings action.
internal static class BridgeSetup
{
    private const string Host = "dev.skarledd.kunai";
    private const string Executable = "Kunai.BrowserHost.exe";

    [DllImport("kernel32.dll")]
    private static extern int GetCurrentPackageFullName(ref uint length, IntPtr name);

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out int processId);

    private static int Main()
    {
        // Packaged registry writes can appear successful but remain invisible to browsers.
        const int NoPackage = 15700;
        uint length = 0;
        if (GetCurrentPackageFullName(ref length, IntPtr.Zero) != NoPackage)
        {
            return 1;
        }

        try
        {
            var pipeName = "Kunai.BridgeSetup." + WindowsIdentity.GetCurrent().User.Value;
            using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.None,
                TokenImpersonationLevel.Identification))
            {
                pipe.Connect(3000);
                int processId;
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out processId))
                {
                    return 1;
                }

                var app = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "Kunai.exe"));
                using (var server = Process.GetProcessById(processId))
                {
                    if (!string.Equals(server.MainModule.FileName, app, StringComparison.OrdinalIgnoreCase))
                    {
                        return 1;
                    }
                }

                var command = pipe.ReadByte();
                if (command != 0 && command != 1)
                {
                    return 1;
                }

                Configure(command == 1);
                pipe.WriteByte(1);
                return 0;
            }
        }
        catch (Exception)
        {
            return 1;
        }
    }

    private static void Configure(bool remove)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Kunai", "BrowserBridge");
        var manifest = Path.Combine(folder, Host + ".json");
        var channel = Path.Combine(folder, "channel.txt");
        var destination = Path.Combine(folder, Executable);
        if (!remove)
        {
            Directory.CreateDirectory(folder);
            File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Executable), destination, true);
            Guid existing;
            if (!File.Exists(channel) || !Guid.TryParseExact(File.ReadAllText(channel), "N", out existing))
            {
                File.WriteAllText(channel, Guid.NewGuid().ToString("N"));
            }

            File.WriteAllText(manifest,
                "{\"name\":\"" + Host + "\",\"description\":\"Kunai download manager\"," +
                "\"path\":\"" + destination.Replace("\\", "\\\\") + "\",\"type\":\"stdio\"," +
                "\"allowed_origins\":[\"chrome-extension://phdbcghlejcoenoobgjimaaalimhocna/\"]}");
        }

        foreach (string browser in new[] { @"Google\Chrome", @"Microsoft\Edge" })
        {
            var path = @"Software\" + browser + @"\NativeMessagingHosts\" + Host;
            if (remove)
            {
                using (var key = Registry.CurrentUser.OpenSubKey(path, true))
                {
                    if (key != null && string.Equals(key.GetValue("") as string, manifest, StringComparison.OrdinalIgnoreCase))
                    {
                        key.DeleteValue("", false);
                    }
                }
            }
            else
            {
                using (var key = Registry.CurrentUser.CreateSubKey(path))
                {
                    key.SetValue("", manifest);
                }
            }
        }

        if (remove)
        {
            File.Delete(destination);
            File.Delete(manifest);
            File.Delete(channel);
        }
    }
}
