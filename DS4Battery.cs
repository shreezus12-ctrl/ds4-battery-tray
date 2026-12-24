// DS4 Battery: shows a DualShock 4's charge level in the system tray. Nothing else.
// Build with build.bat (uses the C# 5 compiler that ships with Windows).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

[assembly: AssemblyTitle("DS4 Battery")]
[assembly: AssemblyProduct("DS4 Battery")]
[assembly: AssemblyVersion("1.0.0.0")]

enum PowerState { Discharging, Charging, Full, Error }

sealed class Reading
{
    public int Percent;
    public PowerState State;
    public bool Bluetooth;
    public string Method; // how it was read; only shown by the test build

    // The low 4 bits are the level in 10% steps and bit 4 is "cable connected".
    // Same interpretation as Sony's own Linux driver (hid-playstation.c), which
    // reports the middle of each step: level 8 means 80-89%, shown as 85%.
    public static Reading FromStatus(byte status, bool bluetooth, string method)
    {
        int level = status & 0x0F;
        bool cable = (status & 0x10) != 0;
        Reading r = new Reading();
        r.Bluetooth = bluetooth;
        r.Method = method;
        r.Percent = level < 10 ? level * 10 + 5 : 100;
        if (!cable) r.State = PowerState.Discharging;
        else if (level <= 10) r.State = PowerState.Charging;
        else if (level == 11) r.State = PowerState.Full;
        else { r.State = PowerState.Error; r.Percent = 0; } // 14/15: voltage, temperature or charge fault
        return r;
    }

    public string Describe()
    {
        string level = (Percent < 100 ? "~" : "") + Percent + "%";
        switch (State)
        {
            case PowerState.Charging: return level + ", charging";
            case PowerState.Full: return "100%, fully charged";
            case PowerState.Error: return "charging problem";
            default: return level;
        }
    }
}

static class Ds4
{
    const int ReadTimeoutMs = 1000;

    // The controller is opened only for the moment it takes to read one report, and
    // always shared, so DS4Windows, Steam and games can use it freely.
    // Returns null, and the reason why, if there is no readable controller.
    public static Reading Read(out string problem)
    {
        problem = "not connected";
        foreach (string path in FindControllers())
        {
            Reading r = ReadDevice(path, out problem);
            if (r != null) return r;
        }
        return null;
    }

    static Reading ReadDevice(string path, out string problem)
    {
        problem = "no battery data";
        bool bluetooth = path.IndexOf("vid&", StringComparison.OrdinalIgnoreCase) >= 0;
        const uint GENERIC_READ = 0x80000000;

        using (SafeFileHandle handle = Native.Open(path, GENERIC_READ))
        {
            if (handle.IsInvalid)
            {
                // DS4Windows' optional exclusive mode does this. There is no way around it:
                // the DS4 rejects direct requests for a report over both USB and Bluetooth.
                problem = "locked by another app (DS4Windows?)";
                return null;
            }
            Native.HIDP_CAPS caps;
            if (!Native.GetCaps(handle, out caps)) return null;

            // Just listen to what the controller is already sending.
            Reading r = Listen(handle, caps.InputReportByteLength, bluetooth, "listen");
            if (r != null || !bluetooth || caps.FeatureReportByteLength == 0) return r;

            // On Bluetooth the controller starts out sending a short report without
            // battery data. Reading its calibration data switches it to the full one
            // (DS4Windows and Steam do the same thing).
            byte[] feature = new byte[caps.FeatureReportByteLength];
            feature[0] = 0x02;
            if (!Native.HidD_GetFeature(handle, feature, feature.Length)) return null;
            return Listen(handle, caps.InputReportByteLength, true, "switch");
        }
    }

    static Reading Listen(SafeFileHandle handle, int reportLength, bool bluetooth, string method)
    {
        Stopwatch clock = Stopwatch.StartNew();
        // A few short reports can still be queued when the full ones start.
        for (int i = 0; i < 50; i++)
        {
            int left = ReadTimeoutMs - (int)clock.ElapsedMilliseconds;
            if (left <= 0) break;
            byte[] report = Native.ReadReport(handle, reportLength, left);
            if (report == null) break;
            Reading r = Parse(report, bluetooth, method);
            if (r != null) return r;
        }
        return null;
    }

    static Reading Parse(byte[] report, bool bluetooth, string method)
    {
        // USB: report 0x01. Bluetooth: report 0x11, same data two bytes later.
        byte id = bluetooth ? (byte)0x11 : (byte)0x01;
        int start = bluetooth ? 3 : 1;
        if (report.Length < start + 32 || report[0] != id) return null;

        // An all-zero body is an empty answer, not a real controller state
        // (both sticks would have to be held in the top left corner).
        if (report[start] == 0 && report[start + 1] == 0 && report[start + 2] == 0 && report[start + 3] == 0)
            return null;

        // Sony's USB wireless adapter sets this bit while no controller is linked to it.
        if ((report[start + 30] & 0x04) != 0) return null;

        return Reading.FromStatus(report[start + 29], bluetooth, method);
    }

