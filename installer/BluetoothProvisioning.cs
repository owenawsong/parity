using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;

internal static class BluetoothProvisioning
{
    internal const string ServiceName = "ParityBluetoothService";
    internal const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\" + ServiceName;
    internal const string BluetoothState = @"SOFTWARE\Parity\Bluetooth";
    internal const int RestartRequired = 3010;
    private const string DriverKey = @"SYSTEM\CurrentControlSet\Services\usbip2_ude";
    private const string InstallState = @"SOFTWARE\Parity\Installer";
    private const string DriverHash = "38cad6d4432b52d5bb9409d9ad03b72fdffc4ada4cd3a48fbeca1a2752a8518a";
    private const string DriverPublisher = "Cloudyne Systems (Scheibling Consulting AB)";
    private const string DriverArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
    private static readonly string Programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    internal static readonly string Folder = Path.Combine(Programs, "Parity Bluetooth");
    private static readonly string ServiceExe = Path.Combine(Folder, "Parity.Bluetooth.exe");
    private static readonly string DriverFolder = Path.Combine(Programs, "USBip");
    private static readonly string DriverExe = Path.Combine(DriverFolder, "usbip.exe");
    private const string ShutdownHelper = "UsbIpShutdownTask.ps1";

    internal static bool WPodsPresent { get { return KeyExists(@"SYSTEM\CurrentControlSet\Services\WPodsService"); } }
    internal static bool Installed { get { return KeyExists(ServiceKey); } }
    internal static bool PendingRestart { get { return Flag(BluetoothState, "WaitsForRestart"); } }

    internal enum ServiceState { Unknown, RestartPending, Running, Starting, Stopping, NotRunning }

    internal sealed class Installation
    {
        // A null registration means Setup could not read the service registration.
        internal readonly bool? Registered;
        internal readonly Version Version;
        internal readonly ServiceState State;

        internal Installation(bool? registered, Version version, ServiceState state)
        {
            Registered = registered;
            Version = version;
            State = state;
        }
    }

    internal static Installation ReadInstallation()
    {
        bool? registered = null;
        Version version = null;
        try
        {
            using (var key = Registry.LocalMachine.OpenSubKey(ServiceKey))
            {
                registered = key != null;
                if (key == null || !UsesExpectedBinary(key) || !File.Exists(ServiceExe))
                    return new Installation(registered, null, ServiceState.Unknown);
            }
            version = InstalledFileVersion.Read(ServiceExe);
            if (PendingRestart) return new Installation(true, version, ServiceState.RestartPending);
            using (var service = new ServiceController(ServiceName))
                return new Installation(true, version, ClassifyStatus(service.Status));
        }
        catch (SecurityException) { }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
        catch (InvalidCastException) { }
        return new Installation(registered, version, ServiceState.Unknown);
    }

    internal static bool? ReadWPodsPresence()
    {
        try { return WPodsPresent; }
        catch (SecurityException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (IOException) { return null; }
    }

    internal static ServiceState ClassifyStatus(ServiceControllerStatus status)
    {
        if (status == ServiceControllerStatus.Running) return ServiceState.Running;
        if (status == ServiceControllerStatus.StartPending) return ServiceState.Starting;
        if (status == ServiceControllerStatus.StopPending) return ServiceState.Stopping;
        return ServiceState.NotRunning;
    }

    private static bool KeyExists(string key)
    {
        using (var value = Registry.LocalMachine.OpenSubKey(key)) return value != null;
    }

    private static bool Flag(string key, string name)
    {
        using (var value = Registry.LocalMachine.OpenSubKey(key))
            return value != null && (int?)value.GetValue(name) == 1;
    }

    private static void SetFlag(string name, bool enabled)
    {
        using (var key = Registry.LocalMachine.CreateSubKey(InstallState))
            if (enabled) key.SetValue(name, 1, RegistryValueKind.DWord);
            else key.DeleteValue(name, false);
    }

    private static void RequireAdmin()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                throw new InvalidOperationException("Administrator approval is required to change the Bluetooth component.");
    }

    private static void AssertRegular(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A link is blocking the Bluetooth installation at " + path + ".");
    }

    private static void VerifyTree(string path)
    {
        AssertRegular(path);
        foreach (string file in Directory.EnumerateFiles(path)) AssertRegular(file);
        foreach (string directory in Directory.EnumerateDirectories(path)) VerifyTree(directory);
    }

