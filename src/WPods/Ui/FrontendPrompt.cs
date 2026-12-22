using WPods.Core;

namespace WPods.Ui;

// Before the WebView and Bluetooth session exist, give a manual launch one
// cancellable window. It closes automatically as soon as control is available.
internal static class FrontendPrompt
{
    internal static bool Show(FrontendGate gate)
    {
        bool contrast = SystemInformation.HighContrast;
        using var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        using var title = new Font("Segoe UI", 14, FontStyle.Bold);
        using var body = new Font("Segoe UI", 10);
        using var window = new Form
        {
            Text = AppIdentity.Name, Icon = icon, Font = body,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false,
            BackColor = contrast ? SystemColors.Window : Color.FromArgb(16, 17, 19),
            ForeColor = contrast ? SystemColors.WindowText : Color.White,
        };
        window.HandleCreated += (_, _) =>
            NativeUi.SetWindowInt(window.Handle, NativeUi.DwmwaUseImmersiveDarkMode, contrast ? 0 : 1);
        var stack = new TableLayoutPanel
        {
            ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(24, 20, 24, 20), Margin = Padding.Empty,
        };
        stack.Controls.Add(new Label
        {
            Text = "WPods is open", AutoSize = true, Font = title, Margin = Padding.Empty,
        });
        stack.Controls.Add(new Label
        {
            Text = "Right-click WPods in the system tray and choose Quit WPods. Parity will open automatically.",
            AutoSize = true, MaximumSize = new Size(312, 0), Margin = new Padding(0, 8, 0, 20),
            ForeColor = contrast ? SystemColors.WindowText : Color.FromArgb(196, 198, 204),
        });
        var cancel = new Button
        {
            Text = "Cancel", DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right,
            AutoSize = true, Padding = new Padding(10, 3, 10, 3), Margin = Padding.Empty,
            FlatStyle = contrast ? FlatStyle.System : FlatStyle.Flat,
            BackColor = contrast ? SystemColors.Control : Color.FromArgb(45, 47, 52),
        };
        cancel.FlatAppearance.BorderSize = 0;
        stack.Controls.Add(cancel);
        window.CancelButton = cancel;
        window.Controls.Add(stack);
        using var check = new System.Windows.Forms.Timer { Interval = 250 };
        check.Tick += (_, _) =>
        {
            switch (gate.Next())
            {
                case FrontendGate.Signal.Exit: window.DialogResult = DialogResult.Cancel; break;
                case FrontendGate.Signal.Acquired: window.DialogResult = DialogResult.OK; break;
                case FrontendGate.Signal.Activate: window.Activate(); break;
            }
        };
        check.Start();
        return window.ShowDialog() == DialogResult.OK;
    }
}
