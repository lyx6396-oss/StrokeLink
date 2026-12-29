using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace StrokeController
{
    internal sealed partial class MainForm
    {
        private CanvasTheme theme = CanvasTheme.Dark();
        internal int settingsOpenGroup = 0;
        internal bool SnapshotMaximized;
        private readonly RectangleF[] settingsGroupRects = new RectangleF[3];
        private readonly Dictionary<string, RectangleF> paramTileRects = new Dictionary<string, RectangleF>();
        internal RectangleF settingsApplyRect, settingsSaveRect, settingsHintRect;
        internal bool settingsHintVisible;
        internal RectangleF rightPageClipRect, calibratedPageClipRect, calibrationTableClipRect;
        private float settingsTileHoverScale = 1.028f;
        
        private enum BtnTone { Neutral, Quiet, Primary, Danger, Stop, WindowClose, Outline, EndpointCapsule, PrimaryOutline, DangerOutline, Tab, Inactive, Placeholder, SoftPrimary, SoftDanger }

        private sealed class HitZone
        {
            internal string Id;
            internal RectangleF Rect;
            internal Action OnDown, OnClick, OnUp;
            internal bool IsField;
        }

        private readonly List<HitZone> regions = new List<HitZone>();
        private readonly List<string> focusOrder = new List<string>();
        private string hoverId = "", pressedId = "";
        private string previousHoverId = "";
        private int hoverStarted;
        private float hoverFrom, previousHoverFrom;
        private string previousPressedId = "";
        private int pressStarted;
        private float pressFrom, previousPressFrom;
        private bool jogHeld;
        private string dragKind = "";
        private PointF mouseLogical = new PointF(-1, -1);
        private RectangleF regionClip;
        private bool clipRegions;
        private float hostPadPixels = 8f, hostScale = 1f;
        private float winW = 1120f, winH = 680f;
        private const float BaseW = 1120f, BaseH = 680f, OuterPadLogical = 8f, HeaderH = 62f, FooterH = 32f;
        private readonly List<RectangleF> headerInteractiveRects = new List<RectangleF>();
        private RectangleF headerRect, footerRect, leftCardRect, rightCardRect, bodyRect, tabStripRect;
        private RectangleF portPickerRect, popupRect, gaugeHitRect, gaugeTrackRect, sparkRect, statsDockRect, currentBarRect;
        internal Color currentBarColor = Color.Transparent;
        internal float currentBarRatio = 0f;
        private readonly RectangleF[] presetRects = new RectangleF[3];
        private RectangleF targetFieldRect, moveButtonRect, jogRetractRect, jogExtendRect;
        private int calVisibleRows = 1;
        private RectangleF calBodyRect, calTableRect, calTableScrollTrack, calTableBodyRect;
        private float calTableThumbY, calTableThumbH;
        private float scrollDragOffset;
        private int monitorScrollBack, monitorVisibleLines = 1, monitorMaxBack;
        private RectangleF monitorFrameRect;
        internal RectangleF exportSplitRect, exportMainRect, exportMenuRect, exportPathBarRect;
        private RectangleF feedbackQualityPillRect = RectangleF.Empty;
        internal RectangleF faultStatusPillRect = RectangleF.Empty;
        internal RectangleF faultGaugeBannerRect = RectangleF.Empty;

        public MainForm() : this(false) { }
        public MainForm(bool demoMode) : this(demoMode, false) { }
        internal MainForm(bool demoMode, bool snapshot)
        {
            theme = CanvasTheme.Dark();
            InitializeHost(snapshot, demoMode);
            InitializeCanvasInput();
            InitializeLogic(demoMode);
        }
        internal CanvasTheme Theme { get { return theme; } }
        internal void SetTheme(bool light)
        {
            theme = light ? CanvasTheme.Light() : CanvasTheme.Dark();
            UpdateControls();
            RequestFrame();
        }
        internal void SetSettingsGroup(int group) { settingsOpenGroup = group; }

        private void InitializeCanvasInput()
        {
            MouseMove += OnCanvasMouseMove;
            MouseDown += OnCanvasMouseDown;
            MouseUp += OnCanvasMouseUp;
            MouseWheel += OnCanvasMouseWheel;
            MouseLeave += delegate { SetHover(""); };
            MouseCaptureChanged += delegate { if (!Capture && jogHeld && !jogLocked) { jogHeld = false; jogDraggingId = ""; jogSlideProgress = 0f; StopJog(); SetPressed(""); RequestFrame(); } };
            KeyDown += OnCanvasKeyDown;
            KeyPress += OnCanvasKeyPress;
        }

        // ---------------- Geometry / input mapping ----------------
        private void UpdateGeometry(int pixelW, int pixelH, bool maximized, bool forWindow)
        {
            float pad = maximized ? 0f : 8f;
            float contentW = Math.Max(1f, pixelW - pad * 2f), contentH = Math.Max(1f, pixelH - pad * 2f);
            float scale = Math.Max(0.78f, Math.Min(Math.Min(contentW / BaseW, contentH / BaseH), 2.6f));
            float lw = contentW / scale, lh = contentH / scale;
            winW = lw; winH = lh;
            if (forWindow)
            {
                hostPadPixels = pad; hostScale = scale;
            }
        }
        private PointF ToLogical(Point p)
        {
            float s = hostScale <= 0.01f ? 1f : hostScale;
            return new PointF((p.X - hostPadPixels) / s, (p.Y - hostPadPixels) / s);
        }
        private PointF ToLogicalF(PointF p)
        {
            float s = hostScale <= 0.01f ? 1f : hostScale;
            return new PointF((p.X - hostPadPixels) / s, (p.Y - hostPadPixels) / s);
        }
        private bool IsHeaderDragArea(PointF lp)
        {
            if (lp.Y < 0 || lp.Y > HeaderH || lp.X < 0 || lp.X > winW) return false;
            for (int i = 0; i < headerInteractiveRects.Count; i++)
                if (headerInteractiveRects[i].Contains(lp)) return false;
            return true;
        }
        private HitZone HitRegion(PointF p)
        {
            for (int i = regions.Count - 1; i >= 0; i--)
                if (regions[i].Rect.Contains(p)) return regions[i];
            return null;
        }
        private HitZone AddRegion(string id, RectangleF rect, Action onClick, Action onDown = null, Action onUp = null, bool isField = false)
        {
            if (clipRegions)
            {
                RectangleF clipped = RectangleF.Intersect(rect, regionClip);
                if (clipped.Width <= 0.5f || clipped.Height <= 0.5f) return null;
                rect = clipped;
            }
            HitZone r = new HitZone { Id = id, Rect = rect, OnClick = onClick, OnDown = onDown, OnUp = onUp, IsField = isField };
            regions.Add(r);
            return r;
        }
        private bool RegionIsField(string id)
        {
            switch (id)
            {
                case "target": case "span": case "speed": case "nearDistance": case "nearPwm": case "tolerance":
                case "limit": case "startupDelay": case "overCurrentConfirm": case "point": case "pointRaw":
                case "measurePos": case "tableCell": return true;
            }
            return false;
        }

        // Reuse the frame timer and always request the final frame of a transition.
        private float TransitionProgress(int started, int durationMs)
        {
            uint elapsed = unchecked((uint)(Environment.TickCount - started));
            if (!motionEnabled || elapsed >= durationMs) return 1f;
            RequestFrame();
            float remaining = 1f - (float)elapsed / durationMs;
            return 1f - remaining * remaining;
        }
        private float HoverAmount(string id)
        {
            if (!motionEnabled || id == "") return 0f;
            if (id == hoverId) return hoverFrom + (1f - hoverFrom) * TransitionProgress(hoverStarted, 150);
            if (id == previousHoverId) return previousHoverFrom * (1f - TransitionProgress(hoverStarted, 150));
            return 0f;
        }
        private void SetHover(string next)
        {
            if (next == hoverId) return;
            float outgoing = HoverAmount(hoverId);
            hoverFrom = HoverAmount(next);
            previousHoverId = hoverId; previousHoverFrom = outgoing;
            hoverId = next; hoverStarted = Environment.TickCount;
            RequestFrame();
        }
        private float PressAmount(string id)
        {
            if (id == "") return 0f;
            if (!motionEnabled) return pressedId == id ? 1f : 0f;
            if (id == pressedId) return pressFrom + (1f - pressFrom) * TransitionProgress(pressStarted, 90);
            if (id == previousPressedId) return previousPressFrom * (1f - TransitionProgress(pressStarted, 90));
            return 0f;
        }
        private void SetPressed(string next)
        {
            if (next == pressedId) return;
            float outgoing = PressAmount(pressedId);
            pressFrom = PressAmount(next);
            previousPressedId = pressedId; previousPressFrom = outgoing;
            pressedId = next; pressStarted = Environment.TickCount;
            RequestFrame();
        }
        private void OnCanvasMouseMove(object sender, MouseEventArgs e)
        {
            PointF p = ToLogical(e.Location); mouseLogical = p;
            if (jogHeld && !jogLocked && !String.IsNullOrEmpty(jogDraggingId))
            {
                bool ext = jogDraggingId == "jogExtend";
                RectangleF pad = ext ? jogExtendRect : jogRetractRect;
                float outward = ext ? (p.X - jogDragStartX) : (jogDragStartX - p.X);
                // Center-origin half-paddle travel (~pad.Width * 0.5f - 44f), with 10px deadzone so ordinary presses keep rail 100% hidden
                float halfRunway = Math.Max(48f, pad.Width * 0.5f - 44f);
                float effective = Math.Max(0f, outward - 10f);
                float nextProg = Math.Max(0f, Math.Min(1f, effective / (halfRunway * 0.88f)));
                if (Math.Abs(nextProg - jogSlideProgress) > 0.003f)
                {
                    jogSlideProgress = nextProg;
                    RequestFrame();
                }
                return;
            }
            if (dragKind == "gauge") { UpdateGaugeFromLogical(p.X); return; }
            if (dragKind == "tableScroll") { UpdateTableScrollDrag(p.Y); return; }
            HitZone hit = HitRegion(p);
            bool popupHit = hit != null && hit.Id.StartsWith("popup", StringComparison.Ordinal);
            string next = hit != null ? hit.Id : "";
            if (popupOpen && (!popupHit || (hit.OnClick == null && hit.OnDown == null))) next = "";
            bool hand = popupOpen
                ? (popupHit && (hit.OnClick != null || hit.OnDown != null))
                : ((hit != null && (hit.OnClick != null || hit.OnDown != null))
                    || (gaugeInteractive && gaugeHitRect.Contains(p) && gaugeValid && gaugeHasSpan));
            Cursor = hand ? Cursors.Hand : Cursors.Default;
            SetHover(next);
        }
        private void OnCanvasMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            PointF p = ToLogical(e.Location); mouseLogical = p;
            HitZone hit = HitRegion(p);
            if (popupOpen)
            {
                if (hit != null && hit.Id.StartsWith("popup", StringComparison.Ordinal))
                {
                    if (hit.OnClick != null) SetPressed(hit.Id);
                }
                else
                {
                    ClosePopup();
                }
                RequestFrame();
                return;
            }
            if (activeField != null && (hit == null || !(hit.IsField && hit.Id == activeField)))
            {
                if (activeField == "tableCell" && hit != null && hit.Id.StartsWith("calRow", StringComparison.Ordinal))
                {
                    CommitCalibrationEdit();
                }
                else if (activeField == "tableCell") CommitCalibrationEdit();
                else CancelField();
                hit = HitRegion(p);
            }
            if (hit != null)
            {
                if (hit.OnDown != null)
                {
                    SetPressed(hit.Id);
                    hit.OnDown();
                }
                else if (hit.OnClick != null) SetPressed(hit.Id);
                RequestFrame();
                return;
            }
            if (gaugeInteractive && gaugeValid && gaugeHasSpan && gaugeHitRect.Contains(p))
            {
                dragKind = "gauge";
                UpdateGaugeFromLogical(p.X);
            }
        }
        private void OnCanvasMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            PointF p = ToLogical(e.Location);
            if (dragKind != "")
            {
                dragKind = ""; SetPressed(""); RequestFrame(); return;
            }
            if (jogHeld)
            {
                string draggedId = jogDraggingId;
                float slide = jogSlideProgress;
                jogHeld = false;
                jogDraggingId = "";
                SetPressed("");
                if (slide >= 0.82f && !String.IsNullOrEmpty(draggedId) && jogCommand != null)
                {
                    EngageJogLock(draggedId);
                }
                else
                {
                    jogSlideProgress = 0f;
                    StopJog();
                }
                RequestFrame();
                return;
            }
            string id = pressedId; SetPressed("");
            if (id != "")
            {
                HitZone hit = HitRegion(p);
                if (hit != null && hit.Id == id && hit.OnClick != null) hit.OnClick();
                RequestFrame();
            }
        }
        private void OnCanvasMouseWheel(object sender, MouseEventArgs e)
        {
            if (popupOpen || confirmationActive) return;
            int notches = e.Delta / 120; if (notches == 0) notches = e.Delta > 0 ? 1 : -1;
            if (drawerIndex == 2)
            {
                PointF p = ToLogical(e.Location);
                if (monitorFrameRect.Contains(p)) ScrollMonitor(notches * 3);
                return;
            }
            if (drawerIndex == 0)
            {
                // 标定页固定顶部录入区与底部操作栏，只允许在中间标定表数据行区域内部滚动。
                PointF p = ToLogical(e.Location);
                if (calTableBodyRect.Contains(p) || calTableRect.Contains(p))
                {
                    int maxFirst = Math.Max(0, points.Count - calVisibleRows);
                    if (maxFirst > 0)
                    {
                        int nextFirst = Math.Max(0, Math.Min(maxFirst, calFirstRow - notches * 3));
                        SetCalibrationFirstRow(nextFirst);
                        RequestFrame();
                    }
                }
            }
        }
        private void UpdateGaugeFromLogical(float lx)
        {
            if (!gaugeInteractive || !gaugeHasSpan || confirmationActive || device == null) return;
            float w = Math.Max(1f, gaugeTrackRect.Width);
            float frac = Math.Max(0f, Math.Min(1f, (lx - gaugeTrackRect.X) / w));
            // Include the nearest physical pixel of each landmark at fractional DPI.
            float halfPixel = 0.51f / Math.Max(0.01f, hostScale);
            if (lx <= gaugeTrackRect.Left + halfPixel) frac = 0f;
            else if (lx >= gaugeTrackRect.Right - halfPixel) frac = 1f;
            else if (Math.Abs(lx - gaugeTrackRect.Left - w / 2f) <= halfPixel) frac = 0.5f;
            decimal span = Distance.Mm(device.Span);
            decimal value = Math.Round((decimal)frac * span, 3, MidpointRounding.AwayFromZero);
            if (value < 0m) value = 0m; if (value > span) value = span;
            targetBox.Text = Distance.Exact(value);
            selectAll = false; caretPos = targetBox.Text.Length; lastEditTick = DateTime.UtcNow;
            UpdateControls(); RequestFrame();
        }
        private void UpdateTableScrollDrag(float ly)
        {
            float trackY = calTableScrollTrack.Y, trackH = calTableScrollTrack.Height;
            if (trackH <= 1f) return;
            int maxFirst = Math.Max(0, points.Count - calVisibleRows);
            float newThumbTop = ly - scrollDragOffset - trackY;
            float range = Math.Max(1f, trackH - calTableThumbH);
            int first = (int)Math.Round(Math.Max(0f, Math.Min(1f, newThumbTop / range)) * maxFirst);
            if (first != calFirstRow) { SetCalibrationFirstRow(first); RequestFrame(); }
        }
        private void ScrollMonitor(int deltaLines)
        {
            monitorScrollBack = Math.Max(0, Math.Min(monitorMaxBack, monitorScrollBack + deltaLines));
            if (monitorScrollBack > 0 && !monitorPaused) { monitorPaused = true; RefreshWireView(false); }
            RequestFrame();
        }
        private void OnCanvasKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                if (confirmationActive && IsModalConfirmation) { CancelCurrentDialog(); e.Handled = true; e.SuppressKeyPress = true; return; }
                bool activeMotion = jogHeld || jogLocked || jogCommand != null || moveAckPending || (Connected && device != null && device.State != "IDLE");
                if (popupOpen && (popupKind == "calRole" || (popupKind == "exportLog" && !activeMotion))) { ClosePopup(); e.Handled = true; e.SuppressKeyPress = true; RequestFrame(); return; }
                if (activeField == "tableCell") { CancelTableEdit(); Feedback("已取消单元格编辑。", false); e.Handled = true; e.SuppressKeyPress = true; RequestFrame(); return; }
                EmergencyStop(); e.Handled = true; e.SuppressKeyPress = true; return;
            }
            if (e.Control && e.KeyCode == Keys.L)
            {
                ExportMotionLog(); e.Handled = true; e.SuppressKeyPress = true; return;
            }
            if (popupOpen)
            {
                if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up) { e.Handled = true; e.SuppressKeyPress = true; return; }
            }
            if (e.KeyCode == Keys.Enter)
            {
                if (confirmationActive && IsModalConfirmation) { ConfirmCurrentDialog(); e.Handled = true; e.SuppressKeyPress = true; return; }
                if (activeField == "invert") { ToggleInvert(); e.Handled = true; e.SuppressKeyPress = true; RequestFrame(); return; }
                if (activeField == "tableCell") { CommitCalibrationEdit(); e.Handled = true; e.SuppressKeyPress = true; RequestFrame(); return; }
                if (activeField == "measurePos" && confirmationActive) { ConfirmCurrentDialog(); e.Handled = true; e.SuppressKeyPress = true; return; }
                if (activeField == "target") { MoveToTarget(); e.Handled = true; e.SuppressKeyPress = true; return; }
                if (activeField == "point" || activeField == "pointRaw") { AddCalibrationPointFromEditor(); e.Handled = true; e.SuppressKeyPress = true; return; }
                if (activeField != null) { CancelField(); e.Handled = true; e.SuppressKeyPress = true; return; }
            }
            if (activeField == "invert" && e.KeyCode == Keys.Space)
            {
                ToggleInvert(); e.Handled = true; e.SuppressKeyPress = true; RequestFrame(); return;
            }
            if ((e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) && activeField == "tableCell")
            {
                StepCalibrationTableEdit(e.KeyCode == Keys.Up ? -1 : 1, true);
                e.Handled = true; e.SuppressKeyPress = true; return;
            }
            if (e.KeyCode == Keys.Tab && activeField == "tableCell")
            {
                StepCalibrationTableEdit(e.Shift ? -1 : 1, false);
                e.Handled = true; e.SuppressKeyPress = true; return;
            }
            if (e.KeyCode == Keys.Tab && activeField != null)
            {
                List<string> tabOrder = focusOrder;
                if (drawerIndex == 1 && IsSettingsParamId(activeField))
                {
                    // Tab 只在参数页 9 项参数小卡之间顺序循环，不跳到左卡片目标输入框。
                    tabOrder = new List<string>();
                    for (int i = 0; i < focusOrder.Count; i++)
                        if (IsSettingsParamId(focusOrder[i])) tabOrder.Add(focusOrder[i]);
                }
                int ci = tabOrder.IndexOf(activeField);
                if (ci >= 0 && tabOrder.Count > 0)
                {
                    int ni = (ci + (e.Shift ? -1 : 1) + tabOrder.Count) % tabOrder.Count;
                    SetActiveField(tabOrder[ni]);
                }
                e.Handled = true; e.SuppressKeyPress = true; return;
            }
            if (activeField == null) return;
            InputField current = activeField == "tableCell" ? activeInput : FieldById(activeField);
            if (current == null) return;
            if (e.KeyCode == Keys.Back)
            {
                if (!selectAll && caretPos > 0) { current.Text = current.Text.Remove(caretPos - 1, 1); caretPos--; }
                else if (selectAll) { current.Text = ""; caretPos = 0; }
                selectAll = false; lastEditTick = DateTime.UtcNow;
                if (activeField == "pointRaw") MarkPointRawManualEdit();
                if (activeField != "tableCell") UpdateControls();
                e.Handled = true; e.SuppressKeyPress = true; RequestFrame(); return;
            }
            if (e.KeyCode == Keys.Delete)
            {
                if (selectAll) { current.Text = ""; caretPos = 0; }
                else if (caretPos < current.Text.Length) current.Text = current.Text.Remove(caretPos, 1);
                selectAll = false; lastEditTick = DateTime.UtcNow;
                if (activeField == "pointRaw") MarkPointRawManualEdit();
                if (activeField != "tableCell") UpdateControls();
                e.Handled = true; e.SuppressKeyPress = true; RequestFrame(); return;
            }
            if (e.KeyCode == Keys.Left) { selectAll = false; caretPos = Math.Max(0, caretPos - 1); lastEditTick = DateTime.UtcNow; e.Handled = true; RequestFrame(); return; }
            if (e.KeyCode == Keys.Right) { selectAll = false; caretPos = Math.Min(current.Text.Length, caretPos + 1); lastEditTick = DateTime.UtcNow; e.Handled = true; RequestFrame(); return; }
            if (e.KeyCode == Keys.Home) { selectAll = false; caretPos = 0; lastEditTick = DateTime.UtcNow; e.Handled = true; RequestFrame(); return; }
            if (e.KeyCode == Keys.End) { selectAll = false; caretPos = current.Text.Length; lastEditTick = DateTime.UtcNow; e.Handled = true; RequestFrame(); return; }
            if (e.Control && e.KeyCode == Keys.A) { selectAll = true; caretPos = current.Text.Length; lastEditTick = DateTime.UtcNow; e.Handled = true; e.SuppressKeyPress = true; RequestFrame(); return; }
            if (e.Control && e.KeyCode == Keys.C)
            {
                if (current.Text.Length > 0) { try { Clipboard.SetText(current.Text); } catch { } }
                e.Handled = true; e.SuppressKeyPress = true; return;
            }
            if (e.Control && e.KeyCode == Keys.V)
            {
                string paste = "";
                try { paste = Clipboard.GetText() ?? ""; } catch { }
                paste = paste.Replace("\r", "").Replace("\n", "");
                string baseText = selectAll ? "" : current.Text;
                int baseCaret = selectAll ? 0 : Math.Min(caretPos, baseText.Length);
                string check = baseText;
                e.Handled = true; e.SuppressKeyPress = true;
                if (paste.Length == 0 || paste.Length + baseText.Length > current.MaxLength) return;
                foreach (char ch in paste)
                {
                    if (!AllowedFieldChar(activeField, ch, check)) return;
                    check += ch;
                }
                current.Text = baseText.Insert(baseCaret, paste); caretPos = baseCaret + paste.Length; selectAll = false; lastEditTick = DateTime.UtcNow;
                if (activeField == "pointRaw") MarkPointRawManualEdit();
                if (activeField != "tableCell") UpdateControls();
                e.Handled = true; e.SuppressKeyPress = true; RequestFrame(); return;
            }
        }
        private bool IsDecimalField(string id)
        {
            return id == "target" || id == "span" || id == "nearDistance" || id == "tolerance" || id == "point" || id == "measurePos" ||
                   (id == "tableCell" && editTableCol == 0);
        }
        private bool AllowedFieldChar(string id, char ch, string currentText)
        {
            if (ch >= '0' && ch <= '9') return true;
            if (ch == '.' && IsDecimalField(id)) return currentText.IndexOf('.') < 0;
            if (ch == '-' && currentText.Length == 0) return true;
            return false;
        }
        private void OnCanvasKeyPress(object sender, KeyPressEventArgs e)
        {
            if (activeField == null) return;
            char ch = e.KeyChar;
            if (char.IsControl(ch)) return;
            InputField current = activeField == "tableCell" ? activeInput : FieldById(activeField);
            if (current == null) return;
            if (!AllowedFieldChar(activeField, ch, selectAll ? "" : current.Text)) { e.Handled = true; return; }
            string baseText = selectAll ? "" : current.Text;
            int baseCaret = selectAll ? 0 : Math.Max(0, Math.Min(caretPos, baseText.Length));
            if (baseText.Length >= current.MaxLength || baseText.Length + 1 > current.MaxLength) { e.Handled = true; return; }
            current.Text = baseText.Insert(baseCaret, ch.ToString());
            caretPos = baseCaret + 1; selectAll = false; lastEditTick = DateTime.UtcNow;
            if (activeField == "pointRaw") MarkPointRawManualEdit();
            if (activeField != "tableCell") UpdateControls();
            e.Handled = true; RequestFrame();
        }
        internal void ToggleTheme() { SetTheme(!theme.IsLight); }
        internal void ToggleSettingsGroup(int index)
        {
            if (settingsOpenGroup == index)
            {
                if (activeField != null && ActiveFieldInGroup(index)) CancelField();
                settingsOpenGroup = -1;
            }
            else
            {
                settingsOpenGroup = index;
                if (activeField != null && FieldById(activeField) != null && !ActiveFieldInGroup(index)) CancelField();
            }
            RequestFrame();
        }
        private bool ActiveFieldInGroup(int group)
        {
            if (group == 0) return activeField == "span" || activeField == "nearDistance" || activeField == "tolerance";
            if (group == 1) return activeField == "speed" || activeField == "nearPwm" || activeField == "invert";
            if (group == 2) return activeField == "limit" || activeField == "startupDelay" || activeField == "overCurrentConfirm";
            return false;
        }
        private static bool IsSettingsParamId(string id)
        {
            return id == "span" || id == "nearDistance" || id == "tolerance" || id == "speed" || id == "nearPwm" ||
                   id == "invert" || id == "limit" || id == "startupDelay" || id == "overCurrentConfirm";
        }
        internal void ToggleInvert()
        {
            if (!settingsFieldsEnabled) return;
            invertChecked = !invertChecked; UpdateControls(); RequestFrame();
        }
        internal void OpenPorts()
        {
            if (!portEnabled) return;
            if (popupOpen && popupKind == "port") ClosePopup();
            else { popupKind = "port"; rolePopupRow = -1; popupOpen = true; }
            RequestFrame();
        }
        private void BuildPopupItems(List<KeyValuePair<string, int>> items)
        {
            for (int i = 0; i < portNames.Count; i++) items.Add(new KeyValuePair<string, int>(portNames[i], i));
            if (portNames.Count == 0) items.Add(new KeyValuePair<string, int>("未检测到串口", -1));
            items.Add(new KeyValuePair<string, int>("", -2));
            if (demo) items.Add(new KeyValuePair<string, int>("退出离线演示", -3));
            else if (serial == null) items.Add(new KeyValuePair<string, int>("离线演示（不连接电机）", -4));
        }
        private void ClickPopupItem(int code)
        {
            ClosePopup();
            if (code >= 0) SelectPort(code);
            else if (code == -3) { SetDemo(false); }
            else if (code == -4) { SetDemo(true); }
            RequestFrame();
        }
        private decimal PresetPosition(int index)
        {
            // Round half a micrometre upwards for odd spans, exactly as for gauge drags.
            return Distance.Mm(index == 0 ? 0 : index == 1 ? (device.Span + 1) / 2 : device.Span);
        }
        private void ClickPreset(int index)
        {
            if (!Fresh || confirmationActive) return;
            targetBox.Text = Distance.Exact(PresetPosition(index));
            BeginField("target", targetBox.Text, true);
            UpdateControls(); RequestFrame();
        }

        // ---------------- Snapshot API ----------------
        internal Bitmap RenderSceneBitmap(int width, int height, bool maximized)
        {
            Bitmap bmp = new Bitmap(Math.Max(1, width), Math.Max(1, height), PixelFormat.Format32bppPArgb);
            bmp.SetResolution(96f, 96f);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                SetGraphicsQuality(g);
                regions.Clear(); focusOrder.Clear(); clipRegions = false; headerInteractiveRects.Clear();
                PaintScene(g, width, height, maximized, false);
            }
            return bmp;
        }
        private bool previewFaultDemo, previewSettingsDirty, previewExportPopupDemo;
        internal void ApplyFaultPreviewState() { previewFaultDemo = true; }
        internal void ApplySettingsDirtyPreviewState() { previewSettingsDirty = true; }
        internal void ApplyExportPopupPreviewState() { previewExportPopupDemo = true; }
        internal void SavePreview(string path, int width, int height, int drawer, bool light)
        {
            SetTheme(light);
            drawerIndex = Math.Max(0, Math.Min(2, drawer));
            popupOpen = false; confirmationActive = false; activeField = null; hoverId = ""; previousHoverId = ""; hoverFrom = previousHoverFrom = 0f;
            pressedId = ""; previousPressedId = ""; pressFrom = previousPressFrom = 0f;
            if (demo)
            {
                for (int i = 0; i < 28; i++) DemoTick();
            }
            if (previewFaultDemo)
            {
                TestConnected = true;
                HandleLine("M,START,0,24250,12140,-12110,1873");
                HandleLine("T,2642,12118,12140,IDLE,OK,POSITION_UNSTABLE,0,3,48500,100,20,116,0,8,7,0,249,3000,75,0,80");
                targetBox.Text = "12.14";
                UpdateControls();
            }
            if (previewSettingsDirty)
            {
                speedBox.Text = "80";
                toleranceBox.Text = "0.02";
                invertChecked = true;
                UpdateControls();
            }
            if (previewExportPopupDemo)
            {
                TestConnected = true;
                string[] previewFrames =
                {
                    "M,START,0,10000,19070,9070,1910",
                    "T,2010,14500,19070,MOVE,OK,NONE,312,3,50000,90,15,660,0,8,6,0,249,3000,75,0,80",
                    "M,NEAR,280,16120,2950,72,18500",
                    "M,BRAKE,510,0,19025,45,32",
                    "M,SETTLE,670,0,19068,2,2138",
                    "M,DONE,760,19069,1,0,REACHED",
                    "T,2139,19069,19070,IDLE,TARGET_REACHED,NONE,0,3,50000,90,15,660,0,8,6,0,249,3000,75,0,80"
                };
                for (int i = 0; i < previewFrames.Length; i++)
                {
                    RecordWire(true, previewFrames[i]);
                    HandleLine(previewFrames[i]);
                }
                CustomMotionLogExportDir = @"D:\StrokeLink\BenchLogs\2026_Test";
                UpdateControls();
                popupKind = "exportLog";
                popupOpen = true;
            }
            if (drawerIndex == 2) RefreshWireView(true);
            using (Bitmap bmp = RenderSceneBitmap(width, height, SnapshotMaximized))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                bmp.Save(path, ImageFormat.Png);
            }
        }
    }
}
