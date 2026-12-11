namespace DevicesBatteryManager;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Build helper: writes the app/installer icon.
        if (args.Length == 2 && args[0] == "--write-icon")
        {
            IconRenderer.WriteIco(args[1], DeviceKind.Gamepad, 70);
            return 0;
        }

        // Dev helpers: render sample tray icons / the panel and overlay to PNG files in a folder.
        if (args.Length == 2 && args[0] == "--preview")
        {
            Directory.CreateDirectory(args[1]);
            WritePreview(Path.Combine(args[1], "icons.png"), number: false);
            WritePreview(Path.Combine(args[1], "numbers.png"), number: true);
            WriteUiPreview(args[1]);
            return 0;
        }

        using var mutex = new Mutex(true, "DevicesBatteryManager_SingleInstance", out bool first);
        if (!first) return 0;

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => Log.Write("UI: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Fatal: " + e.ExceptionObject);

        Log.Write("Started " + Environment.ProcessPath);
        Application.Run(new TrayApp());
        return 0;
    }

    static void WriteUiPreview(string folder)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var items = new List<DeviceView>
        {
            new("a", "DualSense", DeviceKind.Gamepad, 65, false, "Bluetooth", "~6h30", false),
            new("b", "Controle Xbox", DeviceKind.Gamepad, 15, false, "nível: baixa (aproximado)", null, false),
            new("c", "DA Carbon Z1", DeviceKind.Mouse, 100, true, "4.27 V · 2.4 GHz", null, false),
            new("d", "QCY H3", DeviceKind.Headphones, 40, false, null, "~9h", false),
        };
        using (var panel = new Ui.PanelForm())
        {
            panel.ShowPanel(items, "Clique direito: opções · Ctrl+Alt+B: overlay");
            Application.DoEvents();
            using var bmp = new System.Drawing.Bitmap(panel.Width, panel.Height);
            panel.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, panel.Width, panel.Height));
            bmp.Save(Path.Combine(folder, "panel.png"));
        }
        using (var overlay = new Ui.OverlayForm())
        {
            overlay.Toggle(items);
            Application.DoEvents();
            using var bmp = new System.Drawing.Bitmap(overlay.Width, overlay.Height);
            overlay.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, overlay.Width, overlay.Height));
            bmp.Save(Path.Combine(folder, "overlay.png"));
        }
    }

    static void WritePreview(string path, bool number)
    {
        var samples = new (DeviceKind Kind, int Pct, bool Charging)[]
        {
            (DeviceKind.Gamepad, 100, false), (DeviceKind.Gamepad, 75, false), (DeviceKind.Headphones, 45, false),
            (DeviceKind.Mouse, 100, true), (DeviceKind.Gamepad, 5, false), (DeviceKind.Mouse, 62, false),
        };
        int[] sizes = { 16, 24, 32 };
        const int zoom = 6, pad = 8;
        int cell = 32 * zoom + pad;
        using var sheet = new System.Drawing.Bitmap(cell * samples.Length + pad, (cell * sizes.Length + pad) * 2);
        using var g = System.Drawing.Graphics.FromImage(sheet);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        for (int theme = 0; theme < 2; theme++)
        {
            bool light = theme == 1;
            int y0 = theme * (cell * sizes.Length + pad);
            g.FillRectangle(new System.Drawing.SolidBrush(light ? System.Drawing.Color.FromArgb(238, 238, 238) : System.Drawing.Color.FromArgb(32, 32, 32)),
                0, y0, sheet.Width, cell * sizes.Length + pad);
            for (int si = 0; si < sizes.Length; si++)
                for (int i = 0; i < samples.Length; i++)
                {
                    using var bmp = IconRenderer.Render(samples[i].Kind, samples[i].Pct, samples[i].Charging, sizes[si], light, number);
                    int scale = 32 * zoom / sizes[si];
                    g.DrawImage(bmp, pad + i * cell, y0 + pad + si * cell, sizes[si] * scale, sizes[si] * scale);
                }
        }
        sheet.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }
}
