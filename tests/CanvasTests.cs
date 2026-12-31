using System.Text;
using System.IO;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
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
    private static bool CloseColor(Color a, Color b, int tol = 4)
    {
        return Math.Abs(a.R - b.R) <= tol && Math.Abs(a.G - b.G) <= tol && Math.Abs(a.B - b.B) <= tol;
    }
    private static bool Near(decimal a, decimal b) { return Math.Abs(a - b) <= 0.0001m; }
    private static bool HasLitPixel(Bitmap bmp, int x, int y, int radius, int threshold)
    {
        for (int yy = Math.Max(0, y - radius); yy <= Math.Min(bmp.Height - 1, y + radius); yy++)
            for (int xx = Math.Max(0, x - radius); xx <= Math.Min(bmp.Width - 1, x + radius); xx++)
                if (bmp.GetPixel(xx, yy).R >= threshold) return true;
        return false;
    }

    // ---------------- Telemetry & protocol helpers ----------------
    private static string Frame(int raw, int pos, int target, string state, string status, string fault, int current, int mask, int span, int speed, int tol, int limit, int invert, int count, int dirty, int cap, int nearUm, int nearDuty, int startup, int overConfirm)
    {
        return String.Format(CultureInfo.InvariantCulture, "T,{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},8,{13},{14},{15},{16},{17},{18},{19}",
            raw, pos, target, state, status, fault, current, mask, span, speed, tol, limit, invert, count, dirty, cap, nearUm, nearDuty, startup, overConfirm);
    }
    private static string IdleFrame(int speed, int dirty)
    {
        return Frame(2000, 28400, 35000, "IDLE", "OK", "NONE", 0, 3, 50000, speed, 500, 660, 0, 6, dirty, 249, 3000, 75, 0, 80);
    }
    private static string IdleFrame() { return IdleFrame(90, 0); }
    private static string CalListLine()
    {
        return "C,6,0,1390,10000,1910,20000,2370,30000,2760,40000,3090,50000,3355";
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
        bool saveFailedOnce = false;
        while (cursor < writes.Count && guard++ < 80)
        {
            string cmd = writes[cursor++];
            if (cmd == "SAVE" && failAtSave && !saveFailedOnce) { saveFailedOnce = true; Feed(f, "A,ERR,FLASH_SAVE"); continue; }
            if (cmd == "CAL_LIST") { if (finalList != null) Feed(f, finalList); Feed(f, "A,OK,CAL_LIST"); }
            else if (cmd == "CAL_CLEAR") Feed(f, "A,OK,CAL_CLEARED");
            else if (cmd.StartsWith("CAL_SET ", StringComparison.Ordinal)) Feed(f, "A,OK,CAL_SET");
            else if (cmd == "SAVE") Feed(f, "A,OK,SAVED");
            else Feed(f, "A,OK," + cmd);
        }
    }


    private static void CalibrationRedesignTests()
    {
        Section("C1-C5 calibration redesign: header quick-endpoints / editable role dropdown / single-click & Tab cells / decoupled live ADC / pinpoint conflict diagnostics");

        // C1: Missing endpoints expose header quick-capture pills; when both exist, header shows ready state without buttons.
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            Check(!HasZone(f, "calMin") && !HasZone(f, "calMax") && !HasZone(f, "calQuickMin") && !HasZone(f, "calQuickMax"),
                "C1: full calibration hides all endpoint capture buttons and shows quiet ready pill");
            f.SoftDeleteCalibrationPoint(0);
            f.SoftDeleteCalibrationPoint(5);
            Render(f);
            Check(HasZone(f, "calQuickMin") && HasZone(f, "calQuickMax"),
                "C1: missing retract/extend endpoints automatically surface +补缩回端 / +补伸出端 header capsules");
            Set(f, "demoPosition", 1.0m); Refresh(f); Render(f);
            Click(f, "calQuickMin");
            Render(f);
            Check(f.Points[0].Position == 0 && !f.IsCalibrationRowSoftDeleted(f.Points[0]) && !HasZone(f, "calQuickMin") && HasZone(f, "calQuickMax"),
                "C1: clicking +补缩回端 restores/captures 0.00 mm locally with live ADC and hides calQuickMin");
        }

        // C2: Clicking 点位 role capsule opens role popup; switching role updates position or merges via overwrite modal; 中间点 opens position edit.
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            Click(f, "calRole1");
            Render(f);
            Check((bool)Get(f, "popupOpen") && Str(f, "popupKind") == "calRole" && (int)Get(f, "rolePopupRow") == 1
                && HasZone(f, "popupRole0") && HasZone(f, "popupRole1") && HasZone(f, "popupRole2"),
                "C2: clicking a row's 点位 capsule opens the 3-option role selector popup");
            // Press Esc closes the role popup without firing STOP
            List<string> writes = new List<string>();
            f.TestWrite = delegate(string cmd) { writes.Add(cmd); };
            KeyDown(f, Keys.Escape);
            Check(!(bool)Get(f, "popupOpen") && writes.Count == 0,
                "C2/C3: Esc closes the role popup cleanly without sending STOP");

            // Delete 0.00 mm endpoint, then promote row 1 (10.00 mm, ADC 1910) to 缩回端 -> directly snaps to 0.00 mm
            f.SoftDeleteCalibrationPoint(0);
            Render(f);
            Click(f, "calRole1"); Render(f);
            Click(f, "popupRole0"); Render(f);
            Check(f.EffectivePointCount == 5 && f.Points[0].Position == 0 && f.Points[0].Raw == 1910 && !f.IsCalibrationRowSoftDeleted(f.Points[0]),
                "C2: promoting a row to 缩回端 when 0.00 mm was deleted snaps it cleanly to 0.00 mm");

            // Switching an existing 0.00 mm endpoint to 中间点 opens inline position editor immediately
            Click(f, "calRole0"); Render(f);
            Click(f, "popupRole1"); Render(f);
            Check(Str(f, "activeField") == "tableCell" && (int)Get(f, "editTableRow") == 0 && (int)Get(f, "editTableCol") == 0 && (bool)Get(f, "selectAll"),
                "C2: switching an endpoint to 中间点 immediately opens inline position editing");
            KeyDown(f, Keys.Escape);
            Check(Str(f, "activeField") == "" && writes.Count == 0,
                "C3: Esc inside tableCell cancels editing without sending STOP");
        }

        // C2 overwrite merge when target endpoint already exists
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            // Add draft row at 2.00 mm with ADC 1480, then promote it to 缩回端 while 0.00 mm (ADC 1390) exists
            SetText(f, "point", "2.0"); f.FieldById("pointRaw").Text = "1480"; Update(f); Render(f); Click(f, "addPoint");
            Render(f);
            Click(f, "calRole1"); Render(f);
            Click(f, "popupRole0");
            Check(f.HasConfirmation && f.ConfirmationIsOverwrite && f.ConfirmationPositionUm == 0 && f.ConfirmationOldAdc == 1390 && f.ConfirmationNewAdc == 1480,
                "C2: promoting a row to 缩回端 when 0.00 mm exists opens overwrite modal (1390 -> 1480)");
            f.ConfirmCurrentDialog();
            Check(!f.HasConfirmation && f.PointCount == 6 && f.Points[0].Position == 0 && f.Points[0].Raw == 1480,
                "C2: confirming role promotion merges the new ADC into 0.00 mm and removes the temporary intermediate row");
        }

        // C3: Single-click cell editing + Tab / Shift+Tab / Down / Up navigation across cells
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            Click(f, "calCellPos1");
            Check(Str(f, "activeField") == "tableCell" && (int)Get(f, "editTableRow") == 1 && (int)Get(f, "editTableCol") == 0,
                "C3: single-clicking 位置 cell immediately enters inline editing");
            KeyPress(f, '1'); KeyPress(f, '1'); KeyPress(f, '.'); KeyPress(f, '5');
            KeyDown(f, Keys.Tab);
            Check(Str(f, "activeField") == "tableCell" && f.Points[1].Position == 11500 && (int)Get(f, "editTableRow") == 1 && (int)Get(f, "editTableCol") == 1,
                "C3: Tab commits position 11.50 mm and jumps to ADC column on the same row");
            KeyPress(f, '1'); KeyPress(f, '9'); KeyPress(f, '6'); KeyPress(f, '0');
            KeyDown(f, Keys.Tab);
            Check(Str(f, "activeField") == "tableCell" && f.Points[1].Raw == 1960 && (int)Get(f, "editTableRow") == 2 && (int)Get(f, "editTableCol") == 0,
                "C3: Tab from ADC column commits 1960 and advances to next row's 位置 column");
            KeyDown(f, Keys.Down);
            Check(Str(f, "activeField") == "tableCell" && (int)Get(f, "editTableRow") == 3 && (int)Get(f, "editTableCol") == 0,
                "C3: Down arrow moves vertically to the same column on the next row");
            KeyDown(f, Keys.Enter);
            Check(Str(f, "activeField") == "", "C3: Enter commits and exits table editing");
        }

        // C4: Decoupled live ADC tracking when typing manual caliper position + syncRaw button + preserved Measure confirmation panel
        List<string> c4Writes;
        using (MainForm f = NewConnected(out c4Writes))
        {
            Feed(f, Frame(2500, 28400, -1, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Render(f);
            Check(f.PointRawFollowsLive && f.FieldById("pointRaw").Text == "2500" && !HasZone(f, "syncRaw"),
                "C4: pointRaw starts in live-tracking mode without syncRaw button");
            // User types caliper reading 27.15 mm into position field
            Click(f, "point");
            KeyPress(f, '2'); KeyPress(f, '7'); KeyPress(f, '.'); KeyPress(f, '1'); KeyPress(f, '5');
            CancelFocusOnly(f);
            // Push-rod moves/settles to new ADC 2649
            Feed(f, Frame(2649, 32060, -1, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Render(f);
            Check(f.FieldById("point").Text == "27.15" && f.FieldById("pointRaw").Text == "2649" && f.PointRawFollowsLive,
                "C4: typing a caliper position preserves 27.15 mm while ADC box keeps tracking live telemetry (2500 -> 2649)");
            // User manually edits ADC box -> locks manual value and exposes syncRaw icon
            Click(f, "pointRaw");
            KeyPress(f, '2'); KeyPress(f, '6'); KeyPress(f, '1'); KeyPress(f, '0');
            CancelFocusOnly(f);
            Feed(f, Frame(2680, 32500, -1, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Render(f);
            Check(!f.PointRawFollowsLive && f.FieldById("pointRaw").Text == "2610" && HasZone(f, "syncRaw"),
                "C4: manual ADC edit locks 2610 against telemetry changes and exposes syncRaw button");
            Click(f, "syncRaw");
            Render(f);
            Check(f.PointRawFollowsLive && f.FieldById("pointRaw").Text == "2680" && !HasZone(f, "syncRaw"),
                "C4: clicking syncRaw restores live ADC tracking (2680)");
            // Verify 测量该位置 ADC still opens the original inline confirmation panel
            c4Writes.Clear();
            Click(f, "captureAdc");
            Check(c4Writes.Count == 1 && c4Writes[0].StartsWith("CAL_MEASURE ", StringComparison.Ordinal), "C4: captureAdc still sends CAL_MEASURE");
            int tagUm = Distance.Um(Decimal.Parse(c4Writes[0].Substring(12), CultureInfo.InvariantCulture));
            Feed(f, String.Format(CultureInfo.InvariantCulture, "A,OK,CAL_MEASURED,{0},2680,2679,2681", tagUm));
            Check(f.HasConfirmation && f.ConfirmationIsMeasure && f.ConfirmationTitle == "确认标定点",
                "C4: CAL_MEASURED preserves the original 确认标定点 inline confirmation panel");
            f.CancelCurrentDialog();
        }

        // C5: Pinpoint conflict diagnostics for spacing < 0.50 mm, ADC delta < 8, non-monotonic order, and endpoint span < 100
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            SetText(f, "point", "10.30"); f.FieldById("pointRaw").Text = "1950"; Update(f); Render(f); Click(f, "addPoint");
            Check((bool)Get(f, "feedbackError") && Str(f, "feedbackText").Contains("10.00 mm") && Str(f, "feedbackText").Contains("10.30 mm") && Str(f, "feedbackText").Contains("0.30 mm"),
                "C5: spacing < 0.50 mm reports exact conflicting points and 0.30 mm gap (" + Str(f, "feedbackText") + ")");

            SetText(f, "point", "12.00"); f.FieldById("pointRaw").Text = "1914"; Update(f); Render(f); Click(f, "addPoint");
            Check((bool)Get(f, "feedbackError") && Str(f, "feedbackText").Contains("10.00 mm") && Str(f, "feedbackText").Contains("4 码"),
                "C5: ADC delta < 8 reports exact neighbor and 4-code difference (" + Str(f, "feedbackText") + ")");

            SetText(f, "point", "15.00"); f.FieldById("pointRaw").Text = "1850"; Update(f); Render(f); Click(f, "addPoint");
            Check((bool)Get(f, "feedbackError") && Str(f, "feedbackText").Contains("15.00 mm") && Str(f, "feedbackText").Contains("单调递增"),
                "C5: non-monotonic ADC reports exact offending point and trend direction (" + Str(f, "feedbackText") + ")");
        }
    }
    private static void CancelFocusOnly(MainForm f) { Call(f, "CancelField"); }

    [STAThread]
    private static int Main()
    {
        try
        {
            ProtocolTests();
            ThemeTests();
            if (Environment.OSVersion.Platform == PlatformID.Win32NT) HostTests();
            LayoutTests();
            InteractionTests();
            FieldTests();
            SettingsTests();
            CalibrationTests();
            PrecisionTests();
            CalibrationUpdateTests();
            FeedbackAndIconTests();
            VisualRegressionTests();
            SerialMonitorTests();
            CalibrationSyncTests();
            LayoutSlimmingVisualTests();
            ParamMatrixAndScaleBleedTests();
            RollbackAndPiecewiseTests();
            MotionLogExportTests();
            ExportDefaultPathTests();
            CalibrationRedesignTests();
            HudAndJogRedesignTests();
            FaultRetentionAndSettingsCapsuleTests();
            AuditFixes109Tests();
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
        Check(Telemetry.TryParse(IdleFrame(), out t) && t.Raw == 2000 && t.Position == 28400 && t.Target == 35000 && t.Span == 50000 && t.Speed == 90 && t.Mask == 3 && t.Count == 6 && t.Capacity == 249 && t.NearTargetUm == 3000 && t.NearTargetDuty == 75 && t.StartupDelayMs == 0 && t.OverCurrentConfirmMs == 80 && t.PositionValid, "valid 22-field V8 frame parses");
        t = null;
        Check(Telemetry.TryParse(Frame(1390, 0, -1, "IDLE", "UNCALIBRATED", "NONE", 0, 0, 50000, 90, 500, 660, 0, 0, 0, 249, 3000, 75, 0,80), out t) && !t.PositionValid && t.Fault == "NONE", "uncalibrated frame keeps fault=NONE");

        string[] bad = {
            "T,2000,284,350,IDLE,OK,NONE,0,3,500,90,5,660,0,6,0,7,249,30,75,0,80",
            Frame(2000, 28400, 35000, "IDLE", "OK", "NONE", 0, 3, 50000, 24, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80),
            Frame(2000, 28400, 35000, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 2, 6, 0, 249, 3000, 75, 0, 80),
            Frame(2000, 28400, 35000, "JUMP", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80),
            Frame(2000, 28400, 35000, "IDLE", "WEIRD", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80),
            Frame(2000, 28400, 35000, "IDLE", "OK", "FIRE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80),
            Frame(2000, 28400, 35000, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 250, 3000, 75, 0, 80),
            Frame(2000, 28400, 35000, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 15, 80),
            Frame(-1, 28400, 35000, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80),
            Frame(2000, 50100, 35000, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80),
            Frame(2000, 28400, 50100, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80),
            Frame(2000, 28400, 35000, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 1, 0, 249, 3000, 75, 0, 80),
            Frame(2000, 28400, 35000, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 5, 3000, 75, 0, 80)
        };
        bool allRejected = true; int rejected = 0;
        for (int i = 0; i < bad.Length; i++) { Telemetry x; if (!Telemetry.TryParse(bad[i], out x)) rejected++; else allRejected = false; }
        Check(allRejected && rejected == bad.Length, "invalid telemetry frames rejected (" + rejected + "/" + bad.Length + ")");
        Check(Telemetry.TryParse(Frame(2000, 28400, 35000, "IDLE", "TARGET_REACHED", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80), out t) && t.PositionValid, "TARGET_REACHED accepted");
        Check(Telemetry.TryParse(Frame(2000, 28400, 35000, "IDLE", "SENSOR_INVALID", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80), out t) && !t.PositionValid, "SENSOR_INVALID is not position-valid");

        List<CalibrationPoint> pts;
        Check(CalibrationPoint.TryParseList(CalListLine(), 50000, 249, out pts) && pts.Count == 6 && pts[1].Position == 10000 && pts[5].Raw == 3355, "valid calibration list parses");
        string[] badLists = {
            "C,2,0,1390,10000,1910,20000,2370",
            "C,3,0,1390,400,1910,10000,2370",
            "C,3,0,1390,10000,1396,20000,2370",
            "C,3,0,1390,10000,2500,20000,2370",
            "C,2,0,1500,50000,1550",
            "C,2,0,1390,50100,3355"
        };
        bool listsRejected = true; int listCount = 0;
        for (int i = 0; i < badLists.Length; i++) if (!CalibrationPoint.TryParseList(badLists[i], 50000, 249, out pts)) listCount++; else listsRejected = false;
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
            Check(f.DemoMode && Str(f, "linkText") == "离线演示" && f.PointCount == 6 && Str(f, "positionValueText") == "28.40" && f.FieldById("target").Text == "35.00" && f.MoveEnabled && f.JogEnabled, "demo mode starts in a connected idle state with 28.4 mm feedback");
            Render(f);
            Click(f, "preset1");
            Check(f.FieldById("target").Text == "25.00" && Str(f, "activeField") == "target" && (bool)Get(f, "selectAll"), "clicking 25 mm quick preset fills target and focuses the field");
            KeyDown(f, Keys.Enter);
            for (int i = 0; i < 60; i++) Call(f, "DemoTick");
            Check(Near((decimal)Get(f, "demoPosition"), 25.0m) && Str(f, "targetStatText") == "25.00 mm" && Str(f, "errorStatText") == "0.00 mm", "Enter moves to 25.0 mm in demo and live stats follow position");
        }

        using (MainForm f = new MainForm(false, true))
        {
            f.TestConnected = true;
            Feed(f, IdleFrame());
            Set(f, "frameDirty", false);
            Check(!(bool)Get(f, "frameDirty"), "clearing frameDirty simulates a fully painted idle frame");
            Feed(f, Frame(2150, 30000, 35000, "MOVE", "OK", "NONE", 120, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Check((bool)Get(f, "frameDirty") && Str(f, "positionValueText") == "30.00", "new telemetry marks the frame dirty and updates the live position so the 33ms frame timer repaints");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            RectangleF track = (RectangleF)Get(f, "gaugeTrackRect");
            int y = (int)Math.Round(track.Y + track.Height / 2f + 8f);
            int x25 = (int)Math.Round(track.X + track.Width * 0.25f + 8f);
            int x50 = (int)Math.Round(track.X + track.Width * 0.5f + 8f);
            MouseDown(f, x25, y); MouseMove(f, x50, y); MouseUp(f, x50, y);
            Check(f.FieldById("target").Text == "25.00" && Str(f, "dragKind") == "", "dragging the progress track maps pixels back to logical mm (25.0) and releases cleanly");
            MouseDown(f, (int)Math.Round(track.Right + 8f), y); MouseUp(f, (int)Math.Round(track.Right + 8f), y);
            Check(f.FieldById("target").Text == "50.00", "clamped gauge drag reaches full span");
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
            f.portNames.Clear(); f.portNames.Add("COM_TEST"); // deterministic, including machines without UARTs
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
            Check(writes.Count == 1 && writes[0] == "MOVE 42.70", "Enter in target field sends MOVE 42.70");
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
            Check(writes.Count == 1 && writes[0] == "SET SPEED 80", "apply transmits only changed parameters, without reloading a calibration draft");
            Feed(f, "A,OK,SPEED_SET");
            Check(Str(f, "feedbackText").Contains("应用设置完成") && !f.HasConfirmation, "apply sequence completes and reports success");
            Feed(f, IdleFrame(80, 1));
            Check(!(bool)Get(f, "applyEmphasized") && (bool)Get(f, "settingsSaveEmphasized") && (bool)Get(f, "saveEnabled") && Str(f, "draftHintText").Contains("尚未写入 Flash") && Str(f, "savedText") == "未保存", "after telemetry confirms applied speed: 保存 to 控制板 becomes emphasized, hint shows Flash unsaved");
            Render(f); writes.Clear(); Click(f, "saveSettings");
            Check(writes.Count == 1 && writes[0] == "SAVE", "saving writes SAVE");
            Feed(f, "A,OK,SAVED"); Feed(f, IdleFrame(80, 0));
            Check(!(bool)Get(f, "settingsSaveEmphasized") && !(bool)Get(f, "applyEmphasized") && Str(f, "savedText") == "已保存" && Str(f, "draftHintText") == "参数与 Flash 一致。", "SAVED + clean telemetry returns both buttons to quiet state");
            SetText(f, "tolerance", "0.0"); SetText(f, "limit", "0"); Render(f); Click(f, "applySettings");
            Check(Str(f, "toastText").Contains("容差为 0.00 mm") && Str(f, "toastText").Contains("阈值为 0 mA"), "applying zero tolerance/limit produces descriptive warning toast");
        }
    }

    private static void CalibrationTests()
    {
        Section("calibration page: fixed bars / inline actions / local draft save");
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            Check(f.PointCount == 6 && (bool)Get(f, "listReceived") && !f.HasCalibrationChanges && Str(f, "calibrationText") == "" && Str(f, "savedValueText") == "已保存",
                "demo init auto-reads 6 board calibration points and starts clean without count text");
            RectangleF body = (RectangleF)Get(f, "calBodyRect"), table = (RectangleF)Get(f, "calTableRect");
            Check(body.Height > 400f && Near(table.Top, body.Y + 114f, 2f) && table.Bottom <= body.Bottom - 44f,
                "streamlined top entry and fixed bottom bar leave the expanded table between them without outer scrolling");
            Check((int)Get(f, "calVisibleRows") == 9 && Near(table.Height, 302f, 8f) && f.RenderedCalibrationRowCount == 6,
                "removing top endpoint cards expands default table to ~302px (9 visible 29px rows)");
            bool removed = HasZone(f, "clearCal") && HasZone(f, "saveCal")
                && !HasZone(f, "calMin") && !HasZone(f, "calMax")
                && !HasZone(f, "calManageHeader") && !HasZone(f, "deletePoint") && !HasZone(f, "undoPoint") && !HasZone(f, "reloadCal")
                && !HasZone(f, "drawerScrollDrag") && !HasZone(f, "tableScrollDrag");
            Check(removed, "legacy endpoint cards and management drawer removed; balanced clear/save bar shown; no scroll zones with 6 rows");
            Check(HasZone(f, "calSample0") && HasZone(f, "calTrash0") && HasZone(f, "calRole0") && HasZone(f, "calCellPos0") && HasZone(f, "calCellAdc0")
                && HasZone(f, "calTrash2") && !HasZone(f, "calRevert0") && !HasZone(f, "calRestore2"),
                "normal row exposes cell edit zones, role capsule, live-ADC sample icon and trash icon");
            RectangleF trashRect = Zone(f, "calTrash2");
            Check(Near(trashRect.Width, 26f) && Near(trashRect.Height, 26f) && trashRect.Right <= table.Right - 16f + 0.5f && trashRect.X > table.X + table.Width * 0.72f,
                "operation icon is a 26x26 right-aligned fixed hit target in the 操作 column");
            bool topsInside = true; string[] topIds = { "captureAdc", "point", "pointRaw", "addPoint" };
            for (int i = 0; i < topIds.Length; i++)
            {
                if (!HasZone(f, topIds[i]) || Zone(f, topIds[i]).Top < body.Top || Zone(f, topIds[i]).Bottom > table.Top) topsInside = false;
            }
            Check(topsInside, "top entry controls remain fully inside the page above the table with unclipped rounded borders");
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
            foreach (CalibrationPoint bp in (IList)Get(f, "demoBoard")) if (bp.Position == 15000) boardUntouched = false;
            Check(f.PointCount == 6 && HasPoint(f, 15000, 1910) && f.HasCalibrationChanges && Str(f, "savedValueText") == "● 有未保存更改" && !(bool)Get(f, "feedbackError") && boardUntouched,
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
            Check(HasPoint(f, 10000, 1910) && !f.HasCalibrationChanges && Str(f, "savedValueText") == "已保存", "revert restores board original values and clears dirty state");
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
            Set(f, "activeInput", new InputField("tableCell", "0.0001", "", 8));
            Set(f, "activeField", "tableCell");
            f.CommitCalibrationEdit();
            Check(f.PointCount == 6 && f.Points[0].Position == 0 && (bool)Get(f, "feedbackError") && Str(f, "feedbackText").Contains("位置须为") && !f.HasCalibrationChanges,
                "four-decimal table position is rejected and leaves baseline untouched");
            Render(f);
            f.BeginCalibrationEdit(2, 0);
            Set(f, "activeInput", new InputField("tableCell", "1.0", "", 8));
            Set(f, "activeField", "tableCell");
            f.CommitCalibrationEdit();
            Check(f.PointCount == 6 && f.Points[2].Position == 20000 && Str(f, "feedbackText").Contains("单调递增") && Str(f, "feedbackText").Contains("1.00 mm") && !f.HasCalibrationChanges,
                "out-of-order table edit is rejected locally with pinpoint C5 monotonicity diagnostics");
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
            Check(Str(f, "feedbackText") == "已标记待删除：点击该行右侧撤回图标可恢复，保存到控制板后生效。" && !Str(f, "feedbackText").Contains("\u21BA"),
                "soft-delete footer copy is clear and contains no legacy Unicode undo glyph");
            Render(f);
            RectangleF strikeTable = (RectangleF)Get(f, "calTableRect"), strikeBody = (RectangleF)Get(f, "calTableBodyRect");
            float strikeUsable = strikeTable.Width - 98f, strikeCol2 = strikeTable.X + strikeUsable * 0.37f, strikeCol3 = strikeTable.X + strikeUsable * 0.66f;
            int strikeRowY = (int)Math.Round(strikeBody.Y + 2 * 29f + 14.5f) + 8;
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                Color gap1 = bmp.GetPixel((int)Math.Round(strikeCol2 - 4f) + 8, strikeRowY);
                Color gap2 = bmp.GetPixel((int)Math.Round(strikeCol3 - 4f) + 8, strikeRowY);
                Color gap3 = bmp.GetPixel((int)Math.Round(strikeTable.Right - 98f - 4f) + 8, strikeRowY);
                Check(gap1.R < 45 && gap1.G < 45 && gap1.B < 50 && gap2.R < 45 && gap2.G < 45 && gap2.B < 50
                    && gap3.R < 45 && gap3.G < 45 && gap3.B < 50,
                    "soft-deleted row strikethrough is segmented per cell and leaves column gaps clear (" + gap1 + "/" + gap2 + "/" + gap3 + ")");
            }
            RectangleF restoreRect = Zone(f, "calRestore2");
            Check(HasZone(f, "calRestore2") && !HasZone(f, "calTrash2") && !HasZone(f, "calRevert2") && Near(restoreRect.X, trashRect.X) && Near(restoreRect.Y, trashRect.Y),
                "pending-delete row stays visible with restore icon in the exact same operation hot zone");
            Click(f, "calRestore2");
            Check(!f.IsCalibrationRowSoftDeleted(f.Points[2]) && !f.HasCalibrationChanges && writes.Count == 0, "clicking restore cancels pending deletion without board traffic");

            Render(f); Click(f, "calTrash2"); Render(f); writes.Clear(); Click(f, "saveCal");
            Check(writes.Count == 1 && writes[0] == "CAL_CLEAR", "save begins by rewriting board calibration with CAL_CLEAR");
            DriveCalibrationSave(f, writes, 0, null, true);
            bool omitted = true, ordered = writes.Count == 14 && writes[0] == "CAL_CLEAR" && writes[6] == "SAVE" && writes[7] == "CAL_CLEAR";
            if (ordered)
            {
                for (int i = 1; i <= 5; i++)
                {
                    if (!writes[i].StartsWith("CAL_SET ", StringComparison.Ordinal)) ordered = false;
                    if (writes[i].StartsWith("CAL_SET 20", StringComparison.Ordinal)) omitted = false;
                }
                for (int i = 8; i <= 13; i++) if (!writes[i].StartsWith("CAL_SET ", StringComparison.Ordinal)) ordered = false;
            }
            Check(ordered && omitted && writes.Contains("CAL_SET 20.00 2370"),
                "failed SAVE serializes CAL_CLEAR + 5 CAL_SET + SAVE, then auto-rolls back all 6 baseline rows into board RAM");
            Check(f.PointCount == 6 && f.EffectivePointCount == 5 && f.IsCalibrationRowSoftDeleted(f.Points[2]) && f.HasCalibrationChanges
                && Str(f, "savedValueText") == "● 有未保存更改" && (bool)Get(f, "feedbackError")
                && Str(f, "feedbackText").Contains("本地标定修改仍保留") && Str(f, "feedbackText").Contains("已自动恢复控制板原内存标定") && (bool)Get(f, "saveCalEnabled"),
                "failed SAVE restores board RAM, keeps soft-deleted row and pending state ready for retry");
            Render(f); writes.Clear(); Click(f, "saveCal");
            DriveCalibrationSave(f, writes, 0, "C,5,0,1390,10000,1910,30000,2760,40000,3090,50000,3355", false);
            Check(writes.Count == 8 && writes[7] == "CAL_LIST" && f.PointCount == 5 && f.EffectivePointCount == 5 && HasPoint(f, 30000, 2760)
                && !f.HasCalibrationChanges && Str(f, "savedValueText") == "已保存" && Str(f, "calibrationText") == ""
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
            Check(f.PointCount == 0 && f.EffectivePointCount == 0 && !f.HasCalibrationChanges && Str(f, "calibrationText") == "" && Str(f, "savedValueText") == "已保存"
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
            Check(f.PointCount == 7 && HasPoint(f, 12500, 2200) && f.HasCalibrationChanges && ((IList)Get(f, "demoBoard")).Count == 6,
                "增加点位 appends a local draft row without writing the board");
            Render(f);
            int newRow = -1;
            for (int i = 0; i < f.Points.Count; i++) if (f.Points[i].Position == 12500) newRow = i;
            Check(newRow >= 0 && HasZone(f, "calRevert" + newRow) && HasZone(f, "calTrash" + newRow), "new draft row exposes revert + trash actions");
            if (newRow >= 0) Click(f, "calRevert" + newRow);
            Check(f.PointCount == 6 && !f.HasCalibrationChanges, "revert on a new draft row discards it");
            SetText(f, "point", "12.5"); Render(f); Click(f, "addPoint");
            f.FieldById("pointRaw").Text = "2300"; Update(f); Render(f); Click(f, "addPoint");
            Check(f.PointCount == 7 && f.HasConfirmation && f.ConfirmationIsOverwrite && f.ConfirmationTitle == "覆盖已有标定点？",
                "a duplicate with a different ADC asks for overwrite confirmation");
            f.CancelCurrentDialog();
            SetText(f, "point", "60.0"); Render(f);
            Check(!(bool)Get(f, "addPointEnabled") && !HasZone(f, "addPoint"), "out-of-range point disables 增加点位");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); SetText(f, "point", "10.0"); Render(f);
            Click(f, "captureAdc");
            Check(f.HasConfirmation && f.ConfirmationIsMeasure && f.ConfirmationTitle == "确认标定点" && Str(f, "activeField") == "measurePos",
                "测量该位置 ADC opens inline confirmation with editable position");
            Check(f.ConfirmationRaw > 0 && f.ConfirmationLow <= f.ConfirmationRaw && f.ConfirmationHigh >= f.ConfirmationRaw,
                "confirmation carries raw and min/max sample range");
            bool hintErr; f.MeasureHintText(out hintErr);
            Check(!hintErr && f.FieldById("measurePos").Text == "23.487", "averaged ADC is piecewise-interpolated across the calibration table independently of the editor");
            SetText(f, "measurePos", "10.0");
            Check(f.MeasureHintText(out hintErr).Contains("更新") && !hintErr, "a duplicate can proceed to update confirmation");
            SetText(f, "measurePos", "12.34"); f.MeasureHintText(out hintErr);
            Check(!hintErr, "measure hint accepts 2-decimal position");
            SetText(f, "measurePos", "12.3456"); f.MeasureHintText(out hintErr);
            Check(hintErr, "measure hint rejects 4-decimal position");
            SetText(f, "measurePos", "60.0"); f.MeasureHintText(out hintErr);
            Check(hintErr, "measure hint rejects position over span");
            decimal dummy;
            string errText = f.MeasurePositionError(out dummy);
            Check(errText != null && errText.Contains("0.00–50.00 mm"), "measure error text documents valid mm range");
            SetText(f, "measurePos", "12.3"); f.MeasureHintText(out hintErr);
            Check(!hintErr, "measure hint accepts 12.3");
            f.CancelCurrentDialog();
            Check(!f.HasConfirmation && f.PointCount == 6 && Str(f, "activeField") == "", "cancel closes measure confirmation without adding a point");
            SetText(f, "point", "28.4"); Render(f); Click(f, "captureAdc");
            Check(f.HasConfirmation && f.ConfirmationIsMeasure, "valid measured position reopens confirmation");
            int measuredRaw = f.ConfirmationRaw;
            f.ConfirmCurrentDialog();
            Check(!f.HasConfirmation && f.PointCount == 7 && HasPoint(f, 23487, measuredRaw) && f.HasCalibrationChanges && ((IList)Get(f, "demoBoard")).Count == 6,
                "confirming measured point stages it locally without sending CAL_SET");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Set(f, "demoPosition", 2.0m); Refresh(f); Render(f);
            Click(f, "calSample0");
            int capturedRaw = f.Points[0].Raw;
            bool boardMinOriginal = ((CalibrationPoint)((IList)Get(f, "demoBoard"))[0]).Raw == 1390;
            Check(f.PointCount == 6 && f.Points[0].Position == 0 && capturedRaw != 1390 && boardMinOriginal && f.HasCalibrationChanges,
                "row live-ADC sample button stages raw ADC locally onto endpoint and keeps demo board baseline");
            Render(f);
            Check(HasZone(f, "calRevert0") && HasZone(f, "calTrash0") && HasZone(f, "calSample0"), "resampled endpoint row shows sample + revert + trash actions");
            Click(f, "calRevert0");
            Check(f.Points[0].Raw == 1390 && !f.HasCalibrationChanges, "revert on resampled endpoint restores original board ADC");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            string[] addPos = { "5.0", "12.5", "15.0", "17.5", "25.0", "35.0" }, addRaw = { "1650", "2000", "2145", "2250", "2560", "2920" };
            for (int i = 0; i < addPos.Length; i++)
            {
                SetText(f, "point", addPos[i]); f.FieldById("pointRaw").Text = addRaw[i]; Update(f); Render(f); Click(f, "addPoint");
            }
            Set(f, "calFirstRow", 0); Set(f, "tableScrollOffset", 0f);
            Render(f);
            Check(f.PointCount == 12 && (int)Get(f, "calVisibleRows") == 8 && HasZone(f, "tableScrollDrag") && ((RectangleF)Get(f, "calTableScrollTrack")).Height > 0f,
                "more than visible rows (12 > 8 dirty viewport) enables internal table scrollbar only");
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
            Feed(f, "A,OK,READY_3PIN_V8");
            Check((bool)Get(f, "needList"), "serial handshake ACK READY_3PIN_V8 arms automatic board calibration read");
            DateTime due = (DateTime)Get(f, "calListNextSendAt");
            Check(due > DateTime.UtcNow.AddMilliseconds(40) && due <= DateTime.UtcNow.AddMilliseconds(140),
                "first board calibration read is delayed ~100 ms after handshake to avoid DTR/RTS and boot telemetry burst");
            Call(f, "PollSerial", f, EventArgs.Empty);
            Check(log.Count == 0 && (bool)Get(f, "needList"), "poll before the 100 ms delay does not send CAL_LIST early");
            Set(f, "calListNextSendAt", DateTime.UtcNow.AddMilliseconds(-1));
            Call(f, "PollSerial", f, EventArgs.Empty);
            Check(log.Count == 1 && log[0] == "CAL_LIST" && !(bool)Get(f, "needList") && (bool)Get(f, "calListAwaitingList"),
                "delayed first poll automatically sends CAL_LIST and enters 350 ms retry state machine");
        }
    }

    private static void PrecisionTests()
    {
        Section("micrometre protocol / live presets / display rounding");
        Telemetry t;
        string maxFrame = Frame(4095, 499999, 500000, "IDLE", "OK", "NONE", 0, 3, 500000, 35, 1, 660, 0, 2, 0, 249, 1, 60, 0, 80);
        Check(Telemetry.TryParse(maxFrame, out t) && t.Position == 499999 && t.Tolerance == 1 && t.NearTargetUm == 1, "full travel and 1 um parameters fit V8");
        Check(!Telemetry.TryParse(maxFrame.Replace("500000", "500001"), out t), "span above 500 mm rejected");
        List<CalibrationPoint> points;
        Check(CalibrationPoint.TryParseList("C,3,0,0,499500,4050,500000,4095", 500000, 249, out points) &&
            !CalibrationPoint.TryParseList("C,3,0,0,499501,4050,500000,4095", 500000, 249, out points), "physical minimum calibration spacing stays at 500 um");
        List<string> writes;
        using (MainForm f = NewConnected(out writes))
        {
            Feed(f, "A,OK,READY_3PIN_V7");
            Check(!f.MoveEnabled && !f.JogEnabled && !f.canEditPoints && (bool)Get(f, "protocolMismatch"), "V7 handshake blocks operation before telemetry");
            Feed(f, IdleFrame().Replace(",8,6,0,249,", ",7,6,0,249,"));
            Check(!f.MoveEnabled && !f.canEditPoints && (bool)Get(f, "protocolMismatch"), "V7 telemetry with plausible distances cannot be mistaken for V8");
        }
        using (MainForm f = NewConnected(out writes))
        {
            f.SwitchDrawer(1); SetText(f, "tolerance", "0.001"); Render(f); Click(f, "saveSettings");
            Feed(f, "A,ERR,TOL_RANGE_0_TO_5_MM");
            Check(writes.Count == 1 && writes[0] == "SET TOL 0.001" && f.feedbackError && !writes.Contains("SAVE"), "a rejected setting cancels persistence");
            f.SwitchDrawer(0); Render(f); Click(f, "captureAdc");
            Feed(f, "A,OK,CAL_MEASURED,5555,2000,1999,2001");
            Check(!f.HasConfirmation && f.feedbackError && f.PointCount == 6, "an unrelated measurement tag is rejected");
        }
        using (MainForm f = new MainForm(false, true))
        {
            writes = new List<string>(); f.TestWrite = delegate(string cmd) { writes.Add(cmd); }; f.TestConnected = true;
            Feed(f, Frame(1555, 28126, 32543, "IDLE", "OK", "NONE", 0, 3, 73125, 90, 123, 660, 0, 2, 0, 249, 2345, 75, 0, 80));
            Feed(f, "C,2,0,0,73125,4000");
            Render(f);
            Check(f.Text == "StrokeLink" && f.positionValueText == "28.13" && f.targetStatText == "32.54 mm" && f.errorStatText == "+4.42 mm",
                "window brand and all feedback use two decimals, with error computed before rounding");
            Check(!Is(f, "HasDraft") && f.FieldById("span").Text == "73.125" && f.FieldById("nearDistance").Text == "2.345" && f.FieldById("tolerance").Text == "0.123", "rendering the two-place UI preserves all three digits");
            Click(f, "preset0"); Check(f.FieldById("target").Text == "0.00", "preset start");
            Click(f, "preset2"); Check(f.FieldById("target").Text == "73.125", "preset end equals applied travel");
            Click(f, "preset1"); Check(f.FieldById("target").Text == "36.563" && writes.Count == 0, "odd-micrometre midpoint rounds up without moving");
            KeyDown(f, Keys.Enter);
            Check(writes.Count == 1 && writes[0] == "MOVE 36.563", "MOVE preserves preset micrometres");
            Feed(f, "A,OK,MOVE_ACCEPTED");
            SetText(f, "target", "73.126"); Check(!f.MoveEnabled, "1 um over span blocks movement");
            SetText(f, "target", "1.0001"); Check(!f.MoveEnabled, "fractional micrometres rejected");
            SetText(f, "target", "0.001"); Check(f.MoveEnabled, "one micrometre accepted");
            f.SwitchDrawer(1); SetText(f, "nearDistance", "0.001"); SetText(f, "tolerance", "0.002"); Render(f);
            writes.Clear(); Click(f, "saveSettings");
            Check(writes.Count == 1 && writes[0] == "SET APPROACH 0.001 75", "single-click settings save starts with changed approach");
            Feed(f, "A,OK,APPROACH_SET");
            Check(writes.Count == 2 && writes[1] == "SET TOL 0.002", "third digit of tolerance preserved");
            Feed(f, "A,OK,TOL_SET");
            Check(writes.Count == 3 && writes[2] == "SAVE", "persist follows successful parameter ACKs only");
        }
        using (MainForm f = new MainForm(true, true))
        {
            f.SwitchDrawer(1); SetText(f, "span", "17.333"); Render(f); Click(f, "applySettings");
            Check(f.HasConfirmation && f.ConfirmationDanger && f.PointCount == 6, "span change requires consent to clear calibrations");
            f.CancelCurrentDialog(); Render(f); Click(f, "saveSettings"); f.ConfirmCurrentDialog(); Refresh(f);
            f.SwitchDrawer(0); Render(f); Click(f, "preset1");
            Check(f.PointCount == 0 && f.FieldById("target").Text == "8.667" && !f.MoveEnabled && f.gaugeSpan == 17.333m, "applied span updates all presets before re-calibration and keeps MOVE locked");
            Click(f, "preset2"); Check(f.FieldById("target").Text == "17.333", "new end follows changed travel");
        }
        using (MainForm f = NewConnected(out writes))
        {
            SetText(f, "point", "12.345"); SetText(f, "pointRaw", "2150"); Render(f); Click(f, "addPoint");
            f.BeginCalibrationEdit(2, 0); f.CommitCalibrationEdit();
            Check(HasPoint(f, 12345, 2150), "reopening a two-place cell never truncates its stored value");
            f.SaveCalibrationToBoard();
            DriveCalibrationSave(f, writes, 0, "C,7,0,1390,10000,1910,12345,2150,20000,2370,30000,2760,40000,3090,50000,3355", false);
            Check(writes.Contains("CAL_SET 12.345 2150") && HasPoint(f, 12345, 2150) && !f.HasCalibrationChanges, "a micrometre point survives serialize and readback");
            SetText(f, "point", "12.35"); SetText(f, "pointRaw", "2151"); Render(f); Click(f, "addPoint");
            Check(f.HasConfirmation && f.ConfirmationText.Contains("2150"), "re-entering displayed hundredths asks about the original point");
            f.ConfirmCurrentDialog();
            Check(HasPoint(f, 12345, 2151) && f.PointCount == 7, "updating the displayed row preserves its precise position");
        }
    }

    private static void CalibrationUpdateTests()
    {
        Section("ADC estimation and duplicate confirmation");
        List<string> writes;
        using (MainForm f = NewConnected(out writes))
        {
            Feed(f, Frame(1800, 20000, -1, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 6, 3000, 75, 0, 80));
            Render(f);
            Color basePixel;
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false)) basePixel = bmp.GetPixel(28, 308);

            SetText(f, "point", "10"); SetText(f, "pointRaw", "1910"); Render(f); Click(f, "addPoint");
            Check(!f.HasConfirmation && HasPoint(f, 10000, 1910) && f.PointCount == 6 && !f.HasCalibrationChanges &&
                Str(f, "feedbackText") == "位置 10.00 mm 标定值未变化（1910 ADC）",
                "same ADC at an existing position skips overwrite modal and reports unchanged in footer");

            SetText(f, "pointRaw", "1950"); Render(f); Click(f, "addPoint");
            Check(f.HasConfirmation && f.ConfirmationIsOverwrite && f.ConfirmationTitle == "覆盖已有标定点？" && f.ConfirmationVerb == "确认覆盖"
                && !f.ConfirmationIsMeasure && f.ConfirmationOldAdc == 1910 && f.ConfirmationNewAdc == 1950 && f.ConfirmationPositionUm == 10000
                && f.ConfirmationText.Contains("1910") && f.ConfirmationText.Contains("1950") && HasPoint(f, 10000, 1910),
                "different ADC opens overwrite modal with old/new values and keeps the record until confirmed");
            Render(f);
            RectangleF modal = f.OverwriteModalRect;
            float winW = (float)Get(f, "winW"), winH = (float)Get(f, "winH");
            Check(Near(modal.Width, 410f) && Near(modal.Height, 204f) && Near(modal.X, (winW - 410f) / 2f) && Near(modal.Y, (winH - 204f) / 2f),
                "overwrite modal is 410x204 and centered in the window");
            RectangleF oldCard = f.OverwriteOldCardRect, newCard = f.OverwriteNewCardRect;
            Check(Near(oldCard.Width, 370f * 0.44f) && Near(newCard.Width, 370f * 0.44f) && Near(oldCard.Height, 78f) && Near(newCard.Height, 78f)
                && Near(oldCard.X, modal.X + 20f) && Near(newCard.X - oldCard.Right, 370f * 0.12f) && Near(newCard.Right, modal.Right - 20f),
                "overwrite modal comparison cards use 44/12/44 split at 78px height inside 20px padding");
            Check(HasZone(f, "calRow0") && HasZone(f, "calRow1") && ((RectangleF)Get(f, "calTableBodyRect")).Height > 0f,
                "underlying calibration table page stays painted behind the overwrite modal");
            RectangleF cancelZ = Zone(f, "confirmCancel"), okZ = Zone(f, "confirmOk");
            Check(HasZone(f, "modalScrim") && Near(cancelZ.Width, 84f) && Near(cancelZ.Height, 36f) && Near(okZ.Width, 108f) && Near(okZ.Height, 36f)
                && Near(okZ.Right, modal.Right - 20f) && Near(okZ.Bottom, modal.Bottom - 20f) && Near(cancelZ.Y, okZ.Y),
                "overwrite modal buttons are 84x36 cancel + 108x36 confirm, right aligned in card padding");
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                Color c = bmp.GetPixel(28, 308);
                Check(Math.Abs(c.R - Math.Round(basePixel.R * 110.0 / 255.0)) <= 2 && Math.Abs(c.G - Math.Round(basePixel.G * 110.0 / 255.0)) <= 2
                    && Math.Abs(c.B - Math.Round(basePixel.B * 110.0 / 255.0)) <= 2,
                    "dark overwrite scrim blends 145-alpha black across the whole window (" + basePixel + " -> " + c + ")");
                Color oldFill = bmp.GetPixel((int)Math.Round(oldCard.Right - 14f) + 8, (int)Math.Round(oldCard.Bottom - 12f) + 8);
                Color newFill = bmp.GetPixel((int)Math.Round(newCard.Right - 14f) + 8, (int)Math.Round(newCard.Bottom - 12f) + 8);
                Color okFill = bmp.GetPixel((int)Math.Round(okZ.X + okZ.Width / 2f) + 8, (int)Math.Round(okZ.Y + 6f) + 8);
                Check(oldFill.R == 0x20 && oldFill.G == 0x21 && oldFill.B == 0x24, "dark old-value card uses #202124 fill (" + oldFill + ")");
                Check(newFill.B >= newFill.R + 15 && newFill.R > 40, "dark new-value card uses blue highlight fill (" + newFill + ")");
                Check(okFill.R == 0x8A && okFill.G == 0xB4 && okFill.B == 0xF8, "dark confirm button uses #8AB4F8 primary fill (" + okFill + ")");
            }
            KeyDown(f, Keys.Escape);
            Check(!f.HasConfirmation && HasPoint(f, 10000, 1910) && !f.HasCalibrationChanges && writes.Count == 0,
                "Esc cancels overwrite modal without changing the point or sending STOP");
            Render(f); Click(f, "addPoint");
            Check(f.HasConfirmation && f.ConfirmationIsOverwrite, "overwrite modal reopens for Enter confirmation");
            KeyDown(f, Keys.Enter);
            Check(!f.HasConfirmation && HasPoint(f, 10000, 1950) && f.PointCount == 6 && f.HasCalibrationChanges && writes.Count == 0,
                "Enter confirms overwrite into local draft without board traffic");
            f.RevertCalibrationPoint(1);
            SetText(f, "pointRaw", "3900"); Render(f); Click(f, "addPoint"); f.ConfirmCurrentDialog();
            Check(HasPoint(f, 10000, 1910) && !f.HasCalibrationChanges && f.feedbackError, "non-monotone update rolls back cleanly");
            SetText(f, "point", ""); Render(f); Click(f, "captureAdc");
            Check(writes.Count == 1 && writes[0] == "CAL_MEASURE 7.885", "no position entry is required to take a measurement; tag uses piecewise estimate");
            Feed(f, "A,OK,CAL_MEASURED,7885,1930,1929,1931");
            Check(f.HasConfirmation && f.ConfirmationIsMeasure && f.FieldById("measurePos").Text == "10.435", "measurement estimate piecewise-interpolates returned ADC instead of the command tag or live sample");
            SetText(f, "measurePos", "10.00"); f.ConfirmCurrentDialog();
            Check(f.HasConfirmation && f.ConfirmationIsOverwrite && !f.ConfirmationIsMeasure && HasPoint(f, 10000, 1910), "measured duplicate requires a separate consent");
            f.CancelCurrentDialog(); Check(!f.HasCalibrationChanges, "cancelling the measured update preserves the original");
            Render(f); Click(f, "captureAdc"); Feed(f, "A,OK,CAL_MEASURED,7885,1930,1929,1931");
            SetText(f, "measurePos", "10"); f.ConfirmCurrentDialog(); f.ConfirmCurrentDialog();
            Check(HasPoint(f, 10000, 1930) && f.PointCount == 6 && writes.Count == 2 && f.HasCalibrationChanges, "measured update reuses row and never auto-saves");
            f.RevertCalibrationPoint(1); f.SoftDeleteCalibrationPoint(1);
            SetText(f, "point", "10"); SetText(f, "pointRaw", "1935"); Render(f); Click(f, "addPoint");
            Check(f.PointCount == 6 && f.EffectivePointCount == 6 && HasPoint(f, 10000, 1935), "re-adding a deleted location reuses its baseline");
        }
        using (MainForm f = NewConnected(out writes))
        {
            // 测量值与原 ADC 相同：同样免弹窗，只提示未变化。
            Render(f); Click(f, "captureAdc");
            int sameAdcEstimate = (int)Call(f, "EstimatePositionUm", 2000);
            Feed(f, String.Format(CultureInfo.InvariantCulture, "A,OK,CAL_MEASURED,{0},1910,1909,1911", sameAdcEstimate));
            Check(f.HasConfirmation && f.ConfirmationIsMeasure, "measurement result opens its own confirmation first");
            SetText(f, "measurePos", "10.00"); f.ConfirmCurrentDialog();
            Check(!f.HasConfirmation && !f.ConfirmationIsOverwrite && HasPoint(f, 10000, 1910) && !f.HasCalibrationChanges
                && Str(f, "feedbackText") == "位置 10.00 mm 标定值未变化（1910 ADC）" && writes.Count == 1,
                "measured sample equal to existing ADC skips overwrite modal and reports unchanged");
        }
        using (MainForm f = new MainForm(false, true))
        {
            f.SetTheme(true); f.TestConnected = true; List<string> lightWrites = new List<string>();
            f.TestWrite = delegate(string cmd) { lightWrites.Add(cmd); };
            Feed(f, IdleFrame()); Feed(f, CalListLine()); Render(f);
            Color basePixel;
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false)) basePixel = bmp.GetPixel(28, 308);
            SetText(f, "point", "10"); SetText(f, "pointRaw", "1990"); Render(f); Click(f, "addPoint"); Render(f);
            RectangleF modal = f.OverwriteModalRect, oldCard = f.OverwriteOldCardRect, newCard = f.OverwriteNewCardRect, okZ = Zone(f, "confirmOk");
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                int a = 90, sr = 32, sg = 33, sb = 36;
                Color c = bmp.GetPixel(28, 308);
                Check(Math.Abs(c.R - Math.Round(basePixel.R * (255.0 - a) / 255.0 + sr * a / 255.0)) <= 2
                    && Math.Abs(c.G - Math.Round(basePixel.G * (255.0 - a) / 255.0 + sg * a / 255.0)) <= 2
                    && Math.Abs(c.B - Math.Round(basePixel.B * (255.0 - a) / 255.0 + sb * a / 255.0)) <= 2,
                    "light overwrite scrim blends Color.FromArgb(90, 32, 33, 36) across the whole window");
                Color oldFill = bmp.GetPixel((int)Math.Round(oldCard.Right - 14f) + 8, (int)Math.Round(oldCard.Bottom - 12f) + 8);
                Color newFill = bmp.GetPixel((int)Math.Round(newCard.Right - 14f) + 8, (int)Math.Round(newCard.Bottom - 12f) + 8);
                Color okFill = bmp.GetPixel((int)Math.Round(okZ.X + okZ.Width / 2f) + 8, (int)Math.Round(okZ.Y + 6f) + 8);
                Check(oldFill.R == 0xF1 && oldFill.G == 0xF3 && oldFill.B == 0xF4, "light old-value card uses #F1F3F4 fill (" + oldFill + ")");
                Check(newFill.R == 0xE8 && newFill.G == 0xF0 && newFill.B == 0xFE, "light new-value card uses #E8F0FE highlight fill (" + newFill + ")");
                Check(okFill.R == 0x0B && okFill.G == 0x57 && okFill.B == 0xD0, "light confirm button uses #0B57D0 primary fill (" + okFill + ")");
            }
            f.CancelCurrentDialog();
        }
        using (MainForm f = NewConnected(out writes))
        {
            Feed(f, "C,2,0,4000,50000,0");
            Check((int)Call(f, "EstimatePositionUm", 1000) == 37500 && (int)Call(f, "EstimatePositionUm", 4095) == 0, "descending endpoints including ADC zero and clamping");
            f.SoftDeleteCalibrationPoint(1); Render(f); Click(f, "captureAdc"); Feed(f, "A,OK,CAL_MEASURED,0,1900,1899,1901");
            Check(f.FieldById("measurePos").Text == "0.00", "missing or soft-deleted endpoint defaults to zero");
            f.CancelCurrentDialog(); f.RestoreCalibrationRow(1);
            f.BeginCalibrationEdit(0, 1); Set(f, "activeInput", new InputField("tableCell", "3000", "", 6)); f.CommitCalibrationEdit();
            Check((int)Call(f, "EstimatePositionUm", 1500) == 25000, "draft endpoints participate before saving");
            f.SwitchDrawer(1); SetText(f, "speed", "76"); Render(f); Click(f, "applySettings"); Feed(f, "A,OK,SPEED_SET");
            Check(writes.Count == 2 && f.HasCalibrationChanges && f.Points[0].Raw == 3000, "unrelated parameter edits preserve the calibration draft");
        }
        using (MainForm f = new MainForm(true, true))
        {
            Render(f); RectangleF before = Zone(f, "move"); Set(f, "motionEnabled", true);
            Call(f, "SetHover", "move"); Set(f, "hoverStarted", Environment.TickCount - 300); Render(f);
            Check((float)Call(f, "HoverAmount", "move") == 1f && Zone(f, "move") == before, "hover zoom never changes the hit region");
            f.SwitchDrawer(1); Render(f); Set(f, "transitionStarted", Environment.TickCount - 400); Render(f);
            Check(Near((float)Get(f, "tabPosition"), 1f) && !(bool)Get(f, "drawerAnimating"), "tab animation finishes at the selected page");
            Set(f, "motionEnabled", false); f.SwitchDrawer(0); Render(f);
            Check(Near((float)Get(f, "tabPosition"), 0f) && !(bool)Get(f, "drawerAnimating"), "reduced motion skips transitions");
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
            Feed(f, Frame(2000, 28400, 35000, "IDLE", "SENSOR_INVALID", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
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
            Feed(f, Frame(2000, 28400, 35000, "IDLE", "SENSOR_INVALID", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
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
        MethodInfo undo = dp == null ? null : dp.GetMethod("DrawUndoIcon", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        using (Bitmap bmp = new Bitmap(96, 96))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Black); g.SmoothingMode = SmoothingMode.AntiAlias;
                if (undo != null) undo.Invoke(null, new object[] { g, Color.White, 48f, 48f, 24f, 2.4f });
            }
            // size=24 -> u=1, ox=36, oy=36: 顶部横线(9,9)、右侧半圆弧(20,14.5)、底尾(12,20)、左箭头尖(4,9)、箭翼(6.25,6.9)
            Check(undo != null && undo.IsStatic && undo.GetParameters().Length == 6 && undo.GetParameters()[4].ParameterType == typeof(float)
                && undo.GetParameters()[5].ParameterType == typeof(float),
                "DrawUndoIcon is an absolute-coordinate zero-crossing vector helper (cx, cy, size, strokeWidth)");
            Check(HasLitPixel(bmp, 45, 45, 1, 150) && HasLitPixel(bmp, 49, 45, 1, 150) && HasLitPixel(bmp, 56, 50, 2, 120)
                && HasLitPixel(bmp, 48, 56, 1, 150) && HasLitPixel(bmp, 40, 45, 1, 150) && HasLitPixel(bmp, 42, 43, 1, 120),
                "Undo2 geometry draws U-shaped body, right 180-degree arc, bottom tail and left arrow wings");
            Check(!HasLitPixel(bmp, 48, 50, 1, 60) && !HasLitPixel(bmp, 39, 50, 1, 60),
                "Undo2 interior and open left side stay clear of crossing strokes");
        }
        string semVer = AppInfo.Version;
        Check(Regex.IsMatch(semVer, @"^\d+\.\d+\.\d+$"), "AppInfo.Version follows strict Major.Minor.Patch SemVer (" + semVer + ")");
        Version ver = typeof(MainForm).Assembly.GetName().Version;
        Check(ver != null && ver.ToString() == semVer + ".0",
            "assembly version matches AppInfo.Version.0 (actual " + (ver == null ? "null" : ver.ToString()) + ")");
        AssemblyFileVersionAttribute fileVer = null; AssemblyInformationalVersionAttribute infoVer = null;
        foreach (object attr in typeof(MainForm).Assembly.GetCustomAttributes(false))
        {
            if (attr is AssemblyFileVersionAttribute) fileVer = (AssemblyFileVersionAttribute)attr;
            if (attr is AssemblyInformationalVersionAttribute) infoVer = (AssemblyInformationalVersionAttribute)attr;
        }
        Check(fileVer != null && fileVer.Version == semVer + ".0", "file version matches " + semVer + ".0 (actual " + (fileVer == null ? "null" : fileVer.Version) + ")");
        Check(infoVer != null && infoVer.InformationalVersion == semVer, "informational version matches " + semVer + " (actual " + (infoVer == null ? "null" : infoVer.InformationalVersion) + ")");
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            string badgeReady = Str(f, "sessionBadgeText");
            Check(Regex.IsMatch(badgeReady, "^" + Regex.Escape(semVer) + @" · \d{2}:\d{2}:\d{2}$") && !badgeReady.Contains("V7") && !badgeReady.Contains("V8"),
                "status-bar version pill shows " + semVer + " + HH:mm:ss without legacy V7/V8 (" + badgeReady + ")");
        }
        using (MainForm f = new MainForm(false, true))
        {
            string badgeIdle = Str(f, "sessionBadgeText");
            Check(Regex.IsMatch(badgeIdle, @"^1\.\d+\.\d+") && !badgeIdle.Contains("V7") && !badgeIdle.Contains("V8"),
                "disconnected status-bar version text matches ^1\\.\\d+\\.\\d+ and has no V7/V8 (" + badgeIdle + ")");
            f.TestConnected = true; Update(f);
            string badgeWaiting = Str(f, "sessionBadgeText");
            Check(Regex.IsMatch(badgeWaiting, @"^1\.\d+\.\d+") && !badgeWaiting.Contains("V7") && !badgeWaiting.Contains("V8"),
                "waiting-for-telemetry status-bar version text keeps semantic version without V7/V8 (" + badgeWaiting + ")");
        }
    }

    private static void VisualRegressionTests()
    {
        Section("visual regressions: stats dock / inline edit / hover press / clear-fault fade");
        List<string> writes;
        using (MainForm f = NewConnected(out writes))
        {
            Feed(f, Frame(2000, 28400, 35000, "MOVE", "OK", "NONE", 238, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Render(f);
            RectangleF dock = (RectangleF)Get(f, "statsDockRect");
            RectangleF jl = (RectangleF)Get(f, "jogRetractRect"), jr = (RectangleF)Get(f, "jogExtendRect");
            Check(Near(dock.X, jl.X) && Near(dock.Right, jr.Right) && Near(dock.Height, 74f) && dock.Bottom < jl.Top,
                "metric cluster spans 74px height and aligns outer edges with the 4-column grid");
            Check(UiFonts.HudValue.Size == 18.5f && UiFonts.HudValue.Bold
                && UiFonts.StatLabel.Size == 9.5f && UiFonts.StatUnit.Size == 9.5f,
                "arcade scoreboard HUD uses 18.5pt bold primary numerals and 9.5pt units");
            RectangleF bar = (RectangleF)Get(f, "currentBarRect");
            Color barColor = (Color)Get(f, "currentBarColor");
            float barRatio = (float)Get(f, "currentBarRatio");
            Check(Near(bar.Height, 2f) && Near(barRatio, 238f / 660f, 0.001f) && barColor == CanvasTheme.Dark().Success,
                "current module keeps classic 2px smooth bar and normal #81C995 color below 75% of limit");
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                Color screenPx = bmp.GetPixel((int)Math.Round(dock.X + 50f) + 8, (int)Math.Round(dock.Bottom - 6f) + 8);
                Check(screenPx.R == 0x16 && screenPx.G == 0x18 && screenPx.B == 0x1C,
                    "non-current scoreboard screens use pure #16181C fill without bottom bars (" + screenPx + ")");
                float colW = (dock.Width - 30f) / 4f;
                Color gapPx = bmp.GetPixel((int)Math.Round(dock.X + colW + 5f) + 8, (int)Math.Round(dock.Y + 37f) + 8);
                Check(gapPx.R == 0x29 && gapPx.G == 0x2A && gapPx.B == 0x2D,
                    "4 scoreboard modules are physically separated by #292A2D card panel gap (" + gapPx + ")");
                int barX = (int)Math.Round(bar.X + 5f) + 8, barY = (int)Math.Round(bar.Y + 0.8f) + 8;
                bool green = false;
                for (int dy = -1; dy <= 2 && !green; dy++) for (int dx = -1; dx <= 1 && !green; dx++)
                {
                    Color c = bmp.GetPixel(barX + dx, barY + dy);
                    if (Math.Abs(c.G - 0xC9) < 45 && Math.Abs(c.R - 0x81) < 45 && Math.Abs(c.B - 0x95) < 45) green = true;
                }
                Check(green, "current card 2px progress bar paints visible green fill at the start of the track");
            }
            Feed(f, Frame(2000, 28400, 35000, "MOVE", "OK", "NONE", 500, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Render(f);
            Check((Color)Get(f, "currentBarColor") == CanvasTheme.Dark().Warning && Near((float)Get(f, "currentBarRatio"), 500f / 660f, 0.001f),
                "current accent switches to amber above 75% of protection limit");
            Feed(f, Frame(2000, 28400, 35000, "MOVE", "OK", "NONE", 660, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Render(f);
            Check((Color)Get(f, "currentBarColor") == CanvasTheme.Dark().Danger && Near((float)Get(f, "currentBarRatio"), 1f, 0.001f),
                "current accent turns red at 100% when current reaches the protection limit");
        }
        using (MainForm f = new MainForm(false, true))
        {
            Render(f);
            Check(!((RectangleF)Get(f, "currentBarRect")).IsEmpty && (Color)Get(f, "currentBarColor") == Color.Transparent && Near((float)Get(f, "currentBarRatio"), 0f),
                "no-value state leaves the 2px current bar track empty and ready for -- placeholders");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            RectangleF body = (RectangleF)Get(f, "calTableBodyRect");
            f.BeginCalibrationEdit(1, 0);
            Render(f);
            Check(HasZone(f, "tableCell") && !HasZone(f, "calRow1"), "inline edit exposes tableCell and removes the row click hot zone");
            int px = (int)Math.Round(body.Right - 6f) + 8, py = (int)Math.Round(body.Y + 29f + 14f) + 8;
            Set(f, "hoverId", "calRow1"); Render(f);
            Color withHover;
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false)) withHover = bmp.GetPixel(px, py);
            Set(f, "hoverId", ""); Render(f);
            Color noHover;
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false)) noHover = bmp.GetPixel(px, py);
            Color selected = CanvasTheme.Dark().RowSelected;
            Check(withHover == noHover && Math.Abs(withHover.R - selected.R) <= 2 && Math.Abs(withHover.G - selected.G) <= 2 && Math.Abs(withHover.B - selected.B) <= 2,
                "row in inline-edit state locks its background against hover changes (" + withHover + " / " + noHover + ")");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            RectangleF move = Zone(f, "move");
            MethodInfo oldHover = typeof(MainForm).GetMethod("BeginButtonHover", Flags);
            MethodInfo press = typeof(MainForm).GetMethod("BeginButtonPress", Flags);
            float hoverScale, pressedScale, hoverPressedScale;
            using (Bitmap bmp = new Bitmap(16, 16))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Set(f, "hoverId", "move");
                GraphicsState hs = (GraphicsState)press.Invoke(f, new object[] { g, "move", move, false });
                hoverScale = hs == null ? 1f : g.Transform.Elements[0];
            }
            using (Bitmap bmp = new Bitmap(16, 16))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Set(f, "hoverId", "");
                GraphicsState ps = (GraphicsState)press.Invoke(f, new object[] { g, "move", move, true });
                pressedScale = ps == null ? 1f : g.Transform.Elements[0];
            }
            using (Bitmap bmp = new Bitmap(16, 16))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                Set(f, "hoverId", "move");
                GraphicsState hps = (GraphicsState)press.Invoke(f, new object[] { g, "move", move, true });
                hoverPressedScale = hps == null ? 1f : g.Transform.Elements[0];
            }
            Set(f, "hoverId", "");
            Check(oldHover == null && press != null && Near(hoverScale, 1.028f, 0.0005f) && Near(pressedScale, 0.98f, 0.0005f)
                && Near(hoverPressedScale, 1.028f * 0.98f, 0.0008f) && Zone(f, "move") == move,
                "buttons restore smooth hover scale 1.028x, pressed 0.98x and keep the original layout hit region");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            Check(!HasZone(f, "clearFault") && ((RectangleF)Get(f, "clearFaultRect")) == RectangleF.Empty && !(bool)Get(f, "clearFaultDanger"),
                "no-fault state hides 清除故障 completely without a layout hit zone");
        }
        using (MainForm f = new MainForm(false, true))
        {
            f.TestConnected = true; List<string> log = new List<string>(); f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, Frame(2000, 28400, 35000, "IDLE", "OK", "OVERCURRENT", 238, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Render(f);
            RectangleF cf = (RectangleF)Get(f, "clearFaultRect");
            Check(HasZone(f, "clearFault") && Near(cf.Height, 26f) && Near(cf.Width, 100f) && (bool)Get(f, "clearFaultDanger") && Near((float)Get(f, "clearFaultAlpha"), 1f),
                "fault state paints the red warning capsule 清除故障 button left of the state badge");
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                Color c = bmp.GetPixel((int)Math.Round(cf.Right - 8f) + 8, (int)Math.Round(cf.Y + cf.Height / 2f) + 8);
                Check(c.R > c.G + 10 && c.R > c.B + 10, "clear-fault capsule uses red warning tint fill (" + c + ")");
            }
            Set(f, "motionEnabled", true);
            Render(f); log.Clear(); Click(f, "clearFault");
            Check(log.Count == 2 && log[0] == "STOP" && log[1] == "CLEAR_FAULT" && (bool)Get(f, "clearFaultPending"),
                "clear fault sends STOP + CLEAR_FAULT and waits for confirmation");
            Feed(f, "A,OK,FAULT_CLEARED");
            Check(!(bool)Get(f, "clearFaultPending") && (bool)Get(f, "clearFaultFadeActive") && !(bool)Get(f, "clearFaultHidden") && Str(f, "feedbackText").Contains("故障已清除"),
                "FAULT_CLEARED starts the 320ms fade-out and reports clearing");
            Render(f);
            Check(!HasZone(f, "clearFault"), "fading clear-fault capsule releases its hit zone immediately");
            Set(f, "clearFaultFadeStarted", Environment.TickCount - 160);
            Render(f);
            float midAlpha = (float)Get(f, "clearFaultAlpha"), midOffset = (float)Get(f, "clearFaultOffsetX");
            Check(midAlpha > 0.02f && midAlpha < 0.5f && midOffset > 5f && midOffset < 8f,
                "fade midpoint uses EaseOutCubic alpha and rightward 8px drift (" + midAlpha.ToString("0.000", CultureInfo.InvariantCulture) + ", " + midOffset.ToString("0.00", CultureInfo.InvariantCulture) + ")");
            Set(f, "clearFaultFadeStarted", Environment.TickCount - 400);
            Render(f);
            Check((bool)Get(f, "clearFaultHidden") && !(bool)Get(f, "clearFaultFadeActive") && ((RectangleF)Get(f, "clearFaultRect")) == RectangleF.Empty && !HasZone(f, "clearFault"),
                "fade completion removes the clear-fault button and its hot zone completely");
        }
        using (MainForm f = new MainForm(false, true))
        {
            f.TestConnected = true; List<string> log = new List<string>(); f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, Frame(2000, 28400, 35000, "IDLE", "OK", "OVERCURRENT", 238, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Set(f, "motionEnabled", true); Render(f); Click(f, "clearFault");
            // In-flight fault telemetry arriving BEFORE A,OK,FAULT_CLEARED must NOT cause a false "still faulted" error.
            Feed(f, Frame(2000, 28400, 35000, "IDLE", "OK", "OVERCURRENT", 238, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Feed(f, "A,OK,FAULT_CLEARED");
            Render(f);
            Check((bool)Get(f, "clearFaultFadeActive") && !(bool)Get(f, "feedbackError") && Str(f, "feedbackText").Contains("故障已清除"),
                "pre-ACK in-flight fault telemetry does not falsely fail CLEAR_FAULT when A,OK,FAULT_CLEARED arrives");
        }
        using (MainForm f = new MainForm(false, true))
        {
            f.TestConnected = true; List<string> log = new List<string>(); f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, Frame(2000, 28400, 35000, "IDLE", "OK", "OVERCURRENT", 238, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Set(f, "motionEnabled", true); Render(f); Click(f, "clearFault");
            Feed(f, "A,OK,FAULT_CLEARED");
            Feed(f, Frame(2000, 28400, 35000, "IDLE", "OK", "OVERCURRENT", 238, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Render(f);
            Check(!(bool)Get(f, "clearFaultFadeActive") && !(bool)Get(f, "clearFaultHidden") && Str(f, "feedbackText").Contains("仍未解除") && HasZone(f, "clearFault"),
                "a still-active fault telemetry during fade cancels the fade and restores the clear-fault button");
        }
    }

    private static void SerialMonitorTests()
    {
        Section("serial protocol / monitor");
        List<string> writes;
        using (MainForm f = NewConnected(out writes))
        {
            Check(Str(f, "linkText") == "界面模拟" && f.MoveEnabled && Str(f, "positionValueText") == "28.40" && Str(f, "stateText") == "待机" && Str(f, "calibrationText") == "", "valid telemetry renders simulated-connection state, stats and no calibration count");
            f.ProcessSerialInput(IdleFrame().Substring(0, 18));
            f.ProcessSerialInput(IdleFrame().Substring(18) + "\r\n");
            Check(Near((decimal)Get(f, "gaugePosition"), 28.4m) && Str(f, "positionValueText") == "28.40", "fragmented serial chunks + CRLF assemble exactly one telemetry frame");
            string huge = new string('X', 4500) + "\n";
            f.ProcessSerialInput(huge);
            f.ProcessSerialInput(Frame(2000, 30000, 35000, "MOVE", "OK", "NONE", 238, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80) + "\n");
            Check(Str(f, "positionValueText") == "30.00" && Str(f, "targetStatText") == "35.00 mm" && Str(f, "errorStatText") == "+5.00 mm" && Str(f, "currentStatText") == "238 mA" && Str(f, "percentText") == "60.0%" && Str(f, "stateText") == "正在伸出", "telemetry updates position/target/error/ADC/current/percent/motion state");
            Check(f.SparkSamples.Count >= 2 && Near(f.SparkSpan, 50f) && f.SparkLimit == 660, "sparkline keeps bounded samples and span/limit");
            int before = writes.Count;
            Feed(f, Frame(1, 200, 300, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 5, 3000, 75, 0, 80));
            Check(writes.Count == before + 1 && writes[writes.Count - 1] == "STOP" && Str(f, "feedbackText").Contains("遥测内容无效"), "invalid T-frame drops device and requests STOP");
        }

        using (MainForm f = new MainForm(false, true))
        {
            List<string> log = new List<string>();
            f.TestConnected = true; f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, "T,2000,284,350,IDLE,OK,NONE,0,3,500,90,5,660,0");
            Check((bool)Get(f, "protocolMismatch") && Str(f, "linkText") == "版本不匹配" && !f.MoveEnabled && Str(f, "feedbackText").Contains("固件版本不匹配"), "old 14-field firmware is detected and blocks motion");
            Feed(f, IdleFrame());
            Check(!(bool)Get(f, "protocolMismatch") && Str(f, "linkText") == "界面模拟" && f.MoveEnabled, "valid V8 frame recovers from protocol mismatch");
            SetText(f, "target", "30.0"); Render(f); log.Clear(); Click(f, "move");
            Check(log.Count == 1 && log[0] == "MOVE 30.00" && (bool)Get(f, "moveAckPending") && !f.MoveEnabled, "MOVE sends once and waits for MOVE_ACCEPTED before another move");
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
            Feed(f, Frame(2000, 28400, 35000, "IDLE", "OK", "OVERCURRENT", 238, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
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

    private static void CalibrationSyncTests()
    {
        Section("calibration self-healing sync / async frame marshaling / scroll clamp");
        // 1) 100 ms 延迟首读 + 350 ms 超时自动重试，最多 4 次。
        using (MainForm f = new MainForm(false, true))
        {
            List<string> log = new List<string>();
            f.TestConnected = true; f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, IdleFrame());
            Feed(f, "A,OK,READY_3PIN_V8");
            Set(f, "calListNextSendAt", DateTime.UtcNow.AddMilliseconds(-1));
            Call(f, "PollSerial", f, EventArgs.Empty);
            Check(log.Count == 1 && log[0] == "CAL_LIST" && (bool)Get(f, "calListAwaitingList") && (int)Get(f, "calListRetryCount") == 0,
                "first CAL_LIST request starts the retry state machine at retry index 0");
            Set(f, "calListSentAt", DateTime.UtcNow.AddMilliseconds(-400));
            Call(f, "PollSerial", f, EventArgs.Empty);
            Check(log.Count == 1 && (int)Get(f, "calListRetryCount") == 0,
                "400 ms elapsed does not prematurely retransmit a 249-point CAL_LIST before the 750 ms retry interval");
            for (int i = 1; i <= 4; i++)
            {
                Set(f, "calListSentAt", DateTime.UtcNow.AddMilliseconds(-800));
                Call(f, "PollSerial", f, EventArgs.Empty);
                Check(log.Count == i + 1 && log[i] == "CAL_LIST" && (int)Get(f, "calListRetryCount") == i && (bool)Get(f, "calListAwaitingList"),
                    "missing complete CAL_LIST reply retries automatically after 750 ms (" + i + "/4)");
            }
            Set(f, "calListSentAt", DateTime.UtcNow.AddMilliseconds(-800));
            Call(f, "PollSerial", f, EventArgs.Empty);
            Check(log.Count == 5 && !(bool)Get(f, "calListAwaitingList") && (bool)Get(f, "feedbackError")
                && Str(f, "feedbackText").Contains("超时") && Str(f, "feedbackText").Contains("4")
                && (DateTime)Get(f, "calListCooldownUntil") > DateTime.UtcNow,
                "after 4 automatic retries the request stops with timeout feedback and a self-heal cooldown");
        }

        // 2) 遥测自愈补读：板上有效标定但上位机 boardPoints 为空，且不在冷却期时自动补发 CAL_LIST。
        using (MainForm f = new MainForm(false, true))
        {
            List<string> log = new List<string>();
            f.TestConnected = true; f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, IdleFrame());
            Call(f, "PollSerial", f, EventArgs.Empty);
            Check(log.Count == 1 && log[0] == "CAL_LIST" && (bool)Get(f, "calListAwaitingList"),
                "valid telemetry with empty host board snapshot arms a self-healing CAL_LIST request");
            Feed(f, "C,0"); Feed(f, "A,OK,CAL_LIST");
            log.Clear();
            Feed(f, IdleFrame());
            Call(f, "PollSerial", f, EventArgs.Empty);
            Check(f.BoardPointCount == 0 && log.Count == 0 && !(bool)Get(f, "needList"),
                "self-heal cooldown prevents a duplicate CAL_LIST request immediately after an empty list reply");
            Set(f, "calListCooldownUntil", DateTime.UtcNow.AddMilliseconds(-1));
            Feed(f, IdleFrame());
            Call(f, "PollSerial", f, EventArgs.Empty);
            Check(log.Count == 1 && log[0] == "CAL_LIST",
                "after cooldown expires valid telemetry with an empty board snapshot self-heals by re-reading CAL_LIST");
        }

        // 3) 异步收到标定帧：环形缓冲完整拼包 -> UI 封送队列 -> 渲染行集合非空且滚动偏移合法钳制。
        using (MainForm f = new MainForm(false, true))
        {
            List<string> log = new List<string>();
            f.TestConnected = true; f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Render(f);
            Feed(f, IdleFrame());
            Feed(f, "A,OK,READY_3PIN_V8");
            Set(f, "calListNextSendAt", DateTime.UtcNow.AddMilliseconds(-1));
            Call(f, "PollSerial", f, EventArgs.Empty);
            string twelve = "C,12,0,1390,4000,1480,8000,1570,12000,1660,16000,1750,20000,1840,24000,1930,28000,2020,32000,2110,36000,2200,40000,2290,50000,2500";
            Feed(f, twelve); Feed(f, "A,OK,CAL_LIST");
            Render(f);
            Check(f.PointCount == 12 && f.BoardPointCount == 12 && f.RenderedCalibrationRowCount == 9
                && Near(f.tableScrollOffset, 0f) && Near(f.tableMaxScroll, 87f),
                "first board list sync fills the row cache and starts clamped at the top (12 rows, 9 visible, maxScroll 87)");
            RectangleF tbl = (RectangleF)Get(f, "calTableRect");
            int wx = (int)Math.Round(tbl.X + tbl.Width / 2f) + 8, wy = (int)Math.Round(tbl.Y + tbl.Height / 2f) + 8;
            Call(f, "OnCanvasMouseWheel", f, new MouseEventArgs(MouseButtons.None, 0, wx, wy, -120));
            Render(f);
            Check((int)Get(f, "calFirstRow") == 3 && Near(f.tableScrollOffset, 87f) && Near(f.tableScrollOffset, f.tableMaxScroll),
                "wheel scrolling bottoms out at the last 9 of 12 rows with tableScrollOffset synced to maxScroll (87)");

            Queue<Action> posted = new Queue<Action>();
            f.TestUiPost = delegate(Action action) { posted.Enqueue(action); };
            string two = "C,2,0,1000,50000,3200";
            f.ProcessSerialChunkForTest(two.Substring(0, 13));
            Check(posted.Count == 0 && f.PointCount == 12 && f.RenderedCalibrationRowCount == 9 && Near(f.tableScrollOffset, 87f),
                "fragmented calibration frame stays in the ring buffer without prematurely touching UI collections");
            f.ProcessSerialChunkForTest(two.Substring(13) + "\r");
            f.ProcessSerialChunkForTest("\n");
            Check(posted.Count == 1 && f.PointCount == 12 && ((IList)Get(f, "boardPoints")).Count == 12 && f.RenderedCalibrationRowCount == 9,
                "background serial chunk completes the frame and posts exactly one UI callback without writing render collections off-thread");
            while (posted.Count > 0) posted.Dequeue()();
            List<RectangleF> cache = (List<RectangleF>)Get(f, "calRowRectCache");
            bool cacheValid = cache != null && cache.Count == 2;
            if (cacheValid) foreach (RectangleF rr in cache) if (rr.Width <= 0f || rr.Height <= 0f) cacheValid = false;
            Check(f.PointCount == 2 && f.BoardPointCount == 2 && f.RenderedCalibrationRowCount == 2 && cacheValid
                && f.tableScrollOffset >= 0f && f.tableScrollOffset <= f.tableMaxScroll
                && Near(f.tableScrollOffset, 0f) && Near(f.tableMaxScroll, 0f) && (int)Get(f, "calFirstRow") == 0,
                "async calibration frame marshaled to UI updates display rows, rebuilds non-empty row rectangles and clamps stale scroll offset to 0");
            Render(f);
            Check(HasZone(f, "calRow0") && HasZone(f, "calRow1") && !HasZone(f, "calRow2"),
                "after the async sync the visible table paints exactly the two received rows (no blank table caused by stale scroll offset)");
        }
    }

    private static void LayoutSlimmingVisualTests()
    {
        Section("layout slimming / saved badge / modal shadow & arrow / endpoint capsule / header polish");
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            RectangleF card = (RectangleF)Get(f, "leftCardRect"), spark = (RectangleF)Get(f, "sparkRect"), dock = (RectangleF)Get(f, "statsDockRect");
            RectangleF jl = (RectangleF)Get(f, "jogRetractRect");
            RectangleF[] presets = (RectangleF[])Get(f, "presetRects");
            float innerBottom = card.Bottom - 13f, divY = card.Y + 14f + 35f;
            Check(presets[2].Bottom <= innerBottom - 24f && spark.Top > divY && dock.Top > spark.Bottom + 8f && jl.Top > dock.Bottom + 64f + 14f,
                "left-card modules remain ordered and breathe above the bottom edge under the 1.0.5 vertical elastic layout");
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                int minY = int.MaxValue, maxY = int.MinValue;
                int x0 = (int)Math.Round(card.X) + 8, x1 = (int)Math.Round(spark.X - 4f) + 8;
                int y0 = (int)Math.Round(spark.Top) + 8, y1 = (int)Math.Round(spark.Bottom) + 8;
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        Color c = bmp.GetPixel(x, y);
                        if (c.R > 180 && c.G > 180 && c.B > 180)
                        {
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }
                    }
                float glyphCenter = (minY + maxY) / 2f;
                float sparkCenter = spark.Y + 8f + spark.Height / 2f;
                Check(minY < maxY && Math.Abs(glyphCenter - sparkCenter) <= 1.5f,
                    "main position digits use cap-height baseline so their visual center aligns with the sparkline frame (" + glyphCenter + " vs " + sparkCenter + ")");
            }
            Check(Str(f, "calibrationText") == "" && !HasZone(f, "clearFault"),
                "calibration/endpoint count text is gone and spare counter space stays clean");
        }
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            RectangleF clean = (RectangleF)Get(f, "calTableRect");
            Check(Str(f, "connectionHintText") == "" && Str(f, "savedValueText") == "已保存" && clean.Height >= 212f,
                "clean calibration page hides the saved badge text and gives its 22 px line to the table viewport (" + clean.Height + ")");
            f.SoftDeleteCalibrationPoint(2); Render(f);
            RectangleF dirty = (RectangleF)Get(f, "calTableRect");
            Check(Str(f, "savedValueText") == "● 有未保存更改" && Near(dirty.Height, 280f, 8f) && clean.Height - dirty.Height >= 18f && clean.Height - dirty.Height <= 26f,
                "unsaved draft reserves the amber badge row again and shrinks the expanded table viewport by ~22 px (" + clean.Height + " -> " + dirty.Height + ")");
        }

        // 浅色模式：弹窗阴影柔和（最大 Alpha <= 26）、箭头对齐新旧 ADC 大数字几何中心。
        using (MainForm f = new MainForm(true, true))
        {
            f.SetTheme(true); Refresh(f); Render(f);
            float winW = (float)Get(f, "winW"), winH = (float)Get(f, "winH");
            int sx = (int)Math.Round((winW - 410f) / 2f - 3f) + 8, sy = (int)Math.Round((winH - 204f) / 2f + 102f) + 8;
            Color basePixel; using (Bitmap b = f.RenderSceneBitmap(1136, 696, false)) basePixel = b.GetPixel(sx, sy);
            SetText(f, "point", "10"); SetText(f, "pointRaw", "1990"); Render(f); Click(f, "addPoint"); Render(f);
            RectangleF modal = f.OverwriteModalRect, oldCard = f.OverwriteOldCardRect, newCard = f.OverwriteNewCardRect;
            using (Bitmap b = f.RenderSceneBitmap(1136, 696, false))
            {
                Color actual = b.GetPixel(sx, sy);
                int er = (int)Math.Round(basePixel.R * 165.0 / 255.0 + 32 * 90.0 / 255.0);
                int eg = (int)Math.Round(basePixel.G * 165.0 / 255.0 + 33 * 90.0 / 255.0);
                int eb = (int)Math.Round(basePixel.B * 165.0 / 255.0 + 36 * 90.0 / 255.0);
                Check(er - actual.R >= 0 && er - actual.R <= 26 && eg - actual.G <= 26 && eb - actual.B <= 26,
                    "light modal outer shadow at 3 px is subtle (alpha <= 26; scrim " + er + " -> " + actual.R + ")");
                Color bg = b.GetPixel((int)Math.Round((oldCard.Right + newCard.X) / 2f) + 8, (int)Math.Round(oldCard.Top + 8f) + 8);
                int minY = int.MaxValue, maxY = int.MinValue;
                int x0 = (int)Math.Round(oldCard.Right) + 10, x1 = (int)Math.Round(newCard.X) + 6;
                int y0 = (int)Math.Round(oldCard.Top + 6f) + 8, y1 = (int)Math.Round(oldCard.Bottom - 6f) + 8;
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        Color c = b.GetPixel(x, y);
                        if (Math.Abs(c.R - bg.R) + Math.Abs(c.G - bg.G) + Math.Abs(c.B - bg.B) > 45)
                        {
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }
                    }
                float arrowCenter = (minY + maxY) / 2f, numCenter = oldCard.Y + 47f + 8f;
                Check(minY < maxY && Math.Abs(arrowCenter - numCenter) <= 1.5f,
                    "overwritten-value arrow is lowered to the geometric center of the old/new ADC big digits (" + arrowCenter + " vs " + numCenter + ")");
            }
            Check(Near(modal.Height, 204f) && Near(oldCard.Y, modal.Y + 58f) && Near(newCard.Y, modal.Y + 58f) && HasZone(f, "confirmCancel") && HasZone(f, "confirmOk"),
                "light overwrite modal keeps 410x204 compact geometry without the removed helper line");
        }

        // 浅色模式：采集胶囊纯白底 / hover #F1F3F4、顶栏串口下拉收窄 24px、月亮图标中性深灰。
        using (MainForm f = new MainForm(false, true))
        {
            List<string> log = new List<string>();
            f.TestConnected = true; f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            f.SetTheme(true); Feed(f, IdleFrame()); Feed(f, CalListLine());
            f.SoftDeleteCalibrationPoint(0); Render(f);
            RectangleF cap = Zone(f, "calQuickMin"), pp = (RectangleF)Get(f, "portPickerRect"), themeR = Zone(f, "theme");
            int px = (int)Math.Round(cap.X + 7f) + 8, py = (int)Math.Round(cap.Y + cap.Height / 2f) + 8;
            Set(f, "motionEnabled", false);
            Color idleFill; using (Bitmap b = f.RenderSceneBitmap(1136, 696, false)) idleFill = b.GetPixel(px, py);
            Check(idleFill.R >= 250 && idleFill.G >= 250 && idleFill.B >= 250,
                "light endpoint 采集 capsule uses pure white #FFFFFF fill (" + idleFill + ")");
            MouseMove(f, (int)Math.Round(cap.X + cap.Width / 2f) + 8, py);
            Render(f);
            Color hoverFill; using (Bitmap b = f.RenderSceneBitmap(1136, 696, false)) hoverFill = b.GetPixel(px, py);
            Check(Math.Abs(hoverFill.R - 0xF1) <= 3 && Math.Abs(hoverFill.G - 0xF3) <= 3 && Math.Abs(hoverFill.B - 0xF4) <= 3,
                "light endpoint 采集 capsule hover fill transitions to #F1F3F4 (" + hoverFill + ")");
            MouseMove(f, 5, 5); Render(f);
            Check(Near(pp.Width, 120f, 0.5f), "top-bar serial port dropdown is tightened to 120 px (" + pp.Width + ")");
            int mutedPixels = 0;
            using (Bitmap b = f.RenderSceneBitmap(1136, 696, false))
            {
                int tx0 = (int)Math.Round(themeR.X) + 4, tx1 = (int)Math.Round(themeR.Right) - 4;
                int ty0 = (int)Math.Round(themeR.Y) + 4, ty1 = (int)Math.Round(themeR.Bottom) - 4;
                for (int y = ty0; y <= ty1; y++)
                    for (int x = tx0; x <= tx1; x++)
                    {
                        Color c = b.GetPixel(x, y);
                        if (Math.Abs(c.R - 0x5F) <= 16 && Math.Abs(c.G - 0x63) <= 16 && Math.Abs(c.B - 0x68) <= 16) mutedPixels++;
                    }
            }
            Check(mutedPixels >= 3, "light-theme moon icon uses neutral dark gray #5F6368 like other header system icons (" + mutedPixels + " px)");
        }
    }

    private static void ParamMatrixAndScaleBleedTests()
    {
        Section("left-card golden layout / 3x3 param matrix / hover scale / clip bleed");
        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            RectangleF card = (RectangleF)Get(f, "leftCardRect"), spark = (RectangleF)Get(f, "sparkRect");
            RectangleF dock = (RectangleF)Get(f, "statsDockRect"), track = (RectangleF)Get(f, "gaugeTrackRect");
            RectangleF jl = (RectangleF)Get(f, "jogRetractRect");
            RectangleF[] presets = (RectangleF[])Get(f, "presetRects");
            float innerBottom = card.Bottom - 13f, divY = card.Y + 14f + 35f;
            float trackCenter = (track.Y + track.Height / 2f - card.Y) / card.Height;
            float trackInBlock = 18f + Math.Min(26f, Math.Max(14f, 46f * 0.38f));
            float gaugeTop = track.Y + track.Height / 2f - trackInBlock;
            float upperGap = spark.Top - divY;
            float upperGap2 = dock.Top - spark.Bottom;
            float upperGap3 = gaugeTop - dock.Bottom;
            float motionTop = jl.Top - 30f;
            float lowerGap = motionTop - (gaugeTop + 64f);
            float bottomPad = innerBottom - presets[2].Bottom;
            Check(trackCenter >= 0.48f && trackCenter <= 0.50f,
                "gauge progress track re-anchors on the left-card vertical centre line at 48%~50% of card height (" + trackCenter.ToString("0.000", CultureInfo.InvariantCulture) + ")");
            Check(Near(upperGap, upperGap2, 0.5f) && Near(upperGap2, upperGap3, 0.5f) && upperGap > 10f && upperGap < 20f
                && lowerGap > upperGap + 8f && bottomPad > 30f,
                "upper monitoring modules tighten to equal short gaps while spare height breathes below the gauge and above the bottom edge");
        }

        List<string> writes;
        string[] tileKeys = { "span", "nearDistance", "tolerance", "speed", "nearPwm", "invertToggle", "limit", "startupDelay", "overCurrentConfirm" };
        using (MainForm f = NewConnected(out writes))
        {
            f.SwitchDrawer(1); Refresh(f); Render(f);
            RectangleF body = (RectangleF)Get(f, "bodyRect"), hint = (RectangleF)Get(f, "settingsHintRect");
            RectangleF[] groups = (RectangleF[])Get(f, "settingsGroupRects");
            Dictionary<string, RectangleF> tiles = (Dictionary<string, RectangleF>)Get(f, "paramTileRects");
            RectangleF apply = (RectangleF)Get(f, "settingsApplyRect"), save = (RectangleF)Get(f, "settingsSaveRect");
            Check(groups.Length == 3 && Near(groups[0].Y, body.Y, 0.5f) && Near(groups[1].Y - groups[0].Bottom, 11f, 0.5f)
                && Near(groups[2].Y - groups[1].Bottom, 11f, 0.5f) && groups[2].Bottom <= hint.Top - 4f,
                "settings page stacks three fixed expanded group containers with 10~12 px gaps filling the space above the action bar");
            Check(typeof(MainForm).GetMethod("PaintSettingsHeader", Flags) == null && !HasZone(f, "settingsHeader0") && !HasZone(f, "settingsHeader1") && !HasZone(f, "settingsHeader2"),
                "accordion fold headers and arrows are removed; no group needs clicking to reveal its parameters");
            bool tilesOk = tiles.Count == 9, heightOk = true, colsOk = true, rowsOk = true;
            for (int i = 0; i < tileKeys.Length; i++) if (!tiles.ContainsKey(tileKeys[i])) tilesOk = false;
            for (int g = 0; g < 3; g++)
            {
                float expectedW = (groups[g].Width - 20f - 16f) / 3f;
                RectangleF[] row = new RectangleF[3];
                for (int c = 0; c < 3; c++)
                {
                    row[c] = tiles[tileKeys[g * 3 + c]];
                    if (!Near(row[c].Width, expectedW, 0.15f) || row[c].Height < 68f || row[c].Height > 76f) heightOk = false;
                    if (row[c].X < groups[g].X - 0.1f || row[c].Right > groups[g].Right + 0.1f || row[c].Y < groups[g].Y || row[c].Bottom > groups[g].Bottom + 0.1f) colsOk = false;
                }
                if (!Near(row[1].X - row[0].Right, 8f, 0.15f) || !Near(row[2].X - row[1].Right, 8f, 0.15f)
                    || !Near(row[0].Y, row[1].Y, 0.01f) || !Near(row[1].Y, row[2].Y, 0.01f)) rowsOk = false;
            }
            Check(tilesOk && heightOk && colsOk && rowsOk,
                "all 9 parameter tiles are visible in one screen: equal 3-column widths, 68~76 px tile height, one aligned row per group");
            Check(!(bool)Get(f, "settingsHintVisible") && Near(apply.Height, 40f) && Near(save.Top, apply.Top) && Near(save.Right, body.Right, 0.6f)
                && !(bool)Get(f, "applyEmphasized") && !(bool)Get(f, "settingsSaveEmphasized"),
                "clean idle settings page hides the bottom hint line and keeps both buttons quiet above the measured action bar");
            Set(f, "motionEnabled", false);
            Color idleLeft;
            using (Bitmap b = f.RenderSceneBitmap(1136, 696, false))
                idleLeft = b.GetPixel((int)Math.Round(apply.X + 8f) + 8, (int)Math.Round(apply.Y + apply.Height / 2f) + 8);
            Check(CloseColor(idleLeft, CanvasTheme.Dark().Panel, 3), "idle action buttons are low-contrast transparent quiet buttons (" + idleLeft + ")");

            SetText(f, "speed", "80"); Refresh(f); Render(f);
            Check((bool)Get(f, "settingsHintVisible") && Str(f, "draftHintText").Contains("未应用的修改")
                && f.SettingTileDirty("speed") && !f.SettingTileDirty("span") && !f.SettingTileDirty("invert") && !f.SettingTileDirty("limit"),
                "editing one parameter marks only that tile's amber dirty state and shows the compact unsaved hint");
            Color darkLeft, darkRight;
            using (Bitmap b = f.RenderSceneBitmap(1136, 696, false))
            {
                darkLeft = b.GetPixel((int)Math.Round(apply.X + 8f) + 8, (int)Math.Round(apply.Y + apply.Height / 2f) + 8);
                darkRight = b.GetPixel((int)Math.Round(save.X + 8f) + 8, (int)Math.Round(save.Y + save.Height / 2f) + 8);
            }
            CanvasTheme dark = CanvasTheme.Dark();
            Check(CloseColor(darkLeft, CanvasTheme.Blend(dark.Panel, dark.Primary, 0.16f), 4) && CloseColor(darkRight, dark.Primary, 4),
                "dark draft state gives 应用 a 16% soft-blue fill and 应用并保存 a solid theme-blue primary fill");
            f.SetTheme(true); Refresh(f); Render(f);
            Color lightLeft, lightRight;
            using (Bitmap b = f.RenderSceneBitmap(1136, 696, false))
            {
                lightLeft = b.GetPixel((int)Math.Round(apply.X + 8f) + 8, (int)Math.Round(apply.Y + apply.Height / 2f) + 8);
                lightRight = b.GetPixel((int)Math.Round(save.X + 8f) + 8, (int)Math.Round(save.Y + save.Height / 2f) + 8);
            }
            Check(CloseColor(lightLeft, Color.FromArgb(0xE8, 0xF0, 0xFE), 4) && CloseColor(lightRight, CanvasTheme.Light().Primary, 4),
                "light draft state uses #E8F0FE soft-blue fill and solid theme-blue 应用并保存 button");
            f.SetTheme(false); Refresh(f); Render(f);

            SetText(f, "speed", "90"); Refresh(f); Render(f);
            Check(!(bool)Get(f, "settingsHintVisible") && !f.SettingTileDirty("speed"), "restoring the parameter clears its dirty marker and hides the hint line again");

            Dictionary<string, RectangleF> tileMap = (Dictionary<string, RectangleF>)Get(f, "paramTileRects");
            RectangleF spanTileRect = tileMap["span"];
            int cx = (int)Math.Round(spanTileRect.X + 5f) + 8, cy = (int)Math.Round(spanTileRect.Y + 5f) + 8;
            MouseDown(f, cx, cy); MouseUp(f, cx, cy);
            Check(Str(f, "activeField") == "span" && (bool)Get(f, "selectAll"),
                "clicking any corner of a numeric parameter tile enters select-all breathing edit state");
            List<string> visited = new List<string>();
            for (int i = 0; i < 9; i++) { KeyDown(f, Keys.Tab); visited.Add(Str(f, "activeField")); }
            string expectedCycle = "nearDistance,tolerance,speed,nearPwm,invert,limit,startupDelay,overCurrentConfirm,span";
            Check(string.Join(",", visited.ToArray()) == expectedCycle,
                "Tab cycles in order through all 9 parameter tiles, including the boolean tile (" + string.Join(",", visited.ToArray()) + ")");
            f.SetActiveField("invert"); bool beforeInvert = (bool)Get(f, "invertChecked");
            KeyDown(f, Keys.Space);
            Check((bool)Get(f, "invertChecked") != beforeInvert && f.SettingTileDirty("invert"),
                "focused boolean parameter tile toggles with Space and exposes its dirty dot");
            f.ToggleInvert(); Refresh(f); Render(f);
            Click(f, "invertToggle");
            Check((bool)Get(f, "invertChecked") && f.SettingTileDirty("invert") && !f.SettingTileDirty("speed"),
                "clicking the whole boolean tile toggles invert and highlights that tile");
            Click(f, "invertToggle");
            Check(!(bool)Get(f, "invertChecked") && !f.SettingTileDirty("invert"), "clicking the boolean tile again restores the board value");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            RectangleF body = (RectangleF)Get(f, "bodyRect"), rightClip = (RectangleF)Get(f, "rightPageClipRect");
            RectangleF calClip = (RectangleF)Get(f, "calibratedPageClipRect"), tableBody = (RectangleF)Get(f, "calTableBodyRect");
            RectangleF tableClip = (RectangleF)Get(f, "calibrationTableClipRect");
            Check(Near(rightClip.X, body.X - 10f) && Near(rightClip.Y, body.Y - 10f) && Near(rightClip.Width, body.Width + 20f) && Near(rightClip.Height, body.Height + 20f)
                && Near(calClip.X, body.X - 10f) && Near(calClip.Y, body.Y - 10f) && Near(calClip.Width, body.Width + 20f) && Near(calClip.Height, body.Height + 20f),
                "non-scrolling page clip rectangles inflate by 10 px on every side for hover-scale stroke bleed");
            Check(Near(tableClip.X, tableBody.X - 8f) && Near(tableClip.Width, tableBody.Width + 16f) && Near(tableClip.Y, tableBody.Y, 0.01f) && Near(tableClip.Height, tableBody.Height, 0.01f),
                "calibration table scroll viewport clips only top/bottom and expands left/right by 8 px");
        }

        using (MainForm f = new MainForm(true, true))
        {
            Refresh(f); Render(f);
            RectangleF move = Zone(f, "move"), trash = Zone(f, "calTrash0");
            MethodInfo transform = typeof(MainForm).GetMethod("BeginButtonTransform", Flags);
            float hoverScale, pressedScale, bothScale, iconScale, tileScale;
            Set(f, "motionEnabled", false); Set(f, "pressedId", "");
            using (Bitmap b = new Bitmap(16, 16)) using (Graphics g = Graphics.FromImage(b))
            {
                Set(f, "hoverId", "move");
                GraphicsState st = (GraphicsState)transform.Invoke(f, new object[] { g, "move", move, true, 1.028f });
                hoverScale = st == null ? 1f : g.Transform.Elements[0];
            }
            using (Bitmap b = new Bitmap(16, 16)) using (Graphics g = Graphics.FromImage(b))
            {
                Set(f, "hoverId", ""); Set(f, "pressedId", "move");
                GraphicsState st = (GraphicsState)transform.Invoke(f, new object[] { g, "move", move, true, 1.028f });
                pressedScale = st == null ? 1f : g.Transform.Elements[0];
            }
            using (Bitmap b = new Bitmap(16, 16)) using (Graphics g = Graphics.FromImage(b))
            {
                Set(f, "hoverId", "move"); Set(f, "pressedId", "move");
                GraphicsState st = (GraphicsState)transform.Invoke(f, new object[] { g, "move", move, true, 1.028f });
                bothScale = st == null ? 1f : g.Transform.Elements[0];
            }
            using (Bitmap b = new Bitmap(16, 16)) using (Graphics g = Graphics.FromImage(b))
            {
                Set(f, "pressedId", ""); Set(f, "hoverId", "calTrash0");
                GraphicsState st = (GraphicsState)transform.Invoke(f, new object[] { g, "calTrash0", trash, true, 1.08f });
                iconScale = st == null ? 1f : g.Transform.Elements[0];
            }
            Set(f, "hoverId", ""); f.SwitchDrawer(1); Refresh(f); Render(f);
            Dictionary<string, RectangleF> tileMap = (Dictionary<string, RectangleF>)Get(f, "paramTileRects");
            RectangleF spanTile = tileMap["span"]; Set(f, "hoverId", "span");
            using (Bitmap b = new Bitmap(16, 16)) using (Graphics g = Graphics.FromImage(b))
            {
                float ts = (float)Get(f, "settingsTileHoverScale");
                GraphicsState st = (GraphicsState)transform.Invoke(f, new object[] { g, "span", spanTile, true, ts });
                tileScale = st == null ? 1f : g.Transform.Elements[0];
            }
            Set(f, "hoverId", "");
            Check(Near(hoverScale, 1.028f, 0.0005f) && Near(pressedScale, 0.98f, 0.0005f) && Near(bothScale, 1.028f * 0.98f, 0.0008f)
                && Near(iconScale, 1.08f, 0.0005f) && Near(tileScale, 1.028f, 0.0005f) && Zone(f, "span") == spanTile,
                "global buttons and parameter tiles hover-scale to 1.028x (table icon 1.08x), press to 0.98x, and keep layout hit zones unchanged");
            Set(f, "motionEnabled", true); Set(f, "hoverId", ""); Set(f, "pressedId", "");
            Call(f, "SetHover", "span"); Set(f, "hoverStarted", Environment.TickCount - 75);
            float midHover = (float)Call(f, "HoverAmount", "span");
            Set(f, "hoverStarted", Environment.TickCount - 400);
            float endHover = (float)Call(f, "HoverAmount", "span");
            Set(f, "motionEnabled", false); Set(f, "hoverId", "");
            Check(midHover > 0.05f && midHover < 0.99f && Near(endHover, 1f, 0.001f),
                "hover scale is driven by the smooth 150 ms interpolation rather than snapping instantly (mid " + midHover.ToString("0.00", CultureInfo.InvariantCulture) + ")");
        }
    }

    private static void RollbackAndPiecewiseTests()
    {
        Section("calibration RAM rollback & piecewise-linear estimation");
        List<string> writes;
        // 1) Multi-segment piecewise-linear interpolation in both ascending and descending ADC tables
        using (MainForm f = NewConnected(out writes))
        {
            Feed(f, "C,3,0,200,10000,2200,50000,3800");
            Check((int)Call(f, "EstimatePositionUm", 199) == 0 && (int)Call(f, "EstimatePositionUm", 3801) == 50000,
                "piecewise interpolation clamps beyond both endpoints");
            Check((int)Call(f, "EstimatePositionUm", 1200) == 5000 && (int)Call(f, "EstimatePositionUm", 3000) == 30000,
                "ascending nonlinear 3-point table interpolates each segment independently");
            Feed(f, "C,3,0,3800,10000,1800,50000,200");
            Check((int)Call(f, "EstimatePositionUm", 2800) == 5000 && (int)Call(f, "EstimatePositionUm", 1000) == 30000,
                "descending nonlinear 3-point table interpolates each segment independently");
        }

        // 2) Mid-batch CAL_SET failure after CAL_CLEAR automatically replays baseline into board RAM while keeping draft
        using (MainForm f = NewConnected(out writes))
        {
            SetText(f, "point", "15.0"); SetText(f, "pointRaw", "2140"); Render(f); Click(f, "addPoint");
            Check(f.PointCount == 7 && f.HasCalibrationChanges, "staged 15.0 mm draft point before save");
            writes.Clear();
            f.SaveCalibrationToBoard();
            Check(writes.Count == 1 && writes[0] == "CAL_CLEAR", "save transaction starts with CAL_CLEAR");
            Feed(f, "A,OK,CAL_CLEARED");
            Check(writes.Count == 2 && writes[1] == "CAL_SET 0.00 1390", "first CAL_SET follows CAL_CLEARED");
            Feed(f, "A,OK,CAL_SET");
            Check(writes.Count == 3 && writes[2] == "CAL_SET 10.00 1910", "second CAL_SET follows");
            Feed(f, "A,ERR,CAL_SPACING"); // Board rejects second point after RAM was cleared
            Check(writes.Count == 4 && writes[3] == "CAL_CLEAR" && Str(f, "operation") == "回滚控制板标定缓存" && (bool)Get(f, "feedbackError"),
                "mid-batch CAL_SET error after CAL_CLEAR immediately starts automatic RAM rollback");
            int cursor = 3;
            while (cursor < writes.Count && cursor < 20)
            {
                string cmd = writes[cursor++];
                if (cmd == "CAL_CLEAR") Feed(f, "A,OK,CAL_CLEARED");
                else if (cmd.StartsWith("CAL_SET ", StringComparison.Ordinal)) Feed(f, "A,OK,CAL_SET");
            }
            Check(writes.Count == 10 && !writes.Contains("CAL_SET 15.00 2140") && writes[9] == "CAL_SET 50.00 3355",
                "rollback replays only the 6 original baseline points without the unsaved 15.0 mm draft");
            Check(f.PointCount == 7 && HasPoint(f, 15000, 2140) && f.HasCalibrationChanges
                && (bool)Get(f, "feedbackError") && (bool)Get(f, "saveCalEnabled")
                && Str(f, "feedbackText").Contains("已自动恢复控制板原内存标定"),
                "after rollback completes, local 7-point draft and error feedback stay intact for retry");
        }

        // 3) Error on CAL_CLEAR itself does not trigger redundant rollback because board RAM was never cleared
        using (MainForm f = NewConnected(out writes))
        {
            f.SoftDeleteCalibrationPoint(2);
            writes.Clear();
            f.SaveCalibrationToBoard();
            Feed(f, "A,ERR,STOP_BEFORE_CONFIG");
            Check(writes.Count == 1 && Str(f, "operation") == "" && (bool)Get(f, "feedbackError") && f.HasCalibrationChanges,
                "rejected CAL_CLEAR cancels cleanly without issuing a redundant rollback queue");
        }

        // 4) Timeout mid-batch after CAL_CLEAR triggers automatic RAM rollback
        using (MainForm f = NewConnected(out writes))
        {
            f.SoftDeleteCalibrationPoint(2);
            writes.Clear();
            f.SaveCalibrationToBoard();
            Feed(f, "A,OK,CAL_CLEARED");
            Set(f, "pendingAt", DateTime.UtcNow.AddSeconds(-3));
            Call(f, "CheckTimeouts");
            Check(writes.Count == 3 && writes[2] == "CAL_CLEAR" && Str(f, "operation") == "回滚控制板标定缓存" && (bool)Get(f, "feedbackError"),
                "timeout on CAL_SET after CAL_CLEAR automatically initiates RAM rollback");
        }
    }

    private static void MotionLogExportTests()
    {
        Section("motion diagnostic run logger & export");
        List<string> writes;
        string tempDir = Path.Combine(Path.GetTempPath(), "strokelink_motion_log_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            using (MainForm f = NewConnected(out writes))
            {
                f.CustomMotionLogExportDir = tempDir;
                f.SwitchDrawer(2);
                Render(f);
                Check(HasZone(f, "exportMotionLog") && f.MotionRunCount == 0, "serial monitor drawer exposes exportMotionLog button");

                // 0) Empty export displays polite hint without creating files
                Click(f, "exportMotionLog");
                Check(f.LastExportedMotionLogMdPath == null && Str(f, "feedbackText").Contains("尚无推杆目标运动记录"),
                    "exporting with zero runs shows non-error hint without writing empty files");

                // 1) Full firmware M,* servo run lifecycle: 19.070 mm target, initial miss at 19.042 mm (+28 um), 1 micro-pulse -> 19.069 mm (+1 um)
                f.SwitchDrawer(0);
                SetText(f, "target", "19.070");
                Render(f);
                writes.Clear();
                Click(f, "move");
                Check(writes.Count == 1 && writes[0] == "MOVE 19.07" && f.MotionRunCount == 1, "MOVE 19.07 starts run #1 without extra serial chatter");

                Feed(f, "A,OK,MOVE_ACCEPTED");
                Feed(f, "M,START,0,10000,19070,9070,1910");
                Feed(f, "T,2010,14500,19070,MOVE,OK,NONE,312,3,50000,90,15,660,0,8,6,0,249,3000,75,0,80");
                Feed(f, "M,NEAR,280,16120,2950,72,18500");
                Feed(f, "M,BRAKE,510,0,19025,45,32");
                Feed(f, "T,2138,19042,19070,SETTLE,OK,NONE,48,3,50000,90,15,660,0,8,6,0,249,3000,75,0,80");
                Feed(f, "M,SETTLE,670,0,19042,28,2138");
                Feed(f, "M,CORR,670,1,P,1,34,9,19042,28");
                Feed(f, "M,BRAKE,680,1,19066,4,0");
                Feed(f, "M,SETTLE,840,1,19069,1,2139");
                Feed(f, "M,DONE,940,19069,1,1,REACHED");
                Feed(f, "T,2139,19069,19070,IDLE,TARGET_REACHED,NONE,0,3,50000,90,15,660,0,8,6,0,249,3000,75,0,80");

                // 2) Fallback T-only run (simulating TRACE 0 or legacy 1.0.5 firmware): overshoot + correction + emergency stop
                SetText(f, "target", "35.000");
                Render(f);
                Click(f, "move");
                Feed(f, "A,OK,MOVE_ACCEPTED");
                Feed(f, "T,2600,26000,35000,MOVE,OK,NONE,285,3,50000,90,20,660,0,8,6,0,249,3000,75,0,80");
                Feed(f, "T,2960,35180,35000,SETTLE,OK,NONE,0,3,50000,90,20,660,0,8,6,0,249,3000,75,0,80");
                Feed(f, "T,2955,35120,35000,MOVE,OK,NONE,190,3,50000,90,20,660,0,8,6,0,249,3000,75,0,80");
                Feed(f, "T,2950,35005,35000,SETTLE,OK,NONE,0,3,50000,90,20,660,0,8,6,0,249,3000,75,0,80");
                Feed(f, "T,2950,35005,35000,IDLE,TARGET_REACHED,NONE,0,3,50000,90,20,660,0,8,6,0,249,3000,75,0,80");

                Check(f.MotionRunCount == 2, "both M-traced and T-reconstructed runs are recorded");

                // Click exportMotionLog button in Serial Monitor drawer
                f.SwitchDrawer(2);
                Render(f);
                Click(f, "exportMotionLog");
                Check(!String.IsNullOrEmpty(f.LastExportedMotionLogMdPath) && File.Exists(f.LastExportedMotionLogMdPath)
                    && !String.IsNullOrEmpty(f.LastExportedMotionLogCsvPath) && File.Exists(f.LastExportedMotionLogCsvPath),
                    "clicking exportMotionLog writes both .md report and companion .csv file");

                byte[] csvBytes = File.ReadAllBytes(f.LastExportedMotionLogCsvPath);
                Check(csvBytes.Length > 3 && csvBytes[0] == 0xEF && csvBytes[1] == 0xBB && csvBytes[2] == 0xBF,
                    "exported CSV includes UTF-8 BOM for direct Excel opening without mojibake");

                string md = File.ReadAllText(f.LastExportedMotionLogMdPath, Encoding.UTF8);
                string csv = File.ReadAllText(f.LastExportedMotionLogCsvPath, Encoding.UTF8);
                Check(md.Contains("19.070 mm") && md.Contains("19.042 mm") && md.Contains("+0.028 mm")
                    && md.Contains("首次未停准") && md.Contains("微脉冲") && md.Contains("9 ms") && md.Contains("19.069 mm"),
                    "Markdown report captures target, first-stop miss (19.042 mm / +0.028 mm), micro-pulse parameters (9 ms), and post-correction settled position (19.069 mm)");
                Check(md.Contains("35.180 mm") && md.Contains("过冲了 0.180 mm"),
                    "Markdown report reconstructs T-only run and emits overshoot tuning advice");
                Check(csv.Contains("1,") && csv.Contains(",NEAR,") && csv.Contains(",CORR,") && csv.Contains(",SETTLE,") && csv.Contains(",REACHED,"),
                    "CSV timeline exports all M,* and T,* events with structured numeric columns");
            }
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static void HudAndJogRedesignTests()
    {
        Section("4-module arcade scoreboard HUD / stealth center-origin slide-to-lock jog / clear-cal modal / red lens & footer");

        // 1) 4-Module Independent Arcade Scoreboard HUD: physical panel gaps, % badge & 2px bar ONLY on Current (card 3)
        List<string> writes;
        using (MainForm f = NewConnected(out writes))
        {
            Feed(f, Frame(2310, 23450, 38000, "MOVE", "OK", "NONE", 238, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                RectangleF dock = (RectangleF)Get(f, "statsDockRect");
                RectangleF cbar = (RectangleF)Get(f, "currentBarRect");
                Check(Near(dock.Height, 74f, 0.5f), "HUD statsDockRect height is 74px");

                float gap = 10f;
                float cardW = (dock.Width - gap * 3f) / 4f;
                Color darkPanel = CanvasTheme.Dark().Panel;
                bool allThreeGapsSeparated = true;
                for (int gIdx = 1; gIdx <= 3; gIdx++)
                {
                    int gx = (int)Math.Round(dock.X + gIdx * cardW + (gIdx - 0.5f) * gap) + 8;
                    int gy = (int)Math.Round(dock.Y + dock.Height * 0.55f) + 8;
                    if (!CloseColor(bmp.GetPixel(gx, gy), darkPanel, 3)) allThreeGapsSeparated = false;
                }
                Check(allThreeGapsSeparated, "all 4 HUD modules are physically separated by 10px panel gaps");

                // Lower recessed OLED screen fill (#16181C) & exclusive 2px current progress bar on card 3
                int screenSampleX = (int)Math.Round(dock.X + cardW - 14f) + 8;
                int screenSampleY = (int)Math.Round(dock.Y + 34f) + 8;
                Check(CloseColor(bmp.GetPixel(screenSampleX, screenSampleY), Color.FromArgb(0x16, 0x18, 0x1C), 3),
                    "HUD lower readout screen uses recessed #16181C OLED fill");
                float card3X = dock.X + 3f * (cardW + gap);
                Check(Near(cbar.Height, 2f, 0.1f) && cbar.X > card3X + 8f && cbar.Right < card3X + cardW - 8f,
                    "2px rounded load progress bar renders exclusively inside card 3 (Current)");

                // Verify top-cap right-side % badge is absent on cards 0 (目标位置), 1 (距目标), 2 (ADC) and present ONLY on card 3 (电流)
                bool noPctOnFirstThree = true;
                int currentPctPixels = 0;
                for (int i = 0; i < 4; i++)
                {
                    float cx0 = dock.X + i * (cardW + gap);
                    int baseCapX = (int)Math.Round(cx0 + cardW * 0.56f) + 8;
                    int baseCapY = (int)Math.Round(dock.Y + 11f) + 8;
                    Color capBg = bmp.GetPixel(baseCapX, baseCapY);
                    int diffPixels = 0;
                    int rxStart = (int)Math.Round(cx0 + cardW - 36f) + 8;
                    int rxEnd = (int)Math.Round(cx0 + cardW - 10f) + 8;
                    int ryStart = (int)Math.Round(dock.Y + 5f) + 8;
                    int ryEnd = (int)Math.Round(dock.Y + 18f) + 8;
                    for (int py = ryStart; py <= ryEnd; py++)
                    {
                        for (int px = rxStart; px <= rxEnd; px++)
                        {
                            if (!CloseColor(bmp.GetPixel(px, py), capBg, 8)) diffPixels++;
                        }
                    }
                    if (i < 3 && diffPixels > 0) noPctOnFirstThree = false;
                    if (i == 3) currentPctPixels = diffPixels;
                }
                Check(noPctOnFirstThree && currentPctPixels >= 16,
                    "top-cap percentage readout removed from 目标位置/距目标/ADC (0 stray pixels) and kept exclusively on 电流 (" + currentPctPixels + " glyph pixels)");
            }
        }

        // 2) Stealth Center-Origin Slide-to-Lock Jog Paddles + Crimson Lock/Unlock Animations + Click & Esc Unlock
        using (MainForm f = NewConnected(out writes))
        {
            Render(f);
            RectangleF je = (RectangleF)Get(f, "jogExtendRect");
            RectangleF jr = (RectangleF)Get(f, "jogRetractRect");
            int jeCx = Px(je, false), jeCy = Px(je, true);

            // a) Deadzone check: <= 10px outward drag keeps rail 100% hidden (jogSlideProgress == 0)
            writes.Clear();
            MouseDown(f, jeCx, jeCy);
            MouseMove(f, jeCx + 8, jeCy);
            Check((bool)Get(f, "jogHeld") && !(bool)Get(f, "jogLocked") && Near((float)Get(f, "jogSlideProgress"), 0f, 0.001f),
                "outward drag <= 10px stays inside deadzone with rail 100% hidden");
            MouseUp(f, jeCx + 8, jeCy);
            Check(!(bool)Get(f, "jogHeld") && !(bool)Get(f, "jogLocked") && writes.Count == 2 && writes[0] == "JOG EXTEND" && writes[1] == "STOP",
                "releasing inside deadzone stops jog normally without latching");

            // b) Full outward drag to right edge latches jogLocked = true with Crimson Red styling & "lock" animation
            writes.Clear();
            MouseDown(f, jeCx, jeCy);
            MouseMove(f, jeCx + 120, jeCy);
            float slideProg = (float)Get(f, "jogSlideProgress");
            Check(slideProg >= 0.90f, "dragging outward to paddle end reaches slide progress >= 0.90 (" + slideProg.ToString("0.00", CultureInfo.InvariantCulture) + ")");
            MouseUp(f, jeCx + 120, jeCy);
            Check((bool)Get(f, "jogLocked") && !(bool)Get(f, "jogHeld") && Str(f, "jogCommand") == "JOG EXTEND"
                && !writes.Contains("STOP") && Str(f, "jogLockAnimKind") == "lock" && Str(f, "jogLockAnimId") == "jogExtend",
                "releasing at end engages continuous jog lock without sending STOP and starts lock animation");

            using (Bitmap lockedBmp = f.RenderSceneBitmap(1136, 696, false))
            {
                Check(HasZone(f, "jogExtendLock"), "locked paddle exposes dedicated thumb lock zone");
                RectangleF lockThumb = Zone(f, "jogExtendLock");
                Color tc = lockedBmp.GetPixel(Px(lockThumb, false), Px(lockThumb, true));
                Check(tc.R >= 160 && tc.R > tc.G + 80 && tc.R > tc.B + 80,
                    "locked jog thumb renders in Crimson Red rather than blue or amber (" + tc + ")");
            }

            // c) Clicking locked thumb unlocks, sends STOP, and triggers "unlock" animation
            writes.Clear();
            Click(f, "jogExtendLock");
            Render(f);
            Check(!(bool)Get(f, "jogLocked") && Get(f, "jogCommand") == null
                && writes.Count == 1 && writes[0] == "STOP"
                && Str(f, "jogLockAnimKind") == "unlock" && Str(f, "jogLockAnimId") == "jogExtend",
                "clicking locked thumb cancels lock, sends STOP, and triggers unlock return animation");

            // d) Retract slide-to-lock + Esc emergency stop unlock
            int jrCx = Px(jr, false), jrCy = Px(jr, true);
            writes.Clear();
            MouseDown(f, jrCx, jrCy);
            MouseMove(f, jrCx - 120, jrCy);
            MouseUp(f, jrCx - 120, jrCy);
            Check((bool)Get(f, "jogLocked") && Str(f, "jogCommand") == "JOG RETRACT",
                "dragging left on 缩回 paddle engages JOG RETRACT lock");
            writes.Clear();
            KeyDown(f, Keys.Escape);
            Check(!(bool)Get(f, "jogLocked") && Get(f, "jogCommand") == null
                && writes.Contains("STOP") && Str(f, "jogLockAnimKind") == "unlock" && Str(f, "jogLockAnimId") == "jogRetract",
                "pressing Esc while jog-locked unlocks paddle, sends STOP, and triggers unlock animation");
        }

        // 3) Red Translucent Lens on 清空标定 (BtnTone.SoftDanger) & Centered Detailed 清空全部标定点？ Modal
        using (MainForm f = NewConnected(out writes))
        {
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                RectangleF clearBtn = Zone(f, "clearCal");
                // Sample an interior background pixel near left padding (away from centered text)
                int bx = (int)Math.Round(clearBtn.X + 14f) + 8;
                int by = (int)Math.Round(clearBtn.Y + clearBtn.Height * 0.5f) + 8;
                Color lensFill = bmp.GetPixel(bx, by);
                Check(lensFill.R >= 65 && lensFill.R >= lensFill.G + 25 && lensFill.R >= lensFill.B + 25,
                    "清空标定 uses red translucent lens fill (BtnTone.SoftDanger: " + lensFill + ")");
            }

            writes.Clear();
            Click(f, "clearCal");
            Render(f);
            RectangleF modalR = (RectangleF)Get(f, "clearCalModalRect");
            Check(f.HasConfirmation && f.IsModalConfirmation && f.ConfirmationIsClearModal && f.ConfirmationDanger
                && HasZone(f, "modalScrim") && HasZone(f, "confirmCancel") && HasZone(f, "confirmOk")
                && Near(modalR.Width, 446f, 1f) && Near(modalR.Height, 292f, 1f)
                && Near(modalR.X + modalR.Width / 2f, 560f, 1f),
                "clicking 清空标定 opens centered 446x292 detailed modal over window scrim");

            KeyDown(f, Keys.Escape);
            Render(f);
            Check(!f.HasConfirmation && f.EffectivePointCount == 6 && !f.HasCalibrationChanges,
                "pressing Esc dismisses clear-calibration modal without altering points");

            Click(f, "clearCal");
            Render(f);
            Click(f, "confirmOk");
            Render(f);
            Check(!f.HasConfirmation && f.EffectivePointCount == 0 && f.HasCalibrationChanges && writes.Count == 0,
                "confirming clear-calibration modal soft-deletes all 6 points locally without immediate serial erase");
        }

        // 4) Symmetric Bottom Footer Status Capsule Text
        using (MainForm f = new MainForm(false, true))
        {
            Update(f);
            Check(Str(f, "serialSummaryText") == "未连接设备", "disconnected footer capsule displays concise 未连接设备");
            Call(f, "SetDemo", true);
            Check(Str(f, "serialSummaryText") == "本地仿真", "demo mode footer capsule displays 本地仿真");
        }
    }

    private static void FaultRetentionAndSettingsCapsuleTests()
    {
        Section("1.0.8 fault target retention / fault status visuals / phantom log guard / 3x3 capsule settings");
        List<string> writes;

        // 1) Firmware-preserved target + fault status display on POSITION_UNSTABLE
        using (MainForm f = NewConnected(out writes))
        {
            Feed(f, Frame(2642, 12118, 12140, "MOVE", "OK", "NONE", 12, 3, 48500, 100, 20, 116, 0, 7, 0, 249, 3000, 75, 0, 80));
            Feed(f, "A,OK,MOVE_ACCEPTED");
            Feed(f, Frame(2642, 12118, 12140, "IDLE", "OK", "POSITION_UNSTABLE", 0, 3, 48500, 100, 20, 116, 0, 7, 0, 249, 3000, 75, 0, 80));
            Render(f);
            RectangleF faultPill = (RectangleF)Get(f, "faultStatusPillRect");
            RectangleF gaugeBanner = (RectangleF)Get(f, "faultGaugeBannerRect");
            Check(Str(f, "targetStatText") == "12.14 mm" && Str(f, "errorStatText") == "+0.02 mm",
                "POSITION_UNSTABLE retains 目标位置 (12.14 mm) and 距目标 (+0.02 mm)");
            Check(Str(f, "stateText") == "保护停机 · 纠偏未稳" && !faultPill.IsEmpty && !gaugeBanner.IsEmpty
                && !MainForm.FaultDashboardHint("POSITION_UNSTABLE").Contains("已保留目标")
                && !MainForm.FaultDashboardHint("MOVE_TIMEOUT").Contains("已保留目标")
                && (bool)Get(f, "feedbackError") && Str(f, "feedbackText").Contains("保护停机（纠偏未稳）"),
                "fault state surfaces concise fault badge without redundant 已保留目标 wording and immediate crimson footer notice");
        }

        // 2) Target & residual distance stay preserved across fault AND after CLEAR_FAULT (matching normal arrival),
        //    until explicit EmergencyStop / JOG / new MOVE / span change.
        using (MainForm f = NewConnected(out writes))
        {
            Feed(f, Frame(1873, 24250, -1, "IDLE", "OK", "NONE", 0, 3, 48500, 100, 20, 116, 0, 7, 0, 249, 3000, 75, 0, 80));
            Feed(f, "M,START,0,24250,12140,-12110,1873");
            Feed(f, Frame(2642, 12118, -1, "IDLE", "OK", "POSITION_UNSTABLE", 0, 3, 48500, 100, 20, 116, 0, 7, 0, 249, 3000, 75, 0, 80));
            Render(f);
            Check(Str(f, "targetStatText") == "12.14 mm" && Str(f, "errorStatText") == "+0.02 mm"
                && Near((decimal)Get(f, "gaugeTarget"), 12.140m),
                "host defensively preserves last active target even if older firmware sends target=-1 on fault");
            Click(f, "clearFault");
            Feed(f, "A,OK,STOPPED");
            Feed(f, "A,OK,FAULT_CLEARED");
            Feed(f, Frame(2642, 12118, -1, "IDLE", "OK", "NONE", 0, 3, 48500, 100, 20, 116, 0, 7, 0, 249, 3000, 75, 0, 80));
            Render(f);
            Check(Str(f, "targetStatText") == "12.14 mm" && Str(f, "errorStatText") == "+0.02 mm"
                && f.EffectiveTargetUm((Telemetry)Get(f, "device")) == 12140
                && ((RectangleF)Get(f, "faultStatusPillRect")).IsEmpty && ((RectangleF)Get(f, "faultGaugeBannerRect")).IsEmpty,
                "clearing fault removes fault badges while preserving last target & distance for inspection (matching normal arrival)");
            // If target input box is blank, the progress bar also falls back to the retained target cleanly
            SetText(f, "target", "");
            Render(f);
            Check(Near((decimal)Get(f, "gaugeTarget"), 12.140m),
                "progress bar target marker falls back to retained post-clear-fault target when target input is blank");
            f.EmergencyStop();
            Feed(f, "A,OK,STOPPED");
            Feed(f, Frame(2642, 12118, -1, "IDLE", "OK", "NONE", 0, 3, 48500, 100, 20, 116, 0, 7, 0, 249, 3000, 75, 0, 80));
            Render(f);
            Check(Str(f, "targetStatText") == "— mm" && Str(f, "errorStatText") == "— mm"
                && f.EffectiveTargetUm((Telemetry)Get(f, "device")) == -1,
                "explicit EmergencyStop clears retained target back to — mm");
        }

        // 2b) Gauge deceleration band stays strictly on the approach side (zero pale-blue bleed past target marker).
        using (MainForm f = NewConnected(out writes))
        {
            f.SetTheme(true);
            Feed(f, Frame(2100, 20370, 33000, "MOVE", "OK", "NONE", 15, 3, 48500, 100, 10, 116, 0, 7, 0, 249, 3000, 75, 0, 80));
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                RectangleF track = (RectangleF)Get(f, "gaugeTrackRect");
                int txPx = (int)Math.Round(track.X + track.Width * (33000f / 48500f)) + 8;
                int midY = (int)Math.Round(track.Y + track.Height / 2f) + 8;
                Color pastTarget = bmp.GetPixel(txPx + 14, midY);
                Color emptyRail = bmp.GetPixel((int)Math.Round(track.Right - 10f) + 8, midY);
                Check(Math.Abs(pastTarget.R - emptyRail.R) <= 1 && Math.Abs(pastTarget.G - emptyRail.G) <= 1 && Math.Abs(pastTarget.B - emptyRail.B) <= 1,
                    "gauge deceleration band does not bleed past the target marker into the far side of the rail");
            }
        }

        // 2c) In-fill target (target < current) renders a visible luminous retraction band & chevrons on top of the filled bar.
        using (MainForm f = NewConnected(out writes))
        {
            f.SetTheme(true);
            Feed(f, Frame(2600, 33000, 12000, "MOVE", "OK", "NONE", 15, 3, 48500, 100, 10, 116, 0, 7, 0, 249, 3000, 75, 0, 80));
            using (Bitmap bmp = f.RenderSceneBitmap(1136, 696, false))
            {
                RectangleF track = (RectangleF)Get(f, "gaugeTrackRect");
                int txPx = (int)Math.Round(track.X + track.Width * (12000f / 48500f)) + 8;
                int pxPx = (int)Math.Round(track.X + track.Width * (33000f / 48500f)) + 8;
                int midY = (int)Math.Round(track.Y + track.Height / 2f) + 8;
                Color plainFill = bmp.GetPixel(Math.Max((int)track.X + 16, txPx - 28), midY);
                int maxBright = 0;
                for (int sx = txPx + 8; sx < pxPx - 14; sx++)
                {
                    Color c = bmp.GetPixel(sx, midY);
                    int lum = (c.R + c.G + c.B) / 3;
                    if (lum > maxBright) maxBright = lum;
                }
                int plainLum = (plainFill.R + plainFill.G + plainFill.B) / 3;
                Check(maxBright > plainLum + 35,
                    "in-fill target renders visible luminous retraction band and white chevrons over the filled progress bar (maxLum=" + maxBright + ", plainLum=" + plainLum + ")");
            }
        }

        // 3) Motion logger ignores stale TARGET_REACHED telemetry from a previous move before M,START arrives
        using (MainForm f = NewConnected(out writes))
        {
            f.ClearMotionRuns();
            Feed(f, Frame(2000, 24250, 24250, "IDLE", "TARGET_REACHED", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            SetText(f, "target", "6.457"); Render(f); Click(f, "move");
            Feed(f, "A,OK,MOVE_ACCEPTED");
            // Stale frame from previous target arrives right before M,START
            Feed(f, Frame(2000, 24250, 24250, "IDLE", "TARGET_REACHED", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Feed(f, "M,START,0,24250,6457,-17793,2000");
            Feed(f, "M,DONE,2500,6455,2,0,REACHED");
            Check(f.MotionRunCount == 1 && f.MotionRuns[0].CommandedTargetUm == 6457 && f.MotionRuns[0].Outcome == "REACHED",
                "stale TARGET_REACHED telemetry from prior move does not spawn a phantom 0 ms motion run");
        }


        // 5) 1.1.2 One-Click Bidirectional Constant-Speed Auto-Calibration (nonlinear FPC + backlash cancellation)
        {
            const int spanUm = 48500;
            const int adcMin = 3694;
            const int adcMax = 360;
            // Realistic FPC truth: +220 ADC endpoint contact jump near 0 mm + 5.8% bend in 36..44 mm
            Func<double, double> trueAdc = delegate(double mm)
            {
                if (mm <= 0.70) return 3694.0 - (3694.0 - 3422.0) * (mm / 0.70);
                double baseVal = 3422.0 - 63.87 * (mm - 0.70);
                if (mm > 36.0 && mm < 44.0) baseVal += 24.0 * Math.Sin((mm - 36.0) / 8.0 * Math.PI);
                return Math.Max(adcMax, Math.Min(adcMin, baseVal));
            };
            var extPasses = new List<List<AutoCalSample>>();
            var retPasses = new List<List<AutoCalSample>>();
            for (int p = 0; p < 2; p++)
            {
                var ep = new List<AutoCalSample>();
                var rp = new List<AutoCalSample>();
                for (int i = 0; i <= 180; i++)
                {
                    double t = i * 100.0;
                    double s = i / 180.0;
                    double mmExt = 0.20 + (48.10 * s);
                    double mmRet = 48.30 - (48.10 * s);
                    int noise = ((i + p) % 3) - 1;
                    ep.Add(new AutoCalSample { TimeMs = t, RawAdc = (int)Math.Round(trueAdc(Math.Max(0.0, mmExt - 0.25))) + noise * 2 });
                    rp.Add(new AutoCalSample { TimeMs = t, RawAdc = (int)Math.Round(trueAdc(Math.Min(48.5, mmRet + 0.25))) - noise * 2 });
                }
                extPasses.Add(ep);
                retPasses.Add(rp);
            }
            AutoCalResult res = AutoCalibrationBuilder.BuildTable(spanUm, adcMin, adcMax, extPasses, retPasses, 1000);
            Check(res != null && res.Points.Count == 50 && res.ExtendPassCount == 2 && res.RetractPassCount == 2,
                "auto-calibration synthesizes 50-point 1.00 mm integer grid table from 2 extend + 2 retract passes");
            Check(res.Points[0].Position == 0 && res.Points[0].Raw == adcMin &&
                  res.Points[res.Points.Count - 1].Position == spanUm && res.Points[res.Points.Count - 1].Raw == adcMax,
                "auto-calibration preserves exact user-measured endpoints");
            bool spacingOk = true;
            double maxErrMm = 0.0;
            for (int i = 1; i < res.Points.Count; i++)
            {
                if (res.Points[i].Position - res.Points[i - 1].Position < 500 ||
                    res.Points[i - 1].Raw - res.Points[i].Raw < 8)
                    spacingOk = false;
                if (i < res.Points.Count - 1)
                {
                    double mm = res.Points[i].Position / 1000.0;
                    double errMm = Math.Abs(res.Points[i].Raw - trueAdc(mm)) / 63.87;
                    if (errMm > maxErrMm) maxErrMm = errMm;
                }
            }
            Check(spacingOk, "auto-calibration output strictly obeys firmware >= 0.500 mm and >= 8 ADC monotone spacing");
            Check(maxErrMm < 0.20 && res.MaxNonlinearityMm > 1.5,
                "bidirectional fusion cancels backlash and recovers nonlinear FPC curve (maxErr=" + maxErrMm.ToString("0.000", CultureInfo.InvariantCulture) + " mm, nonlin=" + res.MaxNonlinearityMm.ToString("0.00", CultureInfo.InvariantCulture) + " mm)");

            using (MainForm f = NewConnected(out writes))
            {
                f.SwitchDrawer(0); Refresh(f); Render(f);
                Check(HasZone(f, "autoCal") && Zone(f, "autoCal").Width >= 96f,
                    "calibration header exposes full-width autoCal button without ellipsis truncation");
                f.SaveAutoCalBackupFromCurrent();
                Refresh(f); Render(f);
                Check(f.HasAutoCalBackup && HasZone(f, "restoreCalBackup"),
                    "pre-calibration backup exposes restoreCalBackup button on calibration page");
            }
        }

        // 4) Settings 3x3 capsule redesign: per-group dirty counters & capsule pill styling
        using (MainForm f = NewConnected(out writes))
        {
            f.SwitchDrawer(1); Refresh(f); Render(f);
            Check((int)Call(f, "SettingsGroupDirtyCount", 0) == 0 && (int)Call(f, "SettingsGroupDirtyCount", 1) == 0 && (int)Call(f, "SettingsGroupDirtyCount", 2) == 0,
                "clean settings page reports 0 dirty tiles in every group");
            SetText(f, "tolerance", "0.02"); SetText(f, "speed", "80"); f.ToggleInvert(); Refresh(f); Render(f);
            Check((int)Call(f, "SettingsGroupDirtyCount", 0) == 1 && (int)Call(f, "SettingsGroupDirtyCount", 1) == 2 && (int)Call(f, "SettingsGroupDirtyCount", 2) == 0,
                "settings group header dirty capsules accurately count modified parameters per group");
        }
    }

    private static void ExportDefaultPathTests()
    {
        Section("motion log default export path setting, persistence & COM folder picker");

        // 1) Path normalization & rejection of malformed / relative / wildcard / drive-relative inputs
        string norm;
        Check(MainForm.TryNormalizeExportDirectoryPath(@"D:\StrokeLink\Logs\", out norm) && norm == @"D:\StrokeLink\Logs",
            "normalizes trailing backslash on non-root directory");
        Check(MainForm.TryNormalizeExportDirectoryPath(@"D:/StrokeLink/a/../Logs/", out norm) && norm == @"D:\StrokeLink\Logs",
            "normalizes forward slashes and parent dot-segments");
        Check(MainForm.TryNormalizeExportDirectoryPath(@"C:\", out norm) && norm == @"C:\",
            "preserves trailing backslash on drive root");
        Check(MainForm.TryNormalizeExportDirectoryPath(@"C:\Users\测试 用户\运动日志 2026\", out norm) && norm == @"C:\Users\测试 用户\运动日志 2026",
            "accepts Unicode Chinese characters and spaces");
        Check(MainForm.TryNormalizeExportDirectoryPath(@"\\fileserver\share\logs\", out norm) && norm == @"\\fileserver\share\logs",
            "accepts valid UNC network folder paths");
        Check(MainForm.TryNormalizeExportDirectoryPath(@"C:\Logs\CONSOLE\COM10\foo..bar\", out norm) && norm == @"C:\Logs\CONSOLE\COM10\foo..bar",
            "accepts legitimate directory names that merely start with reserved prefixes or contain internal dots");
        Check(!MainForm.TryNormalizeExportDirectoryPath(null, out norm)
            && !MainForm.TryNormalizeExportDirectoryPath("", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath("   ", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath("logs", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"..\logs", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"\logs", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath("C:relative", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath("C:", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"\\onlyserver", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"\\", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"\\\server\share", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"\\.\PhysicalDrive0", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"\\.\pipe\test", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"\\.\C", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"C:\Logs\*", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"C:\Logs\a?b", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"C:\Logs\a:b", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath("C:\\Logs\r\nevil", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"C:\Logs\CON", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"C:\Logs\NUL.txt", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"C:\Logs\COM1", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"C:\Logs\LPT9.log", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"C:\Logs\aux\sub", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"C:\Logs\   \sub", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"C:\Logs\...\sub", out norm)
            && !MainForm.TryNormalizeExportDirectoryPath(@"C:\" + new string('a', 220), out norm),
            "rejects malformed, relative, device-namespace, triple-slash UNC, reserved DOS device, blank/dot-only segment, and over-length paths");

        // 2) Middle-path ellipsis preserves root and leaf folder name
        using (Bitmap measureBmp = new Bitmap(16, 16))
        using (Graphics g = Graphics.FromImage(measureBmp))
        {
            string longPath = @"C:\Users\Administrator\Desktop\Projects\StrokeLink\BenchLogs\2026_Test";
            string shortFitted = Dp.FormatPathMiddle(g, longPath, UiFonts.GaugeLabel, 175f);
            Check(shortFitted.StartsWith(@"C:\...\", StringComparison.Ordinal) && shortFitted.EndsWith("2026_Test", StringComparison.Ordinal),
                "middle-path truncation preserves drive root and leaf folder (" + shortFitted + ")");
            string uncSingle = @"\\very-long-fileserver-hostname\shared-bench-archive\BenchLogs";
            string uncFitted = Dp.FormatPathMiddle(g, uncSingle, UiFonts.GaugeLabel, 160f);
            Check(uncFitted == @"...\BenchLogs", "long UNC single-segment path preserves leaf folder name (" + uncFitted + ")");
            string fitsAlready = Dp.FormatPathMiddle(g, @"D:\Logs", UiFonts.GaugeLabel, 200f);
            Check(fitsAlready == @"D:\Logs", "short path fitting maxWidth is returned verbatim");
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), "strokelink_export_dir_test_" + Guid.NewGuid().ToString("N"));
        string customDirA = Path.Combine(tempRoot, "实测日志 2026");
        string customDirB = Path.Combine(tempRoot, "SubBench", "LogsB");
        string configFile = Path.Combine(tempRoot, "cfg", "settings.ini");
        string dummyFile = Path.Combine(tempRoot, "not_a_folder.txt");
        try
        {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(dummyFile, "file", Encoding.UTF8);

            // 3) Real Windows COM IFileDialog (FOS_PICKFOLDERS) binding check on Win32NT
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                string roundTrip, comErr;
                bool comOk = MainForm.VerifyNativeFolderDialogBinding(tempRoot, out roundTrip, out comErr);
                Check(comOk && String.Equals(roundTrip, tempRoot, StringComparison.OrdinalIgnoreCase),
                    "COM IFileDialog (FOS_PICKFOLDERS) + IShellItem binds and round-trips folder (" + (comErr ?? roundTrip) + ")");
            }

            // 4) Ancestor resolution for non-existent nested folder
            string nestedMissing = Path.Combine(tempRoot, "missingA", "missingB");
            Check(String.Equals(MainForm.ResolveExistingAncestorDirectory(nestedMissing), tempRoot, StringComparison.OrdinalIgnoreCase),
                "ResolveExistingAncestorDirectory walks up to nearest existing parent folder");

            // 5) Full UI flow: split-button, dropdown popup, path bar, export, open folder, Esc safety, persistence
            List<string> writes;
            using (MainForm f = NewConnected(out writes))
            {
                f.UserConfigFilePath = configFile;
                Directory.CreateDirectory(Path.GetDirectoryName(configFile));
                File.WriteAllText(configFile, "# keep comment\nother_pref=keep_value\n", new UTF8Encoding(false));

                f.SwitchDrawer(2);
                Render(f);
                Check(HasZone(f, "exportMotionLog") && HasZone(f, "exportMotionLogMenu") && HasZone(f, "exportPathBar"),
                    "monitor drawer exposes split export button (main + menu chevron) and bottom export path bar");
                RectangleF exportMain = f.exportMainRect, exportMenu = f.exportMenuRect, exportSplit = f.exportSplitRect;
                Check(Near(exportMain.Right, exportMenu.X, 0.01f)
                    && Near(exportMain.Width + exportMenu.Width, exportSplit.Width, 0.01f)
                    && !f.HasCustomMotionLogExportDir
                    && String.Equals(f.EffectiveMotionLogExportDir, MainForm.DefaultMotionLogExportDir, StringComparison.OrdinalIgnoreCase),
                    "split button segments tile cleanly and start on default logs path");

                // Open dropdown popup in default mode: reset item must be disabled; popup stays inside rightCardRect
                Click(f, "exportMotionLogMenu");
                Render(f);
                RectangleF popupR = (RectangleF)Get(f, "popupRect");
                RectangleF rightCard = (RectangleF)Get(f, "rightCardRect");
                Check((bool)Get(f, "popupOpen") && Str(f, "popupKind") == "exportLog"
                    && HasZone(f, "popupExportSetDir") && HasZone(f, "popupExportOpenDir") && !HasZone(f, "popupExportResetDir"),
                    "export popup opens with set/open items enabled and reset disabled when on default path");
                Check(popupR.X >= rightCard.X && popupR.Right <= rightCard.Right,
                    "export path popup stays cleanly aligned within rightCardRect");

                // Narrow 600x420 layout: popup must stay inside rightCardRect and monitorFrame must not overlap exportPathBar
                Render(f, 600, 420);
                RectangleF narrowPopupR = (RectangleF)Get(f, "popupRect");
                RectangleF narrowRightCard = (RectangleF)Get(f, "rightCardRect");
                RectangleF narrowFrame = (RectangleF)Get(f, "monitorFrameRect");
                RectangleF narrowPathBar = f.exportPathBarRect;
                Check(narrowPopupR.X >= narrowRightCard.X && narrowPopupR.Right <= narrowRightCard.Right
                    && narrowFrame.Bottom <= narrowPathBar.Y,
                    "600x420 narrow layout clamps export popup inside rightCardRect without overlapping monitor frame and path bar");
                Render(f);
                popupR = (RectangleF)Get(f, "popupRect");

                // Surface isolation: hovering or clicking the info card / disabled reset row or hovering behind popup must not leak hand cursor or close popup
                int infoCardX = (int)Math.Round(popupR.X + popupR.Width * 0.5f + 8f);
                int infoCardY = (int)Math.Round(popupR.Y + 26f + 8f);
                int disabledResetY = (int)Math.Round(popupR.Bottom - 20f + 8f);
                MouseMove(f, infoCardX, infoCardY);
                Check(f.Cursor == Cursors.Default && Str(f, "hoverId") == "",
                    "hovering export popup info card keeps default cursor and does not bleed through");
                MouseDown(f, infoCardX, infoCardY); MouseUp(f, infoCardX, infoCardY);
                Check((bool)Get(f, "popupOpen"), "clicking non-interactive popup info card keeps export popup open");
                MouseMove(f, infoCardX, disabledResetY);
                Check(f.Cursor == Cursors.Default && Str(f, "hoverId") == "",
                    "hovering disabled 恢复默认路径 row keeps default cursor");
                MouseDown(f, infoCardX, disabledResetY); MouseUp(f, infoCardX, disabledResetY);
                Check((bool)Get(f, "popupOpen"), "clicking disabled 恢复默认路径 row keeps export popup open");
                RectangleF clearBtn = Zone(f, "wireClear");
                MouseMove(f, Px(clearBtn, false), Px(clearBtn, true));
                Check(f.Cursor == Cursors.Default, "hovering background button while popup is open does not show hand cursor");

                // Mouse-up semantics: pressing down on popupExportSetDir must NOT launch picker inside WM_LBUTTONDOWN; dragging off cancels cleanly
                int pickCalls = 0;
                string seenInitial = null;
                f.TestPickExportFolder = delegate(string init) { pickCalls++; seenInitial = init; return null; };
                RectangleF setDirZone = Zone(f, "popupExportSetDir");
                MouseDown(f, Px(setDirZone, false), Px(setDirZone, true));
                Check(pickCalls == 0 && (bool)Get(f, "popupOpen") && Str(f, "pressedId") == "popupExportSetDir",
                    "MouseDown on popupExportSetDir only marks pressed state and never launches modal dialog before MouseUp");
                MouseUp(f, infoCardX, infoCardY);
                Check(pickCalls == 0 && (bool)Get(f, "popupOpen"),
                    "dragging off popupExportSetDir before MouseUp safely cancels without opening folder picker");

                // Cancel folder picker on normal click (MouseDown + MouseUp) leaves default unchanged
                Click(f, "popupExportSetDir");
                Render(f);
                Check(pickCalls == 1 && !(bool)Get(f, "popupOpen") && !f.HasCustomMotionLogExportDir && !String.IsNullOrEmpty(seenInitial) && Directory.Exists(seenInitial),
                    "canceling folder picker closes popup and keeps default export path intact");

                // Pick custom folder with Chinese chars & spaces via dropdown menu
                f.TestPickExportFolder = delegate(string init) { return customDirA + @"\"; };
                Click(f, "exportMotionLogMenu");
                Render(f);
                Click(f, "popupExportSetDir");
                Render(f);
                Check(f.HasCustomMotionLogExportDir && f.EffectiveMotionLogExportDir == customDirA && !(bool)Get(f, "feedbackError"),
                    "picking custom folder via dropdown updates default export path and normalizes trailing slash");

                // Verify persistence file written and preserves unrelated keys
                string cfgText = File.ReadAllText(configFile, Encoding.UTF8);
                Check(cfgText.Contains("other_pref=keep_value") && cfgText.Contains("motion_log_export_dir=" + customDirA),
                    "settings.ini persists custom export dir while preserving unrelated preferences");

                // Record one motion run and click main export button -> writes files into customDirA
                Feed(f, "M,START,0,10000,19070,9070,1910");
                Feed(f, "M,DONE,620,19069,1,0,REACHED");
                Feed(f, "T,2139,19069,19070,IDLE,TARGET_REACHED,NONE,0,3,50000,90,15,660,0,8,6,0,249,3000,75,0,80");
                Render(f);
                Click(f, "exportMotionLog");
                Check(!String.IsNullOrEmpty(f.LastExportedMotionLogMdPath)
                    && String.Equals(Path.GetDirectoryName(f.LastExportedMotionLogMdPath), customDirA, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(f.LastExportedMotionLogMdPath)
                    && File.Exists(f.LastExportedMotionLogCsvPath),
                    "clicking exportMotionLog writes .md and .csv into the configured custom default directory");

                // Open export directory action creates missing directory before launching explorer hook
                string newOpenDir = Path.Combine(tempRoot, "CreatedOnOpen", "Nested");
                Check(f.SetDefaultMotionLogExportDir(newOpenDir) && !Directory.Exists(newOpenDir),
                    "setting a not-yet-created valid custom path succeeds without prematurely creating it");
                string openedDir = null;
                f.TestOpenFolder = delegate(string dir) { openedDir = dir; };
                Click(f, "exportMotionLogMenu");
                Render(f);
                Check(HasZone(f, "popupExportResetDir"), "reset menu item becomes enabled when custom default path is active");
                Click(f, "popupExportOpenDir");
                Check(openedDir == newOpenDir && Directory.Exists(newOpenDir) && !(bool)Get(f, "popupOpen"),
                    "clicking 打开导出目录 creates missing directory and invokes explorer hook with active custom dir");

                // Opening an export path that was later replaced by a regular file fails gracefully without invoking explorer hook
                openedDir = null;
                f.CustomMotionLogExportDir = dummyFile;
                f.OpenDefaultMotionLogExportDir();
                Check(openedDir == null && (bool)Get(f, "feedbackError"),
                    "OpenDefaultMotionLogExportDir fails gracefully when target path is a file instead of a folder");
                f.CustomMotionLogExportDir = newOpenDir;

                // Clicking bottom exportPathBar switches directly to customDirB
                f.TestPickExportFolder = delegate(string init) { return customDirB; };
                Render(f);
                Click(f, "exportPathBar");
                Check(f.EffectiveMotionLogExportDir == customDirB, "clicking bottom exportPathBar updates default export directory");

                // Ctrl+L closes open export popup and respects updated customDirB
                Click(f, "exportMotionLogMenu");
                Render(f);
                KeyDown(f, Keys.Control | Keys.L);
                Check(!(bool)Get(f, "popupOpen")
                    && String.Equals(Path.GetDirectoryName(f.LastExportedMotionLogMdPath), customDirB, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(f.LastExportedMotionLogMdPath),
                    "Ctrl+L shortcut dismisses open export popup and exports into updated custom default directory");

                // Reject file path or invalid path without clobbering existing customDirB
                Check(!f.SetDefaultMotionLogExportDir(dummyFile) && (bool)Get(f, "feedbackError") && f.EffectiveMotionLogExportDir == customDirB,
                    "selecting an existing file path is rejected and preserves previous valid export directory");
                Check(!f.SetDefaultMotionLogExportDir(@"C:\Bad\*Path") && (bool)Get(f, "feedbackError") && f.EffectiveMotionLogExportDir == customDirB,
                    "invalid wildcard path is rejected and preserves previous valid export directory");
                Check(!f.SetDefaultMotionLogExportDir(@"C:\Logs\CON") && (bool)Get(f, "feedbackError") && f.EffectiveMotionLogExportDir == customDirB,
                    "Windows reserved DOS device path is rejected and preserves previous valid export directory");

                // Escape safety: closes popup when IDLE without STOP, sends STOP when moveAckPending or actively moving
                writes.Clear();
                Click(f, "exportMotionLogMenu");
                Render(f);
                KeyDown(f, Keys.Escape);
                Check(!(bool)Get(f, "popupOpen") && writes.Count == 0,
                    "Escape dismisses export path popup without sending STOP while idle");

                Set(f, "moveAckPending", true);
                Click(f, "exportMotionLogMenu");
                Render(f);
                KeyDown(f, Keys.Escape);
                Check(!(bool)Get(f, "popupOpen") && writes.Contains("STOP"),
                    "Escape during pending MOVE ack immediately triggers EmergencyStop even while export popup is open");

                writes.Clear();
                Set(f, "jogHeld", true);
                Click(f, "exportMotionLogMenu");
                Render(f);
                KeyDown(f, Keys.Escape);
                Set(f, "jogHeld", false);
                Check(!(bool)Get(f, "popupOpen") && writes.Contains("STOP"),
                    "Escape while jog is held immediately triggers EmergencyStop even while export popup is open");

                writes.Clear();
                Feed(f, Frame(2010, 14500, 19070, "MOVE", "OK", "NONE", 312, 3, 50000, 90, 15, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
                Render(f);
                Click(f, "exportMotionLogMenu");
                Render(f);
                KeyDown(f, Keys.Escape);
                Check(!(bool)Get(f, "popupOpen") && writes.Contains("STOP"),
                    "Escape during active MOVE immediately triggers EmergencyStop even while export popup is open");
            }

            // 6) Fresh MainForm instance reloads persisted customDirB from settings.ini, then resets cleanly
            using (MainForm f2 = new MainForm(false, true))
            {
                f2.UserConfigFilePath = configFile;
                f2.LoadUserPreferences();
                Check(f2.HasCustomMotionLogExportDir && f2.EffectiveMotionLogExportDir == customDirB,
                    "fresh MainForm reloads persisted default export path from settings.ini");

                // Reset via popup menu item
                f2.SwitchDrawer(2);
                Render(f2);
                Click(f2, "exportMotionLogMenu");
                Render(f2);
                Click(f2, "popupExportResetDir");
                Check(!f2.HasCustomMotionLogExportDir
                    && String.Equals(f2.EffectiveMotionLogExportDir, MainForm.DefaultMotionLogExportDir, StringComparison.OrdinalIgnoreCase),
                    "clicking 恢复默认路径 clears custom path back to default logs folder");

                // Selecting default logs directory explicitly (different case + trailing slash) normalizes to default mode
                Check(f2.SetDefaultMotionLogExportDir(MainForm.DefaultMotionLogExportDir.ToUpperInvariant() + @"\")
                    && !f2.HasCustomMotionLogExportDir,
                    "explicitly picking default logs directory normalizes to default (non-custom) state");
            }

            // 7) Reloading after reset stays default and still preserves unrelated keys; corrupted config handled safely
            using (MainForm f3 = new MainForm(false, true))
            {
                f3.UserConfigFilePath = configFile;
                f3.LoadUserPreferences();
                string cfgAfterReset = File.ReadAllText(configFile, Encoding.UTF8);
                Check(!f3.HasCustomMotionLogExportDir && cfgAfterReset.Contains("other_pref=keep_value"),
                    "reloading after reset stays on default logs dir and keeps unrelated keys intact");

                // Reloading a corrupted config resets an active in-memory custom path back to safe default
                f3.CustomMotionLogExportDir = customDirA;
                File.WriteAllText(configFile, "motion_log_export_dir=" + dummyFile + "\n", Encoding.UTF8);
                f3.LoadUserPreferences();
                Check(!f3.HasCustomMotionLogExportDir,
                    "corrupted config pointing to a file resets active custom path back to default cleanly on load");

                f3.CustomMotionLogExportDir = customDirA;
                File.WriteAllText(configFile, "motion_log_export_dir=C:\\Logs\\CON\n", Encoding.UTF8);
                f3.LoadUserPreferences();
                Check(!f3.HasCustomMotionLogExportDir,
                    "corrupted config containing reserved DOS device name resets back to default cleanly on load");

                // Non-snapshot MainForm resolves config under %LocalAppData%\StrokeLink\settings.ini
                using (MainForm fLive = new MainForm(true, false))
                {
                    string resolved = (string)Call(fLive, "ResolveUserConfigPath");
                    Check(!String.IsNullOrEmpty(resolved) && resolved.EndsWith(@"StrokeLink\settings.ini", StringComparison.OrdinalIgnoreCase),
                        "non-snapshot MainForm resolves user config path to %LocalAppData%\\StrokeLink\\settings.ini");
                }

                // Unwritable config path (pointing to an existing directory) warns without crashing
                f3.UserConfigFilePath = tempRoot;
                Check(f3.SetDefaultMotionLogExportDir(customDirA) && f3.EffectiveMotionLogExportDir == customDirA && (bool)Get(f3, "feedbackError"),
                    "unwritable settings.ini warns gracefully while still updating current session export dir");
            }
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
    }

    private static void AuditFixes109Tests()
    {
        Section("1.0.9 audit fixes: moveAck safety / monitor wheel / jogLock fault & limit / stale M-trace / limit=0 HUD / ring overflow");

        // 1) [HOST-10] Stale IDLE + TARGET_REACHED telemetry must NOT disarm moveAckPending; MOVE/SETTLE or MOVE_ACCEPTED does.
        using (MainForm f = new MainForm(false, true))
        {
            List<string> log = new List<string>();
            f.TestConnected = true; f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, Frame(2000, 28400, 28400, "IDLE", "TARGET_REACHED", "NONE", 0, 3, 50000, 90, 20, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            SetText(f, "target", "35.00");
            Render(f);
            Click(f, "move");
            Check((bool)Get(f, "moveAckPending"), "sending MOVE arms moveAckPending");
            Feed(f, Frame(2000, 28400, 28400, "IDLE", "TARGET_REACHED", "NONE", 0, 3, 50000, 90, 20, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Check((bool)Get(f, "moveAckPending"), "in-flight stale IDLE+TARGET_REACHED frame does NOT disarm moveAckPending");
            // [HOST-4] Stale M,DONE during moveAckPending before M,START must NOT close the new run.
            Feed(f, "M,DONE,950,28400,0,0,REACHED");
            object activeRun = Get(f, "activeMotionRun");
            Check(activeRun != null && !(bool)Get(activeRun, "Completed"), "stale M,DONE arriving before M,START during moveAckPending does not close the new run");
            Feed(f, "A,OK,MOVE_ACCEPTED");
            Check(!(bool)Get(f, "moveAckPending"), "A,OK,MOVE_ACCEPTED disarms moveAckPending");
        }

        // 2) [HOST-1] Monitor wheel direction (+120 scrolls up into history, -120 returns toward live bottom) & hit-area gating.
        using (MainForm f = new MainForm(true, true))
        {
            f.drawerIndex = 2;
            StringBuilder many = new StringBuilder();
            for (int i = 0; i < 60; i++) many.AppendLine("12:00:00.000  RX  FRAME_" + i);
            Set(f, "wireSnapshot", many.ToString());
            Render(f);
            Check((int)Get(f, "monitorMaxBack") > 10 && (int)Get(f, "monitorScrollBack") == 0, "monitor starts at live bottom with positive scrollback capacity");
            RectangleF leftCard = (RectangleF)Get(f, "leftCardRect");
            Call(f, "OnCanvasMouseWheel", f, new MouseEventArgs(MouseButtons.None, 0, Px(leftCard, false), Px(leftCard, true), 120));
            Check((int)Get(f, "monitorScrollBack") == 0 && !f.MonitorPaused, "mouse wheel on left card does not scroll or pause the serial monitor");
            RectangleF monRect = (RectangleF)Get(f, "monitorFrameRect");
            Call(f, "OnCanvasMouseWheel", f, new MouseEventArgs(MouseButtons.None, 0, Px(monRect, false), Px(monRect, true), 120));
            int backUp = (int)Get(f, "monitorScrollBack");
            Check(backUp == 3 && f.MonitorPaused, "scrolling UP (+120) inside monitorFrameRect scrolls back into history and pauses live follow");
            Call(f, "OnCanvasMouseWheel", f, new MouseEventArgs(MouseButtons.None, 0, Px(monRect, false), Px(monRect, true), -120));
            Check((int)Get(f, "monitorScrollBack") == 0, "scrolling DOWN (-120) returns toward latest frames");
        }

        // 3) [HOST-2] jogLocked unlocks automatically on fault (preserving fault message, no extra STOP) and on hitting endpoint limit.
        using (MainForm f = new MainForm(false, true))
        {
            List<string> log = new List<string>();
            f.TestConnected = true; f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, IdleFrame());
            Call(f, "BeginJog", "JOG EXTEND");
            f.EngageJogLock("jogExtend");
            int writesBefore = log.Count;
            Feed(f, Frame(2000, 28400, -1, "IDLE", "OK", "OVERCURRENT", 700, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Check(!f.jogLocked && Get(f, "jogCommand") == null && log.Count == writesBefore && Str(f, "feedbackText").Contains("过流"),
                "fault during jogLocked immediately unlocks without sending extra STOP or clobbering fault message");
        }
        using (MainForm f = new MainForm(false, true))
        {
            List<string> log = new List<string>();
            f.TestConnected = true; f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, IdleFrame());
            Call(f, "BeginJog", "JOG EXTEND");
            f.EngageJogLock("jogExtend");
            Feed(f, Frame(3300, 49500, -1, "JOG_EXT", "OK", "NONE", 40, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Check(f.jogLocked, "jogLocked remains active while board reports JOG_EXT");
            Feed(f, Frame(3345, 49820, -1, "IDLE", "OK", "NONE", 0, 3, 50000, 90, 500, 660, 0, 6, 0, 249, 3000, 75, 0, 80));
            Check(!f.jogLocked && Get(f, "jogCommand") == null && Str(f, "feedbackText").Contains("限位"),
                "jogLocked automatically unlocks when board stops at endpoint limit and returns to IDLE");
        }

        // 4) [HOST-8] limit == 0 with OVERCURRENT renders danger accent on Current HUD card, not green.
        using (MainForm f = new MainForm(false, true))
        {
            f.TestConnected = true;
            Feed(f, Frame(2000, 28400, 35000, "IDLE", "OK", "OVERCURRENT", 0, 3, 50000, 90, 500, 0, 0, 6, 0, 249, 3000, 75, 0, 80));
            Render(f);
            CanvasTheme th = (CanvasTheme)Get(f, "theme");
            MethodInfo hudMethod = typeof(MainForm).GetMethod("GetChannelHudState", Flags);
            object[] args = new object[] { 3, null, null, null, null, null, null, null, null, null, null };
            hudMethod.Invoke(f, args);
            Check((Color)args[2] == th.Danger && (bool)args[10] && (string)args[3] == "故障",
                "OVERCURRENT with currentLimitMa == 0 highlights Current HUD card in danger red with fault cap tag");
        }

        // 5) [HOST-11] SerialRingBuffer drops whole oldest line on newline overflow; LIMIT > 825 emits ADC saturation warning.
        {
            SerialRingBuffer rb = new SerialRingBuffer(6000);
            byte[] lineBytes = Encoding.ASCII.GetBytes(new string('A', 99) + "\n");
            for (int i = 0; i < 65; i++) rb.Append(lineBytes, 0, lineBytes.Length);
            string first;
            Check(rb.TryReadLine(out first) && first != null && first.Length == 99,
                "SerialRingBuffer overflow drops complete oldest line cleanly without shearing its header");
        }
        using (MainForm f = new MainForm(false, true))
        {
            List<string> log = new List<string>();
            f.TestConnected = true; f.TestWrite = delegate(string cmd) { log.Add(cmd); };
            Feed(f, IdleFrame());
            SetText(f, "limit", "1000");
            Call(f, "ApplySettings", false);
            Check(Str(f, "toastText").Contains("825 mA"), "setting LIMIT > 825 mA notifies user about the ~825 mA ADC ceiling backstop");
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