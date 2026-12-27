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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFullName(IntPtr process, ref uint length, System.Text.StringBuilder name);

    private const string Family = "Skarledd.Kunai_t05qxqj0r0xz2";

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
                var package = new System.Text.StringBuilder(256);
                length = (uint)package.Capacity;
                using (var server = Process.GetProcessById(processId))
                {
                    if (!string.Equals(server.MainModule.FileName, app, StringComparison.OrdinalIgnoreCase)
                        || GetPackageFullName(server.Handle, ref length, package) != 0
                        || !package.ToString().StartsWith("Skarledd.Kunai_", StringComparison.Ordinal)
                        || !package.ToString().EndsWith("__t05qxqj0r0xz2", StringComparison.Ordinal))
                    {
                        return 1;
                    }
                }

                var command = pipe.ReadByte();
                if (command != 0 && command != 1)
                {
                    return 1;
                }

                Configure(command == 1, package.ToString());
                pipe.WriteByte(1);
                return 0;
            }
        }
        catch (Exception)
        {
            return 1;
        }
    }

    // MSIX owns LocalState, but the browser host registrations must be visible outside
    // the package. Only remove registrations still pointing at this user's manifest.
    private static void CleanupTask(string package, bool remove)
    {
        string sid = WindowsIdentity.GetCurrent().User.Value;
        string name = "Kunai BrowserBridge Cleanup " + sid;
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        scheduler.Connect();
        dynamic root = scheduler.GetFolder("\\");
        if (remove)
        {
            try
            {
                root.DeleteTask(name, 0);
            }
            catch (FileNotFoundException)
            {
            }
            return;
        }

        dynamic task = scheduler.NewTask(0);
        task.RegistrationInfo.Description = "Remove Kunai's browser registrations when Kunai is uninstalled.";
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.ExecutionTimeLimit = "PT1M";
        dynamic trigger = task.Triggers.Create(0); // TASK_TRIGGER_EVENT
        trigger.Subscription = "<QueryList><Query Id='0'><Select Path='Microsoft-Windows-AppXDeploymentServer/Operational'>" +
            "*[System[EventID=400 and Security[@UserID='" + sid + "']] and EventData[Data[@Name='DeploymentOperation']='2' " +
            "and Data[@Name='PackageFullName']='" + package + "']]</Select></Query></QueryList>";
        trigger.Delay = "PT5S";
        dynamic action = task.Actions.Create(0);
        action.Path = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        action.Arguments = @"-NoProfile -NonInteractive -WindowStyle Hidden -Command ""$ErrorActionPreference='Stop'; " +
            @"if(Get-AppxPackage -Name 'Skarledd.Kunai'){exit}; " +
            @"$file=Join-Path $env:LOCALAPPDATA 'Packages\" + Family + @"\LocalState\BrowserBridge\" + Host + @".json'; " +
            @"foreach($browser in 'Google\Chrome','Microsoft\Edge'){" +
            @"$key='HKCU:\Software\'+$browser+'\NativeMessagingHosts\" + Host + @"'; " +
            @"if((Test-Path -LiteralPath $key) -and (Get-Item -LiteralPath $key).GetValue('') -eq $file)" +
            @"{Remove-Item -LiteralPath $key}}; Unregister-ScheduledTask -TaskPath '\' -TaskName '" + name + "' -Confirm:$false\"";
        root.RegisterTaskDefinition(name, task, 6, sid, null, 3); // Interactive user, no stored password.
    }

    private static void Configure(bool remove, string package)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var legacy = Path.Combine(local, "Kunai", "BrowserBridge");
        var folder = Path.Combine(local, "Packages", Family, "LocalState", "BrowserBridge");
        var marker = Path.Combine(folder, "cleanup.txt");
        var manifest = Path.Combine(folder, Host + ".json");
        var channel = Path.Combine(folder, "channel.txt");
        var destination = Path.Combine(folder, Executable);
        if (!remove)
        {
            Directory.CreateDirectory(folder);
            var source = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Executable);
            var temporary = destination + ".new";
            File.Copy(source, temporary, true);
            if (File.Exists(destination))
            {
                File.Replace(temporary, destination, null);
            }
            else
            {
                File.Move(temporary, destination);
            }

            if (!File.Exists(channel) && File.Exists(Path.Combine(legacy, "channel.txt")))
            {
                File.Copy(Path.Combine(legacy, "channel.txt"), channel);
            }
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
                bool empty = false;
                using (var key = Registry.CurrentUser.OpenSubKey(path, true))
                {
                    var current = key == null ? null : key.GetValue("") as string;
                    if (string.Equals(current, manifest, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(current, Path.Combine(legacy, Host + ".json"), StringComparison.OrdinalIgnoreCase))
                    {
                        key.DeleteValue("", false);
                        empty = key.ValueCount == 0 && key.SubKeyCount == 0;
                    }
                }
                if (empty)
                {
                    Registry.CurrentUser.DeleteSubKey(path, false);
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

        var linked = File.Exists(marker);
        if (linked)
        {
            File.Delete(marker);
        }

        try
        {
            CleanupTask(package, remove);
            if (!remove)
            {
                File.WriteAllText(marker, package);
            }
        }
        catch (Exception)
        {
            if (remove && linked)
            {
                throw;
            }
        }

        if (Directory.Exists(legacy))
        {
            foreach (var file in new[] { Executable, Host + ".json", "channel.txt" })
            {
                File.Delete(Path.Combine(legacy, file));
            }
        }

        if (remove && Directory.Exists(folder))
        {
            File.Delete(destination);
            File.Delete(manifest);
            File.Delete(channel);
        }
    }
}
