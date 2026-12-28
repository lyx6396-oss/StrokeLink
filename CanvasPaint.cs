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
            if (confirmationActive && confirmationOverwriteActive) PaintOverwriteModal(g);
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
                case BtnTone.SoftPrimary:
                    // 参数页“应用 (临时生效)”柔和填充态：浅色 #E8F0FE + #1A73E8；深色 16% 主题蓝 + #8AB4F8。
                    fill = theme.IsLight ? Color.FromArgb(0xE8, 0xF0, 0xFE) : CanvasTheme.Blend(theme.Panel, theme.Primary, 0.16f);
                    ink = theme.IsLight ? Color.FromArgb(0x1A, 0x73, 0xE8) : theme.Primary;
                    line = Color.Transparent; break;
                case BtnTone.Danger: fill = theme.Danger; ink = Color.White; line = Color.Transparent; break;
                case BtnTone.Stop: fill = theme.Danger; ink = Color.White; line = Color.Transparent; break;
                case BtnTone.WindowClose: fill = Color.Transparent; ink = theme.Muted; line = Color.Transparent; break;
                case BtnTone.Outline: fill = Color.Transparent; ink = theme.Text; line = theme.ControlLine; break;
                case BtnTone.EndpointCapsule:
                    // 浅色端点卡片内的“采集”胶囊：纯白底 + #DADCE0 描边，悬停 #F1F3F4。
                    fill = theme.IsLight ? Color.FromArgb(0xFF, 0xFF, 0xFF) : Color.Transparent;
                    ink = theme.Text;
                    line = theme.IsLight ? Color.FromArgb(0xDA, 0xDC, 0xE0) : theme.ControlLine; break;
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

        private float HoverMix(string id)
        {
            if (String.IsNullOrEmpty(id)) return 0f;
            // 减少动态效果或快照渲染时直接呈现最终 Hover 色，不放大按钮几何。
            if (!motionEnabled) return hoverId == id ? 1f : 0f;
            return HoverAmount(id);
        }

        private Color HoverLineColor(Color line)
        {
            Color target = theme.IsLight ? Color.FromArgb(0x20, 0x21, 0x24) : Color.White;
            return CanvasTheme.Blend(line, target, 0.22f);
        }

        private GraphicsState ApplyButtonScale(Graphics g, RectangleF r, float scale)
        {
            if (Math.Abs(scale - 1f) < 0.0001f) return null;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            GraphicsState state = g.Save();
            g.TranslateTransform(cx, cy);
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(-cx, -cy);
            return state;
        }

        private GraphicsState BeginButtonTransform(Graphics g, string id, RectangleF r, bool active, float hoverScale)
        {
            if (!active || String.IsNullOrEmpty(id)) return null;
            float hoverMix = HoverMix(id);
            float pressMix = PressAmount(id);
            float scale = (1f + (hoverScale - 1f) * hoverMix) * (1f - 0.02f * pressMix);
            return ApplyButtonScale(g, r, scale);
        }

        private GraphicsState BeginButtonPress(Graphics g, string id, RectangleF r, bool active)
        {
            if (String.IsNullOrEmpty(id)) return null;
            // 兼容缩放检查入口：active=true 表示按下态（在悬停基础上再乘 0.98）；active=false 时仅呈现当前 Hover 放大。
            float hoverMix = HoverMix(id);
            float scale = 1f + 0.028f * hoverMix;
            if (active) scale *= 0.98f;
            if (scale > 1.0001f && hoverMix <= 0f) scale = 1f;
            return ApplyButtonScale(g, r, scale);
        }

        private static Color ScaleAlpha(Color c, float factor)
        {
            factor = Math.Max(0f, Math.Min(1f, factor));
            return Color.FromArgb((int)Math.Round(c.A * factor), c.R, c.G, c.B);
        }

        private void DrawButton(Graphics g, string id, RectangleF r, string text, string icon, BtnTone tone, bool enabled, Action onClick,
            float radius = 14f, Font font = null, bool stack = false, Action onDown = null, bool selected = false, Color? iconColor = null, Color? backdrop = null,
            bool hold = false, bool alignLeft = false)
        {
            Font f = font ?? UiFonts.SmallBold;
            Color bg = backdrop ?? theme.Panel;
            Color fill, ink, line;
            StyleButton(tone, selected, enabled, bg, out fill, out ink, out line);
            bool clickable = enabled && (onClick != null || onDown != null);
            bool press = clickable && pressedId == id && pressedId.Length > 0;
            Color hoverFill = fill, hoverInk = ink, hoverLine = line.A > 0 ? HoverLineColor(line) : line;
            if (clickable)
            {
                if (tone == BtnTone.Primary) hoverFill = theme.PrimaryHover;
                else if (tone == BtnTone.SoftPrimary) hoverFill = theme.IsLight ? Color.FromArgb(0xD2, 0xE3, 0xFC) : CanvasTheme.Blend(theme.Panel, theme.Primary, 0.24f);
                else if (tone == BtnTone.Danger || tone == BtnTone.Stop) hoverFill = theme.DangerHover;
                else if (tone == BtnTone.WindowClose) { hoverFill = theme.Danger; hoverInk = Color.White; }
                else if (tone == BtnTone.PrimaryOutline) { hoverFill = theme.AccentSoft; }
                else if (tone == BtnTone.DangerOutline) { hoverFill = theme.DangerTint; }
                else if (tone == BtnTone.Inactive) { hoverFill = CanvasTheme.Blend(bg, theme.ControlHover, 0.55f); hoverInk = theme.Text; hoverLine = CanvasTheme.Blend(bg, theme.ControlLine, 0.75f); }
                else if (tone == BtnTone.Outline) { hoverFill = theme.ControlHover; }
                else if (tone == BtnTone.EndpointCapsule) { hoverFill = theme.IsLight ? Color.FromArgb(0xF1, 0xF3, 0xF4) : theme.ControlHover; hoverLine = line; }
                else if (tone == BtnTone.Neutral) { hoverFill = theme.ControlHover; }
                else if (tone == BtnTone.Quiet || tone == BtnTone.Placeholder) { hoverFill = theme.ControlHover; hoverInk = theme.Text; }
                else if (tone == BtnTone.Tab && !selected) { hoverFill = theme.ControlHover; hoverInk = theme.Text; }
            }
            float mix = clickable ? HoverMix(id) : 0f;
            if (mix > 0f)
            {
                fill = CanvasTheme.Blend(fill, hoverFill, mix);
                ink = CanvasTheme.Blend(ink, hoverInk, mix);
                if (line.A > 0 || hoverLine.A > 0) line = CanvasTheme.Blend(line, hoverLine, mix);
            }
            if (press) fill = fill.A == 0 ? CanvasTheme.Blend(bg, theme.ControlHover, 0.65f) : CanvasTheme.Blend(fill, Color.Black, 0.14f);
            // Hover 平滑放大至 1.028f（小图标按钮另用 1.08f），Pressed 平滑缩至 0.98f，均围绕自身中心。
            GraphicsState pressState = BeginButtonTransform(g, id, r, clickable, 1.028f);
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
            if (pressState != null) g.Restore(pressState);
            if (clickable)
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
            float portW = 120f;
            portPickerRect = new RectangleF(refreshR.X - 6f - portW, btnY, portW, btnH);

            // Port picker (custom drawing with trailing chevron)
            Color pFill, pInk, pLine;
            StyleButton(BtnTone.Neutral, false, portEnabled, theme.Window, out pFill, out pInk, out pLine);
            float portMix = portEnabled ? HoverMix("portPicker") : 0f;
            if (portMix > 0f)
            {
                pFill = CanvasTheme.Blend(pFill, theme.ControlHover, portMix);
                if (pLine.A > 0) pLine = CanvasTheme.Blend(pLine, HoverLineColor(pLine), portMix);
            }
            bool portPress = portEnabled && pressedId == "portPicker" && !String.IsNullOrEmpty(pressedId);
            if (portPress) pFill = CanvasTheme.Blend(pFill, Color.Black, 0.10f);
            GraphicsState portPressState = BeginButtonTransform(g, "portPicker", portPickerRect, portEnabled, 1.028f);
            Dp.Round(g, portPickerRect, 14f, pFill, pLine, 1f);
            Dp.Text(g, demo ? "离线演示" : SelectedPortName ?? "选择串口", UiFonts.SmallBold, portEnabled ? theme.Text : theme.Disabled,
                new RectangleF(portPickerRect.X + 12f, portPickerRect.Y, portPickerRect.Width - 34f, portPickerRect.Height), Dp.LeftMidEllipsis);
            Dp.Icon(g, "chevron", portPickerRect.Right - 23f, portPickerRect.Y + (btnH - 13f) / 2f, 13f, portEnabled ? theme.Muted : theme.Disabled);
            if (portPressState != null) g.Restore(portPressState);
            if (portEnabled) AddRegion("portPicker", portPickerRect, OpenPorts);
            headerInteractiveRects.Add(portPickerRect);

            DrawButton(g, "refresh", refreshR, "", "refresh", BtnTone.Neutral, refreshEnabled, RefreshPorts, 14f, UiFonts.SmallBold, false, null, false, null, theme.Window);
            headerInteractiveRects.Add(refreshR);
            DrawButton(g, "connect", connectR, connectText, "plug", BtnTone.Neutral, connectEnabled, ToggleConnection, 14f, UiFonts.SmallBold, false, null, false, null, theme.Window);
            headerInteractiveRects.Add(connectR);
            DrawButton(g, "stop", stopR, "急停  Esc", "stop", BtnTone.Stop, stopEnabled, EmergencyStop, 999f, UiFonts.SmallBold, false, null, false, null, theme.Window);
            headerInteractiveRects.Add(stopR);
            Color themeIcon = theme.IsLight ? theme.Muted : theme.Warning;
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
            SyncClearFaultAnimation();
            float clearW = 100f, clearH = 26f;
            clearFaultRect = RectangleF.Empty;
            bool showClearFault = Connected && device != null && device.Fault != "NONE" && !clearFaultHidden;
            if (showClearFault && clearFaultAlpha > 0.001f)
            {
                float clearX = qX - 8f - clearW + clearFaultOffsetX;
                RectangleF clearRect = new RectangleF(clearX, y + 2f, clearW, clearH);
                clearFaultRect = clearRect;
                PaintClearFaultButton(g, clearRect, clearFaultEnabled, clearFaultAlpha);
            }

            float divY = y + 35f;
            Dp.Line(g, theme.Line, inner.X, divY, inner.Right, divY, 1f);

            // 纵向弹性排版：收紧上方“实时行程 → 主数字/波形 → 四格读数舱”的间距，
            // 把行程进度轨道锚定在左卡片高度约 49% 的黄金腰线位置，作为监测区与运动控制区的视觉分界；
            // 剩余呼吸留白分配给进度条与运动控制之间以及底部内边距。
            float posH = 78f, statsH = 68f, progressH = 64f;
            float gap5 = 8f, gap6 = 10f, gap7 = 10f;
            float gaugeTrackInBlock = 18f + Math.Min(26f, Math.Max(14f, (progressH - 18f) * 0.38f));
            float desiredTrackY = card.Y + card.Height * 0.49f;
            float gaugeTop = desiredTrackY - gaugeTrackInBlock;
            float minGaugeTop = divY + 10f + posH + 10f + statsH + 10f;
            if (gaugeTop < minGaugeTop) gaugeTop = minGaugeTop;
            float upperGap = Math.Max(10f, (gaugeTop - divY - posH - statsH) / 3f);
            float rowY = divY + upperGap;
            RectangleF posRow = new RectangleF(inner.X, rowY, inner.Width, posH);
            PaintPositionRow(g, posRow, inner);
            rowY = posRow.Bottom + upperGap;

            // 一体式内凹读数舱：外边缘与下方 4 列网格严格对齐，内部 4 等分。
            RectangleF statsDock = new RectangleF(inner.X, rowY, inner.Width, statsH);
            PaintStatsDock(g, statsDock);
            rowY = statsDock.Bottom + upperGap;

            PaintGaugeBlock(g, new RectangleF(inner.X, rowY, inner.Width, progressH));
            float gaugeBottom = rowY + progressH;
            float motionH = 22f + gap5 + 48f + gap6 + 48f + gap7 + 28f;
            float lowerAvail = Math.Max(0f, inner.Bottom - gaugeBottom);
            float lowerRemain = Math.Max(0f, lowerAvail - motionH);
            float lowerGap = Math.Max(14f, lowerRemain * 0.42f);
            rowY = gaugeBottom + lowerGap;

            // Motion block: all rows share the same 4-column math grid.
            Dp.Text(g, "运动控制", UiFonts.Strong, theme.Text, inner.X, rowY, inner.Width, 22f, Dp.LeftMid);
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
        }

        private void PaintClearFaultButton(Graphics g, RectangleF r, bool enabled, float alpha)
        {
            bool clickable = enabled && !clearFaultFadeActive;
            float mix = clickable ? HoverMix("clearFault") : 0f;
            bool press = clickable && pressedId == "clearFault";
            Color fill = theme.DangerTint;
            Color border = CanvasTheme.Alpha(theme.Danger, theme.IsLight ? 0.55f : 0.72f);
            Color ink = theme.DangerText;
            Color hoverFill = theme.IsLight ? CanvasTheme.Blend(theme.DangerTint, theme.Danger, 0.10f) : CanvasTheme.Blend(theme.DangerTint, theme.Danger, 0.20f);
            Color hoverBorder = theme.Danger;
            Color hoverInk = theme.IsLight ? theme.DangerText : Color.FromArgb(0xFF, 0xD7, 0xD5);
            if (mix > 0f)
            {
                fill = CanvasTheme.Blend(fill, hoverFill, mix);
                border = CanvasTheme.Blend(border, hoverBorder, mix);
                ink = CanvasTheme.Blend(ink, hoverInk, mix);
            }
            if (press) fill = CanvasTheme.Blend(fill, Color.Black, 0.10f);
            float paintAlpha = (!enabled && !clearFaultFadeActive) ? alpha * 0.55f : alpha;
            fill = ScaleAlpha(fill, paintAlpha);
            border = ScaleAlpha(border, paintAlpha);
            ink = ScaleAlpha(ink, paintAlpha);
            GraphicsState pressState = BeginButtonTransform(g, "clearFault", r, clickable, 1.028f);
            Dp.Round(g, r, r.Height / 2f, fill, border, 1f);
            float iconSize = 14f, pad = 10f;
            Dp.Icon(g, "shield", r.X + pad, r.Y + (r.Height - iconSize) / 2f, iconSize, ink);
            Dp.Text(g, "清除故障", UiFonts.SmallBold, ink, new RectangleF(r.X + pad + iconSize + 4f, r.Y, r.Width - pad * 2f - iconSize - 4f, r.Height), Dp.CenterMidEllipsis);
            if (pressState != null) g.Restore(pressState);
            if (clickable && alpha >= 0.999f) AddRegion("clearFault", r, ClearFaultNow, null, null, false);
        }

        private void PaintStatsDock(Graphics g, RectangleF dock)
        {
            statsDockRect = dock;
            currentBarRect = RectangleF.Empty;
            currentBarColor = Color.Transparent;
            currentBarRatio = 0f;
            Color dockFill = theme.IsLight ? Color.FromArgb(0xF8, 0xF9, 0xFA) : Color.FromArgb(0x20, 0x21, 0x24);
            Color dockBorder = theme.IsLight ? Color.FromArgb(0xDA, 0xDC, 0xE0) : Color.FromArgb(0x3C, 0x40, 0x43);
            Dp.Round(g, dock, 16f, dockFill, dockBorder, 1f);
            float cellW = dock.Width / 4f;
            Color divider = CanvasTheme.Alpha(dockBorder, 0.9f);
            float divTop = dock.Y + dock.Height * 0.22f, divBottom = dock.Y + dock.Height * 0.78f;
            for (int i = 1; i < 4; i++)
                Dp.Line(g, divider, dock.X + cellW * i, divTop, dock.X + cellW * i, divBottom, 1f);

            string[] titles = { "目标位置", "距目标", "ADC", "电流" };
            string[] values = { targetStatText, errorStatText, rawStatText, currentStatText };
            Color[] dots =
            {
                Color.FromArgb(0x8A, 0xB4, 0xF8),
                Color.FromArgb(0x8A, 0xB4, 0xF8),
                theme.IsLight ? Color.FromArgb(0x9A, 0xA0, 0xA6) : Color.FromArgb(0xBD, 0xC1, 0xC6),
                theme.IsLight ? Color.FromArgb(0x13, 0x73, 0x33) : Color.FromArgb(0x81, 0xC9, 0x95)
            };
            for (int i = 0; i < 4; i++)
            {
                RectangleF cell = new RectangleF(dock.X + cellW * i, dock.Y, cellW, dock.Height);
                float padX = 12f, labelY = cell.Y + 8f, labelH = 17f, dotSize = 4f;
                using (Brush dotBrush = new SolidBrush(dots[i])) g.FillEllipse(dotBrush, cell.X + padX, labelY + (labelH - dotSize) / 2f, dotSize, dotSize);
                Dp.Text(g, titles[i], UiFonts.StatLabel, theme.Muted, new RectangleF(cell.X + padX + dotSize + 6f, labelY, Math.Max(10f, cell.Width - padX * 2f - dotSize - 6f), labelH), Dp.LeftMidEllipsis);

                string valueText, unitText; bool hasValue;
                ParseStatValue(values[i], out valueText, out unitText, out hasValue);
                float baselineY = cell.Y + 49f;
                if (!hasValue)
                {
                    DrawBaselineText(g, "--", UiFonts.StatValue, theme.Disabled, cell.X + padX, baselineY);
                }
                else
                {
                    DrawBaselineText(g, valueText, UiFonts.StatValue, theme.Text, cell.X + padX, baselineY);
                    if (unitText.Length > 0)
                    {
                        float valueW = Dp.Measure(g, valueText, UiFonts.StatValue).Width;
                        DrawBaselineText(g, unitText, UiFonts.StatUnit, theme.Muted, cell.X + padX + valueW + 4f, baselineY);
                    }
                }

                if (i == 3)
                {
                    float barX = cell.X + padX, barW = Math.Max(0f, cell.Width - padX * 2f), barH = 2f, barY = dock.Bottom - 8f;
                    RectangleF track = new RectangleF(barX, barY, barW, barH);
                    currentBarRect = track;
                    Dp.FillRound(g, track, 1f, CanvasTheme.Alpha(dockBorder, 0.75f));
                    int current = device != null ? device.Current : -1;
                    int limit = device != null ? device.Limit : 0;
                    if (current >= 0 && limit > 0)
                    {
                        float ratio = Math.Max(0f, Math.Min(1f, (float)current / limit));
                        bool over = (limit > 0 && current >= limit) || (device != null && device.Fault == "OVERCURRENT");
                        Color barColor = over ? theme.Danger : ratio > 0.75f ? theme.Warning : theme.Success;
                        currentBarRatio = ratio;
                        currentBarColor = barColor;
                        if (ratio > 0f)
                            Dp.FillRound(g, new RectangleF(barX, barY, Math.Max(barH, barW * ratio), barH), 1f, barColor);
                    }
                }
            }
        }

        private static void ParseStatValue(string display, out string value, out string unit, out bool hasValue)
        {
            value = ""; unit = ""; hasValue = false;
            string s = (display ?? "").Trim();
            if (s.Length == 0 || s.StartsWith("—", StringComparison.Ordinal)) return;
            if (s.EndsWith(" mm", StringComparison.Ordinal)) { value = s.Substring(0, s.Length - 3); unit = "mm"; }
            else if (s.EndsWith(" mA", StringComparison.Ordinal)) { value = s.Substring(0, s.Length - 3); unit = "mA"; }
            else value = s;
            value = value.Trim();
            hasValue = value.Length > 0;
        }

        private static void DrawBaselineText(Graphics g, string text, Font font, Color color, float x, float baselineY)
        {
            if (String.IsNullOrEmpty(text)) return;
            FontFamily family = font.FontFamily;
            float ascent = font.SizeInPoints * g.DpiY / 72f * family.GetCellAscent(font.Style) / family.GetEmHeight(font.Style);
            using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                format.Alignment = StringAlignment.Near;
                format.LineAlignment = StringAlignment.Near;
                using (Brush brush = new SolidBrush(color))
                    g.DrawString(text, font, brush, new PointF(x, baselineY - ascent), format);
            }
        }

        private void PaintPositionRow(Graphics g, RectangleF row, RectangleF inner)
        {
            float leftW = Math.Max(204f, row.Width * 0.35f);
            // 主行程大数字按数字字形高度居中，与右侧波形图框的几何中心严格对齐（不再受字体 descender 影响整体偏下）。
            SizeF vs = Dp.Measure(g, positionValueText, UiFonts.Position);
            float rowCenterY = row.Y + row.Height / 2f;
            float emPx = UiFonts.Position.SizeInPoints * g.DpiY / 72f;
            float baselineY = rowCenterY + emPx * 0.35f;
            DrawBaselineText(g, positionValueText, UiFonts.Position, theme.Text, row.X - 2f, baselineY);
            float unitX = row.X + Math.Min(leftW - 34f, vs.Width + 6f);
            DrawBaselineText(g, "mm", UiFonts.PositionUnit, theme.Muted, unitX, baselineY);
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

        private void PaintCalibrationRolePopup(Graphics g)
        {
            if (device == null || rolePopupRow < 0 || rolePopupRow >= points.Count || calSoftDeleted.Contains(points[rolePopupRow]))
            {
                ClosePopup();
                return;
            }
            CalibrationPoint pt = points[rolePopupRow];
            int currentRole = pt.Position == 0 ? 0 : (pt.Position == device.Span ? 2 : 1);
            string[] labels =
            {
                "缩回端  0.00 mm",
                "中间点  自定义位置",
                "伸出端  " + FmtCalMm(device.Span) + " mm"
            };
            float w = 178f;
            float itemH = 31f;
            float h = 10f + labels.Length * itemH;
            float x = Math.Max(10f, Math.Min(rolePopupAnchor.X, winW - 14f - w));
            float y = rolePopupAnchor.Bottom + 4f;
            if (y + h > winH - 10f) y = Math.Max(10f, rolePopupAnchor.Y - h - 4f);
            popupRect = new RectangleF(x, y, w, h);
            Dp.Round(g, new RectangleF(x, y + 4f, w, h), 13f, Color.FromArgb(52, 0, 0, 0), Color.Transparent, 1f);
            Dp.Round(g, popupRect, 13f, theme.Surface, theme.Line, 1f);
            int targetRow = rolePopupRow;
            for (int i = 0; i < labels.Length; i++)
            {
                int roleChoice = i;
                RectangleF ir = new RectangleF(x + 4f, y + 5f + i * itemH, w - 8f, itemH);
                string rid = "popupRole" + i;
                bool selected = i == currentRole;
                if (hoverId == rid) Dp.FillRound(g, ir, 8f, theme.ControlHover);
                if (selected) Dp.Icon(g, "check", x + 10f, ir.Y + (itemH - 14f) / 2f, 14f, theme.Primary);
                Dp.Text(g, labels[i], UiFonts.Small, selected ? theme.Primary : theme.Text,
                    new RectangleF(x + 29f, ir.Y, w - 38f, itemH), Dp.LeftMidEllipsis);
                AddRegion(rid, ir, delegate { ApplyCalibrationPointRole(targetRow, roleChoice); });
            }
        }

        private void PaintPopup(Graphics g)
        {
            if (popupKind == "calRole") { PaintCalibrationRolePopup(g); return; }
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