    static List<string> FindControllers()
    {
        List<string> found = new List<string>();
        Guid hid;
        Native.HidD_GetHidGuid(out hid);
        IntPtr set = Native.SetupDiGetClassDevs(ref hid, null, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
        if (set == new IntPtr(-1)) return found;
        try
        {
            Native.SP_DEVICE_INTERFACE_DATA item = new Native.SP_DEVICE_INTERFACE_DATA();
            item.cbSize = Marshal.SizeOf(typeof(Native.SP_DEVICE_INTERFACE_DATA));
            for (int i = 0; Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref item); i++)
            {
                Native.SP_DEVINFO_DATA info = new Native.SP_DEVINFO_DATA();
                info.cbSize = Marshal.SizeOf(typeof(Native.SP_DEVINFO_DATA));
                string path = Native.GetInterfacePath(set, ref item, ref info);
                if (path != null && IsDs4(path) && !IsVirtual(info.DevInst)) found.Add(path);
            }
        }
        finally { Native.SetupDiDestroyDeviceInfoList(set); }
        return found;
    }

    static bool IsDs4(string path)
    {
        string p = path.ToLowerInvariant();
        // USB paths look like "vid_054c&pid_05c4", Bluetooth ones like "vid&0002054c_pid&05c4".
        if (!p.Contains("vid_054c") && !p.Contains("vid&0002054c") && !p.Contains("vid&0001054c")) return false;
        foreach (string pid in new[] { "05c4", "09cc", "0ba0" }) // v1, v2, Sony USB wireless adapter
            if (p.Contains("pid_" + pid) || p.Contains("pid&" + pid)) return true;
        return false;
    }

    // DS4Windows can emulate a DS4, which carries a made-up battery level. Emulated
    // controllers hang off a software bus (ROOT\...) instead of a USB hub.
    static bool IsVirtual(int devInst)
    {
        int node = devInst;
        for (int i = 0; i < 5; i++)
        {
            int parent;
            if (Native.CM_Get_Parent(out parent, node, 0) != 0) return false;
            StringBuilder id = new StringBuilder(400);
            if (Native.CM_Get_Device_ID(parent, id, id.Capacity, 0) != 0) return false;
            string s = id.ToString().ToUpperInvariant();
            if (s.StartsWith("ROOT\\")) return true;
            if (!s.StartsWith("USB\\VID_054C")) return false;
            node = parent;
        }
        return false;
    }
}

sealed class TrayApp : Form
{
#if FAST
    const int PollMs = 100; // for leak testing
#else
    const int PollMs = 30000;
#endif
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "DS4Battery";

    readonly NotifyIcon tray = new NotifyIcon();
    readonly MenuItem status = new MenuItem("Checking...");
    readonly MenuItem autostart = new MenuItem("Start with Windows");
    readonly System.Windows.Forms.Timer deviceChange = new System.Windows.Forms.Timer();
    readonly AutoResetEvent checkNow = new AutoResetEvent(false);

    public TrayApp()
    {
        ShowInTaskbar = false;
        IntPtr unused = Handle; // a real (never shown) window, needed to hear about devices

        status.Enabled = false;
        autostart.Click += delegate { SetAutostart(!GetAutostart()); };
        ContextMenu menu = new ContextMenu(new[] {
            status, new MenuItem("-"), autostart, new MenuItem("Exit", delegate { Quit(); })
        });
        menu.Popup += delegate { autostart.Checked = GetAutostart(); };
        tray.ContextMenu = menu;
        Show(null, "checking...");
        tray.Visible = true;

        deviceChange.Interval = 1500; // let a newly connected controller settle
        deviceChange.Tick += delegate { deviceChange.Stop(); checkNow.Set(); };
        Thread worker = new Thread(CheckLoop);
        worker.IsBackground = true;
        worker.Start();
    }

    protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }

    protected override void WndProc(ref Message m)
    {
        const int WM_DEVICECHANGE = 0x0219, DBT_DEVNODES_CHANGED = 0x0007;
        if (m.Msg == WM_DEVICECHANGE && m.WParam.ToInt64() == DBT_DEVNODES_CHANGED)
        {
            deviceChange.Stop();
            deviceChange.Start();
        }
        base.WndProc(ref m);
    }

    // One long-lived thread: thread pool threads expire between checks, and replacing
    // them each time piles up handles until the next garbage collection.
    void CheckLoop()
    {
        while (true)
        {
            string problem = "not connected";
            Reading r = null;
            try { r = Ds4.Read(out problem); }
            catch (Exception) { } // e.g. unplugged halfway through; the next check sorts it out
            try { BeginInvoke((MethodInvoker)delegate { Show(r, problem); }); }
            catch (InvalidOperationException) { return; } // exiting
            checkNow.WaitOne(PollMs);
        }
    }

    void Show(Reading r, string problem)
    {
        string text = r != null ? r.Describe() : problem;
        status.Text = "Controller: " + text;
        tray.Text = "DS4 controller: " + text;
        Icon old = tray.Icon;
        tray.Icon = TrayIcon.Draw(r);
        if (old != null) { Native.DestroyIcon(old.Handle); old.Dispose(); }
    }

    static bool GetAutostart()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
            return key != null && key.GetValue(RunName) != null;
    }

    static void SetAutostart(bool on)
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) key.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
            else key.DeleteValue(RunName, false);
        }
    }

    void Quit()
    {
        tray.Visible = false;
        Application.Exit();
    }
}

static class TrayIcon
{
    // The number, with a colored charge bar under it. Caller frees the icon handle.
    public static Icon Draw(Reading r)
    {
        using (Bitmap bmp = DrawBitmap(r, SystemInformation.SmallIconSize.Width, LightTaskbar()))
            return Icon.FromHandle(bmp.GetHicon());
    }

    public static Bitmap DrawBitmap(Reading r, int size, bool light)
    {
        Bitmap bmp = new Bitmap(size, size);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            int bar = Math.Max(3, size * 3 / 16);
            string text = r == null ? "-" : r.State == PowerState.Error ? "!" : r.Percent.ToString();
            Color ink = light ? Color.Black : Color.White;
            if (r == null) ink = Color.Gray;
            DrawText(g, text, ink, new RectangleF(0, 0, size, size - bar - 1));

            using (Brush back = new SolidBrush(Color.FromArgb(110, 128, 128, 128)))
                g.FillRectangle(back, 0, size - bar, size, bar);
            if (r != null)
                using (Brush fill = new SolidBrush(BarColor(r)))
                    g.FillRectangle(fill, 0, size - bar, Math.Max(1, size * r.Percent / 100), bar);
        }
        return bmp;
    }

    static void DrawText(Graphics g, string text, Color color, RectangleF box)
    {
        // Scale the glyph outlines to fill the box, so it's readable at 16 pixels.
        using (GraphicsPath path = new GraphicsPath())
        using (FontFamily font = new FontFamily("Segoe UI"))
        using (Brush brush = new SolidBrush(color))
        {
            path.AddString(text, font, (int)FontStyle.Bold, 100, PointF.Empty, StringFormat.GenericTypographic);
            RectangleF b = path.GetBounds();
            float sy = text == "-" ? box.Width * 0.5f / b.Width : box.Height / b.Height;
            float sx = Math.Min(sy, box.Width / b.Width);
            using (Matrix m = new Matrix())
            {
                m.Translate(box.X + (box.Width - b.Width * sx) / 2, box.Y + (box.Height - b.Height * sy) / 2);
                m.Scale(sx, sy);
                m.Translate(-b.X, -b.Y);
                path.Transform(m);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.FillPath(brush, path);
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Default;
        }
    }

    static Color BarColor(Reading r)
    {
        if (r.State == PowerState.Charging) return Color.FromArgb(60, 160, 255);
        if (r.State == PowerState.Full || r.Percent >= 50) return Color.FromArgb(70, 200, 90);
        return r.Percent >= 25 ? Color.FromArgb(245, 180, 40) : Color.FromArgb(240, 70, 60);
    }

    static bool LightTaskbar()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
        {
            object v = key == null ? null : key.GetValue("SystemUsesLightTheme");
            return v is int && (int)v == 1;
        }
    }
}

