# Device status API

Open **Settings → Advanced → Developer features → Device status API**, or press **Ctrl+K** and search for **Device status API**. Turn on **Share until Parity quits**. Closing the window leaves Parity running in the tray. Switch sharing off there or quit Parity to stop the feed.

Any process running under your Windows account with access to the named pipe can read the snapshot while sharing is on. The feed has no HTTP endpoint, permission to change settings, or access to the separate Pulse feed. It provides no device address, personalized name, serial number, song, app identity or heart rate.

## Read a snapshot

Run this in PowerShell on the same PC and Windows account.

```powershell
$pipe = [System.IO.Pipes.NamedPipeClientStream]::new('.', 'Parity.Device.v1', 'In')
try {
    $pipe.Connect(3000)
    $reader = [System.IO.StreamReader]::new($pipe)
    $reader.ReadLine() | ConvertFrom-Json
} finally {
    $pipe.Dispose()
}
```

Each connection receives one newline-terminated UTF-8 JSON object. Close your handle after reading the line. Clients share a single server slot. Parity releases a stalled slot after two seconds. Treat a connection timeout as unavailable and back off before trying again.

| Field | Meaning |
| --- | --- |
| `version` | Integer `1`. |
| `status` | `disconnected` means no attached session. `unavailable` means controls are still unavailable. `ready` means the AirPods control session is ready. |
| `model` | Recognized model, or null. |
| `mode` | Last reported `off`, `transparency`, `noiseCancellation` or `adaptive`, or null. A pending selection does not change the reported mode. |
| `batteries` | `left`, `right`, `case`, and `headphones`. Each contains `percent` (0–100), `charging` and `reportedAtMs`, or is null. |
| `sampledAtMs` | Time of the read in Unix milliseconds. |

Compare each battery’s `reportedAtMs` with `sampledAtMs` before displaying its age. A closed case can go quiet. Reopening the pipe does not refresh the underlying radio reading. Preserve zero as a valid percentage and display missing readings as unknown.
