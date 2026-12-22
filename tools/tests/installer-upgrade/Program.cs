using System;
using System.IO;
using System.Reflection;
using System.ServiceProcess;
using State = BluetoothProvisioning.ServiceState;
using Outcome = Setup.Outcome;

internal static class UpgradeFixtures
{
    private static readonly Version Target = new Version(0, 20, 0, 0);
    private static readonly Version OlderDesktop = new Version(0, 19, 10, 0);
    private static readonly Version OlderControls = new Version(0, 19, 8, 1);

    internal static void Main()
    {
        var fresh = Choices(false, null, false, null, State.Unknown);
        Contains(fresh.Heading, "Install Parity 0.20.0");
        Contains(fresh.CurrentInstallations, "The desktop app is not installed for this account.");
        Contains(fresh.CurrentInstallations, "Parity AirPods controls are not installed.");
        Contains(fresh.DesktopDetails, "Pair and play through Windows Bluetooth.");
        Contains(fresh.ControlsDetails, "Install AirPods controls at version 0.20.0.");
        Contains(fresh.ControlsDetails, "Administrator approval is required.");
        var absent = AdapterCheck.Describe(Array.Empty<string>(), false, false);
        var missing = new SetupChoices(Target, false, null,
            new BluetoothProvisioning.Installation(false, null, State.Unknown), false, absent);
        Assert(!missing.CanChooseControls && absent.Missing, "Setup offered first-time takeover without a radio.");
        Contains(missing.DesktopDetails, "Windows Bluetooth");
        Contains(missing.CompletionDetails(Outcome.DesktopOnly), "add AirPods controls later");
        Assert(AdapterCheck.Describe(Array.Empty<string>(), true, false).State == AdapterCheck.Result.NotUsb,
            "Non-USB hardware was confused with an absent radio.");
        var managed = new SetupChoices(Target, true, OlderDesktop,
            new BluetoothProvisioning.Installation(true, OlderControls, State.Running), false, absent);
        Assert(managed.CanChooseControls && managed.Adapter == null, "Managed service upgrade blocked by its own virtual radio.");
        foreach (string id in new[] { @"USB\VID_2357&PID_0604&REV_0200", @"USB\VID_0BDA&PID_0852",
            @"usb\vid_0489&pid_e0cd&rev_0100&mi_00", @"USB\VID_13D3&PID_3563&MI_00" })
        {
            var report = AdapterCheck.Describe(new[] { @"USB\VID_8087&PID_0033", id }, false, false);
            Assert(report.State == AdapterCheck.Result.Caution && !report.Missing, "Missed an exact adapter report.");
            Contains(report.Detail, "recommend Desktop app only");
        }
        foreach (string id in new[] { @"USB\VID_2357&PID_0604&REV_0300", @"USB\VID_0489&PID_E0CD&REV_0200", @"USB\VID_8087&PID_0033" })
            Assert(AdapterCheck.Describe(new[] { id }, false, false).State == AdapterCheck.Result.Present,
                "An unrelated model or different revision triggered a warning.");
        foreach (var adapterFixture in new[] {
            (Id: @"USB\VID_2357&PID_0604", Model: "2357:0604", Revision: "0200"),
            (Id: @"usb\vid_0489&pid_e0cd&mi_00", Model: "0489:E0CD", Revision: "0100") })
        {
            var report = AdapterCheck.Describe(new[] { adapterFixture.Id }, false, false);
            Assert(report.State == AdapterCheck.Result.Caution && !report.Missing,
                "A revision-specific model without a revision was presented as compatible.");
            Contains(report.Detail, "could not identify the revision of USB " + adapterFixture.Model);
            Contains(report.Detail, "Revision " + adapterFixture.Revision);
            Contains(report.Detail, "Hardware Ids in Device Manager");
            Contains(report.Detail, "recommend Desktop app only until you verify the revision");
            Assert(AdapterCheck.Describe(new[] { adapterFixture.Id, @"USB\VID_8087&PID_0033" }, false, false).State == AdapterCheck.Result.Caution,
                "A missing revision warning was hidden by multiple radios.");
            foreach (var radios in new[] {
                new[] { adapterFixture.Id, @"USB\VID_13D3&PID_3563" },
                new[] { @"USB\VID_13D3&PID_3563", adapterFixture.Id } })
            {
                var knownRisk = AdapterCheck.Describe(radios, false, true);
                Contains(knownRisk.Detail, "USB 13D3:3563 has reports");
                Assert(knownRisk.State == AdapterCheck.Result.Caution && !knownRisk.Detail.Contains("could not identify"),
                    "A confirmed-risk adapter was hidden by an unknown revision or incomplete enumeration.");
            }
        }
        Assert(AdapterCheck.Describe(new[] { @"USB\VID_2357&PID_0604&REV_0300", @"USB\VID_2357&PID_0604&REV_0300" }, false, false).State == AdapterCheck.Result.Multiple,
            "Two physical radios of the same model were collapsed.");
        Assert(AdapterCheck.Describe(new[] { @"USB\VID_0489&PID_E0CD&REV_0200", @"USB\VID_8087&PID_0033" }, false, false).State == AdapterCheck.Result.Multiple,
            "Two identified radios without a reported risk triggered the wrong status.");
        var incomplete = AdapterCheck.Describe(new[] { @"USB\VID_2357&PID_0604\private" }, false, false);
        Assert(incomplete.State == AdapterCheck.Result.Unavailable && !incomplete.Detail.Contains("private"),
            "A serial number escaped or an unavailable check was presented as compatible.");
        var malformedRevision = AdapterCheck.Describe(new[] { @"USB\VID_0489&PID_E0CD&REV_unknown" }, false, false);
        Assert(malformedRevision.State == AdapterCheck.Result.Unavailable && !malformedRevision.Detail.Contains("unknown"),
            "A malformed revision was accepted or exposed in the result.");
        Assert(AdapterCheck.Describe(new[] { @"USB\VID_2357&PID_0604&REV_0300" }, false, true).State == AdapterCheck.Result.Unavailable,
            "An incomplete probe reported the adapter as identified.");
        const string generic = @"USB\VID_2357&PID_0604&MI_00";
        const string reported = @"USB\VID_2357&PID_0604&REV_0200&MI_00";
        const string later = @"USB\VID_2357&PID_0604&REV_0300&MI_00";
        Assert(AdapterCheck.SelectHardwareId(new[] { generic, reported.ToLowerInvariant() }, "") == reported,
            "Missed a reported revision after a generic hardware ID.");
        Assert(AdapterCheck.SelectHardwareId(new[] { generic, later, reported }, "") == generic,
            "Conflicting revisions must keep the missing revision warning.");
        Assert(AdapterCheck.SelectHardwareId(new[] { generic, later.Replace("MI_00", "MI_01"),
            later.Replace("0604", "1234"), later + @"\private" }, "") == generic,
            "Inferred a revision from an unrelated USB function, model or instance.");
        var single = AdapterCheck.Describe(new[] { later }, false, false);
        Contains(single.Detail, "2357:0604 rev 0300");
        Contains(single.Detail, "Compatibility is unconfirmed");
        var risk = AdapterCheck.Describe(new[] { reported }, false, false);
        var pair = AdapterCheck.Describe(new[] { reported, later }, false, false);
        Assert(!AdapterCheck.SameCandidates(risk, pair), "A second candidate was hidden behind the same warning.");
        Assert(AdapterCheck.SameCandidates(pair, AdapterCheck.Describe(new[] { later, reported }, false, false)),
            "Enumeration order changed consent.");
        Console.WriteLine("Read-only radio probe returned " + AdapterCheck.Detect().State + ".");

        var earlier = Choices(true, OlderDesktop, true, OlderControls, State.Running);
        Contains(earlier.Heading, "Update Parity to 0.20.0");
        Contains(earlier.CurrentInstallations, "Desktop app 0.19.10 is installed.");
        Contains(earlier.CurrentInstallations, "AirPods controls 0.19.8.1 are installed.");
        Contains(earlier.DesktopDetails, "Update the desktop app to 0.20.0. Keep AirPods controls at 0.19.8.1.");
        Contains(earlier.ControlsDetails, "Update AirPods controls to 0.20.0.");
        Contains(earlier.ActionLabel(false), "Update desktop app only");
        Contains(earlier.ActionLabel(true), "Update with AirPods controls");

        var desktopOnly = Choices(true, Target, true, OlderControls, State.Running);
        string kept = desktopOnly.CompletionDetails(Outcome.DesktopOnly);
        Contains(kept, "The desktop app 0.20.0 is installed.");
        Contains(kept, "AirPods controls 0.19.8.1 are installed. The Bluetooth service is running.");
        Contains(kept, "To update AirPods controls to 0.20.0");
        Contains(desktopOnly.CompletionDetails(Outcome.ApprovalCanceled), "The Windows administrator prompt was canceled. AirPods controls 0.19.8.1 are installed.");
        Contains(desktopOnly.CompletionDetails(Outcome.ControlsFailed), "AirPods controls setup failed. AirPods controls 0.19.8.1 are installed.");

        var latest = Choices(true, Target, true, Target, State.Running);
        Contains(latest.Heading, "Reinstall Parity 0.20.0");
        Contains(latest.ControlsDetails, "Reinstall AirPods controls at version 0.20.0.");
        Contains(latest.CompletionDetails(Outcome.ControlsInstalled), "AirPods controls 0.20.0 are installed. The Bluetooth service is running.");

        var newer = Choices(true, new Version(0, 21, 0, 0), true, Target, State.Running);
        Contains(newer.DesktopDetails, "Replace the desktop app with version 0.20.0.");
        Contains(newer.ControlsDetails, "Reinstall AirPods controls at version 0.20.0.");

        CheckServiceState(State.Starting, "The Bluetooth service is starting.");
        CheckServiceState(State.Stopping, "The Bluetooth service is stopping.");
        CheckServiceState(State.NotRunning, "The Bluetooth service is not running.");
        CheckServiceState(State.Unknown, "Setup could not verify the Bluetooth service status.");
        Assert(BluetoothProvisioning.ClassifyStatus(ServiceControllerStatus.StartPending) == State.Starting, "Start pending was treated as available.");
        Assert(BluetoothProvisioning.ClassifyStatus(ServiceControllerStatus.StopPending) == State.Stopping, "Stop pending was treated as available.");
        Assert(BluetoothProvisioning.ClassifyStatus(ServiceControllerStatus.Stopped) == State.NotRunning, "Stopped service was treated as available.");
        Assert(BluetoothProvisioning.ClassifyStatus(ServiceControllerStatus.Running) == State.Running, "Running service was missed.");

        var pending = Choices(true, Target, true, OlderControls, State.RestartPending);
        Assert(pending.NeedsRestart(Outcome.DesktopOnly), "Desktop-only setup hid a pending restart.");
        Contains(pending.CompletionDetails(Outcome.DesktopOnly), "AirPods controls 0.19.8.1 are installed. A Windows restart is pending.");
        Contains(pending.CompletionDetails(Outcome.DesktopOnly), "Restart Windows");
        Assert(fresh.NeedsRestart(Outcome.RestartRequired), "The installer restart exit code was ignored.");

        var unknownVersion = Choices(true, Target, true, null, State.Unknown);
        Contains(unknownVersion.DesktopDetails, "Keep the existing AirPods controls installation.");
        Contains(unknownVersion.CompletionDetails(Outcome.DesktopOnly), "Their version is unknown.");
        var unavailable = Choices(true, Target, null, null, State.Unknown);
        Assert(!unavailable.CanChooseControls, "Setup bypassed an unreadable service registration.");
        Contains(unavailable.ControlsDescription, "Check again");
        Contains(unavailable.CompletionDetails(Outcome.ControlsInstalled), "Setup could not check for installed AirPods controls.");
        Contains(unavailable.CompletionDetails(Outcome.ControlsInstalled), "Run Setup again to retry AirPods controls.");

        var blocked = Choices(true, OlderDesktop, false, null, State.Unknown, true);
        Assert(!blocked.CanChooseControls, "Setup permitted AirPods controls while WPods was present.");
        Contains(blocked.ControlsDetails, "Remove it in Installed apps");
        Contains(blocked.CompletionDetails(Outcome.DesktopOnly), "WPods manages Bluetooth on this PC.");
        var unknownWPods = Choices(false, null, false, null, State.Unknown, null);
        Assert(!unknownWPods.CanChooseControls, "Setup bypassed the WPods check.");
        Contains(unknownWPods.ControlsDetails, "You can still set up the desktop app.");

        string fixture = Assembly.GetExecutingAssembly().Location;
        Assert(InstalledFileVersion.Read(fixture) == Target, "File version did not match the fixture's embedded version.");
        Assert(InstalledFileVersion.Read(Path.Combine(Path.GetDirectoryName(fixture), "absent-upgrade-fixture.exe")) == null,
            "An absent executable returned a version.");
        Console.WriteLine("Installer upgrade choices, completion state, and version fixtures passed.");
    }

    private static SetupChoices Choices(bool desktopInstalled, Version desktop, bool? controlsRegistered, Version controls,
        State state, bool? wPodsPresent = false)
    {
        return new SetupChoices(Target, desktopInstalled, desktop,
            new BluetoothProvisioning.Installation(controlsRegistered, controls, state), wPodsPresent);
    }

    private static void CheckServiceState(State state, string expectation)
    {
        var choice = Choices(true, Target, true, Target, state);
        string completion = choice.CompletionDetails(Outcome.ControlsInstalled);
        Contains(completion, expectation);
        Assert(!completion.Contains("The Bluetooth service is running."), "Reported the service running in state " + state);
        Assert(!choice.NeedsRestart(Outcome.ControlsInstalled), "Reported a restart in state " + state);
    }

    private static void Contains(string text, string expected)
    {
        Assert(text.Contains(expected), "Expected \"" + expected + "\" in \"" + text + "\".");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