static class Program
{
#if TEST
    // Test build: print what can be read, and render sample icons.
    static void Main(string[] args)
    {
        for (int i = 0; i < 3; i++)
        {
            string problem;
            Stopwatch clock = Stopwatch.StartNew();
            Reading r = Ds4.Read(out problem);
            Console.WriteLine("{0} ({1} ms)", r == null ? problem :
                r.Describe() + " via " + (r.Bluetooth ? "Bluetooth" : "USB") + "/" + r.Method, clock.ElapsedMilliseconds);
        }
        if (args.Length == 0) return;
        byte[] samples = { 0x01, 0x03, 0x08, 0x0A, 0x14, 0x1A, 0x1B, 0x1F };
        using (Bitmap sheet = new Bitmap((samples.Length + 1) * 144, 288))
        using (Graphics g = Graphics.FromImage(sheet))
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            for (int row = 0; row < 2; row++)
            {
                g.FillRectangle(row == 0 ? Brushes.Black : Brushes.WhiteSmoke, 0, row * 144, sheet.Width, 144);
                for (int i = 0; i <= samples.Length; i++)
                {
                    Reading r = i == samples.Length ? null : Reading.FromStatus(samples[i], false, "");
                    if (row == 0) Console.WriteLine("{0}", r == null ? "none" : samples[i].ToString("X2") + " -> " + r.Describe());
                    using (Bitmap b = TrayIcon.DrawBitmap(r, 16, row == 1))
                        g.DrawImage(b, i * 144 + 8, row * 144 + 8, 128, 128);
                }
            }
            sheet.Save(args[0]);
        }
    }
#else
#if FAST
    const string MutexName = @"Local\DS4BatteryFast";
#else
    const string MutexName = @"Local\DS4Battery";
#endif

    [STAThread]
    static void Main()
    {
        bool first;
        using (Mutex mutex = new Mutex(true, MutexName, out first))
        {
            if (!first) return; // already running
            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            using (TrayApp app = new TrayApp()) Application.Run();
        }
    }
#endif
}

static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid Class; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVINFO_DATA { public int cbSize; public Guid Class; public int DevInst; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
    }

    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);

    [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buffer, int length);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, out HIDP_CAPS caps);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string enumerator, IntPtr parent, int flags);
    [DllImport("setupapi.dll")]
    public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid guid, int index, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int needed, ref SP_DEVINFO_DATA info);

    [DllImport("cfgmgr32.dll")] public static extern int CM_Get_Parent(out int parent, int devInst, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern int CM_Get_Device_ID(int devInst, StringBuilder buffer, int length, int flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, int share, IntPtr security, int mode, int flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(SafeFileHandle h, IntPtr buffer, int length, IntPtr read, IntPtr overlapped);
    [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);
    [DllImport("kernel32.dll")] static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr overlapped, out int count, bool wait);

    public static SafeFileHandle Open(string path, uint access)
    {
        // Share read+write, open existing, overlapped so that reads can time out.
        const int FILE_FLAG_OVERLAPPED = 0x40000000;
        return CreateFile(path, access, 3, IntPtr.Zero, 3, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
    }

    public static bool GetCaps(SafeFileHandle h, out HIDP_CAPS caps)
    {
        caps = new HIDP_CAPS();
        IntPtr data;
        if (!HidD_GetPreparsedData(h, out data)) return false;
        try { return HidP_GetCaps(data, out caps) == 0x00110000; } // HIDP_STATUS_SUCCESS
        finally { HidD_FreePreparsedData(data); }
    }

    public static string GetInterfacePath(IntPtr set, ref SP_DEVICE_INTERFACE_DATA item, ref SP_DEVINFO_DATA info)
    {
        int needed;
        SetupDiGetDeviceInterfaceDetail(set, ref item, IntPtr.Zero, 0, out needed, ref info);
        if (needed <= 0) return null;
        IntPtr detail = Marshal.AllocHGlobal(needed);
        try
        {
            Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6); // cbSize of the header struct
            if (!SetupDiGetDeviceInterfaceDetail(set, ref item, detail, needed, out needed, ref info)) return null;
            return Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
        }
        finally { Marshal.FreeHGlobal(detail); }
    }

    // Reads one input report, or returns null on error or timeout.
    public static byte[] ReadReport(SafeFileHandle h, int length, int timeoutMs)
    {
        const int ERROR_IO_PENDING = 997;
        IntPtr buffer = Marshal.AllocHGlobal(length);
        IntPtr overlapped = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeOverlapped)));
        try
        {
            using (ManualResetEvent done = new ManualResetEvent(false))
            {
                NativeOverlapped o = new NativeOverlapped();
                o.EventHandle = done.SafeWaitHandle.DangerousGetHandle();
                Marshal.StructureToPtr(o, overlapped, false);

                if (!ReadFile(h, buffer, length, IntPtr.Zero, overlapped))
                {
                    if (Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return null;
                    if (!done.WaitOne(timeoutMs)) CancelIoEx(h, overlapped);
                }
                // Waits for the read (or its cancellation) to finish, so the memory is safe to free.
                int count;
                if (!GetOverlappedResult(h, overlapped, out count, true) || count == 0) return null;
                byte[] result = new byte[count];
                Marshal.Copy(buffer, result, 0, count);
                return result;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(overlapped);
            Marshal.FreeHGlobal(buffer);
        }
    }
}