    private static void VerifyOwnedInstall()
    {
        if (Directory.Exists(Folder))
        {
            if (!Flag(InstallState, "OwnsBluetoothFolder"))
                throw new IOException("A folder already exists at " + Folder + ". Setup has left it in place.");
            VerifyTree(Folder);
        }
        using (var key = Registry.LocalMachine.OpenSubKey(ServiceKey))
        {
            if (key != null && (!UsesExpectedBinary(key) || !File.Exists(ServiceExe)))
                throw new IOException("The registered Parity Bluetooth service points to an unexpected file. Its configuration was preserved.");
        }
    }

    private static bool UsesExpectedBinary(RegistryKey key)
    {
        return String.Equals(key.GetValue("ImagePath") as string, "\"" + ServiceExe + "\"", StringComparison.OrdinalIgnoreCase);
    }

    internal static void Unpack(string directory)
    {
        using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("ParityBluetooth.zip"))
        {
            if (payload == null) throw new IOException("The Parity Bluetooth package is missing.");
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Read)) zip.ExtractToDirectory(directory);
        }
    }

    private static string TemporaryFolder()
    {
        AssertRegular(Programs);
        string path = Path.Combine(Programs, ".ParityBluetooth-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteOwnedTree(string path)
    {
        if (!Directory.Exists(path)) return;
        VerifyTree(path);
        Directory.Delete(path, true);
    }

    private static void ShutdownTask(string helper, string operation)
    {
        string powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        if (Setup.Run(powershell, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + helper + "\" -Operation " + operation, false) != 0)
            throw new IOException(operation == "CheckAbsent"
                ? "Parity could not reserve the USB/IP shutdown task name. Existing tasks were preserved."
                : "Parity could not finish the USB/IP shutdown task update. Retry Parity Setup.");
    }

    private static bool TaskReadyToAcquire()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(InstallState))
        {
            string receipt = key == null ? null : key.GetValue("UsbIpShutdownTask") as string;
            return receipt != null && receipt.StartsWith("idle:", StringComparison.Ordinal) && Flag(InstallState, "OwnsUsbIp");
        }
    }

    internal static bool PreviousServiceWasActive()
    {
        using (var service = new ServiceController(ServiceName))
        {
            var status = service.Status;
            return status == ServiceControllerStatus.Running || status == ServiceControllerStatus.StartPending;
        }
    }

    internal static void RestoreServiceBeforeSwap(bool wasActive)
    {
        if (!wasActive) return;
        // The old service registration is still intact before the package swap.
        using (var service = new ServiceController(ServiceName))
        {
            if (service.Status == ServiceControllerStatus.StopPending)
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            if (service.Status == ServiceControllerStatus.Stopped)
                service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
        }
    }

    internal static int Install()
    {
        return WithLock(delegate
        {
            if (WPodsPresent)
                throw new InvalidOperationException("WPods still manages Bluetooth on this PC. Remove it through Installed apps before adding Parity's AirPods controls.");
            VerifyOwnedInstall();
            string work = TemporaryFolder();
            string incoming = Path.Combine(work, "package");
            string previous = Path.Combine(work, "previous");
            bool startAfterRestart = PendingRestart || Flag(InstallState, "UsbIpNeedsRestart");
            bool wasInstalled = Installed;
            bool restartPreviousService = false;
            bool swapped = false;
            bool retainBackup = false;
            byte[] remover = null;
            string taskHelper = Path.Combine(work, ShutdownHelper);
            bool acquiringTask = false;
            try
            {
                Unpack(incoming);
                remover = File.ReadAllBytes(Path.Combine(incoming, "Remove-ParityBluetooth.ps1"));
                File.Copy(Path.Combine(incoming, ShutdownHelper), taskHelper);
                string next = Path.Combine(incoming, "Parity.Bluetooth.exe");
                if (!wasInstalled)
                {
                    int check = Setup.Run(next, "--check-adapter", false);
                    if (check == 20)
                        throw new InvalidOperationException("No compatible USB Bluetooth adapter was detected. Windows Bluetooth is still in charge.");
                    if (check != 0) throw new IOException("The Bluetooth adapter check ended with code " + check + ".");
                }

                if (!File.Exists(DriverExe) && !KeyExists(DriverKey) && !Directory.Exists(DriverFolder))
                {
                    // The vendor installer creates or overwrites its machine-wide task without prompting.
                    ShutdownTask(taskHelper, "CheckAbsent");
                    string driver = Path.Combine(incoming, "USBip-0.9.8.1-x64.exe");
                    try
                    {
                        Setup.RunVerifiedInstaller(driver, DriverArgs +
                            " /TYPE=compact /NOICONS /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS /MERGETASKS=\"!desktopicon\" /RESTARTEXITCODE=3010",
                            DriverPublisher, DriverHash);
                    }
                    finally
                    {
                        if (File.Exists(DriverExe))
                        {
                            SetFlag("OwnsUsbIp", true);
                            SetFlag("UsbIpNeedsRestart", true);
                            ShutdownTask(taskHelper, "Record");
                        }
                    }
                    startAfterRestart = true;
                }
                if (!File.Exists(DriverExe) || !KeyExists(DriverKey))
                    throw new IOException("USB/IP setup is incomplete. Restart Windows if the driver installer requested it, then retry.");
                AssertRegular(DriverFolder);
                AssertRegular(DriverExe);
                if (!Setup.TrustedPublisher(DriverExe, DriverPublisher))
                    throw new IOException("The installed USB/IP client could not be verified. Its files were preserved.");
                File.Delete(Path.Combine(incoming, "USBip-0.9.8.1-x64.exe"));

                if (wasInstalled)
                {
                    restartPreviousService = PreviousServiceWasActive();
                    Setup.StopParityService();
                    if (Setup.Run(ServiceExe, "--restore-native", false) != 0)
                        throw new IOException("Windows could not take back the Bluetooth adapter. The previous Bluetooth files were retained.");
                }
                SetFlag("OwnsBluetoothFolder", true);
                if (Directory.Exists(Folder)) Directory.Move(Folder, previous);
                Directory.Move(incoming, Folder);
                swapped = true;
                if (TaskReadyToAcquire())
                {
                    acquiringTask = true;
                    ShutdownTask(taskHelper, "Acquire");
                }
                int result = Setup.Run(ServiceExe, startAfterRestart ? "--install --no-start" : "--install", false);
                if (result != 0) throw new IOException("Parity Bluetooth returned setup code " + result + ".");
                SetFlag("UsbIpNeedsRestart", false);
                return startAfterRestart ? RestartRequired : 0;
            }
            catch
            {
                try
                {
                    if (swapped && Installed && Setup.Run(ServiceExe, "--uninstall", false) != 0)
                        throw new IOException("Restart Windows and rerun Parity Setup to repair Bluetooth.");
                    if (acquiringTask && !WPodsPresent) ShutdownTask(taskHelper, "Release");
                    if (swapped) DeleteOwnedTree(Folder);
                    if (Directory.Exists(previous))
                    {
                        Directory.Move(previous, Folder);
                        if (swapped && wasInstalled && Setup.Run(ServiceExe, startAfterRestart ? "--install --no-start" : "--install", false) != 0)
                            throw new IOException("Restart Windows and rerun Parity Setup to repair Bluetooth.");
                    }
                    if (!swapped) RestoreServiceBeforeSwap(restartPreviousService);
                    if (!wasInstalled && !Directory.Exists(Folder))
                    {
                        // A retry or uninstall can still remove a driver that was installed before the service failed.
                        bool driverOnly = remover != null && Flag(InstallState, "OwnsUsbIp");
                        SetFlag("OwnsBluetoothFolder", driverOnly);
                        if (driverOnly)
                        {
                            Directory.CreateDirectory(Folder);
                            File.WriteAllBytes(Path.Combine(Folder, "Remove-ParityBluetooth.ps1"), remover);
                            File.Copy(taskHelper, Path.Combine(Folder, ShutdownHelper));
                        }
                    }
                }
                catch
                {
                    retainBackup = Directory.Exists(previous);
                    throw;
                }
                throw;
            }
            finally
            {
                if (!retainBackup)
                {
                    try { DeleteOwnedTree(work); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        });
    }

    private static int WithLock(Func<int> action)
    {
        RequireAdmin();
        using (var gate = new Mutex(false, @"Global\Parity.Bluetooth.Setup"))
        {
            bool acquired;
            try { acquired = gate.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Parity Bluetooth setup is already running.");
            try { return action(); }
            finally { gate.ReleaseMutex(); }
        }
    }
}

internal static class InstalledFileVersion
{
    internal static Version Read(string executable)
    {
        try
        {
            var file = FileVersionInfo.GetVersionInfo(executable);
            var version = new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart, file.FilePrivatePart);
            return version.Equals(new Version(0, 0, 0, 0)) ? null : version;
        }
        catch (IOException) { return null; }
        catch (Win32Exception) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (SecurityException) { return null; }
    }
}
