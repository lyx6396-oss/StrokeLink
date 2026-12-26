using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace StrokeController
{
    internal sealed partial class MainForm
    {
        internal static void SetGraphicsQuality(Graphics g)
        {
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.None;
            g.InterpolationMode = InterpolationMode.Default;
            // CompositingQuality 保持默认：HighQuality 会让 GDI+ 退回逐像素软件合成，单次填充从 0.2ms 暴涨到 17ms。
        }

        private void PaintScene(Graphics g, int pixelW, int pixelH, bool maximized, bool forWindow)
        {
            SetGraphicsQuality(g);
            paintedCaret = CaretVisible();
            UpdateGeometry(pixelW, pixelH, maximized, forWindow);
            if (forWindow)
            {
                regions.Clear(); focusOrder.Clear(); headerInteractiveRects.Clear(); clipRegions = false;
            }
            float pad = maximized ? 0f : 8f;
            float scale = forWindow ? hostScale : Math.Max(0.78f, Math.Min(Math.Min((pixelW - pad * 2f) / BaseW, (pixelH - pad * 2f) / BaseH), 2.6f));
            g.Clear(Color.FromArgb(0, 0, 0, 0));
            using (Brush hit = new SolidBrush(Color.FromArgb(2, 0, 0, 0))) g.FillRectangle(hit, 0, 0, pixelW, pixelH);

            GraphicsState root = g.Save();
            g.TranslateTransform(pad, pad);
            g.ScaleTransform(scale, scale);
            float radius = maximized ? 0f : 22f;
            RectangleF windowRect = new RectangleF(0, 0, winW, winH);
            if (maximized)
            {
                // 最大化时圆角为 0，先把整幅（含抗锯齿边缘外扩 2px）刷成不透明窗口底色，杜绝角像素漏出桌面。
                using (Brush solid = new SolidBrush(theme.Window)) g.FillRectangle(solid, -2, -2, winW + 4, winH + 4);
            }
            if (!maximized)
            {
                for (int i = 7; i >= 1; i--)
                {
                    float grow = i * 0.9f;
                    int alpha = Math.Max(0, 30 - i * 3);
                    using (GraphicsPath sp = Dp.Shape(new RectangleF(-grow, -grow + 3.2f, winW + grow * 2f, winH + grow * 2f), radius + grow))
                    using (Brush sb = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0))) g.FillPath(sb, sp);
                }
            }
            Dp.Round(g, new RectangleF(0.5f, 0.5f, winW - 1f, winH - 1f), radius, theme.Window,
                theme.IsLight ? theme.Line : Color.FromArgb(0x3c, 0x40, 0x43), 1f);

            GraphicsState clipped = g.Save();
            using (GraphicsPath clip = Dp.Shape(windowRect, radius))
            {
                g.SetClip(clip, CombineMode.Intersect);
                PaintChrome(g);
                g.Restore(clipped);
            }

            if (popupOpen) PaintPopup(g);
            g.Restore(root);
        }

        private void PaintChrome(Graphics g)
        {
            float side = 16f, gap = 12f;
            float contentTop = HeaderH + 8f;
            float contentBottom = winH - FooterH - 4f;
            float contentH = Math.Max(200f, contentBottom - contentTop);
            float availW = winW - side * 2f;
            float leftW = (availW - gap) * 0.57f;
            float rightW = availW - gap - leftW;
            leftCardRect = new RectangleF(side, contentTop, leftW, contentH);
            rightCardRect = new RectangleF(leftCardRect.Right + gap, contentTop, rightW, contentH);
            headerRect = new RectangleF(0, 0, winW, HeaderH);
            footerRect = new RectangleF(0, winH - FooterH, winW, FooterH);

            PaintHeader(g);
            PaintLeftCard(g, leftCardRect);
            PaintRightCard(g, rightCardRect);
            PaintFooter(g);
            PaintToast(g);
        }

        private void DrawCard(Graphics g, RectangleF r, float radius)
        {
            Dp.Round(g, r, radius, theme.Panel, Color.FromArgb(theme.IsLight ? 255 : 120, theme.Line), 1f);
        }

        private void StyleButton(BtnTone tone, bool selected, bool enabled, Color backdrop, out Color fill, out Color ink, out Color line)
        {
            fill = Color.Transparent; ink = theme.Text; line = Color.Transparent;
            switch (tone)
            {
                case BtnTone.Neutral: fill = theme.ControlFill; ink = theme.Text; line = theme.ControlLine; break;
                case BtnTone.Quiet: fill = Color.Transparent; ink = theme.Text; line = Color.Transparent; break;
                case BtnTone.Placeholder: fill = Color.Transparent; ink = theme.Muted; line = Color.Transparent; break;
                case BtnTone.Primary: fill = theme.Primary; ink = theme.OnAction; line = Color.Transparent; break;
                case BtnTone.Danger: fill = theme.Danger; ink = Color.White; line = Color.Transparent; break;
                case BtnTone.Stop: fill = theme.Danger; ink = Color.White; line = Color.Transparent; break;
                case BtnTone.WindowClose: fill = Color.Transparent; ink = theme.Muted; line = Color.Transparent; break;
                case BtnTone.Outline: fill = Color.Transparent; ink = theme.Text; line = theme.ControlLine; break;
                case BtnTone.PrimaryOutline: fill = Color.Transparent; ink = theme.Primary; line = theme.Primary; break;
                case BtnTone.DangerOutline: fill = Color.Transparent; ink = theme.DangerText; line = theme.Danger; break;
                case BtnTone.Tab:
                    // The moving selection background is painted once under the tab strip.
                    ink = selected ? theme.Primary : theme.Muted; break;
                case BtnTone.Inactive:
                    fill = Color.Transparent; ink = CanvasTheme.Blend(backdrop, theme.Muted, 0.62f);
                    line = CanvasTheme.Blend(backdrop, theme.ControlLine, 0.42f); break;
            }
            if (!enabled)
            {
                if (tone == BtnTone.Primary || tone == BtnTone.Danger || tone == BtnTone.Stop)
                {
                    fill = CanvasTheme.Blend(backdrop, fill, 0.24f); ink = CanvasTheme.Blend(backdrop, theme.Disabled, 0.78f); line = Color.Transparent;
                }
                else
                {
                    fill = fill.A == 0 ? Color.Transparent : CanvasTheme.Blend(backdrop, fill, 0.32f);
                    ink = CanvasTheme.Blend(backdrop, theme.Disabled, 0.86f);
                    line = line.A == 0 ? Color.Transparent : CanvasTheme.Blend(backdrop, line, 0.32f);
                }
            }
        }

        private GraphicsState BeginButtonHover(Graphics g, string id, RectangleF r, bool enabled, float maxGrowth = 5f)
        {
            if (!enabled || pressedId == id) return null;
            float amount = HoverAmount(id);
            if (amount <= 0f) return null;
            // Only the artwork scales. Layout and mouse targets stay fixed, including jog/stop.
            float extra = Math.Min(0.04f, maxGrowth / Math.Max(r.Width, r.Height)) * amount;
            GraphicsState state = g.Save();
            g.TranslateTransform(-(r.X + r.Width / 2f) * extra, -(r.Y + r.Height / 2f) * extra);
            g.ScaleTransform(1f + extra, 1f + extra);
            return state;
        }
        private void DrawButton(Graphics g, string id, RectangleF r, string text, string icon, BtnTone tone, bool enabled, Action onClick,
            float radius = 14f, Font font = null, bool stack = false, Action onDown = null, bool selected = false, Color? iconColor = null, Color? backdrop = null,
            bool hold = false, bool alignLeft = false)
        {
            Font f = font ?? UiFonts.SmallBold;
            Color bg = backdrop ?? theme.Panel;
            Color fill, ink, line;
            StyleButton(tone, selected, enabled, bg, out fill, out ink, out line);
            bool hover = enabled && hoverId == id && (onClick != null || onDown != null);
            bool press = enabled && pressedId == id && (pressedId.Length > 0) && (onClick != null || onDown != null);
            if (hover)
            {
                if (tone == BtnTone.Primary) fill = theme.PrimaryHover;
                else if (tone == BtnTone.Danger || tone == BtnTone.Stop) fill = theme.DangerHover;
                else if (tone == BtnTone.WindowClose) { fill = theme.Danger; ink = Color.White; }
                else if (tone == BtnTone.PrimaryOutline) { fill = theme.AccentSoft; }
                else if (tone == BtnTone.DangerOutline) { fill = theme.DangerTint; }
                else if (tone == BtnTone.Inactive) { fill = CanvasTheme.Blend(bg, theme.ControlHover, 0.55f); ink = theme.Text; line = CanvasTheme.Blend(bg, theme.ControlLine, 0.75f); }
                else if (tone == BtnTone.Outline) { fill = theme.ControlHover; }
                else if (tone == BtnTone.Neutral) { fill = theme.ControlHover; }
                else if (tone == BtnTone.Quiet || tone == BtnTone.Placeholder) { fill = theme.ControlHover; ink = theme.Text; }
                else if (tone == BtnTone.Tab && !selected) { fill = theme.ControlHover; ink = theme.Text; }
            }
            if (press) fill = fill.A == 0 ? CanvasTheme.Blend(bg, theme.ControlHover, 0.65f) : CanvasTheme.Blend(fill, Color.Black, 0.14f);
            GraphicsState zoom = BeginButtonHover(g, id, r, enabled, tone == BtnTone.Tab ? 2f : 5f);
            Dp.Round(g, r, Math.Min(radius, r.Height / 2f), fill, line, 1f);
            Color ic = iconColor ?? ink;
            float padX = 10f;
            if (stack && !String.IsNullOrEmpty(icon))
            {
                float iconSize = Math.Min(16f, r.Height * 0.36f);
                Dp.Icon(g, icon, r.X + (r.Width - iconSize) / 2f, r.Y + r.Height * 0.16f, iconSize, ic);
                Dp.Text(g, text, UiFonts.Small, ink, new RectangleF(r.X + 2f, r.Y + r.Height * 0.50f, r.Width - 4f, r.Height * 0.42f), Dp.CenterMidEllipsis);
            }
            else if (!String.IsNullOrEmpty(icon))
            {
                float iconSize = 14f;
                SizeF ts = Dp.Measure(g, text ?? "", f);
                float textW = text == null ? 0f : Math.Min(ts.Width, Math.Max(0f, r.Width - iconSize - 6f - padX * 2f - 4f));
                float total = iconSize + (textW > 0 ? 5f + textW : 0f);
                float sx = alignLeft ? r.X + padX : r.X + (r.Width - total) / 2f;
                Dp.Icon(g, icon, sx, r.Y + (r.Height - iconSize) / 2f, iconSize, ic);
                if (textW > 0)
                    Dp.Text(g, text, f, ink, new RectangleF(sx + iconSize + 5f - 2f, r.Y, Math.Max(2f, textW + 4f), r.Height), Dp.LeftMidEllipsis);
            }
            else if (!String.IsNullOrEmpty(text))
            {
                if (alignLeft)
                    Dp.Text(g, text, f, ink, new RectangleF(r.X + padX, r.Y, r.Width - padX * 2f, r.Height), Dp.LeftMidEllipsis);
                else
                    Dp.Text(g, text, f, ink, new RectangleF(r.X + 4f, r.Y, r.Width - 8f, r.Height), Dp.CenterMidEllipsis);
            }
            if (zoom != null) g.Restore(zoom);
            if (enabled && (onClick != null || onDown != null))
            {
                AddRegion(id, r, onClick, onDown, null, false);
            }
        }

        // ---------------- Header ----------------
        private void PaintHeader(Graphics g)
        {
            float cy = HeaderH / 2f;
            float x = 20f;
            RectangleF mark = new RectangleF(x, cy - 14f, 28f, 28f);
            Dp.Round(g, mark, 9f, theme.AccentSoft, CanvasTheme.Alpha(theme.Primary, 0.24f), 1f);
            Dp.Icon(g, "sliders", mark.X + 6f, mark.Y + 6f, 16f, theme.Primary);
            float titleX = mark.Right + 8f;
            Dp.Text(g, Text, UiFonts.Brand, theme.Text, titleX, 0f, 240f, HeaderH, Dp.LeftMid);
            float titleW = Dp.Measure(g, Text, UiFonts.Brand).Width;
            SizeF lw = Dp.Measure(g, linkText, UiFonts.SmallBold);
            float pillW = 10f + 8f + lw.Width + 11f;
            RectangleF pill = new RectangleF(titleX + titleW + 12f, cy - 12f, pillW, 24f);
            Dp.Round(g, pill, 999f, linkPillFill, Color.Transparent, 1f);
            if (linkMark == "spinner")
            {
                float angle = (float)(Environment.TickCount % 1000) / 1000f * 360f;
                using (Pen sp = new Pen(linkColor, 1.8f))
                {
                    sp.StartCap = LineCap.Round; sp.EndCap = LineCap.Round;
                    g.DrawArc(sp, pill.X + 9f, cy - 3.5f, 7f, 7f, angle, 255f);
                }
            }
            else
            {
                using (Brush b = new SolidBrush(linkColor)) g.FillEllipse(b, pill.X + 9.5f, cy - 2.5f, 6f, 6f);
            }
            Dp.Text(g, linkText, UiFonts.SmallBold, linkColor, new RectangleF(pill.X + 21f, pill.Y, pill.Width - 26f, pill.Height), Dp.LeftMid);

            float btnH = 30f, btnY = cy - 15f;
            RectangleF closeR = new RectangleF(winW - 14f - 34f, btnY, 34f, btnH);
            RectangleF maxR = new RectangleF(closeR.X - 4f - 34f, btnY, 34f, btnH);
            RectangleF minR = new RectangleF(maxR.X - 4f - 34f, btnY, 34f, btnH);
            float sepX1 = minR.X - 8f;
            Dp.Line(g, theme.Line, sepX1, cy - 9f, sepX1, cy + 9f, 1f);
            RectangleF themeR = new RectangleF(sepX1 - 8f - 34f, btnY, 34f, btnH);
            float stopW = 106f;
            RectangleF stopR = new RectangleF(themeR.X - 8f - stopW, btnY, stopW, btnH);
            float sepX2 = stopR.X - 10f;
            Dp.Line(g, theme.Line, sepX2, cy - 9f, sepX2, cy + 9f, 1f);

            float connW = Math.Max(88f, 14f + 14f + 5f + Dp.Measure(g, connectText, UiFonts.SmallBold).Width + 14f);
            RectangleF connectR = new RectangleF(sepX2 - 8f - connW, btnY, connW, btnH);
            RectangleF refreshR = new RectangleF(connectR.X - 6f - 32f, btnY, 32f, btnH);
            float portW = 144f;
            portPickerRect = new RectangleF(refreshR.X - 6f - portW, btnY, portW, btnH);

            // Port picker (custom drawing with trailing chevron)
            bool portHover = portEnabled && hoverId == "portPicker";
            Color pFill, pInk, pLine;
            StyleButton(BtnTone.Neutral, false, portEnabled, theme.Window, out pFill, out pInk, out pLine);
            if (portHover) pFill = theme.ControlHover;
            GraphicsState portZoom = BeginButtonHover(g, "portPicker", portPickerRect, portEnabled);
            Dp.Round(g, portPickerRect, 14f, pFill, pLine, 1f);
            Dp.Text(g, demo ? "离线演示" : SelectedPortName ?? "选择串口", UiFonts.SmallBold, portEnabled ? theme.Text : theme.Disabled,
                new RectangleF(portPickerRect.X + 12f, portPickerRect.Y, portPickerRect.Width - 34f, portPickerRect.Height), Dp.LeftMidEllipsis);
            Dp.Icon(g, "chevron", portPickerRect.Right - 23f, portPickerRect.Y + (btnH - 13f) / 2f, 13f, portEnabled ? theme.Muted : theme.Disabled);
            if (portZoom != null) g.Restore(portZoom);
            if (portEnabled) AddRegion("portPicker", portPickerRect, OpenPorts);
            headerInteractiveRects.Add(portPickerRect);

            DrawButton(g, "refresh", refreshR, "", "refresh", BtnTone.Neutral, refreshEnabled, RefreshPorts, 14f, UiFonts.SmallBold, false, null, false, null, theme.Window);
            headerInteractiveRects.Add(refreshR);
            DrawButton(g, "connect", connectR, connectText, "plug", BtnTone.Neutral, connectEnabled, ToggleConnection, 14f, UiFonts.SmallBold, false, null, false, null, theme.Window);
            headerInteractiveRects.Add(connectR);
            DrawButton(g, "stop", stopR, "急停  Esc", "stop", BtnTone.Stop, stopEnabled, EmergencyStop, 999f, UiFonts.SmallBold, false, null, false, null, theme.Window);
            headerInteractiveRects.Add(stopR);
            Color themeIcon = theme.IsLight ? theme.Primary : theme.Warning;
            DrawButton(g, "theme", themeR, "", theme.IsLight ? "moon" : "sun", BtnTone.Quiet, true, ToggleTheme, 14f, UiFonts.SmallBold, false, null, false, themeIcon, theme.Window);
            headerInteractiveRects.Add(themeR);
            DrawButton(g, "min", minR, "", "min", BtnTone.Quiet, true, delegate { WindowState = FormWindowState.Minimized; }, 10f, UiFonts.SmallBold, false, null, false, null, theme.Window);
            headerInteractiveRects.Add(minR);
            DrawButton(g, "max", maxR, "", hostMaximized ? "restore" : "max", BtnTone.Quiet, true, ToggleMaximize, 10f, UiFonts.SmallBold, false, null, false, null, theme.Window);
            headerInteractiveRects.Add(maxR);
            DrawButton(g, "close", closeR, "", "close", BtnTone.WindowClose, true, delegate { Close(); }, 10f, UiFonts.SmallBold, false, null, false, null, theme.Window);
            headerInteractiveRects.Add(closeR);
        }

        // ---------------- Left card ----------------
        private RectangleF GridCell(RectangleF inner, float gap, float y, float h, int col, int span)
        {
            float colW = (inner.Width - gap * 3f) / 4f;
            float x = inner.X + col * (colW + gap);
            float w = colW * span + gap * (span - 1);
            return new RectangleF(x, y, w, h);
        }

        private void PaintLeftCard(Graphics g, RectangleF card)
        {
            DrawCard(g, card, 18f);
            RectangleF inner = new RectangleF(card.X + 18f, card.Y + 14f, card.Width - 36f, card.Height - 27f);
            const float gap = 10f;
            float y = inner.Y;

            // Header row: title, clear-fault button, optional warning capsule (only when feedback invalid), motion state.
            Dp.Text(g, "实时行程", UiFonts.Title, theme.Text, inner.X, y, 140f, 30f, Dp.LeftMid);
            float right = inner.Right;
            float stateW = Math.Min(200f, Math.Max(58f, Dp.Measure(g, stateText, UiFonts.SmallBold).Width + 18f));
            float stateX = right - stateW;
            float stateMid = y + 15f;
            Color dotColorReady = stateColor;
            using (Brush dot = new SolidBrush(dotColorReady)) g.FillEllipse(dot, stateX, stateMid - 3f, 6f, 6f);
            Dp.Text(g, stateText, UiFonts.SmallBold, stateColor, new RectangleF(stateX + 11f, y, stateW - 11f, 30f), Dp.LeftMidEllipsis);
            float qX = stateX;
            feedbackQualityPillRect = RectangleF.Empty;
            if (!String.IsNullOrEmpty(feedbackQualityText))
            {
                string pillText = "⚠ " + feedbackQualityText;
                SizeF qs = Dp.Measure(g, pillText, UiFonts.SmallBold);
                float pillW = Math.Min(148f, qs.Width + 18f);
                float pillH = 24f;
                RectangleF pill = new RectangleF(stateX - 8f - pillW, stateMid - pillH / 2f, pillW, pillH);
                Color pillFill = theme.IsLight ? theme.WarningTint : CanvasTheme.Alpha(theme.Warning, 0.22f);
                Dp.Round(g, pill, pillH / 2f, pillFill, CanvasTheme.Alpha(theme.Warning, theme.IsLight ? 0.38f : 0.30f), 1f);
                Dp.Text(g, pillText, UiFonts.SmallBold, theme.Warning, new RectangleF(pill.X + 4f, pill.Y, pill.Width - 8f, pill.Height), Dp.CenterMidEllipsis);
                feedbackQualityPillRect = pill;
                qX = pill.X;
            }
            float clearW = 100f, clearH = 26f;
            float clearX = qX - 8f - clearW;
            DrawButton(g, "clearFault", new RectangleF(clearX, y + 2f, clearW, clearH), "清除故障", "shield",
                clearFaultDanger ? BtnTone.DangerOutline : BtnTone.Placeholder, clearFaultEnabled, ClearFaultNow, 13f, UiFonts.Small, false, null, false, null, theme.Panel);

            float divY = y + 35f;
            Dp.Line(g, theme.Line, inner.X, divY, inner.Right, divY, 1f);

            // Flexible vertical distribution inside the shared 4-column grid.
            float baseTotal = 449f;
            float spare = Math.Min(160f, Math.Max(0f, inner.Height - baseTotal));
            float extraPos = Math.Min(60f, spare * 0.25f);
            float rem = spare - extraPos;
            float gap1 = 10f + rem * 0.08f, gap2 = 10f + rem * 0.10f, gap3 = 12f + rem * 0.12f, gap4 = 14f + rem * 0.14f;
            float gap5 = 6f + rem * 0.08f, gap6 = 8f + rem * 0.10f, gap7 = 8f + rem * 0.12f, gap8 = 6f + rem * 0.08f;
            float posH = 64f + extraPos, statsH = 52f, progressH = 64f;
            float rowY = divY + gap1;
            RectangleF posRow = new RectangleF(inner.X, rowY, inner.Width, posH);
            PaintPositionRow(g, posRow, inner);
            rowY = posRow.Bottom + gap2;

            // 4 metric cards aligned exactly to the 4 grid columns.
            string[] statTitles = { "目标位置", "距目标", "ADC", "电流" };
            string[] statValues = { targetStatText, errorStatText, rawStatText, currentStatText };
            for (int i = 0; i < 4; i++)
            {
                RectangleF sr = GridCell(inner, gap, rowY, statsH, i, 1);
                Dp.Round(g, sr, 14f, theme.Surface, Color.FromArgb(theme.IsLight ? 255 : 90, theme.Line), 1f);
                Dp.Text(g, statTitles[i], UiFonts.Small, theme.Muted, new RectangleF(sr.X + 12f, sr.Y + 6f, sr.Width - 18f, 16f), Dp.LeftMidEllipsis);
                Dp.Text(g, statValues[i], UiFonts.StatValue, theme.Text, new RectangleF(sr.X + 12f, sr.Y + 24f, sr.Width - 20f, sr.Height - 27f), Dp.LeftMidEllipsis);
            }
            rowY += statsH + gap3;

            PaintGaugeBlock(g, new RectangleF(inner.X, rowY, inner.Width, progressH));
            rowY += progressH + gap4;

            // Motion block: all rows share the same 4-column math grid.
            Dp.Text(g, "运动控制", UiFonts.Strong, theme.Text, inner.X, rowY, inner.Width, 22f, Dp.LeftMid);
            Dp.Text(g, "按住点动，松开停止", UiFonts.Small, theme.Muted, inner.X, rowY, inner.Width, 22f, Dp.RightMid);
            rowY += 22f + gap5;

            RectangleF jogL = GridCell(inner, gap, rowY, 48f, 0, 2);
            RectangleF jogR = GridCell(inner, gap, rowY, 48f, 2, 2);
            jogRetractRect = jogL; jogExtendRect = jogR;
            DrawButton(g, "jogRetract", jogL, "缩回", "left", BtnTone.Neutral, jogRetractEnabled, null, 14f, UiFonts.Strong, false,
                delegate { jogHeld = true; BeginJog("JOG RETRACT"); }, false, null, theme.Panel, true);
            DrawButton(g, "jogExtend", jogR, "伸出", "right", BtnTone.Neutral, jogExtendEnabled, null, 14f, UiFonts.Strong, false,
                delegate { jogHeld = true; BeginJog("JOG EXTEND"); }, false, null, theme.Panel, true);
            rowY += 48f + gap6;

            targetFieldRect = GridCell(inner, gap, rowY, 48f, 0, 2);
            moveButtonRect = GridCell(inner, gap, rowY, 48f, 2, 2);
            DrawField(g, "target", targetFieldRect, targetBox, FieldEditable("target"), "目标位置", targetError, 12f);
            DrawButton(g, "move", moveButtonRect, moveText, "target", BtnTone.Primary, moveEnabled, MoveToTarget, 14f, UiFonts.Strong, false, null, false, null, theme.Panel);
            rowY += 48f + gap7;

            RectangleF presetLabel = GridCell(inner, gap, rowY, 28f, 0, 1);
            Dp.Text(g, "快捷点位", UiFonts.Small, theme.Muted, presetLabel, Dp.LeftMidEllipsis);
            string[] presetNames = { "起点", "中点", "终点" };
            for (int i = 0; i < 3; i++)
            {
                int preset = i;
                string label = presetNames[i];
                if (gaugeHasSpan) label += "  " + Mm(PresetPosition(i)) + " mm";
                RectangleF pr = GridCell(inner, gap, rowY, 28f, i + 1, 1);
                presetRects[i] = pr;
                string pid = "preset" + i;
                bool en = gaugeHasSpan && !confirmationActive;
                DrawButton(g, pid, pr, label, null, BtnTone.Neutral, en, delegate { ClickPreset(preset); }, 999f, UiFonts.Small, false, null, false, null, theme.Panel);
            }
            rowY += 28f + gap8;

            RectangleF statusRect = new RectangleF(inner.X, Math.Min(rowY, inner.Bottom - 18f), inner.Width, 18f);
            string hint = targetError && gaugeHasSpan ? "目标须在 0.00 到 " + Mm(gaugeSpan) + " mm 之间，最多 3 位小数。" : "";
            bool showHint = hint.Length > 0 && (device == null || device.Fault == "NONE");
            Dp.Text(g, showHint ? hint : statusText, UiFonts.Small, showHint ? theme.DangerText : statusColor, statusRect, Dp.LeftMidEllipsis);
        }

        private void PaintPositionRow(Graphics g, RectangleF row, RectangleF inner)
        {
            float leftW = Math.Max(204f, row.Width * 0.35f);
            float valueH = row.Height;
            SizeF vs = Dp.Measure(g, positionValueText, UiFonts.Position);
            Dp.Text(g, positionValueText, UiFonts.Position, theme.Text, row.X - 2f, row.Y, leftW, valueH, Dp.LeftMidEllipsis);
            float unitX = row.X + Math.Min(leftW - 34f, vs.Width + 4f);
            Dp.Text(g, "mm", UiFonts.PositionUnit, theme.Muted, new RectangleF(unitX, row.Y + valueH * 0.18f, 48f, valueH * 0.62f), Dp.LeftMid);
            sparkRect = new RectangleF(row.X + leftW + 10f, row.Y, row.Width - leftW - 10f, row.Height);
            PaintSparkline(g, sparkRect);
        }

        private void PaintSparkline(Graphics g, RectangleF r)
        {
            if (r.Width < 80f || r.Height < 44f) return;
            Dp.Round(g, r, 14f, theme.SparkBg, Color.FromArgb(theme.IsLight ? 255 : 170, theme.Line), 1f);
            float legendY = r.Y + 15f;
            using (Brush b = new SolidBrush(theme.Primary)) g.FillEllipse(b, r.X + 10f, legendY - 2.5f, 5f, 5f);
            Dp.Text(g, "位移", UiFonts.Small, theme.Muted, r.X + 18f, r.Y + 4f, 42f, 20f, Dp.LeftMid);
            float lx = r.X + 48f;
            using (Brush b = new SolidBrush(theme.Muted)) g.FillEllipse(b, lx, legendY - 2.5f, 5f, 5f);
            Dp.Text(g, "电流", UiFonts.Small, theme.Muted, lx + 8f, r.Y + 4f, 42f, 20f, Dp.LeftMid);
            float topPad = r.Height > 80f ? 26f : 20f;
            float bottomPad = r.Height > 80f ? 20f : 15f;
            RectangleF plot = new RectangleF(r.X + 11f, r.Y + topPad, r.Width - 62f, Math.Max(8f, r.Height - topPad - bottomPad));
            Color grid = CanvasTheme.Alpha(theme.Line, 0.7f);
            Dp.Line(g, grid, plot.X, plot.Y, plot.Right, plot.Y, 1f);
            Dp.Line(g, grid, plot.X, plot.Y + plot.Height / 2f, plot.Right, plot.Y + plot.Height / 2f, 1f);
            Dp.Line(g, grid, plot.X, plot.Bottom, plot.Right, plot.Bottom, 1f);
            Dp.Line(g, grid, plot.X, plot.Y, plot.X, plot.Bottom, 1f);
            Dp.Line(g, grid, plot.X + plot.Width / 2f, plot.Y, plot.X + plot.Width / 2f, plot.Bottom, 1f);
            Dp.Line(g, grid, plot.Right, plot.Y, plot.Right, plot.Bottom, 1f);
            string maxLabel = gaugeHasSpan ? Mm(gaugeSpan) : "—";
            Dp.Text(g, maxLabel, UiFonts.GaugeLabel, theme.Muted, new RectangleF(plot.Right + 5f, plot.Y - 7f, 46f, 14f), Dp.LeftMid);
            Dp.Text(g, "0.00", UiFonts.GaugeLabel, theme.Muted, new RectangleF(plot.Right + 5f, plot.Bottom - 7f, 46f, 14f), Dp.LeftMid);
            int n = sparkline.Count;
            if (n == 0) return;
            float span = Math.Max(0.1f, sparkSpan), limit = Math.Max(1f, sparkLimit);
            float step = n <= 1 ? 0f : plot.Width / (n - 1f);
            // Current (secondary) polyline.
            using (Pen cp = new Pen(CanvasTheme.Alpha(theme.Muted, 0.85f), 1.25f))
            {
                cp.LineJoin = LineJoin.Round; cp.StartCap = LineCap.Round; cp.EndCap = LineCap.Round;
                if (n == 1)
                {
                    float y1 = plot.Bottom - Math.Max(0f, Math.Min(1f, sparkline[0].Current / limit)) * plot.Height;
                    g.DrawLine(cp, plot.X, y1, plot.Right, y1);
                }
                else
                {
                    List<PointF> cpts = new List<PointF>(n);
                    for (int i = 0; i < n; i++)
                    {
                        float y = plot.Bottom - Math.Max(0f, Math.Min(1f, sparkline[i].Current / limit)) * plot.Height;
                        cpts.Add(new PointF(plot.X + step * i, y));
                    }
                    g.DrawLines(cp, cpts.ToArray());
                }
            }
            // Displacement (primary) polyline, breaking on invalid samples.
            using (Pen pp = new Pen(theme.Primary, 1.7f))
            {
                pp.LineJoin = LineJoin.Round; pp.StartCap = LineCap.Round; pp.EndCap = LineCap.Round;
                if (n == 1)
                {
                    if (sparkline[0].PositionValid)
                    {
                        float y1 = plot.Bottom - Math.Max(0f, Math.Min(1f, sparkline[0].Position / span)) * plot.Height;
                        g.DrawLine(pp, plot.X, y1, plot.Right, y1);
                    }
                }
                else
                {
                    List<PointF> pts = new List<PointF>();
                    for (int i = 0; i < n; i++)
                    {
                        if (!sparkline[i].PositionValid)
                        {
                            if (pts.Count >= 2) g.DrawLines(pp, pts.ToArray());
                            pts.Clear(); continue;
                        }
                        float y = plot.Bottom - Math.Max(0f, Math.Min(1f, sparkline[i].Position / span)) * plot.Height;
                        pts.Add(new PointF(plot.X + step * i, y));
                    }
                    if (pts.Count >= 2) g.DrawLines(pp, pts.ToArray());
                }
            }
        }

        private void PaintGaugeBlock(Graphics g, RectangleF r)
        {
            Dp.Text(g, "行程进度", UiFonts.Strong, theme.Text, r.X, r.Y, r.Width - 80f, 18f, Dp.LeftMid);
            Dp.Text(g, percentText, UiFonts.MonoValue, theme.Primary, r.X + r.Width - 80f, r.Y, 80f, 18f, Dp.RightMid);
            float trackY = r.Y + 18f + Math.Min(26f, Math.Max(14f, (r.Height - 18f) * 0.38f));
            float trackH = 6f;
            gaugeTrackRect = new RectangleF(r.X + 7f, trackY - trackH / 2f, r.Width - 14f, trackH);
            Dp.FillRound(g, gaugeTrackRect, 3f, theme.Surface);
            decimal span = Math.Max(0.1m, gaugeSpan);
            if (gaugeHasSpan && gaugeValid)
            {
                float f = Math.Max(0f, Math.Min(1f, (float)(gaugePosition / span)));
                if (f > 0.002f)
                    Dp.FillRound(g, new RectangleF(gaugeTrackRect.X, gaugeTrackRect.Y, Math.Max(trackH, gaugeTrackRect.Width * f), gaugeTrackRect.Height), 3f,
                        gaugeInteractive ? theme.Primary : CanvasTheme.Alpha(theme.Primary, 0.55f));
            }
            if (gaugeHasSpan && gaugeTarget >= 0m)
            {
                float tf = Math.Max(0f, Math.Min(1f, (float)(gaugeTarget / span)));
                float tx = gaugeTrackRect.X + gaugeTrackRect.Width * tf;
                Dp.Line(g, theme.Muted, tx, trackY - 8f, tx, trackY + 8f, 1.6f);
            }
            if (gaugeHasSpan && gaugeValid)
            {
                float pf = Math.Max(0f, Math.Min(1f, (float)(gaugePosition / span)));
                float px = gaugeTrackRect.X + gaugeTrackRect.Width * pf;
                using (Brush b = new SolidBrush(gaugeInteractive ? theme.Primary : theme.Disabled)) g.FillEllipse(b, px - 6f, trackY - 6f, 12f, 12f);
                using (Brush b = new SolidBrush(theme.Panel)) g.FillEllipse(b, px - 2.2f, trackY - 2.2f, 4.4f, 4.4f);
            }
            Dp.Text(g, "0.00 mm", UiFonts.GaugeLabel, theme.Muted, new RectangleF(gaugeTrackRect.X, trackY + 10f, 70f, 16f), Dp.LeftMid);
            Dp.Text(g, gaugeHasSpan ? Mm(gaugeSpan) + " mm" : "— mm", UiFonts.GaugeLabel, theme.Muted, new RectangleF(gaugeTrackRect.Right - 70f, trackY + 10f, 70f, 16f), Dp.RightMid);
            gaugeHitRect = new RectangleF(gaugeTrackRect.X - 8f, trackY - 14f, gaugeTrackRect.Width + 16f, 42f);
            if (gaugeInteractive && gaugeHasSpan && gaugeValid && !confirmationActive)
            {
                AddRegion("gaugeDrag", gaugeHitRect, null, delegate { dragKind = "gauge"; UpdateGaugeFromLogical(mouseLogical.X); }, null, false);
            }
        }

        // ---------------- Footer / toast / popup ----------------
        private void PaintFooter(Graphics g)
        {
            Dp.Line(g, CanvasTheme.Alpha(theme.Line, 0.75f), 0f, footerRect.Y, winW, footerRect.Y, 1f);
            float cy = footerRect.Y + footerRect.Height / 2f;
            float x = 22f;
            Dp.Text(g, serialSummaryText, UiFonts.MonoSmall, theme.Muted, x, footerRect.Y, 158f, footerRect.Height, Dp.LeftMidEllipsis);
            float trafficW = String.IsNullOrEmpty(trafficText) ? 0f : 122f;
            RectangleF sessionPill = new RectangleF(winW - 20f - 121f, footerRect.Y + 5f, 121f, footerRect.Height - 10f);
            Dp.Round(g, sessionPill, 999f, theme.Surface, Color.Transparent, 1f);
            Dp.Text(g, sessionBadgeText, UiFonts.Small, theme.Muted, sessionPill, Dp.CenterMidEllipsis);
            if (trafficW > 0f)
                Dp.Text(g, trafficText, UiFonts.MonoSmall, theme.Muted, sessionPill.X - 10f - trafficW, footerRect.Y, trafficW, footerRect.Height, Dp.RightMidEllipsis);
            float fbX = x + 158f + 10f;
            float fbRight = (trafficW > 0f ? sessionPill.X - 10f - trafficW : sessionPill.X) - 10f;
            Dp.Text(g, feedbackText, UiFonts.Small, feedbackColor, new RectangleF(fbX, footerRect.Y, Math.Max(20f, fbRight - fbX), footerRect.Height), Dp.LeftMidEllipsis);
        }

        private void PaintToast(Graphics g)
        {
            if (toastText.Length == 0 || DateTime.UtcNow >= toastUntil) return;
            SizeF ts = Dp.Measure(g, toastText, UiFonts.Small);
            float maxW = winW - 80f;
            float w = Math.Min(maxW, ts.Width + (toastError ? 46f : 32f));
            float h = 34f;
            float x = (winW - w) / 2f;
            float y = winH - FooterH - 12f - h;
            Color fill = theme.IsLight ? Color.FromArgb(0x20, 0x21, 0x24) : Color.FromArgb(0x3c, 0x40, 0x43);
            Color ink = Color.FromArgb(0xf1, 0xf3, 0xf4);
            Dp.Round(g, new RectangleF(x, y + 3f, w, h), 12f, Color.FromArgb(35, 0, 0, 0), Color.Transparent, 1f);
            Dp.Round(g, new RectangleF(x, y, w, h), 12f, fill, CanvasTheme.Alpha(Color.White, 0.12f), 1f);
            float tx = x + 14f;
            if (toastError)
            {
                using (Brush b = new SolidBrush(theme.DangerText)) g.FillEllipse(b, tx, y + h / 2f - 3f, 6f, 6f);
                tx += 13f;
            }
            Dp.Text(g, toastText, UiFonts.Small, ink, new RectangleF(tx, y, w - (tx - x) - 12f, h), Dp.LeftMidEllipsis);
        }

        private void PaintPopup(Graphics g)
        {
            List<KeyValuePair<string, int>> items = new List<KeyValuePair<string, int>>();
            BuildPopupItems(items);
            float w = Math.Max(portPickerRect.Width, 226f);
            float h = 12f;
            for (int i = 0; i < items.Count; i++) h += items[i].Value == -2 ? 9f : 32f;
            float x = Math.Min(portPickerRect.X, winW - 14f - w);
            if (x < 10f) x = 10f;
            float y = Math.Min(portPickerRect.Bottom + 6f, winH - h - 8f);
            popupRect = new RectangleF(x, y, w, h);
            Dp.Round(g, new RectangleF(x, y + 4f, w, h), 14f, Color.FromArgb(50, 0, 0, 0), Color.Transparent, 1f);
            Dp.Round(g, popupRect, 14f, theme.Surface, theme.Line, 1f);
            float rowY = y + 6f;
            for (int i = 0; i < items.Count; i++)
            {
                KeyValuePair<string, int> item = items[i];
                if (item.Value == -2)
                {
                    Dp.Line(g, theme.Line, x + 8f, rowY + 4f, x + w - 8f, rowY + 4f, 1f);
                    rowY += 9f; continue;
                }
                RectangleF ir = new RectangleF(x + 4f, rowY, w - 8f, 32f);
                bool disabled = item.Value == -1;
                string rid = "popup" + i;
                bool isSelected = item.Value >= 0 ? (!demo && item.Value == selectedPortIndex) : item.Value == -3;
                if (!disabled && hoverId == rid) Dp.FillRound(g, ir, 9f, theme.ControlHover);
                if (isSelected) Dp.Icon(g, "check", x + 11f, rowY + 8f, 15f, theme.Primary);
                Dp.Text(g, item.Key, UiFonts.Body, disabled ? theme.Disabled : theme.Text,
                    new RectangleF(x + (isSelected ? 32f : 14f), rowY, w - (isSelected ? 44f : 24f), 32f), Dp.LeftMidEllipsis);
                if (!disabled)
                {
                    int code = item.Value;
                    AddRegion(rid, ir, delegate { ClickPopupItem(code); });
                }
                rowY += 32f;
            }
        }
    }
}
