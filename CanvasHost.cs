using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace StrokeController
{
    internal sealed partial class MainForm : Form
    {
        private const int WS_THICKFRAME = 0x00040000;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WM_SIZE = 0x0005, WM_GETMINMAXINFO = 0x0024, WM_NCCALCSIZE = 0x0083,
            WM_NCACTIVATE = 0x0086, WM_NCPAINT = 0x0085, WM_NCHITTEST = 0x0084,
            WM_NCLBUTTONDBLCLK = 0x00A3, WM_ERASEBKGND = 0x0014;
        private const int HTCLIENT = 1, HTCAPTION = 2, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13,
            HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
        private const int ULW_ALPHA = 2, AC_SRC_OVER = 0, AC_SRC_ALPHA = 1;
        private const int WM_SETTINGCHANGE = 0x001A, SPI_GETCLIENTAREAANIMATION = 0x1042;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool SystemParametersInfo(int action, int parameter, out int value, int flags);

        [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public int CX, CY; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [StructLayout(LayoutKind.Sequential)] private struct BitmapInfoHeader
        {
            public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage;
            public int XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
        }
        [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public BitmapInfoHeader Header; public int Colors; }
        [StructLayout(LayoutKind.Sequential)] private struct NativeMinMaxInfo
        {
            public NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfo bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref NativePoint pptDst, ref NativeSize psize,
            IntPtr hdcSrc, ref NativePoint pptSrc, int crKey, ref BlendFunction pblend, int dwFlags);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern bool ValidateRect(IntPtr hwnd, IntPtr rect);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        private sealed class LayeredSurface : IDisposable
        {
            internal int Width, Height;
            private IntPtr hdc, hBitmap, oldBitmap, bits;
            private Bitmap bitmap;
            internal bool IsValid { get { return hdc != IntPtr.Zero && hBitmap != IntPtr.Zero; } }

            internal void Ensure(int width, int height)
            {
                if (width <= 0 || height <= 0) return;
                if (width == Width && height == Height && IsValid) return;
                Dispose();
                IntPtr screen = GetDC(IntPtr.Zero);
                hdc = CreateCompatibleDC(screen);
                ReleaseDC(IntPtr.Zero, screen);
                BitmapInfo info = new BitmapInfo();
                info.Header.Size = Marshal.SizeOf(typeof(BitmapInfoHeader));
                info.Header.Width = width; info.Header.Height = -height;
                info.Header.Planes = 1; info.Header.BitCount = 32; info.Header.Compression = 0;
                hBitmap = CreateDIBSection(hdc, ref info, 0, out bits, IntPtr.Zero, 0);
                if (hBitmap == IntPtr.Zero) { DeleteDC(hdc); hdc = IntPtr.Zero; return; }
                oldBitmap = SelectObject(hdc, hBitmap);
                bitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, bits);
                // ScaleTransform already handles window DPI. Keep font metrics in logical pixels.
                bitmap.SetResolution(96f, 96f);
                Width = width; Height = height;
            }
            internal Graphics BeginGraphics()
            {
                Graphics g = Graphics.FromImage(bitmap);
                SetGraphicsQuality(g);
                return g;
            }
            internal bool Present(IntPtr hwnd, int left, int top)
            {
                if (!IsValid) return false;
                NativePoint dst = new NativePoint { X = left, Y = top };
                NativeSize size = new NativeSize { CX = Width, CY = Height };
                NativePoint src = new NativePoint();
                BlendFunction blend = new BlendFunction { BlendOp = AC_SRC_OVER, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
                return UpdateLayeredWindow(hwnd, IntPtr.Zero, ref dst, ref size, hdc, ref src, 0, ref blend, ULW_ALPHA);
            }
            public void Dispose()
            {
                if (bitmap != null) { bitmap.Dispose(); bitmap = null; }
                if (hdc != IntPtr.Zero)
                {
                    if (oldBitmap != IntPtr.Zero) { SelectObject(hdc, oldBitmap); oldBitmap = IntPtr.Zero; }
                    if (hBitmap != IntPtr.Zero) { DeleteObject(hBitmap); hBitmap = IntPtr.Zero; }
                    DeleteDC(hdc); hdc = IntPtr.Zero;
                }
                else if (hBitmap != IntPtr.Zero) { DeleteObject(hBitmap); hBitmap = IntPtr.Zero; }
                Width = Height = 0;
            }
        }

        private readonly LayeredSurface surface = new LayeredSurface();
        private Timer frameTimer;
        private bool frameDirty = true, hostMaximized;
        private Rectangle normalWindowBounds = Rectangle.Empty, restoreBoundsTarget = Rectangle.Empty;
        private bool wasMaximized, wasMinimized, restoringNormalBounds, hasShownOnce;
        private Timer restoreGuardTimer;
        private int restoreGuardTicks;
        private bool snapshotMode, motionEnabled, paintedCaret;
        private float startupDpiScale = 1f;
        private long lastPresentTicks;
        
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style = (cp.Style & ~WS_CAPTION) | WS_THICKFRAME;
                cp.ExStyle |= WS_EX_LAYERED;
                return cp;
            }
        }

        private void InitializeHost(bool snapshot, bool demoMode)
        {
            snapshotMode = snapshot;
            UpdateMotionPreference();
            Text = "StrokeLink";
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = !snapshot;
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            if (!snapshot)
            {
                try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) startupDpiScale = Math.Max(1f, g.DpiX / 96f); }
                catch { startupDpiScale = 1f; }
            }
            MinimumSize = new Size((int)Math.Round(884 * startupDpiScale), (int)Math.Round(540 * startupDpiScale));
            ClientSize = new Size((int)Math.Round(1136 * startupDpiScale), (int)Math.Round(696 * startupDpiScale));

            frameTimer = new Timer { Interval = 33 };
            frameTimer.Tick += delegate { FrameTick(); };
            restoreGuardTimer = new Timer { Interval = 20 };
            restoreGuardTimer.Tick += delegate
            {
                restoreGuardTicks--;
                EnforceRestoreBounds();
                if (restoreGuardTicks <= 0) { restoreGuardTicks = 0; restoringNormalBounds = false; restoreGuardTimer.Stop(); }
            };
            HandleCreated += delegate { ApplyNativeCornerPreference(); };
            Shown += delegate
            {
                normalWindowBounds = Bounds; hasShownOnce = true;
                frameDirty = true; FrameTick();
            };
            Resize += delegate(object s, EventArgs e)
            {
                // 最小化/最大化恢复瞬间系统会先发 Resize/Move 再发 WM_SIZE，此时窗口带 7px 隐形 thickframe 边框，
                // 若把这一帧的 Bounds 存成 normalWindowBounds，恢复后会永久胀大 14px，必须排除过渡态。
                if (WindowState == FormWindowState.Normal && !restoringNormalBounds && !wasMinimized && !wasMaximized && hasShownOnce && Visible)
                    normalWindowBounds = Bounds;
                if (!wasMinimized && !wasMaximized) RequestFrame();
            };
            Move += delegate(object s, EventArgs e)
            {
                if (WindowState == FormWindowState.Normal && !restoringNormalBounds && !wasMinimized && !wasMaximized && hasShownOnce && Visible)
                    normalWindowBounds = Bounds;
                if (!wasMinimized && !wasMaximized) RequestFrame();
            };
            FormClosing += delegate { Shutdown(); };
            Deactivate += delegate { jogHeld = false; SetPressed(""); SetHover(""); StopJog(); };
            Activated += delegate { RequestFrame(); };
            if (!snapshot) frameTimer.Start();
        }

        private void Shutdown()
        {
            try { if (frameTimer != null) frameTimer.Stop(); } catch { }
            try { if (restoreGuardTimer != null) restoreGuardTimer.Stop(); } catch { }
            try { Disconnect(true); } catch { }
            surface.Dispose();
        }

        private void UpdateMotionPreference()
        {
            int enabled;
            motionEnabled = !snapshotMode && !SystemInformation.HighContrast &&
                SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out enabled, 0) && enabled != 0;
            RequestFrame();
        }
        private void RequestFrame() { frameDirty = true; }
        private void FrameTick()
        {
            if (snapshotMode || !IsHandleCreated || WindowState == FormWindowState.Minimized) return;
            if (frameDirty || HasContinuousAnimation())
            {
                frameDirty = false;
                RenderFrame();
            }
        }
        private bool HasContinuousAnimation()
        {
            bool hasSelection = selectAll && activeInput != null && !String.IsNullOrEmpty(activeInput.Text);
            bool editing = activeField != null && (hasSelection ? motionEnabled : paintedCaret != CaretVisible());
            return editing || popupOpen || clearFaultFadeActive || (Connected && !Fresh && !protocolMismatch && !serialError) ||
                   (toastUntil != DateTime.MinValue && DateTime.UtcNow < toastUntil) ||
                   (restoringNormalBounds);
        }

        private void RenderFrame()
        {
            int w = Width, h = Height;
            if (w <= 0 || h <= 0) return;
            surface.Ensure(w, h);
            if (!surface.IsValid) return;
            using (Graphics g = surface.BeginGraphics())
                PaintScene(g, w, h, hostMaximized, true);
            surface.Present(Handle, Left, Top);
            lastPresentTicks = Environment.TickCount;
        }

        private void EnforceRestoreBounds()
        {
            if (!restoringNormalBounds || WindowState != FormWindowState.Normal || restoreBoundsTarget.IsEmpty) return;
            if (Bounds != restoreBoundsTarget)
            {
                SetWindowPos(Handle, IntPtr.Zero, restoreBoundsTarget.X, restoreBoundsTarget.Y, restoreBoundsTarget.Width, restoreBoundsTarget.Height, 0x0004 | 0x0010);
            }
        }

        private void ToggleMaximize()
        {
            if (hostMaximized || WindowState == FormWindowState.Maximized)
            {
                WindowState = FormWindowState.Normal;
            }
            else
            {
                MaximizedBounds = Screen.FromHandle(Handle).WorkingArea;
                if (WindowState == FormWindowState.Normal) normalWindowBounds = Bounds;
                WindowState = FormWindowState.Maximized;
            }
            RequestFrame();
        }

        private int EdgeHitTest(int x, int y)
        {
            if (hostMaximized || WindowState == FormWindowState.Maximized) return 0;
            int w = Width, h = Height;
            int pad = hostPadPixels > 0 ? (int)Math.Round(hostPadPixels) : 8;
            if (pad < 6) pad = 8;
            bool left = x >= 0 && x < pad, right = x <= w && x >= w - pad;
            bool top = y >= 0 && y < pad, bottom = y <= h && y >= h - pad;
            if (top && left) return HTTOPLEFT;
            if (top && right) return HTTOPRIGHT;
            if (bottom && left) return HTBOTTOMLEFT;
            if (bottom && right) return HTBOTTOMRIGHT;
            if (left) return HTLEFT;
            if (right) return HTRIGHT;
            if (top) return HTTOP;
            if (bottom) return HTBOTTOM;
            return 0;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_SETTINGCHANGE) UpdateMotionPreference();
            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero) { m.Result = IntPtr.Zero; return; }
            if (m.Msg == WM_NCACTIVATE) { m.Result = (IntPtr)1; return; }
            if (m.Msg == WM_NCPAINT) { m.Result = IntPtr.Zero; return; }
            if (m.Msg == WM_ERASEBKGND) { m.Result = (IntPtr)1; return; }
            if (m.Msg == WM_NCLBUTTONDBLCLK && m.WParam.ToInt32() == HTCAPTION)
            {
                ToggleMaximize(); m.Result = IntPtr.Zero; return;
            }
            if (m.Msg == WM_GETMINMAXINFO && m.LParam != IntPtr.Zero)
            {
                base.WndProc(ref m);
                NativeMinMaxInfo info = (NativeMinMaxInfo)Marshal.PtrToStructure(m.LParam, typeof(NativeMinMaxInfo));
                Screen screen = Screen.FromHandle(Handle);
                Rectangle work = screen.WorkingArea, bounds = screen.Bounds;
                info.MaxPosition.X = work.Left - bounds.Left; info.MaxPosition.Y = work.Top - bounds.Top;
                info.MaxSize.X = work.Width; info.MaxSize.Y = work.Height;
                info.MinTrackSize.X = Math.Max(info.MinTrackSize.X, MinimumSize.Width);
                info.MinTrackSize.Y = Math.Max(info.MinTrackSize.Y, MinimumSize.Height);
                Marshal.StructureToPtr(info, m.LParam, true);
                m.Result = IntPtr.Zero; return;
            }
            if (m.Msg == WM_NCHITTEST)
            {
                long screenPoint = m.LParam.ToInt64();
                int sx = (short)(screenPoint & 0xffff), sy = (short)((screenPoint >> 16) & 0xffff);
                Point p = PointToClient(new Point(sx, sy));
                int edge = EdgeHitTest(p.X, p.Y);
                if (edge != 0) { m.Result = (IntPtr)edge; return; }
                float pad = hostPadPixels, scale = hostScale;
                PointF lp = new PointF((p.X - pad) / Math.Max(0.01f, scale), (p.Y - pad) / Math.Max(0.01f, scale));
                if (!popupOpen && IsHeaderDragArea(lp))
                {
                    m.Result = (IntPtr)HTCAPTION; return;
                }
                m.Result = (IntPtr)HTCLIENT; return;
            }
            if (m.Msg == WM_SIZE)
            {
                int mode = m.WParam.ToInt32();
                if (mode == 2)
                {
                    wasMaximized = true; hostMaximized = true;
                }
                else if (mode == 1)
                {
                    wasMinimized = true; hostMaximized = false;
                }
                else if (mode == 0)
                {
                    if (wasMaximized || wasMinimized)
                    {
                        wasMaximized = false; wasMinimized = false; hostMaximized = false;
                        if (!normalWindowBounds.IsEmpty)
                        {
                            restoreBoundsTarget = normalWindowBounds;
                            restoringNormalBounds = true;
                            restoreGuardTicks = 10;
                            restoreGuardTimer.Stop(); restoreGuardTimer.Start();
                            BeginInvoke((MethodInvoker)EnforceRestoreBounds);
                        }
                    }
                    hostMaximized = false;
                }
                base.WndProc(ref m);
                RequestFrame();
                if (!hostMaximized && mode == 0 && IsHandleCreated && Visible) { /* repaint next timer tick */ }
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        private void ApplyNativeCornerPreference()
        {
            if (!IsHandleCreated) return;
            try { int pref = 1; DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int)); } catch { }
        }
    }
}
