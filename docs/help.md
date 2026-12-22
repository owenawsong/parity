# Getting started with Parity

Use the [browser preview](https://owenawsong.github.io/parity/) to try the interface with a simulated pair. The browser never pairs with AirPods. To change a real pair, you need the Windows app and a compatible Bluetooth setup.

## Which installer option should I use?

| Goal | Choose |
| --- | --- |
| Pair, play and keep the current Windows Bluetooth setup | **Desktop app only**. You can run Setup again later. |
| Battery readings, listening modes and supported device settings | **Desktop app and AirPods controls**. Read the [adapter notes](bluetooth-compatibility.md) first. |
| Unsure about your radio or relying on a Bluetooth keyboard or mouse | Stay with **Desktop app only** until you know the model and have wired or built-in input available. |

In 0.33.2, Setup rechecks Bluetooth when you return to the window and before installation. If the adapter changes while controls are selected, review the new details and choose again. Use **Check again** when available.

Full controls include a Windows service and a signed USB/IP driver. You may see an administrator prompt. Other Bluetooth devices can disconnect during installation. Restart if prompted. If you already use WPods, avoid running competing services. The [migration notes](../README.md#install) explain how to switch.

## Check for updates

In 0.33.2 open **Settings → Updates**. In 0.33.0 and 0.33.1 use **Settings → About & legal**. Select **Include previews** for betas or **Stable only**, then **Check for updates**. Older builds without this check can use [Releases](https://github.com/owenawsong/parity/releases) directly.

The private 0.33.2 candidate won’t appear in the public list. If your installed version is ahead, keep it. If a check fails in 0.33.2, retry when online or select **Browse releases**. Parity leaves download and installation to you.

## Check the installer

For public builds, check the tag on [Releases](https://github.com/owenawsong/parity/releases). For the private candidate, use the installer and checksum shared with you privately. A source ZIP is for developers. For Windows, use the x64 Setup file and the matching `.sha256` from the same version.

The commands below check 0.33.2 if both files are in your current folder. For a different release, use its exact filename.

```powershell
$file = 'Parity-0.33.2-Setup-x64.exe'
$record = (Get-Content -LiteralPath "$file.sha256" -Raw -ErrorAction Stop).Trim()
if ($record -notmatch '^([a-fA-F0-9]{64})  (.+)$' -or $Matches[2] -cne $file) {
    throw 'Check the checksum filename and contents.'
}
$expected = $Matches[1]
if ((Get-FileHash -LiteralPath $file -Algorithm SHA256 -ErrorAction Stop).Hash -ine $expected) {
    throw 'The file does not match the checksum. Do not run it.'
}
'The file matches the checksum.'
```

Matching the checksum checks the file against the supplied digest. It cannot establish who published it. This preview installer is unsigned. A driver signature covers the driver only. If you cannot establish trust or Windows blocks Setup, leave your security settings in place and use the browser demo.

## I can hear music but there are no controls

1. Check which setup option you installed. Desktop-only leaves Bluetooth to Windows.
2. Check the paired device and output in Windows. Open Parity and select that same pair.
3. Go to **Settings → About & legal** and check both app and service versions. An app-only upgrade can leave an older service installed. **Service for this build** is the expected version when Parity has no reply from the running service.
4. In **Settings → Advanced settings → Troubleshooting**, check the adapter, service and audio route. Compare the USB model with the [reported adapters](bluetooth-compatibility.md#adapters-to-test-separately).

## The case percentage stopped changing

A closed or empty case may stop reporting. An age beside the case is the time since the last reading. Open the lid near the PC or seat a bud to see whether a fresh reading arrives. A dash means the charge is unknown.

## One ear went quiet after a call

Stop the recording or close the calling app’s microphone first. Check that the intended stereo output is selected in Windows. Within ten minutes, while still connected, open **Settings → Advanced settings → Troubleshooting → Connection details**. Look for **After mic use**. Version 0.33 of the Parity service can report whether the stereo stream actually resumed. A successful restart message cannot confirm what each ear heard.

If necessary, reconnect the pair after checking. For the next call, go to **Microphone → Windows calls and playback → Use another mic for calls**. Choose a laptop or USB mic and select **Set call mic**. If your calling app overrides the Windows communications input, select the same mic in that app. Use **Switch back** if available when you want to restore the previous input.

## Bluetooth stopped working

Follow the [recovery steps](bluetooth-compatibility.md#recovery). Use **Settings → Apps → Installed apps → Parity → Uninstall** to request native adapter restoration when the service was installed. Keep a shared driver if another program depends on it. If the adapter stays unavailable after a requested restart, stop retrying and report the exact error.

## Remove Parity

Quit Parity from the tray. In Windows, open **Settings → Apps → Installed apps → Parity → Uninstall** and confirm removal of your desktop app. If shared Parity Bluetooth controls are present, versions 0.33.1 and 0.33.2 ask a second question.

| At the shared controls prompt | What happens |
| --- | --- |
| **No** | Removes the desktop app for this account. Other accounts keep the shared service and driver. |
| **Yes** | Requests administrator approval to restore native Windows Bluetooth. This affects all accounts. Bluetooth devices may briefly disconnect. |
| **Cancel** | Keeps both the desktop app and Bluetooth controls installed. |

If you kept the service and later want to restore native Bluetooth, run the same Setup with **Desktop app only**, then uninstall again and choose **Yes** at the shared controls prompt. Keep a shared USB/IP driver if other software uses it. Check pairing and playback after any required restart.

## Share a useful report

[Report an app problem](https://github.com/owenawsong/parity/issues/new?template=bug_report.yml) · [Share a hardware result](https://github.com/owenawsong/parity/issues/new?template=adapter_report.yml)

Include the app and service versions, Windows build, AirPods model and USB model code. For audio problems, mention the left and right sides separately and whether it changed during recording, just after stopping, or on replay. Review **Connection report** before posting. Omit serial numbers, account names, addresses, full logs, personal health data and recordings. GitHub issues are public.
