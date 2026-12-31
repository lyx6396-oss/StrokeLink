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
                // 排除内缩 1.5px 的窗口内部不透明区：零像素差异下将 7 层阴影软件填充耗时从 ~12.6ms 降至 ~2.8ms。
                GraphicsState shState = g.Save();
                using (GraphicsPath inset = Dp.Shape(new RectangleF(2f, 2f, winW - 4f, winH - 4f), Math.Max(0f, radius - 1.5f)))
                {
                    g.SetClip(inset, CombineMode.Exclude);
                    for (int i = 7; i >= 1; i--)
                    {
                        float grow = i * 0.9f;
                        int alpha = Math.Max(0, 30 - i * 3);
                        using (GraphicsPath sp = Dp.Shape(new RectangleF(-grow, -grow + 3.2f, winW + grow * 2f, winH + grow * 2f), radius + grow))
                        using (Brush sb = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0))) g.FillPath(sb, sp);
                    }
                }
                g.Restore(shState);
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
            else if (confirmationActive && confirmationClearModalActive) PaintClearCalibrationModal(g);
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
                case BtnTone.SoftDanger:
                    // 与顶栏“设备标定”蓝色透镜同级质感的红色半透明透镜态（无生硬单线红框）：
                    fill = theme.IsLight ? Color.FromArgb(0xFC, 0xE8, 0xE6) : CanvasTheme.Blend(theme.Panel, theme.Danger, 0.22f);
                    ink = theme.DangerText;
                    line = CanvasTheme.Alpha(theme.DangerText, theme.IsLight ? 0.14f : 0.16f); break;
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
                else if (tone == BtnTone.SoftDanger) { hoverFill = theme.IsLight ? Color.FromArgb(0xFA, 0xD2, 0xCF) : CanvasTheme.Blend(theme.Panel, theme.Danger, 0.34f); hoverLine = CanvasTheme.Alpha(theme.DangerText, 0.32f); }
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

            // Header row: title, clear-fault button, optional warning capsule (only when feedback invalid), motion / fault state.
            Dp.Text(g, "实时行程", UiFonts.Title, theme.Text, inner.X, y, 140f, 30f, Dp.LeftMid);
            float right = inner.Right;
            float stateMid = y + 15f;
            bool hasFaultState = Fresh && device != null && device.Fault != "NONE";
            faultStatusPillRect = RectangleF.Empty;
            float stateX;
            if (hasFaultState)
            {
                SizeF fs = Dp.Measure(g, stateText, UiFonts.SmallBold);
                float pillH = 26f;
                float pillW = Math.Min(210f, Math.Max(118f, fs.Width + 28f));
                stateX = right - pillW;
                RectangleF faultPill = new RectangleF(stateX, stateMid - pillH / 2f, pillW, pillH);
                faultStatusPillRect = faultPill;
                Dp.Round(g, faultPill, pillH / 2f, theme.DangerTint, Color.Transparent, 1f);
                using (Brush dot = new SolidBrush(theme.Danger)) g.FillEllipse(dot, faultPill.X + 10f, stateMid - 3f, 6f, 6f);
                Dp.Text(g, stateText, UiFonts.SmallBold, theme.DangerText, new RectangleF(faultPill.X + 21f, faultPill.Y, faultPill.Width - 28f, pillH), Dp.LeftMidEllipsis);
            }
            else
            {
                float stateW = Math.Min(200f, Math.Max(58f, Dp.Measure(g, stateText, UiFonts.SmallBold).Width + 18f));
                stateX = right - stateW;
                using (Brush dot = new SolidBrush(stateColor)) g.FillEllipse(dot, stateX, stateMid - 3f, 6f, 6f);
                Dp.Text(g, stateText, UiFonts.SmallBold, stateColor, new RectangleF(stateX + 11f, y, stateW - 11f, 30f), Dp.LeftMidEllipsis);
            }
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
            float posH = 78f, statsH = 74f, progressH = 64f;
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
            PaintJogPaddle(g, "jogRetract", jogL, false, jogRetractEnabled,
                delegate
                {
                    if (jogLocked) { UnlockJog(); return; }
                    BeginJog("JOG RETRACT");
                    if (jogCommand != null)
                    {
                        jogHeld = true; jogDraggingId = "jogRetract"; jogDragStartX = mouseLogical.X; jogSlideProgress = 0f;
                    }
                });
            PaintJogPaddle(g, "jogExtend", jogR, true, jogExtendEnabled,
                delegate
                {
                    if (jogLocked) { UnlockJog(); return; }
                    BeginJog("JOG EXTEND");
                    if (jogCommand != null)
                    {
                        jogHeld = true; jogDraggingId = "jogExtend"; jogDragStartX = mouseLogical.X; jogSlideProgress = 0f;
                    }
                });
            rowY += 48f + gap6;

            targetFieldRect = GridCell(inner, gap, rowY, 48f, 0, 2);
            moveButtonRect = GridCell(inner, gap, rowY, 48f, 2, 2);
            DrawField(g, "target", targetFieldRect, targetBox, FieldEditable("target"), "目标位置", targetError, 12f);
            DrawButton(g, "move", moveButtonRect, moveText, "target", BtnTone.Primary, moveEnabled, MoveToTarget, 14f, UiFonts.Strong, false, null, false, null, theme.Panel);
            rowY += 48f + gap7;

            RectangleF presetLabel = GridCell(inner, gap, rowY, 28f, 0, 1);
            Dp.Text(g, "快捷点位", UiFonts.Strong, theme.Text, presetLabel, Dp.LeftMid);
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

        // ---------------- 4-Module Independent Arcade Scoreboard HUD (四模块独立电玩像素计分屏仪表盘) ----------------
        private static void GetMicroGlyph3x5(char c, out int cols, out byte[] rows)
        {
            switch (c)
            {
                case '0': cols = 3; rows = new byte[] { 0x7, 0x5, 0x5, 0x5, 0x7 }; return;
                case '1': cols = 3; rows = new byte[] { 0x2, 0x6, 0x2, 0x2, 0x7 }; return;
                case '2': cols = 3; rows = new byte[] { 0x7, 0x1, 0x7, 0x4, 0x7 }; return;
                case '3': cols = 3; rows = new byte[] { 0x7, 0x1, 0x7, 0x1, 0x7 }; return;
                case '4': cols = 3; rows = new byte[] { 0x5, 0x5, 0x7, 0x1, 0x1 }; return;
                case '5': cols = 3; rows = new byte[] { 0x7, 0x4, 0x7, 0x1, 0x7 }; return;
                case '6': cols = 3; rows = new byte[] { 0x7, 0x4, 0x7, 0x5, 0x7 }; return;
                case '7': cols = 3; rows = new byte[] { 0x7, 0x1, 0x2, 0x2, 0x2 }; return;
                case '8': cols = 3; rows = new byte[] { 0x7, 0x5, 0x7, 0x5, 0x7 }; return;
                case '9': cols = 3; rows = new byte[] { 0x7, 0x5, 0x7, 0x1, 0x7 }; return;
                case '%': cols = 5; rows = new byte[] { 0x19, 0x1A, 0x04, 0x0B, 0x13 }; return;
                default:  cols = 3; rows = new byte[] { 0x0, 0x0, 0x7, 0x0, 0x0 }; return;
            }
        }

        private static int MeasureMicroPixelText(string text, int px)
        {
            if (String.IsNullOrEmpty(text)) return 0;
            int totalCols = 0;
            for (int i = 0; i < text.Length; i++)
            {
                int cols; byte[] rows;
                GetMicroGlyph3x5(text[i], out cols, out rows);
                totalCols += cols + (i < text.Length - 1 ? 1 : 0);
            }
            return totalCols * px;
        }

        private static void DrawMicroPixelText(Graphics g, string text, RectangleF box, int px, Color color)
        {
            if (String.IsNullOrEmpty(text)) return;
            int w = MeasureMicroPixelText(text, px);
            int h = 5 * px;
            int startX = (int)Math.Round(box.X + (box.Width - w) / 2f);
            int startY = (int)Math.Round(box.Y + (box.Height - h) / 2f);
            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            using (Brush b = new SolidBrush(color))
            {
                int cx = startX;
                for (int i = 0; i < text.Length; i++)
                {
                    int cols; byte[] rows;
                    GetMicroGlyph3x5(text[i], out cols, out rows);
                    for (int r = 0; r < 5; r++)
                    {
                        byte bits = rows[r];
                        for (int c = 0; c < cols; c++)
                        {
                            if (((bits >> (cols - 1 - c)) & 1) != 0)
                                g.FillRectangle(b, cx + c * px, startY + r * px, px, px);
                        }
                    }
                    cx += (cols + 1) * px;
                }
            }
            g.Restore(st);
        }

        // Draws an authentic 2-step pixel-chamfered cartridge box (zero smooth GDI+ curves — crisp integer pixel steps)
        private static void DrawPixelSteppedBox(Graphics g, RectangleF rect, int step, Color fill, Color border, Color? topBevel, Color? shoulderAccent)
        {
            int x = (int)Math.Round(rect.X), y = (int)Math.Round(rect.Y);
            int w = Math.Max(16, (int)Math.Round(rect.Width)), h = Math.Max(12, (int)Math.Round(rect.Height));
            int s = Math.Max(1, step);
            int c2 = s * 2;

            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Half;

            using (Brush fb = new SolidBrush(fill))
            {
                g.FillRectangle(fb, x + c2, y, w - c2 * 2, h);
                g.FillRectangle(fb, x + s, y + s, w - s * 2, h - s * 2);
                g.FillRectangle(fb, x, y + c2, w, h - c2 * 2);
            }

            if (topBevel.HasValue && topBevel.Value.A > 0)
            {
                using (Brush tb = new SolidBrush(topBevel.Value))
                    g.FillRectangle(tb, x + c2, y + 1, w - c2 * 2, 1);
            }

            if (border.A > 0)
            {
                using (Brush bb = new SolidBrush(border))
                {
                    g.FillRectangle(bb, x + c2, y, w - c2 * 2, 1);
                    g.FillRectangle(bb, x + c2, y + h - 1, w - c2 * 2, 1);
                    g.FillRectangle(bb, x, y + c2, 1, h - c2 * 2);
                    g.FillRectangle(bb, x + w - 1, y + c2, 1, h - c2 * 2);

                    g.FillRectangle(bb, x + s, y + s, s, 1);
                    g.FillRectangle(bb, x + s, y + s, 1, s);

                    g.FillRectangle(bb, x + w - c2, y + s, s, 1);
                    g.FillRectangle(bb, x + w - s - 1, y + s, 1, s);

                    g.FillRectangle(bb, x + s, y + h - s - 1, s, 1);
                    g.FillRectangle(bb, x + s, y + h - c2, 1, s);

                    g.FillRectangle(bb, x + w - c2, y + h - s - 1, s, 1);
                    g.FillRectangle(bb, x + w - s - 1, y + h - c2, 1, s);
                }
            }

            if (shoulderAccent.HasValue && shoulderAccent.Value.A > 0)
            {
                using (Brush ab = new SolidBrush(shoulderAccent.Value))
                using (Brush pb = new SolidBrush(CanvasTheme.Alpha(shoulderAccent.Value, 0.55f)))
                {
                    g.FillRectangle(ab, x + c2 + 4, y, 26, 2);
                    g.FillRectangle(pb, x + c2 + 33, y, 3, 2);
                    g.FillRectangle(pb, x + c2 + 38, y, 3, 2);
                }
            }

            g.Restore(st);
        }

        private static void DrawPixelTopCap(Graphics g, RectangleF card, float capH, int step, Color capFill, Color dividerColor)
        {
            int x = (int)Math.Round(card.X), y = (int)Math.Round(card.Y);
            int w = Math.Max(16, (int)Math.Round(card.Width));
            int h = Math.Max(8, (int)Math.Round(capH));
            int s = Math.Max(1, step), c2 = s * 2;
            GraphicsState st = g.Save();
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            using (Brush fb = new SolidBrush(capFill))
            {
                g.FillRectangle(fb, x + c2, y + 1, w - c2 * 2, s);
                g.FillRectangle(fb, x + s, y + s, w - s * 2, s);
                g.FillRectangle(fb, x + 1, y + c2, w - 2, Math.Max(1, h - c2));
            }
            if (dividerColor.A > 0)
            {
                using (Brush db = new SolidBrush(dividerColor))
                    g.FillRectangle(db, x + 1, y + h, w - 2, 1);
            }
            g.Restore(st);
        }

        private void GetChannelHudState(int idx, out string title, out Color accent, out string badgePct,
            out string valText, out string unitText, out bool hasVal, out float normRatio, out bool isLockedTol, out bool isOver, out bool isFaultChannel)
        {
            bool hasDev = Fresh && device != null;
            int raw = hasDev ? device.Raw : -1;
            int current = device != null ? device.Current : -1;
            int limit = device != null ? device.Limit : 0;
            bool isFault = hasDev && device.Fault != "NONE";
            bool isPosFault = isFault && device.Fault != "OVERCURRENT";
            int effTarget = hasDev ? EffectiveTargetUm(device) : -1;
            bool hasErr = hasDev && device.PositionValid && effTarget >= 0;
            int errUm = hasErr ? (effTarget - device.Position) : 0;
            isLockedTol = !isFault && hasErr && Math.Abs(errUm) <= Math.Max(1, device.Tolerance);
            isOver = false;
            isFaultChannel = false;
            normRatio = 0f;
            badgePct = "";

            if (idx == 0)
            {
                title = "目标位置";
                accent = isPosFault ? theme.Warning : theme.Primary;
                ParseStatValue(targetStatText, out valText, out unitText, out hasVal);
                if (gaugeHasSpan && gaugeTarget >= 0m && gaugeSpan > 0m)
                    normRatio = Math.Max(0f, Math.Min(1f, (float)(gaugeTarget / gaugeSpan)));
            }
            else if (idx == 1)
            {
                title = "距目标";
                ParseStatValue(errorStatText, out valText, out unitText, out hasVal);
                if (isPosFault)
                {
                    accent = theme.Danger;
                    isFaultChannel = true;
                }
                else if (hasErr)
                {
                    if (isLockedTol)
                    {
                        accent = theme.Success;
                    }
                    else
                    {
                        accent = (device.State == "SETTLE")
                            ? theme.Warning
                            : (theme.IsLight ? Color.FromArgb(0x3B, 0x5B, 0xDB) : Color.FromArgb(0x9A, 0xA8, 0xFF));
                    }
                }
                else
                {
                    accent = theme.IsLight ? Color.FromArgb(0x3B, 0x5B, 0xDB) : Color.FromArgb(0x9A, 0xA8, 0xFF);
                }
            }
            else if (idx == 2)
            {
                title = "ADC";
                accent = theme.IsLight ? Color.FromArgb(0x00, 0x7B, 0x83) : Color.FromArgb(0x78, 0xD9, 0xEC);
                ParseStatValue(rawStatText, out valText, out unitText, out hasVal);
                if (raw >= 0 && raw <= 4095)
                    normRatio = raw / 4095f;
            }
            else
            {
                title = "电流";
                ParseStatValue(currentStatText, out valText, out unitText, out hasVal);
                isFaultChannel = device != null && device.Fault == "OVERCURRENT";
                if (current >= 0 && limit > 0)
                {
                    normRatio = Math.Max(0f, Math.Min(1f, (float)current / limit));
                    isOver = current >= limit || isFaultChannel;
                    accent = isOver ? theme.Danger : normRatio > 0.75f ? theme.Warning : theme.Success;
                    badgePct = Math.Min(999, (int)Math.Round((float)current / limit * 100f)).ToString(CultureInfo.InvariantCulture) + "%";
                }
                else if (isFaultChannel)
                {
                    isOver = true;
                    normRatio = 1f;
                    accent = theme.Danger;
                    badgePct = "故障";
                }
                else
                {
                    accent = theme.Success;
                }
            }
        }

        // 1x4 Independent Arcade Scoreboard Split-Screen Modules (无前置图标纯文字顶帽 + 大字数显屏 + 电流专属微像素负载百分比与 2px 进度条)
        private void PaintStatsDock(Graphics g, RectangleF dock)
        {
            statsDockRect = dock;
            currentBarRect = RectangleF.Empty;
            currentBarColor = Color.Transparent;
            currentBarRatio = 0f;

            const float gap = 10f;
            const float capH = 23f;
            Color screenFill = theme.IsLight ? Color.FromArgb(0xFA, 0xFB, 0xFE) : Color.FromArgb(0x16, 0x18, 0x1C);
            Color frameBorder = theme.IsLight ? Color.FromArgb(0xC9, 0xD2, 0xDF) : Color.FromArgb(0x3D, 0x42, 0x4B);

            for (int i = 0; i < 4; i++)
            {
                RectangleF card = GridCell(dock, gap, dock.Y, dock.Height, i, 1);
                string title, badgePct, valText, unitText;
                Color accent; bool hasVal, isLockedTol, isOver, isFaultChannel;
                float normRatio;
                GetChannelHudState(i, out title, out accent, out badgePct, out valText, out unitText, out hasVal,
                    out normRatio, out isLockedTol, out isOver, out isFaultChannel);

                // 1) Recessed OLED/LCD Screen Base + Tinted Pixel Marquee Cap + Crisp 2-Step Pixel Outer Frame
                DrawPixelSteppedBox(g, card, 2, screenFill, Color.Transparent, null, null);
                Color capBase = theme.IsLight ? Color.FromArgb(0xEC, 0xF0, 0xF7) : Color.FromArgb(0x24, 0x27, 0x2E);
                Color capFill = CanvasTheme.Blend(capBase, accent, isFaultChannel ? (theme.IsLight ? 0.22f : 0.30f) : (theme.IsLight ? 0.14f : 0.18f));
                Color capRule = CanvasTheme.Alpha(accent, isFaultChannel ? 0.55f : (theme.IsLight ? 0.25f : 0.30f));
                Color cardBorder = isFaultChannel ? CanvasTheme.Alpha(theme.Danger, theme.IsLight ? 0.65f : 0.72f) : frameBorder;
                DrawPixelTopCap(g, card, capH, 2, capFill, capRule);
                DrawPixelSteppedBox(g, card, 2, Color.Transparent, cardBorder, null, null);

                // 2) Clean Icon-Free Marquee Cap Header: Title flush on left; 3x5 Micro-Pixel % ONLY on Current card
                float padX = 11f;
                float rightReserve = badgePct.Length > 0 ? 34f : (isFaultChannel && i == 1 ? 34f : 0f);
                Dp.Text(g, title, UiFonts.SmallBold, isFaultChannel ? theme.DangerText : (theme.IsLight ? theme.Text : Color.FromArgb(0xDC, 0xE0, 0xE6)),
                    new RectangleF(card.X + padX, card.Y, card.Width - padX * 2f - rightReserve, capH), Dp.LeftMid);

                if (badgePct.Length > 0)
                {
                    int mpw = MeasureMicroPixelText(badgePct, 2);
                    RectangleF mpBox = new RectangleF(card.Right - padX - mpw - 1f, card.Y + 4f, mpw + 2f, 15f);
                    DrawMicroPixelText(g, badgePct, mpBox, 2, accent);
                }
                else if (isFaultChannel && i == 1)
                {
                    Dp.Text(g, "故障", UiFonts.SmallBold, theme.DangerText,
                        new RectangleF(card.Right - padX - 32f, card.Y, 32f, capH), Dp.RightMid);
                }

                // 3) Lower Recessed Screen: Enlarged 18.5pt Solid Readout on a Unified Baseline across all 4 cards
                float screenTop = card.Y + capH + 1f;
                float screenH = card.Bottom - screenTop;
                float screenMidY = screenTop + screenH * 0.5f - 1.2f;

                if (!hasVal)
                {
                    float emPx = UiFonts.HudValue.SizeInPoints * g.DpiY / 72f;
                    DrawBaselineText(g, "--", UiFonts.HudValue, theme.Disabled, card.X + padX, screenMidY + emPx * 0.34f);
                }
                else
                {
                    Font vFont = UiFonts.HudValue; // 18.5pt Consolas Bold
                    float maxTextW = card.Width - padX * 2f + 2f;
                    float uw = unitText.Length > 0 ? (Dp.Measure(g, unitText, UiFonts.StatUnit).Width + 3.5f) : 0f;
                    float vw = Dp.Measure(g, valText, vFont).Width;
                    if (vw + uw > maxTextW)
                    {
                        vFont = UiFonts.StatValue;
                        vw = Dp.Measure(g, valText, vFont).Width;
                    }
                    if (vw + uw > maxTextW)
                    {
                        vFont = UiFonts.ParamValue;
                        vw = Dp.Measure(g, valText, vFont).Width;
                    }
                    float emPx = vFont.SizeInPoints * g.DpiY / 72f;
                    float numBaseY = screenMidY + emPx * 0.34f;
                    Color vCol = (i == 1 && isFaultChannel) ? theme.DangerText : (i == 1 && isLockedTol) ? theme.Success : (i == 3 && isOver) ? theme.DangerText : theme.Text;
                    DrawBaselineText(g, valText, vFont, vCol, card.X + padX, numBaseY);
                    if (unitText.Length > 0)
                        DrawBaselineText(g, unitText, UiFonts.StatUnit, theme.Muted, card.X + padX + vw + 3.5f, numBaseY);
                }

                // 4) Classic 2px Smooth Rounded Progress Bar ONLY on Current Card (i == 3)
                if (i == 3)
                {
                    float barX = card.X + padX;
                    float barW = Math.Max(8f, card.Width - padX * 2f);
                    float barH = 2f;
                    float barY = card.Bottom - 8.5f;
                    RectangleF track = new RectangleF(barX, barY, barW, barH);
                    currentBarRect = track;

                    Color trackCol = theme.IsLight ? Color.FromArgb(0xDC, 0xE2, 0xEC) : Color.FromArgb(0x2F, 0x33, 0x3B);
                    Dp.FillRound(g, track, 1f, trackCol);

                    if (device != null && device.Current >= 0 && device.Limit > 0)
                    {
                        currentBarRatio = normRatio;
                        currentBarColor = accent;
                        if (normRatio > 0f)
                        {
                            Dp.FillRound(g, new RectangleF(barX, barY, Math.Max(barH, barW * normRatio), barH), 1f, accent);
                        }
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

        private static float EaseOutCubic(float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }
        private static float EaseOutBack(float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            const float c1 = 1.70158f;
            const float c3 = c1 + 1f;
            float tm1 = t - 1f;
            return 1f + c3 * tm1 * tm1 * tm1 + c1 * tm1 * tm1;
        }
        private static float SmoothRange(float edge0, float edge1, float x)
        {
            float t = Math.Max(0f, Math.Min(1f, (x - edge0) / Math.Max(0.0001f, edge1 - edge0)));
            return t * t * (3f - 2f * t);
        }
        private static void DrawMorphPadlock(Graphics g, Color color, float cx, float cy, float size, float openProgress, float strokeWidth)
        {
            if (color.A <= 2) return;
            openProgress = Math.Max(0f, Math.Min(1f, openProgress));
            float u = size / 20f;
            RectangleF body = new RectangleF(cx - 5.6f * u, cy - 0.6f * u, 11.2f * u, 8.6f * u);
            Dp.Round(g, body, 2.4f * u, CanvasTheme.Alpha(color, 0.18f), color, strokeWidth);
            using (Brush keyhole = new SolidBrush(color))
                g.FillEllipse(keyhole, cx - 1.15f * u, cy + 2.4f * u, 2.3f * u, 2.3f * u);

            float liftY = -2.8f * u * openProgress;
            float tiltDeg = -28f * openProgress;
            float hingeX = cx + 3.4f * u;
            float hingeY = body.Y;
            GraphicsState st = g.Save();
            g.TranslateTransform(hingeX, hingeY + liftY);
            g.RotateTransform(tiltDeg);
            g.TranslateTransform(-hingeX, -(hingeY + liftY));
            using (Pen sp = new Pen(color, strokeWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                float shW = 6.8f * u;
                float shLeft = cx - shW / 2f;
                float shTop = body.Y - 6.6f * u + liftY;
                g.DrawArc(sp, shLeft, shTop, shW, shW, 180f, 180f);
                float leftBottom = (body.Y + liftY) - (1.8f * u * openProgress);
                g.DrawLine(sp, shLeft, shTop + shW / 2f, shLeft, leftBottom);
                g.DrawLine(sp, shLeft + shW, shTop + shW / 2f, shLeft + shW, body.Y - 0.2f * u);
            }
            g.Restore(st);
        }

        // Crisp geometric vector morph: triple chevron <<< / >>> converges & rotates upright into the padlock shackle ∩,
        // while the lock body rises underneath and the shackle snaps shut at 100% (zero muddy ghost overlap!).
        private static void DrawThumbMorphIcon(Graphics g, Color baseColor, float cx, float cy, bool isExtend, float morph, float shackleOpen, float pulseShift)
        {
            morph = Math.Max(0f, Math.Min(1f, morph));
            float dirSign = isExtend ? 1f : -1f;

            // Stage 1 (0.00 -> 0.46): outer 2 chevrons converge into the lead chevron & rotate upward toward -90/+90 deg arch
            float chevPhase = 1f - SmoothRange(0.32f, 0.54f, morph);
            if (chevPhase > 0.01f)
            {
                float compress = SmoothRange(0.02f, 0.42f, morph);
                float rotDeg = (isExtend ? -90f : 90f) * SmoothRange(0.08f, 0.48f, morph);
                float liftToShackle = -2.4f * SmoothRange(0.12f, 0.48f, morph);
                float spread = 4.6f * (1f - compress);
                float h = 4.3f * (1f - 0.16f * compress);
                float d = 3.5f * dirSign;
                float ox = cx + dirSign * pulseShift * (1f - compress);

                GraphicsState cst = g.Save();
                g.TranslateTransform(ox, cy + liftToShackle);
                g.RotateTransform(rotDeg);
                float[] offsets = { -spread, 0f, spread };
                float[] baseAlphas = { 0.46f, 0.74f, 1.0f };
                for (int i = 0; i < 3; i++)
                {
                    // Outer chevrons fade cleanly as they merge into the center arch
                    float sideFade = (i == 2) ? 1f : (1f - compress * 0.85f);
                    Color cc = CanvasTheme.Alpha(baseColor, (baseColor.A / 255f) * baseAlphas[i] * sideFade * chevPhase);
                    if (cc.A <= 2) continue;
                    using (Pen cp = new Pen(cc, 1.75f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        float x0 = offsets[i] * dirSign;
                        g.DrawLines(cp, new PointF[]
                        {
                            new PointF(x0 - d * 0.75f, -h),
                            new PointF(x0 + d * 0.45f, 0f),
                            new PointF(x0 - d * 0.75f, h)
                        });
                    }
                }
                g.Restore(cst);
            }

            // Stage 2 (0.34 -> 1.00): rounded padlock takes over seamlessly with open shackle closing smoothly into lock body
            float lockPhase = SmoothRange(0.34f, 0.56f, morph);
            if (lockPhase > 0.01f)
            {
                float lockScale = 0.84f + 0.16f * SmoothRange(0.34f, 0.82f, morph);
                Color lc = CanvasTheme.Alpha(baseColor, (baseColor.A / 255f) * lockPhase);
                DrawMorphPadlock(g, lc, cx, cy + 0.8f, 16.0f * lockScale, shackleOpen, 1.7f);
            }
        }

        private void PaintJogPaddle(Graphics g, string id, RectangleF r, bool isExtend, bool enabled, Action onDown)
        {
            string myCmd = isExtend ? "JOG EXTEND" : "JOG RETRACT";
            bool isDrivingThis = device != null && (isExtend ? device.State == "JOG_EXT" : device.State == "JOG_RET");
            bool isLockedThis = jogLocked && jogCommand == myCmd && Connected;
            bool isHeldThis = jogHeld && jogCommand == myCmd && !jogLocked;
            bool activeDrive = (isDrivingThis || isHeldThis || isLockedThis) && Connected;

            float lockAnimT = JogLockAnimProgress(id, "lock", 340);
            float unlockAnimT = JogLockAnimProgress(id, "unlock", 300);
            bool playingLock = lockAnimT >= 0f && lockAnimT < 1f;
            bool playingUnlock = unlockAnimT >= 0f && unlockAnimT < 1f;

            bool clickable = (enabled || isLockedThis) && onDown != null;
            float hoverMix = (clickable && !activeDrive) ? HoverMix(id) : 0f;
            float pressMix = (isHeldThis ? 1f : (clickable && !isLockedThis ? PressAmount(id) : 0f));
            if (activeDrive && motionEnabled) RequestFrame();

            // Slider travel: 0.0 = default horizontally centered home, 1.0 = pulled outward to directional end
            float visualSlide = 0f;
            if (isLockedThis)
                visualSlide = playingLock ? Math.Max(0f, Math.Min(1.04f, 0.80f + 0.20f * EaseOutBack(lockAnimT))) : 1f;
            else if (playingUnlock)
                visualSlide = Math.Max(0f, 1f - EaseOutCubic(unlockAnimT));
            else if (isHeldThis && jogDraggingId == id)
                visualSlide = jogSlideProgress;

            float clampedSlide = Math.Max(0f, Math.Min(1f, visualSlide));

            // Crimson Red lock palette
            Color lockRedFill = theme.Danger; // #D93025
            Color lockRedAccent = theme.IsLight ? theme.Danger : Color.FromArgb(0xF2, 0x6B, 0x63);
            float redMix = isLockedThis ? 1f : playingUnlock ? (1f - EaseOutCubic(unlockAnimT)) : SmoothRange(0.22f, 0.86f, clampedSlide);
            Color dynamicAccent = CanvasTheme.Blend(theme.Primary, lockRedAccent, redMix);

            // Outer paddle housing
            Color idleFill = theme.IsLight ? Color.FromArgb(0xF3, 0xF5, 0xF8) : Color.FromArgb(0x31, 0x33, 0x37);
            Color hoverFill = theme.IsLight ? Color.FromArgb(0xEB, 0xEF, 0xF5) : Color.FromArgb(0x38, 0x3B, 0x40);
            Color idleLine = theme.IsLight ? Color.FromArgb(0xD2, 0xD7, 0xDF) : Color.FromArgb(0x49, 0x4D, 0x54);
            Color hoverLine = CanvasTheme.Blend(idleLine, theme.Primary, theme.IsLight ? 0.45f : 0.50f);

            Color bodyFill = CanvasTheme.Blend(idleFill, hoverFill, hoverMix);
            Color bodyLine = CanvasTheme.Blend(idleLine, hoverLine, hoverMix);
            if (!enabled && !activeDrive && !playingUnlock)
            {
                bodyFill = CanvasTheme.Blend(theme.Panel, idleFill, 0.38f);
                bodyLine = CanvasTheme.Blend(theme.Panel, idleLine, 0.35f);
            }

            float scale = (clickable || activeDrive)
                ? (1f + 0.020f * hoverMix) * (1f - 0.012f * pressMix)
                : 1f;
            GraphicsState st = ApplyButtonScale(g, r, scale);

            if (activeDrive || playingUnlock)
            {
                float glowStrength = playingUnlock ? (1f - EaseOutCubic(unlockAnimT)) : 1f;
                Color nearEdge = CanvasTheme.Blend(idleFill, isLockedThis ? lockRedFill : dynamicAccent, (theme.IsLight ? 0.18f : 0.28f) * glowStrength);
                Color farEdge = CanvasTheme.Blend(idleFill, isLockedThis ? lockRedFill : dynamicAccent, (theme.IsLight ? 0.05f : 0.09f) * glowStrength);
                Color cLeft = isExtend ? farEdge : nearEdge;
                Color cRight = isExtend ? nearEdge : farEdge;
                using (GraphicsPath path = Dp.Shape(r, 14f))
                using (LinearGradientBrush lg = new LinearGradientBrush(
                    new PointF(r.X - 1f, r.Y), new PointF(r.Right + 1f, r.Y), cLeft, cRight))
                {
                    g.FillPath(lg, path);
                    if (playingLock)
                    {
                        GraphicsState sheenClip = g.Save();
                        g.SetClip(path, CombineMode.Intersect);
                        float sheenX = isExtend
                            ? (r.X + (r.Width + 60f) * EaseOutCubic(lockAnimT) - 30f)
                            : (r.Right - (r.Width + 60f) * EaseOutCubic(lockAnimT) - 30f);
                        RectangleF sheenR = new RectangleF(sheenX, r.Y, 56f, r.Height);
                        using (Brush sb = new SolidBrush(CanvasTheme.Alpha(lockRedAccent, (1f - lockAnimT) * 0.26f)))
                            g.FillRectangle(sb, sheenR);
                        g.Restore(sheenClip);
                    }
                }
                Dp.StrokeRound(g, r, 14f, CanvasTheme.Blend(idleLine, dynamicAccent, glowStrength), 1f + 0.65f * glowStrength);
            }
            else
            {
                Dp.Round(g, r, 14f, bodyFill, bodyLine, 1f);
            }

            // Default Horizontally Centered [Thumb + Text] Pair & Center-Origin Stealth Half-Rail:
            // Left  (缩回): [<<<]  缩回   centered around cx; rail starts at center (homeX + thumbW) and runs LEFT to r.X + railPad.
            // Right (伸出): 伸出  [>>>]   centered around cx; rail starts at center (homeX) and runs RIGHT to r.Right - railPad.
            string baseLabel = isExtend ? "伸出" : "缩回";
            float cx = r.X + r.Width / 2f;
            float railPad = 6f;
            float thumbW = 38f, thumbH = 34f;
            float thumbY = r.Y + (r.Height - thumbH) / 2f;
            float pairGap = 9f;
            float baseLabelW = Dp.Measure(g, baseLabel, UiFonts.Strong).Width;
            float groupW = thumbW + pairGap + baseLabelW;
            float groupLeft = cx - groupW / 2f;

            float homeX = isExtend ? (groupLeft + baseLabelW + pairGap) : groupLeft;
            float endX = isExtend ? (r.Right - railPad - thumbW) : (r.X + railPad);
            float curThumbX = homeX + (endX - homeX) * clampedSlide;

            // Center-origin rail stays 100% HIDDEN unless slid outward past threshold (clampedSlide > 0.10f)!
            float railAlpha = SmoothRange(0.10f, 0.32f, clampedSlide);
            if (railAlpha > 0.01f)
            {
                float railLeft = isExtend ? homeX : endX;
                float railRight = isExtend ? (endX + thumbW) : (homeX + thumbW);
                RectangleF halfRail = new RectangleF(railLeft, thumbY, Math.Max(thumbW, railRight - railLeft), thumbH);
                Color grooveFill = CanvasTheme.Alpha(theme.IsLight ? Color.FromArgb(0xE2, 0xE7, 0xEF) : Color.FromArgb(0x1D, 0x1F, 0x23), railAlpha * 0.90f);
                Color grooveLine = CanvasTheme.Alpha(dynamicAccent, railAlpha * 0.44f);
                Dp.Round(g, halfRail, 10f, grooveFill, grooveLine, 1f);

                // Directional wake trail from center origin to moving thumb (NO lock button drawn at endX!)
                float trailLeft = isExtend ? homeX : curThumbX;
                float trailRight = isExtend ? (curThumbX + thumbW) : (homeX + thumbW);
                if (trailRight > trailLeft + 4f)
                {
                    Dp.FillRound(g, new RectangleF(trailLeft, thumbY, trailRight - trailLeft, thumbH), 10f,
                        CanvasTheme.Alpha(dynamicAccent, railAlpha * 0.24f));
                }
            }

            // Label sits cleanly on its non-rail side of the centered pair (never collided with by the outward-sliding thumb!)
            string label = isLockedThis
                ? (isExtend ? "伸出 · 已锁定" : "缩回 · 已锁定")
                : baseLabel;
            Color labelInk = (!enabled && !activeDrive) ? theme.Disabled
                : isLockedThis ? (theme.IsLight ? theme.DangerText : Color.FromArgb(0xFF, 0xB4, 0xAB))
                : activeDrive ? (theme.IsLight ? theme.Primary : theme.Text)
                : theme.Text;

            if (isExtend)
            {
                RectangleF tr = new RectangleF(r.X + 10f, r.Y, Math.Max(40f, homeX - pairGap - (r.X + 10f)), r.Height);
                Dp.Text(g, label, UiFonts.Strong, labelInk, tr, Dp.RightMid);
            }
            else
            {
                float lx = homeX + thumbW + pairGap;
                RectangleF tr = new RectangleF(lx, r.Y, Math.Max(40f, r.Right - 10f - lx), r.Height);
                Dp.Text(g, label, UiFonts.Strong, labelInk, tr, Dp.LeftMid);
            }

            // Unlock animation release ring radiating around the moving thumb itself in Crimson Red
            if (playingUnlock)
            {
                RectangleF movingCapR = new RectangleF(curThumbX, thumbY, thumbW, thumbH);
                float expand = 2f + 11f * EaseOutCubic(unlockAnimT);
                RectangleF ring = RectangleF.Inflate(movingCapR, expand, expand * 0.75f);
                Dp.StrokeRound(g, ring, 10f + expand * 0.5f, CanvasTheme.Alpha(lockRedAccent, (1f - unlockAnimT) * 0.72f), 1.6f);
            }

            // Moving Thumb Cap
            RectangleF thumbR = new RectangleF(curThumbX, thumbY, thumbW, thumbH);
            Color capFill, capLine, iconInk;
            if (isLockedThis)
            {
                capFill = lockRedFill;
                capLine = lockRedAccent;
                iconInk = Color.White;
            }
            else if (activeDrive || clampedSlide > 0.05f)
            {
                Color driveFill = CanvasTheme.Blend(theme.Primary, lockRedFill, redMix);
                capFill = driveFill;
                capLine = driveFill;
                iconInk = redMix > 0.45f ? Color.White : theme.OnAction;
            }
            else if (!enabled)
            {
                capFill = CanvasTheme.Blend(theme.Panel, theme.Field, 0.35f);
                capLine = CanvasTheme.Alpha(theme.Line, 0.35f);
                iconInk = theme.Disabled;
            }
            else
            {
                Color capIdleFill = theme.IsLight ? Color.White : Color.FromArgb(0x25, 0x27, 0x2C);
                Color capIdleLine = theme.IsLight ? Color.FromArgb(0xD0, 0xD6, 0xDF) : Color.FromArgb(0x48, 0x4C, 0x55);
                capFill = CanvasTheme.Blend(capIdleFill, theme.AccentSoft, hoverMix);
                capLine = CanvasTheme.Blend(capIdleLine, CanvasTheme.Alpha(theme.Primary, 0.70f), hoverMix);
                iconInk = CanvasTheme.Blend(theme.Text, theme.Primary, Math.Max(0.25f, hoverMix));
            }
            Dp.Round(g, thumbR, 10f, capFill, capLine, 1f);

            // Lock animation dual Crimson Red shockwave rings
            if (playingLock)
            {
                for (int w = 0; w < 2; w++)
                {
                    float wt = Math.Max(0f, Math.Min(1f, (lockAnimT - w * 0.18f) / 0.82f));
                    if (wt <= 0f || wt >= 1f) continue;
                    float grow = 2f + 12f * EaseOutCubic(wt);
                    RectangleF waveR = RectangleF.Inflate(thumbR, grow, grow * 0.75f);
                    Dp.StrokeRound(g, waveR, 10f + grow * 0.5f, CanvasTheme.Alpha(lockRedAccent, (1f - wt) * 0.78f), 1.7f - 0.7f * wt);
                }
            }

            // Center icon morph inside thumb: <<< / >>> at center -> folds & rotates into 🔒 at outer end!
            float morphProgress = isLockedThis ? 1f : playingUnlock ? (1f - EaseOutCubic(unlockAnimT)) : clampedSlide;
            float shackleOpen = isLockedThis
                ? (playingLock ? Math.Max(0f, 1f - lockAnimT * 2.3f) : 0f)
                : playingUnlock
                    ? Math.Min(1f, unlockAnimT * 2.4f)
                    : (1f - SmoothRange(0.55f, 0.96f, clampedSlide));
            float pulseShift = 0f;
            if (activeDrive && !isLockedThis && clampedSlide < 0.15f)
            {
                double phase = (Environment.TickCount % 680) / 680.0;
                pulseShift = motionEnabled ? (float)(Math.Sin(phase * Math.PI * 2.0) * 1.6) : 1.0f;
            }
            else if (!activeDrive)
            {
                pulseShift = 1.6f * hoverMix;
            }
            DrawThumbMorphIcon(g, iconInk, thumbR.X + thumbR.Width / 2f, thumbR.Y + thumbR.Height / 2f, isExtend, morphProgress, shackleOpen, pulseShift);

            if (st != null) g.Restore(st);
            if (isLockedThis)
            {
                AddRegion(id, r, delegate { UnlockJog(); }, null, null, false);
                AddRegion(id + "Lock", thumbR, delegate { UnlockJog(); }, null, null, false);
            }
            else if (clickable)
            {
                AddRegion(id, r, null, onDown, null, false);
            }
        }

        private void PaintGaugeBlock(Graphics g, RectangleF r)
        {
            bool isFault = Fresh && device != null && device.Fault != "NONE";
            bool isTargetLocked = Fresh && device != null && device.State == "IDLE" && device.Status == "TARGET_REACHED" && device.Fault == "NONE";
            bool isMoving = Fresh && device != null && (device.State == "MOVE" || device.State == "SETTLE" || device.State == "JOG_EXT" || device.State == "JOG_RET");
            Color mainAccent = isFault ? theme.Danger : isTargetLocked ? theme.Success : (Fresh && device != null && device.State == "SETTLE") ? theme.Warning : theme.Primary;

            // Minimalist header row: "行程进度" on the left, bold percentage on the right, and a fault diagnostic pill ONLY while latched in fault.
            Dp.Text(g, "行程进度", UiFonts.Strong, theme.Text, r.X, r.Y - 3f, 82f, 24f, Dp.LeftMid);
            faultGaugeBannerRect = RectangleF.Empty;
            if (isFault)
            {
                string fHint = "⚠ " + FaultDashboardHint(device.Fault);
                float maxPillW = Math.Max(120f, r.Width - 178f);
                float pillW = Math.Min(maxPillW, Dp.Measure(g, fHint, UiFonts.Small).Width + 18f);
                RectangleF fPill = new RectangleF(r.X + 82f, r.Y - 1f, pillW, 20f);
                faultGaugeBannerRect = fPill;
                Dp.Round(g, fPill, 10f, theme.DangerTint, CanvasTheme.Alpha(theme.Danger, theme.IsLight ? 0.35f : 0.45f), 1f);
                Dp.Text(g, fHint, UiFonts.Small, theme.DangerText, new RectangleF(fPill.X + 8f, fPill.Y, fPill.Width - 16f, fPill.Height), Dp.LeftMidEllipsis);
            }
            Dp.Text(g, percentText, UiFonts.MonoValue, isFault ? theme.DangerText : (gaugeHasSpan && gaugeValid ? mainAccent : theme.Primary), r.X + r.Width - 84f, r.Y - 3f, 84f, 24f, Dp.RightMid);

            decimal span = Math.Max(0.1m, gaugeSpan);
            bool gaugeHovered = hoverId == "gaugeDrag" || dragKind == "gauge";

            float trackY = r.Y + 18f + Math.Min(26f, Math.Max(14f, (r.Height - 18f) * 0.38f));
            float trackH = 12f;
            gaugeTrackRect = new RectangleF(r.X + 7f, trackY - trackH / 2f, r.Width - 14f, trackH);

            Color railFill = theme.IsLight ? Color.FromArgb(0xEC, 0xEF, 0xF3) : Color.FromArgb(0x1B, 0x1C, 0x1F);
            Color railBorder = theme.IsLight ? Color.FromArgb(0xD0, 0xD5, 0xDD) : Color.FromArgb(0x3A, 0x3D, 0x42);
            Dp.Round(g, gaugeTrackRect, trackH / 2f, railFill, railBorder, 1f);

            float railInnerX = gaugeTrackRect.X + 1.5f;
            float railInnerW = Math.Max(2f, gaugeTrackRect.Width - 3f);
            float railInnerY = gaugeTrackRect.Y + 1.5f;
            float railInnerH = trackH - 3f;

            float pf = (gaugeHasSpan && gaugeValid) ? Math.Max(0f, Math.Min(1f, (float)(gaugePosition / span))) : 0f;
            float px = gaugeTrackRect.X + gaugeTrackRect.Width * pf;
            bool hasTarget = gaugeHasSpan && gaugeTarget >= 0m;
            float tf = hasTarget ? Math.Max(0f, Math.Min(1f, (float)(gaugeTarget / span))) : -1f;
            float tx = hasTarget ? (gaugeTrackRect.X + gaugeTrackRect.Width * tf) : -1f;

            GraphicsState railClip = g.Save();
            using (GraphicsPath clipPath = Dp.Shape(new RectangleF(railInnerX, railInnerY, railInnerW, railInnerH), railInnerH / 2f))
            {
                g.SetClip(clipPath, CombineMode.Intersect);

                if (gaugeHasSpan && gaugeValid && pf > 0.002f)
                {
                    float fillW = Math.Max(railInnerH, px - railInnerX);
                    RectangleF fillRect = new RectangleF(railInnerX, railInnerY, Math.Min(railInnerW, fillW), railInnerH);
                    Color fillLeft = !gaugeInteractive
                        ? CanvasTheme.Alpha(theme.Primary, 0.40f)
                        : isFault
                            ? (theme.IsLight ? Color.FromArgb(0xC5, 0x22, 0x1F) : Color.FromArgb(0xB3, 0x26, 0x1E))
                        : isTargetLocked
                            ? (theme.IsLight ? Color.FromArgb(0x1E, 0x8E, 0x3E) : Color.FromArgb(0x46, 0x9B, 0x61))
                            : (theme.IsLight ? Color.FromArgb(0x1A, 0x73, 0xE8) : Color.FromArgb(0x4E, 0x8D, 0xF5));
                    Color fillRight = !gaugeInteractive
                        ? CanvasTheme.Alpha(theme.Primary, 0.55f)
                        : isFault
                            ? theme.DangerText
                        : isTargetLocked
                            ? theme.Success
                            : theme.Primary;
                    using (LinearGradientBrush fg = new LinearGradientBrush(
                        new PointF(fillRect.X - 1f, fillRect.Y), new PointF(fillRect.Right + 1f, fillRect.Y), fillLeft, fillRight))
                    {
                        Dp.FillRound(g, fillRect, railInnerH / 2f, fillRight);
                        g.FillRectangle(fg, fillRect);
                    }
                    using (Pen spec = new Pen(CanvasTheme.Alpha(Color.White, theme.IsLight ? 0.25f : 0.20f), 1f))
                    {
                        g.DrawLine(spec, fillRect.X + 3f, fillRect.Y + 1.2f, Math.Max(fillRect.X + 3f, fillRect.Right - 3f), fillRect.Y + 1.2f);
                    }
                }

                bool targetInsideFill = hasTarget && gaugeValid && tx < px;
                if (hasTarget && gaugeValid && Fresh && device != null && device.NearTargetUm > 0 &&
                    Math.Abs(tx - px) > 2.5f && (!isTargetLocked || isMoving))
                {
                    // 仅在“当前位置 -> 目标位置”的接近侧绘制减速区高亮带，绝不越过目标刻度向远侧溢出。
                    float nearPx = gaugeTrackRect.Width * Math.Min(0.25f, (float)Distance.Mm(device.NearTargetUm) / (float)span);
                    float nx0 = tx > px ? Math.Max(px, tx - nearPx) : tx;
                    float nx1 = tx > px ? tx : Math.Min(px, tx + nearPx);
                    nx0 = Math.Max(railInnerX, nx0);
                    nx1 = Math.Min(railInnerX + railInnerW, nx1);
                    if (nx1 > nx0 + 1f)
                    {
                        Color nearColor = targetInsideFill
                            ? CanvasTheme.Alpha(Color.White, theme.IsLight ? 0.16f : 0.20f)
                            : CanvasTheme.Alpha(theme.Primary, theme.IsLight ? 0.10f : 0.12f);
                        using (Brush nb = new SolidBrush(nearColor))
                            g.FillRectangle(nb, nx0, railInnerY, nx1 - nx0, railInnerH);
                    }
                }

                if (hasTarget && gaugeValid && Math.Abs(tx - px) > 2.5f)
                {
                    float dx0 = Math.Min(px, tx), dx1 = Math.Max(px, tx);
                    Color bandStart = targetInsideFill
                        ? CanvasTheme.Alpha(Color.White, theme.IsLight ? 0.08f : 0.10f)
                        : CanvasTheme.Alpha(theme.Primary, theme.IsLight ? 0.12f : 0.14f);
                    Color bandEnd = targetInsideFill
                        ? CanvasTheme.Alpha(Color.White, theme.IsLight ? 0.30f : 0.34f)
                        : CanvasTheme.Alpha(theme.Primary, theme.IsLight ? 0.32f : 0.36f);
                    Color cL = tx > px ? bandStart : bandEnd;
                    Color cR = tx > px ? bandEnd : bandStart;
                    using (LinearGradientBrush bandBrush = new LinearGradientBrush(
                        new PointF(dx0 - 1f, railInnerY), new PointF(dx1 + 1f, railInnerY), cL, cR))
                    {
                        g.FillRectangle(bandBrush, dx0, railInnerY, dx1 - dx0, railInnerH);
                    }
                    float dir = tx > px ? 1f : -1f;
                    Color chevronColor = targetInsideFill
                        ? CanvasTheme.Alpha(Color.White, theme.IsLight ? 0.82f : 0.88f)
                        : CanvasTheme.Alpha(theme.Primary, theme.IsLight ? 0.42f : 0.50f);
                    float chevronWidth = targetInsideFill ? 1.25f : 1.15f;
                    float step = 9.5f;
                    int cycleMs = isMoving ? 520 : 960;
                    float phase = motionEnabled ? (float)((Environment.TickCount & 0x7FFFFFFF) % cycleMs) / cycleMs : 0f;
                    float shift = dir > 0f ? (phase * step) : ((1f - phase) * step);
                    GraphicsState bandClip = g.Save();
                    g.SetClip(new RectangleF(dx0 + 1.5f, railInnerY, Math.Max(0f, dx1 - dx0 - 3f), railInnerH), CombineMode.Intersect);
                    using (Pen stripePen = new Pen(chevronColor, chevronWidth)
                        { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        for (float sx = dx0 - step + shift; sx < dx1 + step; sx += step)
                        {
                            g.DrawLines(stripePen, new PointF[]
                            {
                                new PointF(sx - 1.8f * dir, trackY - 2.6f),
                                new PointF(sx + 1.4f * dir, trackY),
                                new PointF(sx - 1.8f * dir, trackY + 2.6f)
                            });
                        }
                    }
                    g.Restore(bandClip);
                }
            }
            g.Restore(railClip);

            float tickTop = gaugeTrackRect.Bottom + 1.8f;
            for (int i = 0; i <= 20; i++)
            {
                float frac = i / 20f;
                float gx = gaugeTrackRect.X + 4f + (gaugeTrackRect.Width - 8f) * frac;
                bool major = (i % 5) == 0;
                float th = major ? 3.8f : 2.0f;
                Color tc = major
                    ? CanvasTheme.Alpha(theme.Muted, theme.IsLight ? 0.55f : 0.50f)
                    : CanvasTheme.Alpha(theme.Muted, theme.IsLight ? 0.26f : 0.22f);
                Dp.Line(g, tc, gx, tickTop, gx, tickTop + th, major ? 1.15f : 0.9f);
            }
            if (gaugeHasSpan && device != null && device.Span > 0 && points.Count > 0)
            {
                Color anchorColor = CanvasTheme.Alpha(theme.Primary, theme.IsLight ? 0.72f : 0.78f);
                using (Brush ab = new SolidBrush(anchorColor))
                {
                    for (int i = 0; i < points.Count; i++)
                    {
                        CalibrationPoint cp = points[i];
                        if (calSoftDeleted.Contains(cp) || cp.Position < 0 || cp.Position > device.Span) continue;
                        float cf = (float)cp.Position / device.Span;
                        float ax = gaugeTrackRect.X + 4f + (gaugeTrackRect.Width - 8f) * cf;
                        g.FillEllipse(ab, ax - 1.5f, gaugeTrackRect.Bottom - 1.2f, 3f, 3f);
                    }
                }
            }

            if (hasTarget)
            {
                Color targetColor = isFault ? theme.DangerText : isTargetLocked ? theme.Success : (Math.Abs(tx - px) > 2f ? theme.Primary : theme.Muted);
                Dp.Line(g, CanvasTheme.Alpha(targetColor, 0.85f), tx, gaugeTrackRect.Y - 1.5f, tx, gaugeTrackRect.Bottom + 1.5f, 1.4f);
                if (gaugeValid && pf > 0.002f && tx < px - 1f && tx > railInnerX)
                {
                    Dp.Line(g, CanvasTheme.Alpha(Color.White, 0.92f), tx, railInnerY, tx, railInnerY + railInnerH, 1.5f);
                }
                using (Brush tb = new SolidBrush(targetColor))
                {
                    PointF[] topJaw =
                    {
                        new PointF(tx - 3.6f, gaugeTrackRect.Y - 3.6f),
                        new PointF(tx + 3.6f, gaugeTrackRect.Y - 3.6f),
                        new PointF(tx, gaugeTrackRect.Y + 0.8f)
                    };
                    PointF[] botJaw =
                    {
                        new PointF(tx - 3.6f, gaugeTrackRect.Bottom + 3.6f),
                        new PointF(tx + 3.6f, gaugeTrackRect.Bottom + 3.6f),
                        new PointF(tx, gaugeTrackRect.Bottom - 0.8f)
                    };
                    g.FillPolygon(tb, topJaw);
                    g.FillPolygon(tb, botJaw);
                }
            }

            if (gaugeHasSpan && gaugeValid)
            {
                Color thumbAccent = !gaugeInteractive ? theme.Disabled : mainAccent;
                float haloR = (gaugeHovered || isMoving) ? 10.5f : 8.8f;
                using (Brush halo = new SolidBrush(CanvasTheme.Alpha(thumbAccent, (gaugeHovered || isMoving) ? 0.25f : 0.15f)))
                    g.FillEllipse(halo, px - haloR, trackY - haloR, haloR * 2f, haloR * 2f);

                float outerR = 7.2f;
                using (Brush shadow = new SolidBrush(Color.FromArgb(theme.IsLight ? 38 : 70, 0, 0, 0)))
                    g.FillEllipse(shadow, px - outerR, trackY - outerR + 1.2f, outerR * 2f, outerR * 2f);
                using (Brush ringFill = new SolidBrush(theme.IsLight ? Color.White : theme.Panel))
                    g.FillEllipse(ringFill, px - outerR, trackY - outerR, outerR * 2f, outerR * 2f);
                using (Pen ringPen = new Pen(thumbAccent, 2.2f))
                    g.DrawEllipse(ringPen, px - outerR + 0.6f, trackY - outerR + 0.6f, (outerR - 0.6f) * 2f, (outerR - 0.6f) * 2f);

                float coreR = 2.7f;
                using (Brush core = new SolidBrush(thumbAccent))
                    g.FillEllipse(core, px - coreR, trackY - coreR, coreR * 2f, coreR * 2f);
            }

            // Minimalist numeric endpoints only (0.00 mm and Span mm)
            float labelY = trackY + 10.5f;
            Dp.Text(g, "0.00 mm", UiFonts.GaugeLabel, theme.Muted, new RectangleF(gaugeTrackRect.X, labelY, 84f, 22f), Dp.LeftMid);
            Dp.Text(g, gaugeHasSpan ? Mm(gaugeSpan) + " mm" : "— mm", UiFonts.GaugeLabel, theme.Muted,
                new RectangleF(gaugeTrackRect.Right - 84f, labelY, 84f, 22f), Dp.RightMid);

            // Pure numeric readout bubble on drag/hover ("38.00 mm", zero prose prefix!)
            if (gaugeInteractive && gaugeHasSpan && gaugeValid && !confirmationActive && gaugeHovered && mouseLogical.X >= 0f)
            {
                float cursorX;
                decimal readoutMm;
                if (dragKind == "gauge" && hasTarget)
                {
                    cursorX = tx;
                    readoutMm = gaugeTarget;
                }
                else
                {
                    float hf = Math.Max(0f, Math.Min(1f, (mouseLogical.X - gaugeTrackRect.X) / Math.Max(1f, gaugeTrackRect.Width)));
                    cursorX = gaugeTrackRect.X + gaugeTrackRect.Width * hf;
                    readoutMm = Math.Round((decimal)hf * span, 2, MidpointRounding.AwayFromZero);
                }
                string tip = Mm(readoutMm) + " mm";
                float tw = Dp.Measure(g, tip, UiFonts.SmallBold).Width + 16f;
                float th = 22f;
                float bx = Math.Max(r.X, Math.Min(r.Right - tw, cursorX - tw / 2f));
                float by = gaugeTrackRect.Y - th - 5f;
                RectangleF bubble = new RectangleF(bx, by, tw, th);
                Color bFill = theme.IsLight ? Color.FromArgb(0x20, 0x21, 0x24) : Color.FromArgb(0x36, 0x39, 0x40);
                Color bLine = CanvasTheme.Alpha(theme.Primary, 0.70f);
                Dp.Round(g, bubble, 6f, bFill, bLine, 1f);
                using (Brush ptr = new SolidBrush(bFill))
                {
                    float pxTip = Math.Max(bubble.X + 6f, Math.Min(bubble.Right - 6f, cursorX));
                    g.FillPolygon(ptr, new PointF[]
                    {
                        new PointF(pxTip - 3.2f, bubble.Bottom - 0.5f),
                        new PointF(pxTip + 3.2f, bubble.Bottom - 0.5f),
                        new PointF(pxTip, bubble.Bottom + 3.2f)
                    });
                }
                Dp.Text(g, tip, UiFonts.SmallBold, Color.FromArgb(0xF1, 0xF3, 0xF4), bubble, Dp.CenterMid);
            }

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
            float pillY = footerRect.Y + 5f;
            float pillH = footerRect.Height - 10f;

            // Left status capsule aligned flush with leftCardRect.X (replaces raw jarring monospace "串口未连接")
            float leftEdge = leftCardRect.Width > 0f ? leftCardRect.X : 16f;
            float rightEdge = rightCardRect.Width > 0f ? rightCardRect.Right : (winW - 16f);
            bool isDisconnectedBadge = !demo && (!Connected || serialSummaryText == "未连接设备");
            Color dotCol = demo ? theme.Warning : !isDisconnectedBadge ? theme.Success : theme.Disabled;
            Color serialInk = !isDisconnectedBadge || demo ? theme.Text : theme.Muted;
            float serialTextW = Dp.Measure(g, serialSummaryText, UiFonts.Small).Width;
            float serialPillW = Math.Max(82f, 10f + 6f + 6f + serialTextW + 12f);
            RectangleF serialPill = new RectangleF(leftEdge, pillY, serialPillW, pillH);
            Dp.Round(g, serialPill, 999f, theme.Surface, Color.Transparent, 1f);
            using (Brush dotB = new SolidBrush(dotCol))
                g.FillEllipse(dotB, serialPill.X + 10f, serialPill.Y + (pillH - 5.6f) / 2f, 5.6f, 5.6f);
            Dp.Text(g, serialSummaryText, UiFonts.Small, serialInk,
                new RectangleF(serialPill.X + 21f, serialPill.Y, serialPill.Width - 28f, pillH), Dp.LeftMid);

            // Right version/time capsule aligned flush with rightCardRect.Right
            float sessionW = Math.Max(118f, Dp.Measure(g, sessionBadgeText, UiFonts.Small).Width + 22f);
            RectangleF sessionPill = new RectangleF(rightEdge - sessionW, pillY, sessionW, pillH);
            Dp.Round(g, sessionPill, 999f, theme.Surface, Color.Transparent, 1f);
            Dp.Text(g, sessionBadgeText, UiFonts.Small, theme.Muted, sessionPill, Dp.CenterMid);

            float trafficW = String.IsNullOrEmpty(trafficText) ? 0f : 122f;
            if (trafficW > 0f)
                Dp.Text(g, trafficText, UiFonts.MonoSmall, theme.Muted, sessionPill.X - 10f - trafficW, footerRect.Y, trafficW, footerRect.Height, Dp.RightMidEllipsis);

            float fbX = serialPill.Right + 12f;
            float fbRight = (trafficW > 0f ? sessionPill.X - 10f - trafficW : sessionPill.X) - 10f;
            if (fbRight > fbX + 20f && !String.IsNullOrEmpty(feedbackText))
                Dp.Text(g, feedbackText, UiFonts.Small, feedbackColor, new RectangleF(fbX, footerRect.Y, fbRight - fbX, footerRect.Height), Dp.LeftMidEllipsis);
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
            AddRegion("popupSurface", popupRect, null);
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

        private void PaintExportPathPopup(Graphics g)
        {
            if (drawerIndex != 2 || confirmationActive)
            {
                ClosePopup();
                return;
            }
            bool isCustom = HasCustomMotionLogExportDir;
            float maxRight = rightCardRect.Width > 0f ? (rightCardRect.Right - 16f) : (winW - 14f);
            float minLeft = rightCardRect.Width > 0f ? Math.Max(10f, rightCardRect.X + 12f) : 10f;
            float availPopupW = Math.Max(180f, Math.Min(winW - 24f, maxRight - minLeft));
            float w = Math.Min(280f, availPopupW);
            float cardH = 54f;
            float itemH = 32f;
            float h = 8f + cardH + 9f + itemH * 3f + 6f;

            RectangleF anchor = exportSplitRect.Width > 0f ? exportSplitRect : new RectangleF(rightCardRect.Right - 150f, bodyRect.Y + 1f, 130f, 28f);
            float x = Math.Max(minLeft, Math.Min(anchor.X, maxRight - w));
            float y = anchor.Bottom + 6f;
            if (y + h > winH - 10f) y = Math.Max(10f, anchor.Y - h - 6f);
            popupRect = new RectangleF(x, y, w, h);

            int shadowMax = theme.IsLight ? 14 : 24;
            int shadowStep = theme.IsLight ? 4 : 6;
            GraphicsState popSh = g.Save();
            using (GraphicsPath inset = Dp.Shape(new RectangleF(x + 2f, y + 2f, Math.Max(4f, w - 4f), Math.Max(4f, h - 4f)), 12.5f))
            {
                g.SetClip(inset, CombineMode.Exclude);
                for (int i = 1; i <= 3; i++)
                {
                    float spread = i * 1.8f;
                    int alpha = Math.Max(2, shadowMax - i * shadowStep);
                    Dp.FillRound(g, new RectangleF(x - spread, y - spread + 2.5f + i * 0.8f, w + spread * 2f, h + spread * 2f),
                        14f + spread, Color.FromArgb(alpha, 0, 0, 0));
                }
            }
            g.Restore(popSh);
            Dp.Round(g, popupRect, 14f, theme.Surface, theme.Line, 1f);
            AddRegion("popupExportSurface", popupRect, null);

            // Top recessed path card
            RectangleF infoR = new RectangleF(x + 8f, y + 8f, w - 16f, cardH);
            Dp.Round(g, infoR, 10f, theme.Field, CanvasTheme.Alpha(theme.Line, theme.IsLight ? 0.85f : 0.65f), 1f);
            Dp.Icon(g, "folder", infoR.X + 9f, infoR.Y + 8.5f, 13f, isCustom ? theme.Primary : theme.Muted);

            string badgeText = isCustom ? "自定义" : "默认";
            float badgeW = Math.Max(32f, Dp.Measure(g, badgeText, UiFonts.ParamBadge).Width + 14f);
            float badgeH = 17f;
            RectangleF badgeR = new RectangleF(infoR.Right - 9f - badgeW, infoR.Y + 6.5f, badgeW, badgeH);
            Color badgeFill = isCustom
                ? theme.AccentSoft
                : (theme.IsLight ? Color.FromArgb(0xEB, 0xEE, 0xF2) : Color.FromArgb(0x31, 0x34, 0x3A));
            Color badgeLine = isCustom ? CanvasTheme.Alpha(theme.Primary, 0.28f) : Color.Transparent;
            Dp.Round(g, badgeR, badgeH / 2f, badgeFill, badgeLine, 1f);
            Dp.Text(g, badgeText, UiFonts.ParamBadge, isCustom ? theme.Primary : theme.Muted, badgeR, Dp.CenterMid);

            Dp.Text(g, "当前默认导出路径", UiFonts.SmallBold, theme.Text,
                new RectangleF(infoR.X + 27f, infoR.Y + 5f, Math.Max(40f, badgeR.X - infoR.X - 33f), 20f), Dp.LeftMidEllipsis);

            RectangleF pathTextR = new RectangleF(infoR.X + 9f, infoR.Y + 28f, infoR.Width - 18f, 19f);
            string shownPath = Dp.FormatPathMiddle(g, EffectiveMotionLogExportDir, UiFonts.GaugeLabel, pathTextR.Width);
            Dp.Text(g, shownPath, UiFonts.GaugeLabel, isCustom ? theme.Text : theme.Muted, pathTextR, Dp.LeftMidEllipsis);

            float divY = infoR.Bottom + 4.5f;
            Dp.Line(g, theme.Line, x + 8f, divY, x + w - 8f, divY, 1f);

            float rowY = infoR.Bottom + 9f;
            PaintExportPopupItem(g, "popupExportSetDir", new RectangleF(x + 4f, rowY, w - 8f, itemH),
                "folder", "设置默认导出路径…", true, true, ChooseDefaultMotionLogExportDir);
            rowY += itemH;
            PaintExportPopupItem(g, "popupExportOpenDir", new RectangleF(x + 4f, rowY, w - 8f, itemH),
                "folderOpen", "打开导出目录", true, false, OpenDefaultMotionLogExportDir);
            rowY += itemH;
            PaintExportPopupItem(g, "popupExportResetDir", new RectangleF(x + 4f, rowY, w - 8f, itemH),
                "undo", "恢复默认路径 (logs)", isCustom, false, isCustom ? (Action)ResetDefaultMotionLogExportDir : null);
        }

        private void PaintExportPopupItem(Graphics g, string id, RectangleF ir, string icon, string label, bool enabled, bool primaryIcon, Action onClick)
        {
            bool hovered = enabled && hoverId == id;
            bool pressed = enabled && pressedId == id;
            if (pressed) Dp.FillRound(g, ir, 9f, CanvasTheme.Blend(theme.ControlHover, Color.Black, 0.10f));
            else if (hovered) Dp.FillRound(g, ir, 9f, theme.ControlHover);
            Color iconInk = !enabled ? theme.Disabled : (primaryIcon ? theme.Primary : (hovered || pressed ? theme.Text : theme.Muted));
            Color textInk = !enabled ? theme.Disabled : theme.Text;
            Dp.Icon(g, icon, ir.X + 10f, ir.Y + (ir.Height - 14f) / 2f, 14f, iconInk);
            Dp.Text(g, label, UiFonts.Body, textInk, new RectangleF(ir.X + 31f, ir.Y, ir.Width - 40f, ir.Height), Dp.LeftMidEllipsis);
            if (enabled && onClick != null) AddRegion(id, ir, onClick);
        }

        private void PaintPopup(Graphics g)
        {
            if (popupKind == "calRole") { PaintCalibrationRolePopup(g); return; }
            if (popupKind == "exportLog") { PaintExportPathPopup(g); return; }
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
            AddRegion("popupSurface", popupRect, null);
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
