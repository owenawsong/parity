// Link the installer against a simulated ServiceController so the test cannot reach the live service.
namespace System.ServiceProcess
{
    internal enum ServiceControllerStatus { Stopped, StartPending, StopPending, Running }

    internal sealed class ServiceController(string name) : IDisposable
    {
        internal static ServiceControllerStatus CurrentStatus { get; set; }
        internal static List<string> Calls { get; } = [];

        public ServiceControllerStatus Status => name == BluetoothProvisioning.ServiceName
            ? CurrentStatus
            : throw new InvalidOperationException($"Unexpected service {name}.");

        public void Start()
        {
            if (Status != ServiceControllerStatus.Stopped)
                throw new InvalidOperationException($"Cannot start a service in {Status}.");
            Calls.Add("start");
            CurrentStatus = ServiceControllerStatus.StartPending;
        }

        public void WaitForStatus(ServiceControllerStatus status, TimeSpan timeout)
        {
            Calls.Add($"wait {status}");
            if (Status != status && (Status, status) is not
                ((ServiceControllerStatus.StopPending, ServiceControllerStatus.Stopped) or
                 (ServiceControllerStatus.StartPending, ServiceControllerStatus.Running)))
                throw new TimeoutException($"Service in {Status} cannot reach {status} in {timeout}.");
            CurrentStatus = status;
        }

        public void Dispose() { }
    }
}

internal static class Setup
{
    internal static int Run(string executable, string args, bool visible) => throw new NotSupportedException();
    internal static int RunVerifiedInstaller(string file, string args, string publisher, string hash) => throw new NotSupportedException();
    internal static bool TrustedPublisher(string file, string publisher) => throw new NotSupportedException();
    internal static void StopParityService() => throw new NotSupportedException();
}
