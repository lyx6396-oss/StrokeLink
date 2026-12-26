using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace StrokeController
{
    internal sealed partial class MainForm
    {
        private bool CaretVisible()
        {
            return ((Environment.TickCount / 530) % 2 == 0) || (DateTime.UtcNow - lastEditTick).TotalMilliseconds < 520;
        }

        private Color SelectionFill()
        {
            if (!motionEnabled) return theme.Primary;
            // Ease between two opaque blues. The selected text stays readable at both extremes.
            double ms = (DateTime.UtcNow - lastEditTick).TotalMilliseconds;
            float pulse = (float)(0.5 + 0.5 * Math.Cos(ms * 2.0 * Math.PI / 1800.0));
            Color low = CanvasTheme.Blend(theme.Primary, theme.Field, theme.IsLight ? 0.12f : 0.19f);
            return CanvasTheme.Blend(low, theme.PrimaryHover, pulse);
        }

        private void DrawField(Graphics g, string id, RectangleF r, InputField field, bool editable, string insideLabel, bool invalid, float radius)
        {
            bool active = activeField == id;
            Color fill = editable ? theme.Field : theme.ControlFill;
            Color line = active ? theme.Primary : editable ? theme.ControlLine : CanvasTheme.Alpha(theme.ControlLine, 0.36f);
            if (invalid && editable) line = theme.Danger;
            Dp.Round(g, r, Math.Min(radius, r.Height / 2f), fill, line, active ? 1.7f : 1f);
            float padX = 12f;
            float left = r.X + padX, right = r.Right - padX;
            string unit = field.Unit ?? "";
            float unitW = 0f;
            if (unit.Length > 0)
            {
                unitW = Dp.Measure(g, unit, UiFonts.Small).Width + 5f;
                Dp.Text(g, unit, UiFonts.Small, editable ? theme.Muted : theme.Disabled,
                    new RectangleF(right - unitW + 4f, r.Y, unitW - 4f, r.Height), Dp.RightMid);
            }
            if (!String.IsNullOrEmpty(insideLabel))
            {
                float lw = Dp.Measure(g, insideLabel, UiFonts.Small).Width;
                Dp.Text(g, insideLabel, UiFonts.Small, editable ? theme.Muted : theme.Disabled,
                    new RectangleF(left, r.Y, lw + 2f, r.Height), Dp.LeftMid);
                left += lw + 8f;
            }
            float valueRight = right - (unitW > 0f ? unitW + 2f : 0f);
            RectangleF vr = new RectangleF(left, r.Y, Math.Max(4f, valueRight - left), r.Height);
            Font vf = UiFonts.MonoValue;
            Color ink = editable ? theme.Text : theme.Disabled;
            string text = field.Text ?? "";
            decimal mm;
            if (field.Unit == "mm" && (!active || selectAll) && TryNumber(field, 0m, 500m, 3, out mm))
                text = Mm(mm);
            SizeF ts = Dp.Measure(g, text, vf);
            float tx = valueRight - ts.Width;
            if (active && selectAll && text.Length > 0)
            {
                float bw = Math.Min(vr.Width + 2f, ts.Width + 10f);
                float bx = Math.Max(vr.X - 2f, valueRight - ts.Width - 5f);
                float inset = Math.Min(7f, Math.Max(3f, (r.Height - 20f) / 2f));
                Dp.FillRound(g, new RectangleF(bx, r.Y + inset, bw, r.Height - 2f * inset), 5f, SelectionFill());
                ink = theme.OnAction;
            }
            GraphicsState st = g.Save();
            g.SetClip(new RectangleF(vr.X - 1f, vr.Y + 2f, vr.Width + 2f, r.Height - 4f), CombineMode.Intersect);
            Dp.Text(g, text, vf, ink, new RectangleF(vr.X - 4f, vr.Y, vr.Width + 4f, vr.Height), Dp.RightMid);
            if (active && (!selectAll || text.Length == 0) && paintedCaret)
            {
                int cp = Math.Max(0, Math.Min(caretPos, text.Length));
                float pw = Dp.Measure(g, text.Substring(0, cp), vf).Width;
                float cx = Math.Max(vr.X + 1f, Math.Min(vr.Right - 1f, tx + pw));
                Dp.Line(g, theme.Primary, cx, r.Y + 11f, cx, r.Bottom - 11f, 1.5f);
            }
            g.Restore(st);
            if (editable)
            {
                AddRegion(id, r, null, delegate { SetActiveField(id); }, null, true);
                focusOrder.Add(id);
            }
        }

        private void DrawToggle(Graphics g, RectangleF r, bool on, bool enabled)
        {
            Color track = on ? theme.Primary : theme.ControlFill;
            Color line = on ? theme.Primary : theme.ControlLine;
            Color knob = on ? theme.OnAction : theme.Muted;
            if (!enabled)
            {
                track = CanvasTheme.Blend(theme.Panel, track, 0.32f);
                line = CanvasTheme.Blend(theme.Panel, line, 0.32f);
                knob = theme.Disabled;
            }
            Dp.Round(g, r, r.Height / 2f, track, line, 1f);
            float d = r.Height - 6f;
            float kx = on ? r.Right - d - 3f : r.X + 3f;
            using (Brush b = new SolidBrush(knob)) g.FillEllipse(b, kx, r.Y + 3f, d, d);
        }

        // ---------------- Right card ----------------
        private int drawnDrawer = -1, drawnGroup, transitionStarted;
        private bool drawnConfirmation, drawerAnimating;
        private float tabOrigin, tabPosition;

        private float AdvanceDrawerTransition()
        {
            if (drawnDrawer != drawerIndex || drawnConfirmation != confirmationActive ||
                (drawerIndex == 1 && drawnGroup != settingsOpenGroup))
            {
                drawerAnimating = drawnDrawer >= 0 && motionEnabled;
                tabOrigin = tabPosition;
                transitionStarted = Environment.TickCount;
                drawnDrawer = drawerIndex;
                drawnGroup = settingsOpenGroup;
                drawnConfirmation = confirmationActive;
            }
            float progress = drawerAnimating ? TransitionProgress(transitionStarted, 190) : 1f;
            drawerAnimating = progress < 1f;
            tabPosition = tabOrigin + (drawerIndex - tabOrigin) * progress;
            return progress;
        }

        private void PaintRightCard(Graphics g, RectangleF card)
        {
            DrawCard(g, card, 18f);
            RectangleF inner = new RectangleF(card.X + 16f, card.Y + 14f, card.Width - 32f, card.Height - 27f);
            float y = inner.Y;
            Dp.Icon(g, "sliders", inner.X, y + 4f, 19f, theme.Primary);
            Dp.Text(g, "设备工具", UiFonts.Title, theme.Text, inner.X + 26f, y, 180f, 28f, Dp.LeftMid);

            tabStripRect = new RectangleF(inner.X, y + 36f, inner.Width, 36f);
            Dp.Round(g, tabStripRect, 14f, theme.Surface, Color.FromArgb(theme.IsLight ? 255 : 140, theme.Line), 1f);
            string[] tabNames = { "设备标定", "设备参数", "串口监视" };
            string[] tabIcons = { "ruler", "sliders", "terminal" };
            float stripPad = 3f, tabGap = 2f;
            float tabW = (tabStripRect.Width - stripPad * 2f - tabGap * 2f) / 3f;
            float progress = AdvanceDrawerTransition();
            RectangleF highlight = new RectangleF(tabStripRect.X + stripPad + tabPosition * (tabW + tabGap),
                tabStripRect.Y + stripPad, tabW, tabStripRect.Height - stripPad * 2f);
            Dp.FillRound(g, highlight, 11f, theme.AccentSoft);
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                RectangleF tr = new RectangleF(tabStripRect.X + stripPad + i * (tabW + tabGap), tabStripRect.Y + stripPad, tabW, tabStripRect.Height - stripPad * 2f);
                DrawButton(g, "tab" + i, tr, tabNames[i], tabIcons[i], BtnTone.Tab, !confirmationActive, delegate { SwitchDrawer(idx); },
                    11f, UiFonts.SmallBold, false, null, drawerIndex == i, null, theme.Surface);
            }
            bodyRect = new RectangleF(inner.X, tabStripRect.Bottom + 11f, inner.Width, Math.Max(80f, inner.Bottom - tabStripRect.Bottom - 11f));
            if (confirmationActive) PaintConfirmation(g, bodyRect);
            else if (drawerIndex == 0) PaintCalibration(g, bodyRect);
            else if (drawerIndex == 1) PaintSettings(g, bodyRect);
            else PaintMonitor(g, bodyRect);
            // Fade in the new page in place so its controls are immediately usable.
            if (progress < 1f)
                using (Brush veil = new SolidBrush(CanvasTheme.Alpha(theme.Panel, 0.42f * (1f - progress))))
                    g.FillRectangle(veil, RectangleF.Inflate(bodyRect, 3f, 2f));
        }

        // ---------------- Calibration page ----------------
        private void PaintCalibration(Graphics g, RectangleF body)
        {
            calBodyRect = body;
            float x = body.X, W = body.Width;
            float topY = body.Y;

            // 顶部录入栏与底部操作栏固定，只有中间标定表数据行在内部滚动（不再对整页做外层滚动）。
            GraphicsState pageState = g.Save();
            g.SetClip(body, CombineMode.Intersect);
            RectangleF previousClip = regionClip;
            bool previousClipOn = clipRegions;
            regionClip = body; clipRegions = true;

            Dp.Text(g, "端点采集", UiFonts.Strong, theme.Text, x, topY, 160f, 23f, Dp.LeftMid);
            Dp.Text(g, connectionHintText, UiFonts.Small, theme.Muted, x + W - 166f, topY, 166f, 23f, Dp.RightMidEllipsis);

            float endY = topY + 29f;
            float endGap = 10f, endW = (W - endGap) / 2f;
            PaintEndpointCard(g, new RectangleF(x, endY, endW, 54f), true, "缩回端", endpointMinText, "calMin", calMinEnabled);
            PaintEndpointCard(g, new RectangleF(x + endW + endGap, endY, endW, 54f), false, "伸出端", endpointMaxText, "calMax", calMaxEnabled);

            float inputY = topY + 91f;
            Dp.Text(g, "标定点录入", UiFonts.Strong, theme.Text, x, inputY, 160f, 28f, Dp.LeftMid);
            RectangleF captureR = new RectangleF(x + W - 156f, inputY, 156f, 28f);
            DrawButton(g, "captureAdc", captureR, pending != null && pending.Expected == "CAL_MEASURED" ? "正在测量…" : "测量该位置 ADC", "activity", BtnTone.PrimaryOutline, captureEnabled, MeasureCalibrationPoint,
                999f, UiFonts.Small, false, null, false, null, theme.Panel);

            float fieldsY = topY + 126f;
            float addW = 98f, gap = 8f;
            float fieldSpace = W - addW - gap * 2f;
            float posW = fieldSpace * 0.52f, adcW = fieldSpace - posW;
            RectangleF posR = new RectangleF(x, fieldsY, posW, 40f);
            RectangleF adcR = new RectangleF(posR.Right + gap, fieldsY, adcW, 40f);
            RectangleF addR = new RectangleF(x + W - addW, fieldsY, addW, 40f);
            decimal temp;
            bool badPosition = device != null && !TryNumber(pointBox, 0m, Distance.Mm(device.Span), 3, out temp);
            bool badRaw = !TryNumber(pointRawBox, 0m, 4095m, 0, out temp);
            DrawField(g, "point", posR, pointBox, FieldEditable("point"), "位置", badPosition, 12f);
            DrawField(g, "pointRaw", adcR, pointRawBox, FieldEditable("pointRaw"), "ADC", badRaw, 12f);
            DrawButton(g, "addPoint", addR, "增加点位", "plus", BtnTone.Primary, addPointEnabled, AddCalibrationPointFromEditor,
                14f, UiFonts.SmallBold, false, null, false, null, theme.Panel);

            float titleY = topY + 173f;
            Dp.Text(g, "标定表", UiFonts.Strong, theme.Text, x, titleY, 80f, 22f, Dp.LeftMid);
            if (points.Count > 0) Dp.Text(g, "双击数值编辑", UiFonts.Small, theme.Muted, x + 52f, titleY, 150f, 22f, Dp.LeftMid);
            Dp.Text(g, calibrationText, UiFonts.Small, theme.Muted, x + W - 140f, titleY, 140f, 22f, Dp.RightMidEllipsis);

            const float bottomBarH = 62f;
            float barTop = body.Bottom - bottomBarH;
            float tableY = topY + 199f;
            float tableH = Math.Max(92f, barTop - 8f - tableY);
            RectangleF table = new RectangleF(x, tableY, W, tableH);
            calTableRect = table;
            int visRows = Math.Max(1, (int)((table.Height - 31f) / 27f));
            calVisibleRows = visRows;
            int maxFirst = Math.Max(0, points.Count - visRows);
            if (calFirstRow > maxFirst) calFirstRow = maxFirst;
            if (calFirstRow < 0) calFirstRow = 0;

            Dp.Round(g, table, 14f, theme.Field, Color.FromArgb(theme.IsLight ? 255 : 150, theme.Line), 1f);
            float opColW = 80f;
            float opLeft = table.Right - opColW;
            float usable = Math.Max(80f, opLeft - table.X);
            float col2 = table.X + usable * 0.42f, col3 = table.X + usable * 0.72f;
            Dp.Text(g, "位置 (mm)", UiFonts.Small, theme.Muted, new RectangleF(table.X + 11f, table.Y, col2 - table.X - 14f, 29f), Dp.LeftMidEllipsis);
            Dp.Text(g, "ADC 原始值", UiFonts.Small, theme.Muted, new RectangleF(col2, table.Y, col3 - col2 - 6f, 29f), Dp.LeftMidEllipsis);
            Dp.Text(g, "点位", UiFonts.Small, theme.Muted, new RectangleF(col3, table.Y, Math.Max(10f, opLeft - col3 - 6f), 29f), Dp.LeftMidEllipsis);
            Dp.Text(g, "操作", UiFonts.Small, theme.Muted, new RectangleF(opLeft, table.Y, opColW - 16f, 29f), Dp.RightMid);
            Dp.Line(g, theme.TableRule, table.X + 1f, table.Y + 29f, table.Right - 1f, table.Y + 29f, 1f);

            RectangleF tableBody = new RectangleF(table.X + 1f, table.Y + 29f, table.Width - 2f, Math.Max(10f, table.Height - 30f));
            calTableBodyRect = tableBody;
            GraphicsState ts = g.Save();
            g.SetClip(tableBody, CombineMode.Intersect);
            Color trashInk = theme.Disabled;
            Color trashHoverInk = Color.FromArgb(0xD9, 0x30, 0x25);
            float actionYOff = (27f - 26f) / 2f;
            float rightEdge = table.Right - 16f;
            for (int r = 0; r < visRows; r++)
            {
                int idx = calFirstRow + r;
                if (idx >= points.Count) break;
                CalibrationPoint pt = points[idx];
                bool deleted = IsCalibrationRowSoftDeleted(pt);
                bool modified = IsCalibrationPointModified(pt);
                bool isNew = IsCalibrationPointNew(pt);
                Color ink = deleted ? theme.Disabled : theme.Text;
                Color kindInk = deleted ? theme.Disabled : theme.Muted;
                RectangleF row = new RectangleF(table.X + 1f, tableBody.Y + r * 27f, table.Width - 2f, 27f);
                if (!deleted && idx == selectedPoint)
                    Dp.FillRound(g, new RectangleF(row.X + 2f, row.Y + 1f, row.Width - 4f, row.Height - 2f), 7f, theme.RowSelected);
                else if (hoverId == "calRow" + idx)
                    Dp.FillRound(g, new RectangleF(row.X + 2f, row.Y + 1f, row.Width - 4f, row.Height - 2f), 7f, theme.RowHover);

                bool editingRow = editTableRow == idx;
                Dp.Text(g, Mm(Distance.Mm(pt.Position)), UiFonts.MonoSmall, ink, new RectangleF(row.X + 10f, row.Y, col2 - row.X - 14f, 27f), Dp.LeftMidEllipsis);
                Dp.Text(g, pt.Raw.ToString(CultureInfo.InvariantCulture), UiFonts.MonoSmall, ink, new RectangleF(col2, row.Y, col3 - col2 - 6f, 27f), Dp.LeftMidEllipsis);
                string kind = pt.Position == 0 ? "缩回端" : device != null && pt.Position == device.Span ? "伸出端" : "中间点";
                Dp.Text(g, kind, UiFonts.Small, kindInk, new RectangleF(col3, row.Y, Math.Max(10f, opLeft - col3 - 6f), 27f), Dp.LeftMidEllipsis);
                if (deleted)
                    Dp.Line(g, theme.Disabled, row.X + 10f, row.Y + row.Height / 2f, opLeft - 10f, row.Y + row.Height / 2f, 1.3f);

                RectangleF trashR = new RectangleF(rightEdge - 26f, row.Y + actionYOff, 26f, 26f);
                RectangleF revertR = new RectangleF(trashR.X - 4f - 26f, row.Y + actionYOff, 26f, 26f);
                if (editingRow && (editTableCol == 0 || editTableCol == 1) && activeField == "tableCell" && activeInput != null)
                {
                    RectangleF cell = editTableCol == 0 ? new RectangleF(row.X + 4f, row.Y + 2f, col2 - row.X - 8f, 23f)
                                                        : new RectangleF(col2 + 2f, row.Y + 2f, col3 - col2 - 4f, 23f);
                    Dp.Round(g, cell, 6f, theme.Field, theme.Primary, 1.4f);
                    Font cf = UiFonts.MonoSmall;
                    string cellText = activeInput.Text;
                    decimal position;
                    if (editTableCol == 0 && selectAll && TryNumber(activeInput, 0m, 500m, 3, out position))
                        cellText = Mm(position);
                    SizeF cs = Dp.Measure(g, cellText, cf);
                    float tx = cell.X + 5f;
                    if (selectAll && activeInput.Text.Length > 0)
                        Dp.FillRound(g, new RectangleF(tx - 2f, cell.Y + 3f, Math.Min(cs.Width + 4f, cell.Width - 6f), cell.Height - 6f), 4f, SelectionFill());
                    Dp.Text(g, cellText, cf, selectAll ? theme.OnAction : theme.Text, new RectangleF(tx, cell.Y, cell.Width - 8f, cell.Height), Dp.LeftMid);
                    if ((!selectAll || activeInput.Text.Length == 0) && paintedCaret)
                    {
                        int cp = Math.Max(0, Math.Min(caretPos, activeInput.Text.Length));
                        float cx = tx + Dp.Measure(g, activeInput.Text.Substring(0, cp), cf).Width;
                        Dp.Line(g, theme.Primary, cx, cell.Y + 4f, cx, cell.Bottom - 4f, 1.4f);
                    }
                    AddRegion("tableCell", cell, null, delegate { activeField = "tableCell"; selectAll = true; caretPos = activeInput.Text.Length; lastEditTick = DateTime.UtcNow; RequestFrame(); }, null, true);
                }
                else
                {
                    int rowIdx = idx;
                    AddRegion("calRow" + idx, new RectangleF(row.X, row.Y, row.Width, row.Height), null,
                        delegate { ClickCalibrationRow(rowIdx, mouseLogical.X, table.X, table.Width, opLeft); }, null, false);
                }

                if (deleted)
                {
                    int rowIdx = idx;
                    DrawCalibrationIconButton(g, "calRestore" + idx, trashR, "undo", theme.Primary, theme.AccentSoft, theme.Primary, theme.AccentSoft, true,
                        delegate { RestoreCalibrationRow(rowIdx); }, canEditPoints);
                }
                else
                {
                    int rowIdx = idx;
                    if (modified || isNew)
                        DrawCalibrationIconButton(g, "calRevert" + idx, revertR, "undo", theme.Muted, Color.Transparent, theme.Primary, theme.AccentSoft, false,
                            delegate { RevertCalibrationPoint(rowIdx); }, canEditPoints);
                    DrawCalibrationIconButton(g, "calTrash" + idx, trashR, "trash", trashInk, Color.Transparent, trashHoverInk, theme.DangerTint, false,
                        delegate { SoftDeleteCalibrationPoint(rowIdx); }, canEditPoints);
                }

                if (idx < points.Count - 1)
                    Dp.Line(g, theme.TableRule, row.X + 10f, row.Bottom - 0.5f, row.Right - 10f, row.Bottom - 0.5f, 1f);
            }
            if (points.Count == 0)
                Dp.Text(g, !Fresh ? "连接设备或选择离线演示" : !listReceived ? "等待标定表" : "先采集缩回端和伸出端，再添加中间点",
                    UiFonts.Body, theme.Muted, tableBody, Dp.CenterMidEllipsis);
            g.Restore(ts);

            // 仅表格数据行区域内部滚动条（默认 6 行无需滚动）。
            if (points.Count > visRows)
            {
                float trackX = table.Right - 10f, trackY = table.Y + 33f, trackW = 6f, trackH = Math.Max(12f, table.Height - 37f);
                calTableScrollTrack = new RectangleF(trackX, trackY, trackW, trackH);
                calTableThumbH = Math.Max(24f, trackH * Math.Min(1f, (float)visRows / points.Count));
                calTableThumbY = trackY + (trackH - calTableThumbH) * (maxFirst <= 0 ? 0f : (float)calFirstRow / maxFirst);
                Dp.FillRound(g, new RectangleF(trackX, calTableThumbY, trackW, calTableThumbH), 3f, CanvasTheme.Alpha(theme.Text, hoverId == "tableScrollDrag" ? 0.36f : 0.20f));
                RectangleF hitR = new RectangleF(trackX - 5f, trackY, 16f, trackH);
                AddRegion("tableScrollDrag", hitR, null, delegate { BeginTableScrollDrag(mouseLogical.Y); }, null, false);
            }
            else calTableScrollTrack = RectangleF.Empty;

            // 固定底部状态 + 清空/保存操作栏。
            Dp.Text(g, savedValueText, UiFonts.Small, savedColor, x + 2f, barTop, W - 4f, 18f, Dp.LeftMidEllipsis);
            float btnY = body.Bottom - 40f;
            float btnGap = 8f;
            float clearW = (W - btnGap) * 0.30f;
            RectangleF clearR = new RectangleF(x, btnY, clearW, 40f);
            RectangleF saveR = new RectangleF(clearR.Right + btnGap, btnY, W - clearW - btnGap, 40f);
            DrawButton(g, "clearCal", clearR, "清空标定", null, BtnTone.DangerOutline, clearCalEnabled, RequestClearCalibration,
                14f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
            DrawButton(g, "saveCal", saveR, "保存到控制板", null, HasCalibrationChanges ? BtnTone.Primary : BtnTone.Inactive, saveCalEnabled, SaveCalibrationToBoard,
                14f, UiFonts.SmallBold, false, null, false, null, theme.Panel);

            clipRegions = previousClipOn; regionClip = previousClip;
            g.Restore(pageState);
        }

        private void DrawCalibrationIconButton(Graphics g, string id, RectangleF r, string icon, Color ink, Color fill, Color hoverInk, Color hoverFill, bool alwaysFill, Action onClick, bool enabled)
        {
            bool hover = enabled && hoverId == id;
            GraphicsState zoom = BeginButtonHover(g, id, r, enabled);
            if (alwaysFill)
                Dp.FillRound(g, r, 8f, hover ? CanvasTheme.Blend(fill, hoverFill, 0.35f) : fill);
            else if (hover)
                Dp.FillRound(g, r, 8f, hoverFill);
            Dp.Icon(g, icon, r.X + 4f, r.Y + 4f, 18f, hover ? hoverInk : ink);
            if (zoom != null) g.Restore(zoom);
            if (enabled && onClick != null) AddRegion(id, r, onClick, null, null, false);
        }

        private void PaintEndpointCard(Graphics g, RectangleF r, bool minimum, string title, string status, string buttonId, bool buttonEnabled)
        {
            Dp.Round(g, r, 14f, theme.Surface, Color.FromArgb(theme.IsLight ? 255 : 90, theme.Line), 1f);
            Dp.Text(g, title, UiFonts.Strong, theme.Text, new RectangleF(r.X + 10f, r.Y + 6f, r.Width - 70f, 22f), Dp.LeftMid);
            Dp.Text(g, status, UiFonts.Small, theme.Muted, new RectangleF(r.X + 10f, r.Y + 27f, r.Width - 66f, 21f), Dp.LeftMidEllipsis);
            RectangleF br = new RectangleF(r.Right - 54f, r.Y + (r.Height - 28f) / 2f, 46f, 28f);
            DrawButton(g, buttonId, br, "采集", null, BtnTone.Outline, buttonEnabled, delegate { CapturePoint(minimum ? "CAL_MIN" : "CAL_MAX"); }, 14f, UiFonts.Small, false, null, false, null, theme.Surface);
        }

        private int lastCalRow = -1, lastCalCol = -1; private int lastCalClickTick;
        private void ClickCalibrationRow(int idx, float lx, float tableX, float tableW, float opLeft)
        {
            float usable = Math.Max(80f, opLeft - tableX);
            float col2 = tableX + usable * 0.42f, col3 = tableX + usable * 0.72f;
            int col = lx < col2 ? 0 : lx < col3 ? 1 : 2;
            int now = Environment.TickCount;
            if (idx == lastCalRow && col == lastCalCol && col <= 1 && now - lastCalClickTick < 420)
            {
                lastCalClickTick = 0;
                BeginCalibrationEdit(idx, col);
                RequestFrame();
                return;
            }
            selectedPoint = idx; lastCalRow = idx; lastCalCol = col; lastCalClickTick = now;
            UpdateControls(); RequestFrame();
        }
        private void BeginTableScrollDrag(float pointerY)
        {
            int maxFirst = Math.Max(0, points.Count - calVisibleRows);
            if (maxFirst <= 0 || calTableScrollTrack.Height <= 1f) return;
            float trackY = calTableScrollTrack.Y, trackH = calTableScrollTrack.Height, h = calTableThumbH;
            float range = Math.Max(1f, trackH - h);
            float top = Math.Max(0f, Math.Min(range, pointerY - trackY - h / 2f));
            calFirstRow = (int)Math.Round(top / range * maxFirst);
            calTableThumbY = trackY + (float)calFirstRow / maxFirst * range;
            scrollDragOffset = pointerY - calTableThumbY;
            dragKind = "tableScroll"; RequestFrame();
        }

        // ---------------- Settings page ----------------
        private void PaintSettings(Graphics g, RectangleF body)
        {
            float x = body.X, W = body.Width, y = body.Y;
            Dp.Text(g, "临时应用可试用参数，保存到控制板后断电保留。", UiFonts.Small, theme.Muted, x, y, W, 24f, Dp.LeftMidEllipsis);
            y += 30f;
            PaintSettingsHeader(g, x, y, W, 0, "位置参数");
            y += 36f;
            if (settingsOpenGroup == 0)
            {
                y = PaintSettingRow(g, x, y, W, "实际总行程", spanBox);
                y = PaintSettingRow(g, x, y, W, "接近距离", nearDistanceBox);
                y = PaintSettingRow(g, x, y, W, "到位容差", toleranceBox);
                y += 2f;
            }
            y += 8f;
            PaintSettingsHeader(g, x, y, W, 1, "运动参数");
            y += 36f;
            if (settingsOpenGroup == 1)
            {
                y = PaintSettingRow(g, x, y, W, "PWM 运行速度", speedBox);
                y = PaintSettingRow(g, x, y, W, "接近 PWM", nearPwmBox);
                y = PaintToggleRow(g, x, y, W, "反转电机伸出方向");
                y += 2f;
            }
            y += 8f;
            PaintSettingsHeader(g, x, y, W, 2, "电流保护");
            y += 36f;
            if (settingsOpenGroup == 2)
            {
                y = PaintSettingRow(g, x, y, W, "电流保护阈值估算", limitBox);
                y = PaintSettingRow(g, x, y, W, "启动过流延时", startupDelayBox);
                y = PaintSettingRow(g, x, y, W, "持续过流确认时间", overCurrentConfirmBox);
                y += 2f;
            }
            y += 8f;
            float gap = 10f, bw = (W - gap) / 2f;
            RectangleF applyR = new RectangleF(x, y, bw, 40f);
            RectangleF saveR = new RectangleF(x + bw + gap, y, bw, 40f);
            bool hasDraft = HasDraft;
            BtnTone applyTone = applyEmphasized ? BtnTone.Primary : hasDraft ? BtnTone.PrimaryOutline : BtnTone.Inactive;
            DrawButton(g, "applySettings", applyR, "应用（临时生效）", null, applyTone, applyEnabled, ApplySettings, 14f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
            BtnTone saveTone = settingsSaveEmphasized ? BtnTone.Primary : hasDraft ? BtnTone.PrimaryOutline : BtnTone.Inactive;
            DrawButton(g, "saveSettings", saveR, hasDraft ? "应用并保存" : "保存到控制板", null, saveTone, settingsSaveEnabled, SaveSettings, 14f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
            y += 46f;
            Dp.Text(g, draftHintText, UiFonts.Small, draftHintColor, x, y, W, 20f, Dp.LeftMidEllipsis);
        }
        private void PaintSettingsHeader(Graphics g, float x, float y, float W, int index, string title)
        {
            RectangleF hr = new RectangleF(x, y, W, 36f);
            string id = "settingsHeader" + index;
            bool hover = hoverId == id;
            GraphicsState zoom = BeginButtonHover(g, id, hr, true);
            Dp.Round(g, hr, 12f, hover ? theme.ControlHover : theme.Surface, Color.FromArgb(theme.IsLight ? 255 : 110, theme.Line), 1f);
            Dp.Text(g, title, UiFonts.Strong, theme.Text, x + 12f, y, W - 48f, 36f, Dp.LeftMid);
            Dp.Icon(g, settingsOpenGroup == index ? "up" : "down", x + W - 27f, y + 10f, 15f, theme.Muted);
            if (zoom != null) g.Restore(zoom);
            AddRegion(id, hr, delegate { ToggleSettingsGroup(index); });
        }
        private float PaintSettingRow(Graphics g, float x, float y, float W, string label, InputField field)
        {
            const float rowH = 36f;
            Dp.Text(g, label, UiFonts.Small, settingsFieldsEnabled ? theme.Text : theme.Disabled, new RectangleF(x + 2f, y, W - 138f, rowH), Dp.LeftMidEllipsis);
            RectangleF fr = new RectangleF(x + W - 128f, y + 4f, 128f, 28f);
            DrawField(g, field.Id, fr, field, FieldEditable(field.Id), null, false, 14f);
            Dp.Line(g, theme.TableRule, x, y + rowH - 0.5f, x + W, y + rowH - 0.5f, 1f);
            return y + rowH;
        }
        private float PaintToggleRow(Graphics g, float x, float y, float W, string label)
        {
            const float rowH = 40f;
            RectangleF row = new RectangleF(x, y, W, rowH);
            bool hover = hoverId == "invertToggle" && settingsFieldsEnabled;
            if (hover) Dp.FillRound(g, new RectangleF(x - 4f, y + 2f, W + 8f, rowH - 4f), 9f, CanvasTheme.Alpha(theme.ControlHover, 0.55f));
            Dp.Text(g, label, UiFonts.Small, settingsFieldsEnabled ? theme.Text : theme.Disabled, new RectangleF(x + 2f, y, W - 60f, rowH), Dp.LeftMid);
            RectangleF tr = new RectangleF(x + W - 46f, y + 8f, 44f, 24f);
            DrawToggle(g, tr, invertChecked, settingsFieldsEnabled);
            if (settingsFieldsEnabled) AddRegion("invertToggle", row, ToggleInvert);
            return y + rowH;
        }

        // ---------------- Serial monitor page ----------------
        private void PaintMonitor(Graphics g, RectangleF body)
        {
            float x = body.X, y = body.Y, W = body.Width;
            Dp.Text(g, "串口原始帧", UiFonts.Strong, theme.Text, x, y, W - 160f, 30f, Dp.LeftMid);
            RectangleF clearR = new RectangleF(x + W - 156f, y + 1f, 62f, 28f);
            RectangleF pauseR = new RectangleF(x + W - 88f, y + 1f, 88f, 28f);
            DrawButton(g, "wireClear", clearR, "清空", null, BtnTone.Neutral, true, ClearWire, 999f, UiFonts.Small, false, null, false, null, theme.Panel);
            DrawButton(g, "wirePause", pauseR, monitorPaused ? "恢复跟随" : "暂停滚动", null, BtnTone.Neutral, true, ToggleMonitorPause, 999f, UiFonts.Small, false, null, false, null, theme.Panel);
            float frameTop = y + 38f;
            monitorFrameRect = new RectangleF(x, frameTop, W, Math.Max(80f, body.Bottom - 26f - frameTop));
            Dp.Round(g, monitorFrameRect, 12f, theme.Field, Color.FromArgb(theme.IsLight ? 255 : 150, theme.Line), 1f);
            RectangleF inner = new RectangleF(monitorFrameRect.X + 12f, monitorFrameRect.Y + 9f, monitorFrameRect.Width - 24f, monitorFrameRect.Height - 18f);
            string text = wireSnapshot.Length > 0 ? wireSnapshot : "没有真实串口帧。";
            string[] raw = text.Replace("\r", "").Split('\n');
            int n = raw.Length; while (n > 1 && raw[n - 1].Length == 0) n--;
            float lineH = 18f;
            int vis = Math.Max(1, (int)(inner.Height / lineH));
            monitorVisibleLines = vis;
            if (!monitorPaused) monitorScrollBack = 0;
            monitorMaxBack = Math.Max(0, n - vis);
            monitorScrollBack = Math.Max(0, Math.Min(monitorMaxBack, monitorScrollBack));
            int end = n - monitorScrollBack, start = Math.Max(0, end - vis), count = Math.Min(vis, end - start);
            GraphicsState st = g.Save();
            g.SetClip(inner, CombineMode.Intersect);
            for (int i = 0; i < count; i++)
            {
                string line = raw[start + i];
                Color lc = line.IndexOf("  RX  ", StringComparison.Ordinal) >= 0 ? theme.Text : line.IndexOf("  TX  ", StringComparison.Ordinal) >= 0 ? theme.Primary : theme.Text;
                Dp.Text(g, line, UiFonts.Mono, lc, new RectangleF(inner.X, inner.Y + i * lineH, inner.Width, lineH), Dp.LeftMidEllipsis);
            }
            g.Restore(st);
            if (monitorMaxBack > 0)
            {
                float trackX = monitorFrameRect.Right - 8f, trackY = monitorFrameRect.Y + 8f, trackH = monitorFrameRect.Height - 16f;
                float thumbH = Math.Max(24f, trackH * Math.Min(1f, (float)vis / n));
                float thumbY = trackY + (trackH - thumbH) * (monitorMaxBack <= 0 ? 0f : (float)monitorScrollBack / monitorMaxBack);
                Dp.FillRound(g, new RectangleF(trackX, thumbY, 5f, thumbH), 2.5f, CanvasTheme.Alpha(theme.Text, 0.20f));
            }
            Dp.Text(g, MonitorStatusText, UiFonts.Small, theme.Muted, x, body.Bottom - 19f, W, 19f, Dp.LeftMidEllipsis);
        }

        // ---------------- Inline confirmation panel ----------------
        private void PaintConfirmation(Graphics g, RectangleF body)
        {
            float x = body.X, y = body.Y, W = body.Width;
            Dp.Text(g, ConfirmationTitle, UiFonts.Title, theme.Text, x, y, W, 30f, Dp.LeftMid);
            float cy = y + 38f;
            if (ConfirmationIsMeasure)
            {
                RectangleF fieldR = new RectangleF(x, cy, W, 44f);
                bool invalid = !MeasurePositionValid;
                DrawField(g, "measurePos", fieldR, measurePositionBox, FieldEditable("measurePos"), "标定位置", invalid, 14f);
                cy += 48f;
                bool hintErr; string hint = MeasureHintText(out hintErr);
                Dp.Text(g, hint, UiFonts.Small, hintErr ? theme.DangerText : theme.Muted, x + 2f, cy, W - 4f, 20f, Dp.LeftMidEllipsis);
                cy += 24f;
                RectangleF res = new RectangleF(x, cy, W, 88f);
                Dp.Round(g, res, 14f, theme.Surface, Color.FromArgb(theme.IsLight ? 255 : 110, theme.Line), 1f);
                float half = (W - 28f) / 2f;
                Dp.Text(g, "ADC 结果", UiFonts.Small, theme.Muted, new RectangleF(res.X + 14f, res.Y + 8f, half, 18f), Dp.LeftMid);
                Dp.Text(g, "采样范围", UiFonts.Small, theme.Muted, new RectangleF(res.X + 14f + half, res.Y + 8f, half, 18f), Dp.RightMid);
                Dp.Text(g, ConfirmationRaw.ToString(CultureInfo.InvariantCulture), UiFonts.MeasureValue, theme.Primary, new RectangleF(res.X + 14f, res.Y + 25f, half, 36f), Dp.LeftMid);
                Dp.Text(g, ConfirmationLow + " – " + ConfirmationHigh, UiFonts.MonoValue, theme.Text, new RectangleF(res.X + 14f + half, res.Y + 25f, half, 36f), Dp.RightMid);
                Dp.Text(g, "已去除最高值和最低值，取其余样本的平均值。", UiFonts.Small, theme.Muted, new RectangleF(res.X + 14f, res.Y + 63f, W - 28f, 18f), Dp.LeftMidEllipsis);
                cy += 88f + 12f;
                PaintConfirmButtons(g, body, cy + 4f);
            }
            else
            {
                RectangleF note = new RectangleF(x, cy, W, 88f);
                Dp.Round(g, note, 12f, ConfirmationDanger ? theme.DangerTint : theme.Surface, theme.Line, 1f);
                Dp.Wrapped(g, ConfirmationText, UiFonts.Body, theme.Text, RectangleF.Inflate(note, -14f, -14f));
                PaintConfirmButtons(g, body, note.Bottom + 16f);
            }
        }
        private void PaintConfirmButtons(Graphics g, RectangleF body, float y)
        {
            y = Math.Max(body.Y, Math.Min(body.Bottom - 38f, y));
            float gap = 10f;
            float confirmW = Math.Min(118f, (body.Width - gap) * 0.46f);
            float cancelW = Math.Min(92f, (body.Width - gap) * 0.34f);
            float x0 = body.Right - confirmW - gap - cancelW;
            RectangleF cancelR = new RectangleF(x0, y, cancelW, 38f);
            RectangleF confirmR = new RectangleF(x0 + cancelW + gap, y, confirmW, 38f);
            DrawButton(g, "confirmCancel", cancelR, "取消", null, BtnTone.Neutral, true, CancelCurrentDialog, 999f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
            DrawButton(g, "confirmOk", confirmR, ConfirmationVerb, null, ConfirmationDanger ? BtnTone.Danger : BtnTone.Primary, confirmEnabled && (!ConfirmationIsMeasure || MeasurePositionValid), ConfirmCurrentDialog, 999f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
        }
    }
}
