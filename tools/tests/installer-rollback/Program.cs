using System.ServiceProcess;
using static System.ServiceProcess.ServiceControllerStatus;

CheckRollback(Running, Stopped, Running, "start", "wait Running");
CheckRollback(Running, StopPending, Running, "wait Stopped", "start", "wait Running");
CheckRollback(Running, Running, Running, "wait Running");
CheckRollback(StartPending, StartPending, Running, "wait Running");
CheckRollback(Stopped, Stopped, Stopped);
CheckRollback(StopPending, Stopped, Stopped);
Console.WriteLine("Bluetooth Setup pre-swap rollback fixtures passed.");

static void CheckRollback(ServiceControllerStatus beforeUpdate, ServiceControllerStatus afterFailure,
    ServiceControllerStatus expectedStatus, params string[] expectedCalls)
{
    ServiceController.CurrentStatus = beforeUpdate;
    ServiceController.Calls.Clear();
    bool wasActive = BluetoothProvisioning.PreviousServiceWasActive();
    ServiceController.CurrentStatus = afterFailure;
    BluetoothProvisioning.RestoreServiceBeforeSwap(wasActive);
    if (ServiceController.CurrentStatus != expectedStatus || !ServiceController.Calls.SequenceEqual(expectedCalls))
    {
        throw new InvalidOperationException($"Rollback from {beforeUpdate} after failure in {afterFailure} " +
            $"ended in {ServiceController.CurrentStatus} with [{string.Join(", ", ServiceController.Calls)}].");
    }
}
