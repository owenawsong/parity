using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

// Build the real Framework controls in a hidden fixture. Never run Main, Begin or Install.
internal static class SetupLayout
{
    private static readonly Version Product = new Version(0, 33, 1, 0);

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string folder = args[0];
        var empty = new BluetoothProvisioning.Installation(false, null, BluetoothProvisioning.ServiceState.Unknown);
        var old = new Version(0, 19, 7, 0);
        var running = new BluetoothProvisioning.Installation(true, old, BluetoothProvisioning.ServiceState.Running);
        var available = AdapterCheck.Describe(new[] { @"USB\VID_8087&PID_0033&REV_0001" }, false, false);
        var caution = AdapterCheck.Describe(new[] { @"USB\VID_2357&PID_0604&REV_0200" }, false, false);
        var absent = AdapterCheck.Describe(new string[0], false, false);
        Capture(folder, "fresh", new SetupChoices(Product, false, null, empty, false, available));
        Capture(folder, "firstPC", new SetupChoices(Product, false, null, empty, false, available));
        Capture(folder, "caution", new SetupChoices(Product, false, null, empty, false, caution));
        var unknownRevision = AdapterCheck.Describe(new[] { @"USB\VID_2357&PID_0604" }, false, false);
        Capture(folder, "revision", new SetupChoices(Product, false, null, empty, false, unknownRevision));
        Capture(folder, "absent", new SetupChoices(Product, false, null, empty, false, absent));
        Capture(folder, "unidentified", new SetupChoices(Product, false, null, empty, false,
            AdapterCheck.Describe(new string[0], false, true)));
        Capture(folder, "multiple", new SetupChoices(Product, false, null, empty, false,
            AdapterCheck.Describe(new[] { @"USB\VID_8087&PID_0033&REV_0001", @"USB\VID_2357&PID_0604&REV_0300" }, false, false)));
        Capture(folder, "nonusb", new SetupChoices(Product, false, null, empty, false,
            AdapterCheck.Describe(new string[0], true, false)));
        Capture(folder, "managed", new SetupChoices(Product, false, null, empty, true));
        Capture(folder, "unknown", new SetupChoices(Product, false, null,
            new BluetoothProvisioning.Installation(null, null, BluetoothProvisioning.ServiceState.Unknown), false));
        Capture(folder, "upgrade", new SetupChoices(Product, true, old, running, false));
        CheckRadioChange(empty, caution);
        Console.WriteLine("Setup passed eleven layouts and reset the controls choice after a radio change.");
        return 0;
    }

    private static void CheckRadioChange(BluetoothProvisioning.Installation empty, AdapterCheck caution)
    {
        var current = caution;
        using (var form = new SetupWindow(() => new SetupChoices(Product, false, null, empty, false, current)))
        {
            var panel = form.Controls.OfType<TableLayoutPanel>().Single();
            var cards = panel.Controls.OfType<RadioButton>().ToArray();
            var retry = (IButtonControl)panel.Controls.OfType<LinkLabel>().Single();
            cards[1].Checked = true;
            retry.PerformClick();
            if (!cards[1].Checked) throw new InvalidOperationException("Unchanged radio reset selection.");
            current = AdapterCheck.Describe(new[] { @"USB\VID_2357&PID_0604&REV_0200", @"USB\VID_8087&PID_0033" }, false, false);
            retry.PerformClick();
            if (!cards[0].Checked || cards[1].Checked)
                throw new InvalidOperationException("Radio changed behind a warning without resetting consent.");
        }
    }

    private static void Capture(string folder, string name, SetupChoices choice)
    {
        using (var form = new SetupWindow(() => choice, name == "firstPC" ?
            "Setup will also download and install .NET 10 Desktop Runtime and Edge WebView2 from Microsoft." : ""))
        {
            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-30000, -30000);
            form.Opacity = 0;
            form.Show();
            Application.DoEvents();
            var panel = form.Controls.OfType<TableLayoutPanel>().Single();
            var cards = panel.Controls.OfType<RadioButton>().ToArray();
            var button = (Button)form.AcceptButton;
            if (choice.Adapter != null)
            {
                var result = panel.Controls.OfType<Label>().Single(x => x.Text == choice.Adapter.Detail);
                if (!result.Visible || result.Bottom >= cards[0].Top ||
                    !cards[1].AccessibleDescription.Contains(result.Text))
                    throw new InvalidOperationException(name + ": Missing or misplaced Bluetooth result.");
            }
            if (cards.Length != 2 || !cards[0].Checked || cards[1].Enabled != choice.CanChooseControls ||
                cards[0].Bottom >= cards[1].Top || cards[0].Width != cards[1].Width ||
                panel.HorizontalScroll.Visible || (!panel.VerticalScroll.Visible &&
                    (panel.Controls.OfType<Control>().Where(x => x.Visible).Max(x => x.Bottom) > panel.Height ||
                     panel.Height - panel.Controls.OfType<Control>().Where(x => x.Visible).Max(x => x.Bottom) > button.Height * 2)) ||
                button.Width < button.PreferredSize.Width ||
                button.Height < button.Font.Height || button.Text != choice.ActionLabel(false))
                throw new InvalidOperationException(name + ": Missing option, overflow or incorrect default.");
            Save(folder, name, form);
            if (choice.CanChooseControls)
            {
                cards[1].Checked = true;
                if (cards[0].Checked || button.Text != choice.ActionLabel(true))
                    throw new InvalidOperationException(name + ": Incorrect consent label.");
                if (name == "fresh") Save(folder, "controls", form);
            }
            Console.WriteLine("{0} {1}x{2} scroll={3}", name, form.ClientSize.Width, form.ClientSize.Height, panel.VerticalScroll.Visible);
        }
    }

    private static void Save(string folder, string name, Form form)
    {
        using (var image = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
            image.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
        }
    }
}
