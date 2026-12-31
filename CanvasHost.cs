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
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string lpExistingFileName, string lpNewFileName, uint dwFlags);
        private const uint MOVEFILE_REPLACE_EXISTING = 0x00000001;
        private const uint MOVEFILE_WRITE_THROUGH = 0x00000008;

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
        private Icon appIcon;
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
                try
                {
                    appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                    if (appIcon != null) Icon = appIcon;
                }
                catch { }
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
            try { if (pollTimer != null) pollTimer.Stop(); } catch { }
            try { if (jogTimer != null) jogTimer.Stop(); } catch { }
            try { Disconnect(true); } catch { }
            surface.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Shutdown();
                try { if (frameTimer != null) frameTimer.Dispose(); } catch { }
                try { if (restoreGuardTimer != null) restoreGuardTimer.Dispose(); } catch { }
                try { if (pollTimer != null) pollTimer.Dispose(); } catch { }
                try { if (jogTimer != null) jogTimer.Dispose(); } catch { }
                try { if (appIcon != null) { appIcon.Dispose(); appIcon = null; } } catch { }
            }
            base.Dispose(disposing);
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
            bool gaugeFlow = motionEnabled && gaugeHasSpan && gaugeValid && gaugeTarget >= 0m &&
                             Math.Abs(gaugeTarget - gaugePosition) > 0.02m;
            return editing || popupOpen || clearFaultFadeActive || gaugeFlow ||
                   (Connected && !Fresh && !protocolMismatch && !serialError) ||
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

        internal void FlushWindowFrameImmediately()
        {
            if (snapshotMode || !IsHandleCreated || !Visible || WindowState == FormWindowState.Minimized) return;
            frameDirty = false;
            RenderFrame();
        }

        // ---------------- Modern Windows folder picker (IFileDialog + FOS_PICKFOLDERS) ----------------
        private const uint FOS_NOCHANGEDIR = 0x00000008;
        private const uint FOS_PICKFOLDERS = 0x00000020;
        private const uint FOS_FORCEFILESYSTEM = 0x00000040;
        private const uint FOS_PATHMUSTEXIST = 0x00000800;
        private const uint SIGDN_FILESYSPATH = 0x80058000;
        private const int HRESULT_CANCELLED = unchecked((int)0x800704C7);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class NativeFileOpenDialog { }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int GetParent(out IShellItem ppsi);
            [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            [PreserveSig] int SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            [PreserveSig] int SetFileTypeIndex(uint iFileType);
            [PreserveSig] int GetFileTypeIndex(out uint piFileType);
            [PreserveSig] int Advise(IntPtr pfde, out uint pdwCookie);
            [PreserveSig] int Unadvise(uint dwCookie);
            [PreserveSig] int SetOptions(uint fos);
            [PreserveSig] int GetOptions(out uint pfos);
            [PreserveSig] int SetDefaultFolder(IShellItem psi);
            [PreserveSig] int SetFolder(IShellItem psi);
            [PreserveSig] int GetFolder(out IShellItem ppsi);
            [PreserveSig] int GetCurrentSelection(out IShellItem ppsi);
            [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            [PreserveSig] int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            [PreserveSig] int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            [PreserveSig] int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            [PreserveSig] int GetResult(out IShellItem ppsi);
            [PreserveSig] int AddPlace(IShellItem psi, int fdap);
            [PreserveSig] int SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            [PreserveSig] int Close(int hr);
            [PreserveSig] int SetClientGuid(ref Guid guid);
            [PreserveSig] int ClearClientData();
            [PreserveSig] int SetFilter(IntPtr pFilter);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

        internal static bool VerifyNativeFolderDialogBinding(string existingDir, out string roundTripPath, out string error)
        {
            roundTripPath = null;
            error = null;
            IFileDialog dialog = null;
            IShellItem initialItem = null;
            IShellItem readBack = null;
            try
            {
                dialog = (IFileDialog)new NativeFileOpenDialog();
                uint opts;
                int hr = dialog.GetOptions(out opts);
                if (hr != 0) { error = "GetOptions hr=0x" + hr.ToString("X8"); return false; }
                hr = dialog.SetOptions(opts | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_PATHMUSTEXIST);
                if (hr != 0) { error = "SetOptions hr=0x" + hr.ToString("X8"); return false; }
                dialog.SetTitle("StrokeLink COM Verification");
                dialog.SetOkButtonLabel("选择此文件夹");
                if (!String.IsNullOrEmpty(existingDir) && System.IO.Directory.Exists(existingDir))
                {
                    Guid shellItemGuid = typeof(IShellItem).GUID;
                    hr = SHCreateItemFromParsingName(existingDir, IntPtr.Zero, ref shellItemGuid, out initialItem);
                    if (hr != 0 || initialItem == null) { error = "SHCreateItemFromParsingName hr=0x" + hr.ToString("X8"); return false; }
                    hr = dialog.SetFolder(initialItem);
                    if (hr != 0) { error = "SetFolder hr=0x" + hr.ToString("X8"); return false; }
                    hr = dialog.GetFolder(out readBack);
                    if (hr != 0 || readBack == null) { error = "GetFolder hr=0x" + hr.ToString("X8"); return false; }
                    hr = readBack.GetDisplayName(SIGDN_FILESYSPATH, out roundTripPath);
                    if (hr != 0) { error = "GetDisplayName hr=0x" + hr.ToString("X8"); return false; }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
            finally
            {
                if (readBack != null) try { Marshal.ReleaseComObject(readBack); } catch { }
                if (initialItem != null) try { Marshal.ReleaseComObject(initialItem); } catch { }
                if (dialog != null) try { Marshal.ReleaseComObject(dialog); } catch { }
            }
        }

        private string PickFolderNative(string initialDir, string title, out bool cancelled, out string pickError)
        {
            cancelled = false;
            pickError = null;
            IFileDialog dialog = null;
            IShellItem initialItem = null;
            IShellItem resultItem = null;
            try
            {
                dialog = (IFileDialog)new NativeFileOpenDialog();
                uint opts;
                if (dialog.GetOptions(out opts) == 0
                    && dialog.SetOptions(opts | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_PATHMUSTEXIST) == 0)
                {
                    if (!String.IsNullOrEmpty(title)) dialog.SetTitle(title);
                    dialog.SetOkButtonLabel("选择此文件夹");
                    if (!String.IsNullOrEmpty(initialDir) && System.IO.Directory.Exists(initialDir))
                    {
                        Guid shellItemGuid = typeof(IShellItem).GUID;
                        if (SHCreateItemFromParsingName(initialDir, IntPtr.Zero, ref shellItemGuid, out initialItem) == 0 && initialItem != null)
                            dialog.SetFolder(initialItem);
                    }
                    IntPtr owner = IsHandleCreated ? Handle : IntPtr.Zero;
                    int hr = dialog.Show(owner);
                    if (hr == HRESULT_CANCELLED)
                    {
                        cancelled = true;
                        return null;
                    }
                    if (hr == 0)
                    {
                        string selectedPath;
                        if (dialog.GetResult(out resultItem) == 0 && resultItem != null
                            && resultItem.GetDisplayName(SIGDN_FILESYSPATH, out selectedPath) == 0
                            && !String.IsNullOrWhiteSpace(selectedPath))
                        {
                            return selectedPath;
                        }
                        pickError = "所选位置不是有效的文件系统文件夹，请重新选择本地或网络目录。";
                        return null;
                    }
                }
            }
            catch
            {
                // Fall back to WinForms FolderBrowserDialog if COM IFileDialog is unavailable.
            }
            finally
            {
                if (resultItem != null) try { Marshal.ReleaseComObject(resultItem); } catch { }
                if (initialItem != null) try { Marshal.ReleaseComObject(initialItem); } catch { }
                if (dialog != null) try { Marshal.ReleaseComObject(dialog); } catch { }
            }

            using (FolderBrowserDialog fallback = new FolderBrowserDialog())
            {
                fallback.Description = String.IsNullOrEmpty(title) ? "选择运动日志默认导出路径" : title;
                fallback.ShowNewFolderButton = true;
                if (!String.IsNullOrEmpty(initialDir) && System.IO.Directory.Exists(initialDir))
                {
                    try { fallback.SelectedPath = initialDir; } catch { }
                }
                DialogResult dr = IsHandleCreated ? fallback.ShowDialog(this) : fallback.ShowDialog();
                if (dr == DialogResult.OK)
                {
                    if (!String.IsNullOrWhiteSpace(fallback.SelectedPath)) return fallback.SelectedPath;
                    pickError = "所选位置不是有效的文件系统文件夹，请重新选择本地或网络目录。";
                    return null;
                }
                cancelled = true;
                return null;
            }
        }

        internal string PickCalibrationExportFile(string defaultFileName, string initialDir, out bool cancelled)
        {
            cancelled = false;
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "导出标定表";
                dlg.Filter = "标定表文件 (*.txt)|*.txt|CSV 表格 (*.csv)|*.csv|所有文件 (*.*)|*.*";
                dlg.DefaultExt = "txt";
                dlg.AddExtension = true;
                dlg.OverwritePrompt = true;
                dlg.FileName = String.IsNullOrEmpty(defaultFileName) ? "StrokeLink_Calibration.txt" : defaultFileName;
                if (!String.IsNullOrEmpty(initialDir) && System.IO.Directory.Exists(initialDir))
                {
                    try { dlg.InitialDirectory = initialDir; } catch { }
                }
                DialogResult dr = IsHandleCreated ? dlg.ShowDialog(this) : dlg.ShowDialog();
                if (dr == DialogResult.OK && !String.IsNullOrWhiteSpace(dlg.FileName))
                    return dlg.FileName;
                cancelled = true;
                return null;
            }
        }

        internal string PickCalibrationImportFile(string initialDir, out bool cancelled)
        {
            cancelled = false;
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "导入标定表";
                dlg.Filter = "标定表文件 (*.txt;*.csv)|*.txt;*.csv|文本文件 (*.txt)|*.txt|CSV 表格 (*.csv)|*.csv|所有文件 (*.*)|*.*";
                dlg.CheckFileExists = true;
                dlg.Multiselect = false;
                if (!String.IsNullOrEmpty(initialDir) && System.IO.Directory.Exists(initialDir))
                {
                    try { dlg.InitialDirectory = initialDir; } catch { }
                }
                DialogResult dr = IsHandleCreated ? dlg.ShowDialog(this) : dlg.ShowDialog();
                if (dr == DialogResult.OK && !String.IsNullOrWhiteSpace(dlg.FileName))
                    return dlg.FileName;
                cancelled = true;
                return null;
            }
        }
    }
}
