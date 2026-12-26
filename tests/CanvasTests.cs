using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using StrokeController;

internal static class CanvasTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static int passed, failed;
    private static readonly List<string> failures = new List<string>();

    private static object Get(object target, string field)
    {
        Type t = target.GetType();
        while (t != null)
        {
            FieldInfo f = t.GetField(field, Flags);
            if (f != null) return f.GetValue(target);
            PropertyInfo p = t.GetProperty(field, Flags);
            if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(target, null);
            t = t.BaseType;
        }
        throw new InvalidOperationException("Missing field/property " + field);
    }
    private static void Set(object target, string field, object value)
    {
        Type t = target.GetType();
        while (t != null)
        {
            FieldInfo f = t.GetField(field, Flags);
            if (f != null) { f.SetValue(target, value); return; }
            t = t.BaseType;
        }
        throw new InvalidOperationException("Missing field " + field);
    }
    private static object Call(object target, string method, params object[] args)
    {
        Type t = target.GetType();
        while (t != null)
        {
            MethodInfo m = t.GetMethod(method, Flags, null, Type.EmptyTypes, null);
            if (m != null && m.GetParameters().Length == 0) return m.Invoke(target, null);
            MethodInfo[] all = t.GetMethods(Flags);
            foreach (MethodInfo candidate in all)
            {
                if (candidate.Name != method) continue;
                ParameterInfo[] ps = candidate.GetParameters();
                if (ps.Length != args.Length) continue;
                bool ok = true;
                for (int i = 0; i < ps.Length; i++)
                    if (args[i] != null && !ps[i].ParameterType.IsInstanceOfType(args[i])) { ok = false; break; }
                if (ok) return candidate.Invoke(target, args);
            }
            t = t.BaseType;
        }
        throw new InvalidOperationException("Missing method " + method);
    }
    private static bool Is(object target, string prop)
    {
        PropertyInfo p = target.GetType().GetProperty(prop, Flags);
        return (bool)p.GetValue(target, null);
    }
    private static string Str(object target, string field) { object v = Get(target, field); return v == null ? "" : v.ToString(); }

    private static void Check(bool condition, string name)
    {
        if (condition) { passed++; return; }
        failed++; failures.Add(name);
        Console.WriteLine("FAIL: " + name);
    }
    private static void Section(string name) { Console.WriteLine("-- " + name); }
    private static bool Near(float a, float b, float eps = 0.02f) { return Math.Abs(a - b) <= eps; }
    private static bool Near(decimal a, decimal b) { return Math.Abs(a - b) <= 0.0001m; }

    // ---------------- Telemetry & protocol helpers ----------------
    private static string Frame(int raw, int pos, int target, string state, string status, string fault, int current, int mask, int span, int speed, int tol, int limit, int invert, int count, int dirty, int cap, int nearTenth, int nearDuty, int startup, int overConfirm)
    {
        return String.Format(CultureInfo.InvariantCulture, "T,{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},7,{13},{14},{15},{16},{17},{18},{19}",
            raw, pos, target, state, status, fault, current, mask, span, speed, tol, limit, invert, count, dirty, cap, nearTenth, nearDuty, startup, overConfirm);
    }
    private static string IdleFrame(int speed, int dirty)
    {
        return Frame(2000, 284, 350, "IDLE", "OK", "NONE", 0, 3, 500, speed, 5, 660, 0, 6, dirty, 249, 30, 75, 0, 80);
    }
    private static string IdleFrame() { return IdleFrame(90, 0); }
    private static string CalListLine()
    {
        return "C,6,0,1390,100,1910,200,2370,300,2760,400,3090,500,3355";
    }
    private static void Feed(MainForm f, string line) { f.HandleLine(line); }
    private static void Refresh(MainForm f)
    {
        if (f.DemoMode) Call(f, "DemoTick"); else Feed(f, IdleFrame());
    }
    private static bool HasPoint(MainForm f, int position, int raw)
    {
        foreach (CalibrationPoint p in f.Points) if (p.Position == position && (raw < 0 || p.Raw == raw)) return true;
        return false;
    }
    private static void Update(MainForm f) { Call(f, "UpdateControls"); }

    // ---------------- Pixel click simulation (100% snapshot canvas, pad 8, scale 1) ----------------
    private class ZoneInfo { public string Id; public RectangleF Rect; }
    private static List<ZoneInfo> Zones(MainForm f)
    {
        List<ZoneInfo> result = new List<ZoneInfo>();
        IEnumerable raw = (IEnumerable)Get(f, "regions");
        foreach (object z in raw)
        {
            ZoneInfo info = new ZoneInfo();
            info.Id = (string)Get(z, "Id");
            info.Rect = (RectangleF)Get(z, "Rect");
            result.Add(info);
        }
        return result;
    }
    private static RectangleF Zone(MainForm f, string id)
    {
        foreach (ZoneInfo z in Zones(f)) if (z.Id == id) return z.Rect;
        throw new InvalidOperationException("Zone not found: " + id + " in [" + string.Join(",", Zones(f).ConvertAll(delegate(ZoneInfo z) { return z.Id; }).ToArray()) + "]");
    }
    private static bool HasZone(MainForm f, string id)
    {
        foreach (ZoneInfo z in Zones(f)) if (z.Id == id) return true;
        return false;
    }
    private static void Render(MainForm f) { Render(f, 1136, 696); }
    private static void Render(MainForm f, int w, int h)
    {
        using (Bitmap bmp = f.RenderSceneBitmap(w, h, false)) { }
    }
    private static int Px(RectangleF logical, bool vertical) { return (int)Math.Round((vertical ? logical.Y + logical.Height / 2f : logical.X + logical.Width / 2f) + 8f); }
    private static void MouseDown(MainForm f, int x, int y)
    {
        Call(f, "OnCanvasMouseDown", f, new MouseEventArgs(MouseButtons.Left, 1, x, y, 0));
    }
    private static void MouseUp(MainForm f, int x, int y)
    {
        Call(f, "OnCanvasMouseUp", f, new MouseEventArgs(MouseButtons.Left, 1, x, y, 0));
    }
    private static void MouseMove(MainForm f, int x, int y)
    {
        Call(f, "OnCanvasMouseMove", f, new MouseEventArgs(MouseButtons.Left, 0, x, y, 0));
    }
    private static void Click(MainForm f, string id)
    {
        RectangleF r = Zone(f, id);
        int x = Px(r, false), y = Px(r, true);
        MouseDown(f, x, y); MouseUp(f, x, y);
    }
    private static void KeyDown(MainForm f, Keys k) { Call(f, "OnCanvasKeyDown", f, new KeyEventArgs(k)); }
    private static void KeyPress(MainForm f, char c) { Call(f, "OnCanvasKeyPress", f, new KeyPressEventArgs(c)); }
    private static void SetText(MainForm f, string id, string text) { f.FieldById(id).Text = text; Update(f); }

    private static MainForm NewConnected(out List<string> writes)
    {
        MainForm f = new MainForm(false, true);
        List<string> log = new List<string>();
        writes = log;
        f.TestConnected = true;
        f.TestWrite = delegate(string cmd) { log.Add(cmd); };
        Feed(f, IdleFrame());
        Feed(f, CalListLine());
        return f;
    }

    private static void DriveCalibrationSave(MainForm f, List<string> writes, int start, string finalList, bool failAtSave)
    {
        int cursor = start, guard = 0;
        while (cursor < writes.Count && guard++ < 60)
        {
            string cmd = writes[cursor++];
            if (cmd == "SAVE" && failAtSave) { Feed(f, "A,ERR,FLASH_SAVE"); return; }
            if (cmd == "CAL_LIST") { if (finalList != null) Feed(f, finalList); Feed(f, "A,OK,CAL_LIST"); }
            else if (cmd == "CAL_CLEAR") Feed(f, "A,OK,CAL_CLEARED");
            else if (cmd.StartsWith("CAL_SET ", StringComparison.Ordinal)) Feed(f, "A,OK,CAL_SET");
            else if (cmd == "SAVE") Feed(f, "A,OK,SAVED");
            else Feed(f, "A,OK," + cmd);
        }
    }

    [STAThread]
    private static int Main()
    {
        try
        {
            ProtocolTests();
            ThemeTests();
            HostTests();
            LayoutTests();
            InteractionTests();
            FieldTests();
            SettingsTests();
            CalibrationTests();
            FeedbackAndIconTests();
            SerialMonitorTests();
            PerformanceTests();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("HARNESS ERROR: " + error);
            return 2;
        }
        Console.WriteLine("RESULT " + passed + "/" + (passed + failed) + " checks passed.");
        if (failed > 0) { Console.WriteLine("FAILED: " + string.Join(" | ", failures.ToArray())); return 1; }
        return 0;
    }

    private static void ProtocolTests()
    {
        Section("protocol");
        Telemetry t;
        Check(Telemetry.TryParse(IdleFrame(), out t) && t.Raw == 2000 && t.Position == 284 && t.Target == 350 && t.Span == 500 && t.Speed == 90 && t.Mask == 3 && t.Count == 6 && t.Capacity == 249 && t.NearTargetTenth == 30 && t.NearTargetDuty == 75 && t.StartupDelayMs == 0 && t.OverCurrentConfirmMs == 80 && t.PositionValid, "valid 22-field V7 frame parses");
        t = null;
        Check(Telemetry.TryParse(Frame(1390, 0, -1, "IDLE", "UNCALIBRATED", "NONE", 0, 0, 500, 90, 5, 660, 0, 0, 0, 249, 30, 75, 0,80), out t) && !t.PositionValid && t.Fault == "NONE", "uncalibrated frame keeps fault=NONE");

        string[] bad = {
            "T,2000,284,350,IDLE,OK,NONE,0,3,500,90,5,660,0,6,0,7,249,30,75,0,80",
            Frame(2000, 284, 350, "IDLE", "OK", "NONE", 0, 3, 500, 24, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80),
            Frame(2000, 284, 350, "IDLE", "OK", "NONE", 0, 3, 500, 90, 5, 660, 2, 6, 0, 249, 30, 75, 0, 80),
            Frame(2000, 284, 350, "JUMP", "OK", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80),
            Frame(2000, 284, 350, "IDLE", "WEIRD", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80),
            Frame(2000, 284, 350, "IDLE", "OK", "FIRE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80),
            Frame(2000, 284, 350, "IDLE", "OK", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 250, 30, 75, 0, 80),
            Frame(2000, 284, 350, "IDLE", "OK", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 15, 80),
            Frame(-1, 284, 350, "IDLE", "OK", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80),
            Frame(2000, 501, 350, "IDLE", "OK", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80),
            Frame(2000, 284, 501, "IDLE", "OK", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80),
            Frame(2000, 284, 350, "IDLE", "OK", "NONE", 0, 3, 500, 90, 5, 660, 0, 1, 0, 249, 30, 75, 0, 80),
            Frame(2000, 284, 350, "IDLE", "OK", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 5, 30, 75, 0, 80)
        };
        bool allRejected = true; int rejected = 0;
        for (int i = 0; i < bad.Length; i++) { Telemetry x; if (!Telemetry.TryParse(bad[i], out x)) rejected++; else allRejected = false; }
        Check(allRejected && rejected == bad.Length, "invalid telemetry frames rejected (" + rejected + "/" + bad.Length + ")");
        Check(Telemetry.TryParse(Frame(2000, 284, 350, "IDLE", "TARGET_REACHED", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80), out t) && t.PositionValid, "TARGET_REACHED accepted");
        Check(Telemetry.TryParse(Frame(2000, 284, 350, "IDLE", "SENSOR_INVALID", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80), out t) && !t.PositionValid, "SENSOR_INVALID is not position-valid");

        List<CalibrationPoint> pts;
        Check(CalibrationPoint.TryParseList(CalListLine(), 500, 249, out pts) && pts.Count == 6 && pts[1].Position == 100 && pts[5].Raw == 3355, "valid calibration list parses");
        string[] badLists = {
            "C,2,0,1390,100,1910,200,2370",
            "C,3,0,1390,4,1910,100,2370",
            "C,3,0,1390,100,1396,200,2370",
            "C,3,0,1390,100,2500,200,2370",
            "C,2,0,1500,500,1550",
            "C,2,0,1390,501,3355"
        };
        bool listsRejected = true; int listCount = 0;
        for (int i = 0; i < badLists.Length; i++) if (!CalibrationPoint.TryParseList(badLists[i], 500, 249, out pts)) listCount++; else listsRejected = false;
        Check(listsRejected && listCount == badLists.Length, "invalid calibration lists rejected (" + listCount + "/" + badLists.Length + ")");
    }

    private static void ThemeTests()
    {
        Section("theme / fonts");
        CanvasTheme d = CanvasTheme.Dark(), l = CanvasTheme.Light();
        Check(d.Window == Color.FromArgb(0x20, 0x21, 0x24) && d.Panel == Color.FromArgb(0x29, 0x2a, 0x2d) && d.Line == Color.FromArgb(0x3c, 0x40, 0x43) && d.Primary == Color.FromArgb(0x8a, 0xb4, 0xf8) && d.Danger == Color.FromArgb(0xd9, 0x30, 0x25), "dark palette matches Chrome-like neutral scale");
        Check(l.Window.ToArgb() == Color.FromArgb(0xf1, 0xf3, 0xf4).ToArgb() && l.Panel.ToArgb() == Color.White.ToArgb() && l.Primary.ToArgb() == Color.FromArgb(0x0b, 0x57, 0xd0).ToArgb(), "light palette matches");
        Check(CanvasTheme.Alpha(Color.White, 0.5f).A == 128 && CanvasTheme.Blend(Color.Black, Color.White, 0.5f).R == 128, "Alpha/Blend helpers exact");
        Check(Object.ReferenceEquals(UiFonts.Body, UiFonts.Body) && Object.ReferenceEquals(UiFonts.Position, UiFonts.Position), "fonts are cached (no per-frame Font allocation)");
        Check(UiFonts.Position.Size == 37f && UiFonts.Position.Unit == GraphicsUnit.Point, "position font is a 37pt point font so ScaleTransform rasterizes it as vectors");
    }

    private static void HostTests()
    {
        Section("single-window host");
        using (MainForm f = new MainForm(false, true))
        {
            Check(f.Controls.Count == 0 && f.OwnedForms.Length == 0 && f.Region == null, "zero child controls, zero owned overlay forms, no Form.Region");
            Check(f.FormBorderStyle == FormBorderStyle.None && f.AutoScaleMode == AutoScaleMode.None && f.KeyPreview, "borderless form, manual scaling, KeyPreview");
            Check(f.ClientSize == new Size(1136, 696) && f.MinimumSize == new Size(884, 540), "window is 1136x696 (1120x680 + 8px pad sides), minimum 884x540 at 100% DPI");
            CreateParams cp = (CreateParams)typeof(MainForm).GetProperty("CreateParams", Flags).GetValue(f, null);
            Check((cp.ExStyle & 0x00080000) != 0 && (cp.ExStyle & 0x00000020) == 0, "WS_EX_LAYERED set, WS_EX_TRANSPARENT not set");
            Check((cp.Style & 0x00040000) != 0 && (cp.Style & 0x00C00000) == 0, "WS_THICKFRAME kept, WS_CAPTION removed");
            Timer ft = (Timer)Get(f, "frameTimer");
            Check(!ft.Enabled, "snapshot mode does not start the frame timer");
        }

        // LayeredSurface DIB reuse + pixel format + ULW safety.
        Type lsType = typeof(MainForm).GetNestedType("LayeredSurface", BindingFlags.NonPublic);
        Check(lsType != null, "LayeredSurface type exists");
        object surface = Activator.CreateInstance(lsType, true);
        try
        {
            Call(surface, "Ensure", 1136, 696);
            IntPtr hdc1 = (IntPtr)Get(surface, "hdc"), hb1 = (IntPtr)Get(surface, "hBitmap"), bits1 = (IntPtr)Get(surface, "bits");
            Bitmap bmp = (Bitmap)Get(surface, "bitmap");
            Check((bool)Get(surface, "IsValid") && bmp != null && bmp.Width == 1136 && bmp.Height == 696 && bmp.PixelFormat == PixelFormat.Format32bppPArgb && bits1 != IntPtr.Zero, "CreateDIBSection surface is 32bpp Parse-able PArgb bitmap backed by shared bits");
            Call(surface, "Ensure", 1136, 696);
            Check((IntPtr)Get(surface, "hdc") == hdc1 && (IntPtr)Get(surface, "hBitmap") == hb1 && Object.ReferenceEquals(Get(surface, "bitmap"), bmp), "same-size resize/repaint reuses the DIB, HDC and bitmap");
            using (Graphics g = (Graphics)Call(surface, "BeginGraphics")) { Check(g.TextRenderingHint == TextRenderingHint.ClearTypeGridFit && g.PixelOffsetMode == PixelOffsetMode.None, "surface graphics uses ClearTypeGridFit without half-pixel shift for crisp text on opaque layers"); }
            Call(surface, "Ensure", 900, 560);
            Check((IntPtr)Get(surface, "hdc") != hdc1 && (IntPtr)Get(surface, "hBitmap") != hb1 && (bool)Get(surface, "IsValid") && (int)Get(surface, "Width") == 900, "size change rebuilds the DIB");
            Call(surface, "Dispose");
            Check(!(bool)Get(surface, "IsValid"), "Dispose releases DIB/HDC");
        }
        finally { ((IDisposable)surface).Dispose(); }

        using (Bitmap probe = new Bitmap(16, 16))
        using (Graphics g = Graphics.FromImage(probe))
        {
            MainForm.SetGraphicsQuality(g);
            Check(g.TextRenderingHint == TextRenderingHint.ClearTypeGridFit && g.SmoothingMode == SmoothingMode.AntiAlias && g.PixelOffsetMode == PixelOffsetMode.None && g.CompositingQuality != CompositingQuality.HighQuality, "SetGraphicsQuality uses ClearTypeGridFit + AntiAlias without half-pixel offset or slow software compositing");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f);
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                Color center = bmp.GetPixel(568, 400), corner = bmp.GetPixel(1, 1), card = bmp.GetPixel(30, 250);
                Check(bmp.PixelFormat == PixelFormat.Format32bppPArgb && center.A == 255 && center.R == 0x29 && center.G == 0x2a && center.B == 0x2d, "rendered scene is PArgb, opaque card pixel is #292A2D");
                Check(corner.A <= 8, "outer padding corner is transparent (alpha " + corner.A + "), so desktop shows through with soft shadow only");
                Check(card.A == 255 && card.R == 0x29 && card.G == 0x2a, "inside rounded left card is opaque");
                bool interiorOpaque = true;
                for (int y = 24; y < 696 - 24 && interiorOpaque; y += 3)
                    for (int x = 24; x < 1136 - 24; x += 3)
                        if (bmp.GetPixel(x, y).A != 255) { interiorOpaque = false; break; }
                Check(interiorOpaque, "ClearType text keeps every interior pixel fully opaque (no alpha damage on layered DIB)");
            }
            using (Bitmap max = f.RenderSceneBitmap(1000, 700, true))
            {
                Color c = max.GetPixel(0, 0), c2 = max.GetPixel(999, 699), inner = max.GetPixel(12, 12);
                Check(c.A == 255 && c2.A == 255 && inner.A == 255 && inner.R == 0x20 && inner.G == 0x21 && inner.B == 0x24, "maximized render fills the whole client rectangle with opaque square corners (radius 0, pad 0)");
            }
            Check(f.Controls.Count == 0, "rendering never creates child handles");
        }
    }

    private static void LayoutTests()
    {
        Section("geometry & 4-column alignment");
        int[] widths = { 1136, 1420, 1704, 900, 884 };
        int[] heights = { 696, 870, 1044, 560, 540 };
        float[] expectedScale = { 1f, 1.25446f, 1.50714f, 0.78929f, 0.78f };
        for (int i = 0; i < widths.Length; i++)
        {
            using (MainForm f = new MainForm(true, true))
            {
                Refresh(f);
                using (Bitmap bmp = f.RenderSceneBitmap(widths[i], heights[i], false)) { }
                float winW = (float)Get(f, "winW"), winH = (float)Get(f, "winH");
                float contentW = widths[i] - 16f, contentH = heights[i] - 16f;
                float scale = Math.Max(0.78f, Math.Min(Math.Min(contentW / 1120f, contentH / 680f), 2.6f));
                Check(Near(scale, expectedScale[i], 0.002f) && Near(winW, contentW / scale, 0.05f) && Near(winH, contentH / scale, 0.05f), "scale " + widths[i] + "x" + heights[i] + " -> " + scale.ToString("0.000", CultureInfo.InvariantCulture) + ", logical " + winW.ToString("0.0", CultureInfo.InvariantCulture) + "x" + winH.ToString("0.0", CultureInfo.InvariantCulture));
                RectangleF jl = (RectangleF)Get(f, "jogRetractRect"), jr = (RectangleF)Get(f, "jogExtendRect");
                RectangleF tf = (RectangleF)Get(f, "targetFieldRect"), mb = (RectangleF)Get(f, "moveButtonRect");
                RectangleF[] presets = (RectangleF[])Get(f, "presetRects");
                RectangleF left = (RectangleF)Get(f, "leftCardRect"), right = (RectangleF)Get(f, "rightCardRect");
                bool equalRows = Near(jl.Width, jr.Width) && Near(jl.Width, tf.Width) && Near(tf.Width, mb.Width) && Near(jl.Height, 48f) && Near(tf.Height, 48f) && Near(jr.Height, 48f) && Near(mb.Height, 48f);
                Check(equalRows, "4-col grid: jog pair and target/move pair share exact 2-column widths and 48px height");
                float centerSeam = (jl.Right + jr.Left) / 2f, targetSeam = (tf.Right + mb.Left) / 2f, cardCenter = (left.Left + left.Right) / 2f;
                Check(Near(centerSeam, targetSeam) && Near(centerSeam, cardCenter) && Near(jl.Right, tf.Right) && Near(jr.Left, mb.Left), "center seams converge on the same vertical line at " + centerSeam.ToString("0.00", CultureInfo.InvariantCulture));
                float colW = (jl.Width - 10f) / 2f;
                Check(Near(jr.Left - jl.Right, 10f) && Near(presets[0].X, jl.X + colW + 10f) && Near(presets[0].Width, colW) && Near(presets[1].X, jr.X) && Near(presets[2].X, mb.X + colW + 10f) && Near(presets[2].Right, mb.Right) && Near(presets[0].Height, 28f), "quick presets occupy columns 1/2/3 and align flush with the right edge of the 2+2 rows");
                Check(left.Left >= 0 && left.Right < right.Left && right.Right <= winW + 0.01f && presets[2].Right <= left.Right && presets[2].X >= left.X, "cards and controls stay inside the logical window at every scale");
            }
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f);
            Render(f);
            string[] ids = { "move", "jogRetract", "jogExtend", "preset0", "preset1", "preset2", "target", "tab0", "tab1", "tab2", "captureAdc", "addPoint", "clearCal", "saveCal", "calTrash0", "portPicker", "theme", "min", "max", "close", "stop", "connect" };
            bool all = true; string missing = "";
            for (int i = 0; i < ids.Length; i++) if (!HasZone(f, ids[i])) { all = false; missing += ids[i] + " "; }
            Check(all && !HasZone(f, "applySettings") && !HasZone(f, "calManageHeader") && !HasZone(f, "deletePoint") && !HasZone(f, "undoPoint") && !HasZone(f, "reloadCal") && !HasZone(f, "drawerScrollDrag"), "calibration view registers fixed entry/table/bottom zones and no legacy management drawer zones" + (missing.Length > 0 ? " (missing " + missing + ")" : ""));
            int count = Zones(f).Count;
            Check(count > 24 && count < 80, "hit zone table stays compact (" + count + " zones)");
        }
    }

    private static void InteractionTests()
    {
        Section("input pump / left card");
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f);
            Check(f.DemoMode && Str(f, "linkText") == "离线演示" && f.PointCount == 6 && Str(f, "positionValueText") == "28.4" && f.FieldById("target").Text == "35.0" && f.MoveEnabled && f.JogEnabled, "demo mode starts in a connected idle state with 28.4 mm feedback");
            Render(f);
            Click(f, "preset1");
            Check(f.FieldById("target").Text == "25.0" && Str(f, "activeField") == "target" && (bool)Get(f, "selectAll"), "clicking 25 mm quick preset fills target and focuses the field");
            KeyDown(f, Keys.Enter);
            for (int i = 0; i < 60; i++) Call(f, "DemoTick");
            Check(Near((decimal)Get(f, "demoPosition"), 25.0m) && Str(f, "targetStatText") == "25.0 mm" && Str(f, "errorStatText") == "0.0 mm", "Enter moves to 25.0 mm in demo and live stats follow position");
        }

        using (MainForm f = new MainForm(false, true))
        {
            f.TestConnected = true;
            Feed(f, IdleFrame());
            Set(f, "frameDirty", false);
            Check(!(bool)Get(f, "frameDirty"), "clearing frameDirty simulates a fully painted idle frame");
            Feed(f, Frame(2150, 300, 350, "MOVE", "OK", "NONE", 120, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80));
            Check((bool)Get(f, "frameDirty") && Str(f, "positionValueText") == "30.0", "new telemetry marks the frame dirty and updates the live position so the 33ms frame timer repaints");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            RectangleF track = (RectangleF)Get(f, "gaugeTrackRect");
            int y = (int)Math.Round(track.Y + track.Height / 2f + 8f);
            int x25 = (int)Math.Round(track.X + track.Width * 0.25f + 8f);
            int x50 = (int)Math.Round(track.X + track.Width * 0.5f + 8f);
            MouseDown(f, x25, y); MouseMove(f, x50, y); MouseUp(f, x50, y);
            Check(f.FieldById("target").Text == "25.0" && Str(f, "dragKind") == "", "dragging the progress track maps pixels back to logical mm (25.0) and releases cleanly");
            MouseDown(f, (int)Math.Round(track.Right + 8f), y); MouseUp(f, (int)Math.Round(track.Right + 8f), y);
            Check(f.FieldById("target").Text == "50.0", "clamped gauge drag reaches full span");
        }

        using (MainForm f = new MainForm(true, true))
        {
            List<string> writes = new List<string>();
            Refresh(f); f.TestWrite = delegate(string cmd) { writes.Add(cmd); };
            Render(f);
            RectangleF je = Zone(f, "jogExtend");
            int x = Px(je, false), y = Px(je, true);
            MouseDown(f, x, y);
            Check(writes.Count == 1 && writes[0] == "JOG EXTEND" && !f.JogEnabled && Str(f, "jogCommand") == "JOG EXTEND", "holding 伸出 sends JOG EXTEND once and disables both jog buttons while held");
            MouseUp(f, x, y);
            Check(writes.Count == 2 && writes[1] == "STOP" && (bool)Get(f, "jogExtendEnabled") && (bool)Get(f, "jogRetractEnabled"), "releasing the jog button sends STOP and re-enables jog");
        }

        using (MainForm f = new MainForm(true, true))
        {
            List<string> writes = new List<string>();
            Refresh(f); f.TestWrite = delegate(string cmd) { writes.Add(cmd); };
            Render(f);
            Click(f, "portPicker"); Render(f);
            Click(f, "tab1"); // behind popup: should only close the popup and not switch tabs
            Check(!(bool)Get(f, "popupOpen") && f.drawerIndex == 0 && writes.Count == 0, "clicking behind an open popup closes it and is swallowed (no tab change, no command leaked)");
            Click(f, "portPicker"); Render(f);
            List<ZoneInfo> popup = Zones(f).FindAll(delegate(ZoneInfo z) { return z.Id.StartsWith("popup"); });
            Check(popup.Count >= 2, "port popup registers its own item hit zones (" + popup.Count + ")");
            ZoneInfo demoItem = popup[popup.Count - 1];
            MouseDown(f, Px(demoItem.Rect, false), Px(demoItem.Rect, true)); MouseUp(f, Px(demoItem.Rect, false), Px(demoItem.Rect, true));
            Check(!f.DemoMode && !(bool)Get(f, "popupOpen"), "choosing 退出离线演示 leaves demo mode and closes popup");
            // Enter demo again from the popup, then exit through 连接实机 path.
            Render(f); Click(f, "portPicker"); Render(f);
            popup = Zones(f).FindAll(delegate(ZoneInfo z) { return z.Id.StartsWith("popup"); });
            demoItem = popup[popup.Count - 1];
            MouseDown(f, Px(demoItem.Rect, false), Px(demoItem.Rect, true)); MouseUp(f, Px(demoItem.Rect, false), Px(demoItem.Rect, true));
            Check(f.DemoMode && !(bool)Get(f, "popupOpen"), "choosing 离线演示（不连接电机） enters demo mode and closes popup");
        }

        using (MainForm f = new MainForm(true, true))
        {
            List<string> writes = new List<string>();
            Refresh(f); f.TestWrite = delegate(string cmd) { writes.Add(cmd); };
            Render(f);
            Click(f, "theme");
            Check(f.Theme.IsLight, "theme toggle switches to light palette");
            Click(f, "theme");
            Check(!f.Theme.IsLight, "theme toggle switches back to dark palette");
            f.BeginField("target", "35.0", true); f.OpenPorts();
            f.EmergencyStop();
            Check(writes.Count == 1 && writes[0] == "STOP" && Str(f, "activeField") == "" && !(bool)Get(f, "popupOpen"), "EmergencyStop closes field/popup and always writes STOP");
        }
    }

    private static void FieldTests()
    {
        Section("inline input fields / keyboard");
        List<string> writes;
        using (MainForm f = NewConnected(out writes))
        {
            Render(f);
            Click(f, "target");
            Check(Str(f, "activeField") == "target" && (bool)Get(f, "selectAll"), "clicking target field activates inline editor with select-all");
            KeyPress(f, '4'); KeyPress(f, '2'); KeyPress(f, '.'); KeyPress(f, '5');
            Check(f.FieldById("target").Text == "42.5" && (int)Get(f, "caretPos") == 4, "typing replaces selection and enforces one decimal point");
            KeyPress(f, '.'); KeyPress(f, 'x');
            Check(f.FieldById("target").Text == "42.5", "duplicate dot and letters are rejected");
            KeyDown(f, Keys.Back);
            Check(f.FieldById("target").Text == "42.", "Backspace edits at caret");
            KeyPress(f, '7');
            writes.Clear(); KeyDown(f, Keys.Enter);
            Check(writes.Count == 1 && writes[0] == "MOVE 42.7", "Enter in target field sends MOVE 42.7");
        }

        using (MainForm f = NewConnected(out writes))
        {
            f.BeginField("target", "35.0", true);
            KeyPress(f, '-'); KeyPress(f, '5');
            Check(f.FieldById("target").Text == "-5" && (bool)Get(f, "targetError") && !f.MoveEnabled, "negative target is accepted as text but blocks move (inline validation)");
            writes.Clear(); KeyDown(f, Keys.Enter);
            Check(writes.Count == 0, "invalid target does not send MOVE");
        }

        using (MainForm f = NewConnected(out writes))
        {
            f.BeginField("speed", "", true);
            string input = "1234567";
            for (int i = 0; i < input.Length; i++) KeyPress(f, input[i]);
            Check(f.FieldById("speed").Text == "12345", "field MaxLength caps speed input at 5 characters");
            f.BeginField("span", "50", true);
            KeyDown(f, Keys.Left); KeyDown(f, Keys.Home); KeyDown(f, Keys.End); KeyDown(f, Keys.Delete);
            Check(f.FieldById("span").Text == "50", "Home/End/Left/Delete keys are handled without corrupting the text");
        }

        using (MainForm f = NewConnected(out writes))
        {
            f.SwitchDrawer(1); f.settingsOpenGroup = 0; Render(f);
            List<string> order = (List<string>)Get(f, "focusOrder");
            Check(order.Count >= 3 && order.Contains("span") && order.Contains("nearDistance") && order.Contains("tolerance"), "focus order only contains visible settings fields (" + string.Join(",", order.ToArray()) + ")");
            f.BeginField("span", "50", true);
            KeyDown(f, Keys.Tab);
            string firstNext = Str(f, "activeField");
            Check(firstNext != "span" && order.Contains(firstNext), "Tab moves focus to the next visible field: " + firstNext);
            KeyDown(f, Keys.Escape);
            Check(Str(f, "activeField") == "" && writes.Count >= 1 && writes[writes.Count - 1] == "STOP", "Esc cancels editing through EmergencyStop (STOP sent)");
        }
    }

    private static void SettingsTests()
    {
        Section("settings page: draft / apply / save");
        List<string> writes;
        using (MainForm f = NewConnected(out writes))
        {
            f.SwitchDrawer(1); f.settingsOpenGroup = 0; Render(f);
            Check(!(bool)Get(f, "applyEmphasized") && !(bool)Get(f, "settingsSaveEmphasized") && (bool)Get(f, "applyEnabled") && (bool)Get(f, "saveEnabled") && Str(f, "draftHintText") == "参数与 Flash 一致。", "synced idle board: both buttons are quiet/enabled and hint reads Flash-consistent");
            Click(f, "tab1");
            f.SwitchDrawer(1); f.settingsOpenGroup = 1; Render(f);
            Check(HasZone(f, "invertToggle"), "motion group exposes custom toggle hit zone");
            Click(f, "invertToggle");
            Check((bool)Get(f, "invertChecked") && (bool)Get(f, "applyEmphasized") && !(bool)Get(f, "saveEnabled"), "flipping invert marks draft -> 应用 emphasized, 保存 disabled");
            Click(f, "invertToggle");
            Check(!(bool)Get(f, "invertChecked") && !(bool)Get(f, "applyEmphasized"), "flipping invert back clears draft emphasis");
            f.settingsOpenGroup = 0; SetText(f, "speed", "80"); Render(f);
            Check((bool)Get(f, "applyEmphasized") && !(bool)Get(f, "settingsSaveEmphasized") && !(bool)Get(f, "saveEnabled") && Str(f, "draftHintText").Contains("未应用的修改"), "editing speed to 80 creates draft: only 应用 is emphasized, 保存 disabled");
            SetText(f, "speed", "24"); Render(f);
            writes.Clear(); Click(f, "applySettings");
            Check(writes.Count == 0 && Str(f, "toastText").Contains("运行 PWM") && (bool)Get(f, "feedbackError") && !(bool)Get(f, "applyEmphasized"), "invalid PWM 24 is rejected with notice and no command");
            SetText(f, "speed", "80"); Render(f);
            writes.Clear(); Click(f, "applySettings");
            string[] expected = { "SPAN_SET", "SPEED_SET", "APPROACH_SET", "TOL_SET", "LIMIT_SET", "STARTUP_DELAY_SET", "OVERCURRENT_CONFIRM_SET", "INVERT_SET", "CAL_LIST" };
            string[] prefixes = { "SET SPAN 50.0", "SET SPEED 80", "SET APPROACH 3.0 75", "SET TOL 0.5", "SET LIMIT 660", "SET STARTUP_DELAY 0", "SET OVERCURRENT_CONFIRM 80", "SET INVERT 0", "CAL_LIST" };
            bool seqOk = true;
            for (int i = 0; i < expected.Length; i++)
            {
                if (writes.Count != i + 1 || !writes[i].StartsWith(prefixes[i], StringComparison.Ordinal)) { seqOk = false; break; }
                if (expected[i] == "CAL_LIST") Feed(f, CalListLine());
                Feed(f, "A,OK," + expected[i]);
            }
            Check(seqOk && writes.Count == 9, "应用 serializes all 8 SET commands then CAL_LIST in order [" + string.Join(" | ", writes.ToArray()) + "]");
            Check(Str(f, "feedbackText").Contains("应用设置完成") && !f.HasConfirmation, "apply sequence completes and reports success");
            Feed(f, IdleFrame(80, 1));
            Check(!(bool)Get(f, "applyEmphasized") && (bool)Get(f, "settingsSaveEmphasized") && (bool)Get(f, "saveEnabled") && Str(f, "draftHintText").Contains("尚未写入 Flash") && Str(f, "savedText") == "未保存", "after telemetry confirms applied speed: 保存 to 控制板 becomes emphasized, hint shows Flash unsaved");
            Render(f); writes.Clear(); Click(f, "saveSettings");
            Check(writes.Count == 1 && writes[0] == "SAVE", "saving writes SAVE");
            Feed(f, "A,OK,SAVED"); Feed(f, IdleFrame(80, 0));
            Check(!(bool)Get(f, "settingsSaveEmphasized") && !(bool)Get(f, "applyEmphasized") && Str(f, "savedText") == "已保存" && Str(f, "draftHintText") == "参数与 Flash 一致。", "SAVED + clean telemetry returns both buttons to quiet state");
            SetText(f, "tolerance", "0.0"); SetText(f, "limit", "0"); Render(f); Click(f, "applySettings");
            Check(Str(f, "toastText").Contains("容差为 0.0 mm") && Str(f, "toastText").Contains("阈值为 0 mA"), "applying zero tolerance/limit produces descriptive warning toast");
        }
    }

    private static void CalibrationTests()
    {
        Section("calibration page: fixed bars / inline actions / local draft save");
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            Check(f.PointCount == 6 && (bool)Get(f, "listReceived") && !f.HasCalibrationChanges && Str(f, "calibrationText") == "6 / 249" && Str(f, "savedValueText") == "已保存",
                "demo init auto-reads 6 board calibration points and starts clean");
            RectangleF body = (RectangleF)Get(f, "calBodyRect"), table = (RectangleF)Get(f, "calTableRect");
            Check(body.Height > 400f && table.Top >= body.Y + 195f && table.Bottom <= body.Bottom - 62f, "fixed top entry and fixed bottom bar leave the table between them without outer scrolling");
            Check((int)Get(f, "calVisibleRows") == 6 && Near(table.Height, 195f, 8f), "default table fits 6 rows without scrolling");
            bool removed = HasZone(f, "clearCal") && HasZone(f, "saveCal")
                && !HasZone(f, "calManageHeader") && !HasZone(f, "deletePoint") && !HasZone(f, "undoPoint") && !HasZone(f, "reloadCal")
                && !HasZone(f, "drawerScrollDrag") && !HasZone(f, "tableScrollDrag");
            Check(removed, "legacy management drawer removed; balanced clear/save bar shown; no scroll zones with 6 rows");
            Check(HasZone(f, "calTrash0") && HasZone(f, "calTrash2") && !HasZone(f, "calRevert0") && !HasZone(f, "calRestore2"), "normal row shows only the gray trash operation icon");
            RectangleF trashRect = Zone(f, "calTrash2");
            Check(Near(trashRect.Width, 26f) && Near(trashRect.Height, 26f) && trashRect.Right <= table.Right - 16f + 0.5f && trashRect.X > table.X + table.Width * 0.72f,
                "operation icon is a 26x26 right-aligned fixed hit target in the new 操作 column");
            bool topsInside = true; string[] topIds = { "calMin", "calMax", "captureAdc", "point", "pointRaw", "addPoint" };
            for (int i = 0; i < topIds.Length; i++)
            {
                if (!HasZone(f, topIds[i]) || Zone(f, topIds[i]).Top < body.Top || Zone(f, topIds[i]).Bottom > table.Top) topsInside = false;
            }
            Check(topsInside, "top endpoint / entry controls remain fully inside the page above the table with unclipped rounded borders");
            MouseMove(f, Px(trashRect, false), Px(trashRect, true)); Render(f);
            Check(Str(f, "hoverId") == "calTrash2", "trash icon hit zone exposes hover state");
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                int sx = (int)Math.Round(trashRect.X + 4f) + 8, sy = (int)Math.Round(trashRect.Y + 13f) + 8;
                Color c = bmp.GetPixel(sx, sy), expected = CanvasTheme.Dark().DangerTint;
                Check(Math.Abs(c.R - expected.R) < 12 && Math.Abs(c.G - expected.G) < 12 && Math.Abs(c.B - expected.B) < 12,
                    "trash hover paints light red rounded background (" + c.ToString() + ")");
            }
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            f.BeginCalibrationEdit(1, 0);
            Set(f, "activeInput", new InputField("tableCell", "15.0", "", 8));
            Set(f, "activeField", "tableCell");
            f.CommitCalibrationEdit();
            bool boardUntouched = true;
            foreach (CalibrationPoint bp in (IList)Get(f, "demoBoard")) if (bp.Position == 150) boardUntouched = false;
            Check(f.PointCount == 6 && HasPoint(f, 150, 1910) && f.HasCalibrationChanges && Str(f, "savedValueText") == "● 有未保存更改" && !(bool)Get(f, "feedbackError") && boardUntouched,
                "inline position edit stages a local override and marks unsaved without writing the board");
            Render(f);
            Check(HasZone(f, "calRevert1") && HasZone(f, "calTrash1") && !HasZone(f, "calRevert0"), "modified row paints revert + trash actions");
            RectangleF saveDirty = Zone(f, "saveCal");
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                Color c = bmp.GetPixel((int)Math.Round(saveDirty.X + 15f) + 8, (int)Math.Round(saveDirty.Y + saveDirty.Height / 2f) + 8);
                Color primary = CanvasTheme.Dark().Primary;
                Check(Math.Abs(c.R - primary.R) < 10 && Math.Abs(c.G - primary.G) < 10 && Math.Abs(c.B - primary.B) < 10,
                    "dirty save button paints solid primary blue (" + c.ToString() + ")");
            }
            Render(f); Click(f, "calRevert1");
            Check(HasPoint(f, 100, 1910) && !f.HasCalibrationChanges && Str(f, "savedValueText") == "已保存", "revert restores board original values and clears dirty state");
            Render(f);
            Check(!HasZone(f, "calRevert1") && HasZone(f, "calTrash1"), "revert icon disappears after row matches board baseline");
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                Color c = bmp.GetPixel((int)Math.Round(saveDirty.X + 15f) + 8, (int)Math.Round(saveDirty.Y + saveDirty.Height / 2f) + 8);
                Color panel = CanvasTheme.Dark().Panel;
                Check(Math.Abs(c.R - panel.R) < 8 && Math.Abs(c.G - panel.G) < 8 && Math.Abs(c.B - panel.B) < 8,
                    "clean save button paints quiet outline/inactive state (" + c.ToString() + ")");
            }

            f.BeginCalibrationEdit(2, 1);
            Set(f, "activeInput", new InputField("tableCell", "2600", "", 6));
            Set(f, "activeField", "tableCell");
            f.CommitCalibrationEdit();
            Check(f.Points[2].Raw == 2600 && f.IsCalibrationPointModified(f.Points[2]) && f.HasCalibrationChanges, "ADC edit stages an override row");
            Render(f); Click(f, "calRevert2");
            Check(f.Points[2].Raw == 2370 && !f.HasCalibrationChanges, "ADC override reverts to board value");

            f.BeginCalibrationEdit(0, 0);
            Set(f, "activeInput", new InputField("tableCell", "0.01", "", 8));
            Set(f, "activeField", "tableCell");
            f.CommitCalibrationEdit();
            Check(f.PointCount == 6 && f.Points[0].Position == 0 && (bool)Get(f, "feedbackError") && Str(f, "feedbackText").Contains("位置须为") && !f.HasCalibrationChanges,
                "two-decimal table position is rejected and leaves baseline untouched");
            Render(f);
            f.BeginCalibrationEdit(2, 0);
            Set(f, "activeInput", new InputField("tableCell", "1.0", "", 8));
            Set(f, "activeField", "tableCell");
            f.CommitCalibrationEdit();
            Check(f.PointCount == 6 && f.Points[2].Position == 200 && Str(f, "feedbackText").Contains("标定点顺序或间距无效") && !f.HasCalibrationChanges,
                "out-of-order table edit is rejected locally by calibration validation");
            f.BeginCalibrationEdit(2, 1);
            Set(f, "activeInput", new InputField("tableCell", "9999", "", 6));
            Set(f, "activeField", "tableCell");
            f.CommitCalibrationEdit();
            Check(f.Points[2].Raw == 2370 && Str(f, "feedbackText").Contains("ADC须为0到4095") && !f.HasCalibrationChanges, "out-of-range ADC table edit is rejected");
        }

        List<string> writes;
        using (MainForm f = NewConnected(out writes))
        {
            Refresh(f); Render(f);
            RectangleF trashRect = Zone(f, "calTrash2");
            Click(f, "calTrash2");
            Check(writes.Count == 0 && f.PointCount == 6 && f.EffectivePointCount == 5 && f.IsCalibrationRowSoftDeleted(f.Points[2]) && f.HasCalibrationChanges && Str(f, "savedValueText") == "● 有未保存更改",
                "trash soft-deletes row locally at 20.0 mm without sending any board command");
            Render(f);
            RectangleF restoreRect = Zone(f, "calRestore2");
            Check(HasZone(f, "calRestore2") && !HasZone(f, "calTrash2") && !HasZone(f, "calRevert2") && Near(restoreRect.X, trashRect.X) && Near(restoreRect.Y, trashRect.Y),
                "pending-delete row stays visible with restore icon in the exact same operation hot zone");
            Click(f, "calRestore2");
            Check(!f.IsCalibrationRowSoftDeleted(f.Points[2]) && !f.HasCalibrationChanges && writes.Count == 0, "clicking restore cancels pending deletion without board traffic");

            Render(f); Click(f, "calTrash2"); Render(f); writes.Clear(); Click(f, "saveCal");
            Check(writes.Count == 1 && writes[0] == "CAL_CLEAR", "save begins by rewriting board calibration with CAL_CLEAR");
            DriveCalibrationSave(f, writes, 0, null, true);
            bool omitted = true, ordered = writes.Count == 7 && writes[0] == "CAL_CLEAR" && writes[writes.Count - 1] == "SAVE";
            if (ordered)
            {
                for (int i = 1; i <= 5; i++) if (!writes[i].StartsWith("CAL_SET ", StringComparison.Ordinal)) ordered = false;
            }
            foreach (string w in writes) if (w == "CAL_SET 20.0 2370") omitted = false;
            Check(ordered && omitted, "save serializes CAL_CLEAR + 5 CAL_SET rows (soft-deleted 20.0 omitted) + SAVE [" + string.Join(" | ", writes.ToArray()) + "]");
            Check(f.PointCount == 6 && f.EffectivePointCount == 5 && f.IsCalibrationRowSoftDeleted(f.Points[2]) && f.HasCalibrationChanges
                && Str(f, "savedValueText") == "● 有未保存更改" && (bool)Get(f, "feedbackError") && Str(f, "feedbackText").Contains("本地标定修改仍保留") && (bool)Get(f, "saveCalEnabled"),
                "failed SAVE keeps soft-deleted row and pending state ready for retry");
            Render(f); writes.Clear(); Click(f, "saveCal");
            DriveCalibrationSave(f, writes, 0, "C,5,0,1390,100,1910,300,2760,400,3090,500,3355", false);
            Check(writes.Count == 8 && writes[7] == "CAL_LIST" && f.PointCount == 5 && f.EffectivePointCount == 5 && HasPoint(f, 300, 2760)
                && !f.HasCalibrationChanges && Str(f, "savedValueText") == "已保存" && Str(f, "calibrationText") == "5 / 249"
                && Str(f, "feedbackText").Contains("保存标定到控制板完成"),
                "successful save removes soft-deleted row, updates baseline and completes CAL_LIST sync");
            Render(f);
            Check(!HasZone(f, "calRestore2") && HasZone(f, "calTrash2") && HasZone(f, "calTrash4"), "after save remaining rows are clean and normal trash actions return");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f); Click(f, "clearCal");
            Check(f.IsConfirmActive && f.ConfirmationTitle == "清空标定" && f.ConfirmationDanger, "清空标定 opens danger confirmation");
            f.CancelCurrentDialog();
            Check(!f.IsConfirmActive && f.PointCount == 6 && f.EffectivePointCount == 6 && !f.HasCalibrationChanges, "cancel keeps all calibration rows untouched");
            Render(f); Click(f, "clearCal"); f.ConfirmCurrentDialog();
            Check(!f.IsConfirmActive && f.PointCount == 6 && f.EffectivePointCount == 0 && f.HasCalibrationChanges && Str(f, "savedValueText") == "● 有未保存更改",
                "confirm clears only by marking every row pending deletion locally");
            Check(((IList)Get(f, "demoBoard")).Count == 6, "clear confirmation does not send CAL_CLEAR before save");
            Render(f);
            Check(HasZone(f, "calRestore0") && !HasZone(f, "calTrash0") && HasZone(f, "saveCal") && !HasZone(f, "clearCal"), "all-cleared state shows restore icons and disables 清空标定");
            Click(f, "saveCal");
            Check(f.PointCount == 0 && f.EffectivePointCount == 0 && !f.HasCalibrationChanges && Str(f, "calibrationText") == "0 / 249" && Str(f, "savedValueText") == "已保存"
                && ((IList)Get(f, "demoBoard")).Count == 0 && (int)Get(f, "demoDirty") == 0,
                "saving the cleared table empties both working rows and demo board");
            Render(f);
            Check(HasZone(f, "saveCal") && !HasZone(f, "clearCal") && Str(f, "feedbackQualityText") == "位置反馈无效", "empty board becomes uncalibrated and signals invalid feedback");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); SetText(f, "point", "12.5"); f.FieldById("pointRaw").Text = "2200"; Update(f); Render(f);
            Check(HasZone(f, "addPoint"), "valid new point enables 增加点位");
            Click(f, "addPoint");
            Check(f.PointCount == 7 && HasPoint(f, 125, 2200) && f.HasCalibrationChanges && ((IList)Get(f, "demoBoard")).Count == 6,
                "增加点位 appends a local draft row without writing the board");
            Render(f);
            int newRow = -1;
            for (int i = 0; i < f.Points.Count; i++) if (f.Points[i].Position == 125) newRow = i;
            Check(newRow >= 0 && HasZone(f, "calRevert" + newRow) && HasZone(f, "calTrash" + newRow), "new draft row exposes revert + trash actions");
            if (newRow >= 0) Click(f, "calRevert" + newRow);
            Check(f.PointCount == 6 && !f.HasCalibrationChanges, "revert on a new draft row discards it");
            SetText(f, "point", "12.5"); Render(f); Click(f, "addPoint");
            Render(f); Click(f, "addPoint");
            Check(f.PointCount == 7 && (bool)Get(f, "feedbackError") && Str(f, "feedbackText").Contains("已有标定点"), "duplicate position is rejected locally");
            SetText(f, "point", "60.0"); Render(f);
            Check(!(bool)Get(f, "addPointEnabled") && !HasZone(f, "addPoint"), "out-of-range point disables 增加点位");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); SetText(f, "point", "10.0"); Render(f);
            Click(f, "captureAdc");
            Check(f.HasConfirmation && f.ConfirmationIsMeasure && f.ConfirmationTitle == "确认标定点" && Str(f, "activeField") == "measurePos",
                "测量该位置 ADC (50次) opens inline confirmation with editable position");
            Check(f.ConfirmationRaw > 0 && f.ConfirmationLow <= f.ConfirmationRaw && f.ConfirmationHigh >= f.ConfirmationRaw,
                "confirmation carries raw and min/max sample range");
            bool hintErr; f.MeasureHintText(out hintErr);
            Check(hintErr && Str(f, "measurePositionBox") != "", "duplicate position 10.0 is flagged in measure hint");
            SetText(f, "measurePos", "12.34"); f.MeasureHintText(out hintErr);
            Check(hintErr, "measure hint rejects 2-decimal position");
            SetText(f, "measurePos", "60.0"); f.MeasureHintText(out hintErr);
            Check(hintErr, "measure hint rejects position over span");
            decimal dummy;
            string errText = f.MeasurePositionError(out dummy);
            Check(errText != null && errText.Contains("0.0–50.0 mm"), "measure error text documents valid mm range");
            SetText(f, "measurePos", "12.3"); f.MeasureHintText(out hintErr);
            Check(!hintErr, "measure hint accepts 12.3");
            f.CancelCurrentDialog();
            Check(!f.HasConfirmation && f.PointCount == 6 && Str(f, "activeField") == "", "cancel closes measure confirmation without adding a point");
            SetText(f, "point", "28.4"); Render(f); Click(f, "captureAdc");
            Check(f.HasConfirmation && f.ConfirmationIsMeasure, "valid measured position reopens confirmation");
            int measuredRaw = f.ConfirmationRaw;
            f.ConfirmCurrentDialog();
            Check(!f.HasConfirmation && f.PointCount == 7 && HasPoint(f, 284, measuredRaw) && f.HasCalibrationChanges && ((IList)Get(f, "demoBoard")).Count == 6,
                "confirming measured point stages it locally without sending CAL_SET");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Set(f, "demoPosition", 2.0m); Refresh(f); Render(f);
            Click(f, "calMin");
            int capturedRaw = f.Points[0].Raw;
            bool boardMinOriginal = ((CalibrationPoint)((IList)Get(f, "demoBoard"))[0]).Raw == 1390;
            Check(f.PointCount == 6 && f.Points[0].Position == 0 && capturedRaw != 1390 && boardMinOriginal && f.HasCalibrationChanges,
                "endpoint capture stages raw ADC locally and keeps demo board baseline");
            Render(f);
            Check(HasZone(f, "calRevert0") && HasZone(f, "calTrash0"), "captured endpoint row shows revert + trash actions");
            Click(f, "calRevert0");
            Check(f.Points[0].Raw == 1390 && !f.HasCalibrationChanges, "revert on captured endpoint restores original board ADC");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            string[] addPos = { "12.5", "15.0", "17.5" }, addRaw = { "2000", "2145", "2250" };
            for (int i = 0; i < addPos.Length; i++)
            {
                SetText(f, "point", addPos[i]); f.FieldById("pointRaw").Text = addRaw[i]; Update(f); Render(f); Click(f, "addPoint");
            }
            Render(f);
            Check(f.PointCount == 9 && (int)Get(f, "calVisibleRows") == 6 && HasZone(f, "tableScrollDrag") && ((RectangleF)Get(f, "calTableScrollTrack")).Height > 0f,
                "more than 6 rows enables internal table scrollbar only");
            RectangleF tbody = (RectangleF)Get(f, "calTableBodyRect");
            Call(f, "OnCanvasMouseWheel", f, new MouseEventArgs(MouseButtons.None, 0, Px(tbody, false), Px(tbody, true), -120));
            Check((int)Get(f, "calFirstRow") == 3, "wheel over table body scrolls rows (first row 0 -> 3)");
            RectangleF body = (RectangleF)Get(f, "calBodyRect");
            Call(f, "OnCanvasMouseWheel", f, new MouseEventArgs(MouseButtons.None, 0, (int)Math.Round(body.X + body.Width / 2f) + 8, (int)Math.Round(body.Y + 26f) + 8, -120));
            Check((int)Get(f, "calFirstRow") == 3, "wheel over top entry area does not scroll the calibration page");
            Render(f);
            Check(HasZone(f, "calRow3") && !HasZone(f, "calRow0") && HasZone(f, "calTrash3") && !HasZone(f, "calTrash0"), "only table data rows move; top controls stay fixed");
        }

        using (MainForm f = new MainForm(false, true))
        {
            List<string> log = new List<string>();
            f.TestConnected = true; f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, IdleFrame());
            Feed(f, "A,OK,READY_3PIN_V7");
            Check((bool)Get(f, "needList"), "serial handshake ACK READY_3PIN_V7 arms automatic board calibration read");
            Call(f, "PollSerial", f, EventArgs.Empty);
            Check(log.Count == 1 && log[0] == "CAL_LIST" && !(bool)Get(f, "needList"), "next poll automatically sends CAL_LIST without any manual button");
        }
    }

    private static void FeedbackAndIconTests()
    {
        Section("feedback visibility / warning capsule / crescent moon / version");
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            Check(Str(f, "feedbackQualityText") == "" && ((RectangleF)Get(f, "feedbackQualityPillRect")) == RectangleF.Empty,
                "valid position feedback renders no '位置反馈有效' text or capsule");
        }
        using (MainForm f = new MainForm(false, true))
        {
            f.TestConnected = true; Feed(f, IdleFrame()); Render(f);
            Check(Str(f, "feedbackQualityText") == "" && ((RectangleF)Get(f, "feedbackQualityPillRect")) == RectangleF.Empty,
                "normal connected feedback hides quality label completely");
            Feed(f, Frame(2000, 284, 350, "IDLE", "SENSOR_INVALID", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80));
            Render(f);
            RectangleF pill = (RectangleF)Get(f, "feedbackQualityPillRect");
            Check(Str(f, "feedbackQualityText") == "位置反馈无效" && pill.Width > 80f && pill.Height >= 22f,
                "invalid feedback paints warning capsule left of state");
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                Color c = bmp.GetPixel((int)Math.Round(pill.Right - 6f) + 8, (int)Math.Round(pill.Top + 4f) + 8);
                Check(c.R > c.B + 12 && c.G > c.B, "dark warning capsule uses translucent amber background (" + c.ToString() + ")");
            }
        }
        using (MainForm f = new MainForm(false, true))
        {
            f.SetTheme(true); f.TestConnected = true; Feed(f, IdleFrame());
            Feed(f, Frame(2000, 284, 350, "IDLE", "SENSOR_INVALID", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80));
            Render(f);
            RectangleF pill = (RectangleF)Get(f, "feedbackQualityPillRect");
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                Color c = bmp.GetPixel((int)Math.Round(pill.Right - 6f) + 8, (int)Math.Round(pill.Top + 4f) + 8);
                Check(pill.Width > 80f && c.R > 246 && c.G > 240 && c.B > 210, "light warning capsule uses #FEF7E0 amber tint background (" + c.ToString() + ")");
            }
        }
        Type dp = typeof(MainForm).Assembly.GetType("StrokeController.Dp");
        MethodInfo moon = dp == null ? null : dp.GetMethod("DrawCrescentMoon", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        using (Bitmap bmp = new Bitmap(96, 96))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Black); g.SmoothingMode = SmoothingMode.AntiAlias;
                if (moon != null) moon.Invoke(null, new object[] { g, Color.White, 48f, 48f, 32f, 3f });
            }
            int lit = 0;
            for (int y = 0; y < 96; y++) for (int x = 0; x < 96; x++) if (bmp.GetPixel(x, y).R > 60) lit++;
            Check(moon != null && moon.IsStatic && lit > 120, "moon icon is drawn via exact two-circle intersection DrawCrescentMoon (no estimated AddArc)");
        }
        Version ver = typeof(MainForm).Assembly.GetName().Version;
        Check(ver != null && ver.Major == 1 && ver.Minor == 0 && ver.Build == 0, "assembly version is 1.0.0 (actual " + (ver == null ? "null" : ver.ToString()) + ")");
    }

    private static void SerialMonitorTests()
    {
        Section("serial protocol / monitor");
        List<string> writes;
        using (MainForm f = NewConnected(out writes))
        {
            Check(Str(f, "linkText") == "界面模拟" && f.MoveEnabled && Str(f, "positionValueText") == "28.4" && Str(f, "stateText") == "待机" && Str(f, "calibrationText") == "6 / 249", "valid telemetry renders simulated-connection state, stats and calibration count");
            f.ProcessSerialInput(IdleFrame().Substring(0, 18));
            f.ProcessSerialInput(IdleFrame().Substring(18) + "\r\n");
            Check(Near((decimal)Get(f, "gaugePosition"), 28.4m) && Str(f, "positionValueText") == "28.4", "fragmented serial chunks + CRLF assemble exactly one telemetry frame");
            string huge = new string('X', 4500) + "\n";
            f.ProcessSerialInput(huge);
            f.ProcessSerialInput(Frame(2000, 300, 350, "MOVE", "OK", "NONE", 238, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80) + "\n");
            Check(Str(f, "positionValueText") == "30.0" && Str(f, "targetStatText") == "35.0 mm" && Str(f, "errorStatText") == "+5.0 mm" && Str(f, "currentStatText") == "238 mA" && Str(f, "percentText") == "60.0%" && Str(f, "stateText") == "正在伸出", "telemetry updates position/target/error/ADC/current/percent/motion state");
            Check(f.SparkSamples.Count >= 2 && Near(f.SparkSpan, 50f) && f.SparkLimit == 660, "sparkline keeps bounded samples and span/limit");
            int before = writes.Count;
            Feed(f, Frame(1, 2, 3, "IDLE", "OK", "NONE", 0, 3, 500, 90, 5, 660, 0, 6, 0, 5, 30, 75, 0, 80));
            Check(writes.Count == before + 1 && writes[writes.Count - 1] == "STOP" && Str(f, "feedbackText").Contains("遥测内容无效"), "invalid T-frame drops device and requests STOP");
        }

        using (MainForm f = new MainForm(false, true))
        {
            List<string> log = new List<string>();
            f.TestConnected = true; f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, "T,2000,284,350,IDLE,OK,NONE,0,3,500,90,5,660,0");
            Check((bool)Get(f, "protocolMismatch") && Str(f, "linkText") == "版本不匹配" && !f.MoveEnabled && Str(f, "feedbackText").Contains("固件版本不匹配"), "old 14-field firmware is detected and blocks motion");
            Feed(f, IdleFrame());
            Check(!(bool)Get(f, "protocolMismatch") && Str(f, "linkText") == "界面模拟" && f.MoveEnabled, "valid V7 frame recovers from protocol mismatch");
            SetText(f, "target", "30.0"); Render(f); log.Clear(); Click(f, "move");
            Check(log.Count == 1 && log[0] == "MOVE 30.0" && (bool)Get(f, "moveAckPending") && !f.MoveEnabled, "MOVE sends once and waits for MOVE_ACCEPTED before another move");
            Feed(f, "A,OK,MOVE_ACCEPTED");
            Check(!(bool)Get(f, "moveAckPending") && Str(f, "feedbackText").Contains("目标已接受"), "MOVE_ACCEPTED clears wait");
            log.Clear(); Render(f); Click(f, "move");
            Feed(f, "A,ERR,MOVE_TIMEOUT");
            Check(!(bool)Get(f, "moveAckPending") && (bool)Get(f, "feedbackError") && Str(f, "feedbackText").Contains("控制板拒绝") && Str(f, "feedbackText").Contains("超时"), "ERR ack explains rejection and clears pending move");
            Feed(f, IdleFrame()); Render(f); SetText(f, "target", "30.0"); log.Clear(); Click(f, "move");
            Set(f, "moveCommandAt", DateTime.UtcNow.AddSeconds(-5)); Call(f, "CheckTimeouts");
            Check(!(bool)Get(f, "moveAckPending") && log.Contains("STOP") && Str(f, "feedbackText").Contains("1.8 秒"), "missing MOVE ack times out at 1.8 s and sends STOP");
            Feed(f, IdleFrame()); Set(f, "lastTelemetryAt", DateTime.UtcNow.AddSeconds(-5)); log.Clear(); Call(f, "CheckTimeouts");
            Check((bool)Get(f, "staleStopSent") && log.Contains("STOP") && Str(f, "feedbackText").Contains("超过 1.2 秒") && !f.MoveEnabled, "stale telemetry sends STOP and blocks motion");
            Feed(f, IdleFrame());
            Check(!(bool)Get(f, "staleStopSent") && f.MoveEnabled, "fresh telemetry restores motion permission");
            Feed(f, Frame(2000, 284, 350, "IDLE", "OK", "OVERCURRENT", 238, 3, 500, 90, 5, 660, 0, 6, 0, 249, 30, 75, 0, 80));
            Check(!f.MoveEnabled && (bool)Get(f, "clearFaultDanger"), "fault frame blocks motion and highlights 清除故障");
            Render(f); log.Clear(); Click(f, "clearFault");
            Check(log.Count == 2 && log[0] == "STOP" && log[1] == "CLEAR_FAULT" && (bool)Get(f, "clearFaultPending"), "clearing fault sends STOP + CLEAR_FAULT and waits for ack");
            Feed(f, "A,OK,FAULT_CLEARED");
            Check(!(bool)Get(f, "clearFaultPending") && Str(f, "feedbackText").Contains("故障已清除"), "FAULT_CLEARED ack completes clearing");
            Feed(f, IdleFrame());
            Check(f.MoveEnabled, "clean telemetry after fault clear restores move");
            f.SwitchDrawer(2); f.ToggleMonitorPause();
            Check(f.MonitorPaused && f.MonitorStatusText.Contains("已暂停显示"), "monitor pause toggles status");
            f.ToggleMonitorPause(); f.ClearWire();
            Check(!f.MonitorPaused && f.wireSnapshot == "没有真实串口帧。", "monitor resume/clear resets view");
        }
    }

    private static void PerformanceTests()
    {
        Section("performance");
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f);
            for (int i = 0; i < 2; i++) Render(f);
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 10; i++) Render(f);
            sw.Stop();
            double avg = sw.Elapsed.TotalMilliseconds / 10.0;
            Console.WriteLine("avg full-scene paint (1136x696, software GDI+): " + avg.ToString("0.0", CultureInfo.InvariantCulture) + " ms");
            Check(avg < 120.0, "full-scene 1136x696 paint stays below 120 ms/frame (avg " + avg.ToString("0.0", CultureInfo.InvariantCulture) + " ms)");
            Check(f.Controls.Count == 0 && f.OwnedForms.Length == 0, "still zero child handles after many frames");
            for (int i = 0; i < 50; i++) Call(f, "FrameTick");
            Check((long)Get(f, "lastPresentTicks") == 0, "snapshot FrameTick is a no-op (never touches UpdateLayeredWindow)");
        }
    }
}