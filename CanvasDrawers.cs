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
            Color unitColor = editable ? theme.Muted : theme.Disabled;
            bool showSyncRawBtn = false;
            if (id == "pointRaw" && !active && Fresh && device != null && device.Raw >= 0 && device.Raw <= 4095 &&
                device.Status != "ADC_ERROR" && device.Status != "SENSOR_INVALID")
            {
                if (PointRawFollowsLive)
                {
                    unit = "实时";
                    unitColor = editable ? theme.Success : theme.Disabled;
                }
                else if (editable)
                {
                    showSyncRawBtn = true;
                }
            }
            float unitW = 0f;
            if (showSyncRawBtn)
            {
                unitW = 24f;
            }
            else if (unit.Length > 0)
            {
                unitW = Dp.Measure(g, unit, UiFonts.Small).Width + 5f;
                Dp.Text(g, unit, UiFonts.Small, unitColor,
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
                if (showSyncRawBtn)
                {
                    RectangleF syncR = new RectangleF(r.Right - 29f, r.Y + (r.Height - 24f) / 2f, 24f, 24f);
                    DrawCalibrationIconButton(g, "syncRaw", syncR, "refresh", theme.Muted, Color.Transparent, theme.Primary, theme.AccentSoft, false, SyncPointRawToLive, true);
                }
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
            bool inlineConfirmation = confirmationActive && !IsModalConfirmation;
            if (drawnDrawer != drawerIndex || drawnConfirmation != inlineConfirmation ||
                (drawerIndex == 1 && drawnGroup != settingsOpenGroup))
            {
                drawerAnimating = drawnDrawer >= 0 && motionEnabled;
                tabOrigin = tabPosition;
                transitionStarted = Environment.TickCount;
                drawnDrawer = drawerIndex;
                drawnGroup = settingsOpenGroup;
                drawnConfirmation = inlineConfirmation;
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
            // 非滚动页面容器裁剪框外扩 10px 出血余量，保证 Hover 放大 1.028x 后的抗锯齿描边和焦点光环不被页面边界削平。
            GraphicsState pageClipState = g.Save();
            rightPageClipRect = RectangleF.Inflate(bodyRect, 10f, 10f);
            g.SetClip(rightPageClipRect, CombineMode.Intersect);
            if (confirmationActive && !IsModalConfirmation) PaintConfirmation(g, bodyRect);
            else if (drawerIndex == 0) PaintCalibration(g, bodyRect);
            else if (drawerIndex == 1) PaintSettings(g, bodyRect);
            else PaintMonitor(g, bodyRect);
            // Fade in the new page in place so its controls are immediately usable.
            if (progress < 1f)
                using (Brush veil = new SolidBrush(CanvasTheme.Alpha(theme.Panel, 0.42f * (1f - progress))))
                    g.FillRectangle(veil, RectangleF.Inflate(bodyRect, 3f, 2f));
            g.Restore(pageClipState);
        }

        // ---------------- Calibration page ----------------
        private void PaintCalibration(Graphics g, RectangleF body)
        {
            calBodyRect = body;
            float x = body.X, W = body.Width;
            float topY = body.Y;

            // 顶部录入栏与底部操作栏固定，只有中间标定表数据行在内部滚动（移除原顶部双灰卡“端点采集”，释放约 85px 给标定表）。
            GraphicsState pageState = g.Save();
            RectangleF pageClip = RectangleF.Inflate(body, 10f, 10f);
            calibratedPageClipRect = pageClip;
            g.SetClip(pageClip, CombineMode.Intersect);
            RectangleF previousClip = regionClip;
            bool previousClipOn = clipRegions;
            regionClip = pageClip; clipRegions = true;

            float inputY = topY;
            Dp.Text(g, "标定点录入", UiFonts.Strong, theme.Text, x, inputY, 160f, 28f, Dp.LeftMid);
            RectangleF captureR = new RectangleF(x + W - 156f, inputY, 156f, 28f);
            DrawButton(g, "captureAdc", captureR, pending != null && pending.Expected == "CAL_MEASURED" ? "正在测量…" : "测量该位置 ADC", "activity", BtnTone.PrimaryOutline, captureEnabled, MeasureCalibrationPoint,
                999f, UiFonts.Small, false, null, false, null, theme.Panel);

            float fieldsY = topY + 35f;
            float addW = 98f, gap = 8f;
            float fieldSpace = W - addW - gap * 2f;
            float posW = fieldSpace * 0.50f, adcW = fieldSpace - posW;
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

            float titleY = topY + 86f;
            Dp.Text(g, "标定表", UiFonts.Strong, theme.Text, x, titleY, 72f, 24f, Dp.LeftMid);
            PaintCalibrationHeaderStatus(g, x, titleY, W);

            // 无未保存草稿时隐藏“有未保存更改”小字，把释放出的纵向高度全部分配给标定表数据视口。
            float btnY = body.Bottom - 40f;
            bool showSavedBadge = HasCalibrationChanges;
            float savedTop = btnY - 22f;
            float tableBottomLimit = btnY - (showSavedBadge ? 22f : 0f) - 8f;
            float tableY = topY + 114f;
            float tableH = Math.Max(92f, tableBottomLimit - tableY);
            RectangleF table = new RectangleF(x, tableY, W, tableH);
            calTableRect = table;
            int visRows = Math.Max(1, (int)((table.Height - 31f) / CalTableRowHeight));
            calVisibleRows = visRows;
            ClampTableScroll(tableScrollOffset, false);

            Dp.Round(g, table, 14f, theme.Field, Color.FromArgb(theme.IsLight ? 255 : 150, theme.Line), 1f);
            float opColW = 98f;
            float opLeft = table.Right - opColW;
            float usable = Math.Max(90f, opLeft - table.X);
            float col2 = table.X + usable * 0.37f, col3 = table.X + usable * 0.66f;
            Dp.Text(g, "位置 (mm)", UiFonts.Small, theme.Muted, new RectangleF(table.X + 14f, table.Y, col2 - table.X - 18f, 29f), Dp.LeftMidEllipsis);
            Dp.Text(g, "ADC 原始值", UiFonts.Small, theme.Muted, new RectangleF(col2 + 2f, table.Y, col3 - col2 - 8f, 29f), Dp.LeftMidEllipsis);
            Dp.Text(g, "点位", UiFonts.Small, theme.Muted, new RectangleF(col3 + 2f, table.Y, Math.Max(10f, opLeft - col3 - 8f), 29f), Dp.LeftMidEllipsis);
            Dp.Text(g, "操作", UiFonts.Small, theme.Muted, new RectangleF(opLeft, table.Y, opColW - 16f, 29f), Dp.RightMid);
            Dp.Line(g, theme.TableRule, table.X + 1f, table.Y + 29f, table.Right - 1f, table.Y + 29f, 1f);

            RectangleF tableBody = new RectangleF(table.X + 1f, table.Y + 29f, table.Width - 2f, Math.Max(10f, table.Height - 30f));
            calTableBodyRect = tableBody;
            RebuildCalibrationRowCache(visRows, tableBody);
            GraphicsState ts = g.Save();
            // 滚动数据视口仅裁剪上下边界，左右两侧外扩 8px，避免行内小图标按钮 Hover 放大后的外描边被裁切。
            calibrationTableClipRect = new RectangleF(tableBody.X - 8f, tableBody.Y, tableBody.Width + 16f, tableBody.Height);
            g.SetClip(calibrationTableClipRect, CombineMode.Intersect);

            Color trashInk = theme.Disabled;
            Color trashHoverInk = Color.FromArgb(0xD9, 0x30, 0x25);
            float rowH = CalTableRowHeight;
            float actionYOff = (rowH - 26f) / 2f;
            float rightEdge = table.Right - 16f;
            bool liveRawOk = canEditPoints && Fresh && device != null && device.Raw >= 0 && device.Raw <= 4095 &&
                             device.Status != "ADC_ERROR" && device.Status != "SENSOR_INVALID";
            bool conflictActive = conflictHighlightPosUm >= 0 && DateTime.UtcNow < conflictHighlightUntil;
            if (conflictActive) RequestFrame();

            for (int r = 0; r < visRows; r++)
            {
                int idx = calFirstRow + r;
                if (idx >= points.Count) break;
                CalibrationPoint pt = points[idx];
                bool deleted = IsCalibrationRowSoftDeleted(pt);
                bool modified = IsCalibrationPointModified(pt);
                bool isNew = IsCalibrationPointNew(pt);
                Color ink = deleted ? theme.Disabled : theme.Text;
                RectangleF row = new RectangleF(table.X + 1f, tableBody.Y + r * rowH, table.Width - 2f, rowH);
                bool editingRow = editTableRow == idx;
                bool editingCell = editingRow && (editTableCol == 0 || editTableCol == 1) && activeField == "tableCell" && activeInput != null;
                bool rowHovered = hoverId == "calRow" + idx || hoverId == "calCellPos" + idx || hoverId == "calCellAdc" + idx || hoverId == "calRole" + idx;
                bool isConflictRow = conflictActive && !deleted && pt.Position == conflictHighlightPosUm;

                // 编辑中的行锁定背景与悬停热区，避免悬停态切换导致编辑框像素偏移。
                RectangleF rowBg = new RectangleF(row.X + 2f, row.Y + 1f, row.Width - 4f, row.Height - 2f);
                if (isConflictRow)
                    Dp.Round(g, rowBg, 7f, theme.DangerTint, CanvasTheme.Alpha(theme.Danger, 0.60f), 1f);
                else if (!deleted && (idx == selectedPoint || editingRow))
                    Dp.FillRound(g, rowBg, 7f, theme.RowSelected);
                else if (!editingRow && rowHovered)
                    Dp.FillRound(g, rowBg, 7f, theme.RowHover);

                if (!deleted && (modified || isNew))
                {
                    using (Brush dirtyDot = new SolidBrush(theme.Warning))
                        g.FillEllipse(dirtyDot, row.X + 5.5f, row.Y + (rowH - 4.8f) / 2f, 4.8f, 4.8f);
                }

                RectangleF posCellR = new RectangleF(row.X + 10f, row.Y + 3f, col2 - row.X - 14f, rowH - 6f);
                RectangleF adcCellR = new RectangleF(col2 - 1f, row.Y + 3f, col3 - col2 - 5f, rowH - 6f);
                if (!deleted && canEditPoints && !editingCell)
                {
                    if (hoverId == "calCellPos" + idx)
                        Dp.Round(g, posCellR, 6f, CanvasTheme.Alpha(theme.Field, 0.72f), CanvasTheme.Alpha(theme.Primary, 0.58f), 1f);
                    else if (hoverId == "calCellAdc" + idx)
                        Dp.Round(g, adcCellR, 6f, CanvasTheme.Alpha(theme.Field, 0.72f), CanvasTheme.Alpha(theme.Primary, 0.58f), 1f);
                }

                string posText = FmtCalMm(pt.Position);
                string rawText = pt.Raw.ToString(CultureInfo.InvariantCulture);
                int roleCode = pt.Position == 0 ? 0 : (device != null && pt.Position == device.Span ? 2 : 1);
                string kind = roleCode == 0 ? "缩回端" : roleCode == 2 ? "伸出端" : "中间点";

                // 内联编辑激活时跳过该单元格静态文本，杜绝底层原数字与编辑文字重叠形成残影。
                if (!(editingCell && editTableCol == 0))
                    Dp.Text(g, posText, UiFonts.MonoSmall, ink, new RectangleF(row.X + 14f, row.Y, col2 - row.X - 18f, rowH), Dp.LeftMidEllipsis);
                if (!(editingCell && editTableCol == 1))
                    Dp.Text(g, rawText, UiFonts.MonoSmall, ink, new RectangleF(col2 + 3f, row.Y, col3 - col2 - 9f, rowH), Dp.LeftMidEllipsis);

                float pillW = Math.Min(70f, Math.Max(58f, opLeft - col3 - 6f));
                RectangleF rolePill = new RectangleF(col3 + 1f, row.Y + (rowH - 21f) / 2f, pillW, 21f);
                if (deleted)
                {
                    Dp.Text(g, kind, UiFonts.Small, theme.Disabled, new RectangleF(col3 + 3f, row.Y, Math.Max(10f, opLeft - col3 - 8f), rowH), Dp.LeftMidEllipsis);
                    // 分段删除线：仅覆盖每列文字自身宽度，不穿过列间空白区。
                    SizeF posSize = g.MeasureString(posText, UiFonts.MonoSmall);
                    SizeF rawSize = g.MeasureString(rawText, UiFonts.MonoSmall);
                    SizeF kindSize = g.MeasureString(kind, UiFonts.Small);
                    float strikeY = row.Y + row.Height / 2f;
                    float posX = row.X + 14f, rawX = col2 + 3f, kindX = col3 + 3f;
                    float strikePosW = Math.Min(posSize.Width, Math.Max(0f, col2 - posX - 6f));
                    float strikeRawW = Math.Min(rawSize.Width, Math.Max(0f, col3 - rawX - 8f));
                    float strikeKindW = Math.Min(kindSize.Width, Math.Max(0f, opLeft - kindX - 8f));
                    using (Pen strike = new Pen(theme.Disabled, 1f))
                    {
                        g.DrawLine(strike, posX, strikeY, posX + strikePosW, strikeY);
                        g.DrawLine(strike, rawX, strikeY, rawX + strikeRawW, strikeY);
                        g.DrawLine(strike, kindX, strikeY, kindX + strikeKindW, strikeY);
                    }
                }
                else
                {
                    PaintCalibrationRoleCapsule(g, idx, rolePill, kind, roleCode != 1, canEditPoints);
                }

                RectangleF trashR = new RectangleF(rightEdge - 26f, row.Y + actionYOff, 26f, 26f);
                RectangleF revertR = new RectangleF(trashR.X - 2f - 26f, row.Y + actionYOff, 26f, 26f);
                RectangleF sampleR = (modified || isNew)
                    ? new RectangleF(revertR.X - 2f - 26f, row.Y + actionYOff, 26f, 26f)
                    : new RectangleF(trashR.X - 2f - 26f, row.Y + actionYOff, 26f, 26f);

                if (editingCell)
                {
                    RectangleF cell = editTableCol == 0 ? posCellR : adcCellR;
                    Dp.Round(g, cell, 6f, theme.Field, theme.Primary, 1.4f);
                    Font cf = UiFonts.MonoSmall;
                    string cellText = activeInput.Text;
                    decimal position;
                    if (editTableCol == 0 && selectAll && TryNumber(activeInput, 0m, 500m, 3, out position))
                        cellText = Distance.Exact(position);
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
                    CalibrationPoint rowPt = pt;
                    AddRegion("calRow" + idx, new RectangleF(row.X, row.Y, row.Width, row.Height), null,
                        delegate
                        {
                            int liveIdx = points.IndexOf(rowPt);
                            if (liveIdx >= 0) { selectedPoint = liveIdx; UpdateControls(); RequestFrame(); }
                        }, null, false);
                    if (!deleted && canEditPoints)
                    {
                        AddRegion("calCellPos" + idx, posCellR,
                            delegate
                            {
                                int liveIdx = points.IndexOf(rowPt);
                                if (liveIdx >= 0) BeginCalibrationEdit(liveIdx, 0);
                            }, null, null, false);
                        AddRegion("calCellAdc" + idx, adcCellR,
                            delegate
                            {
                                int liveIdx = points.IndexOf(rowPt);
                                if (liveIdx >= 0) BeginCalibrationEdit(liveIdx, 1);
                            }, null, null, false);
                        RectangleF roleAnchor = rolePill;
                        AddRegion("calRole" + idx, rolePill,
                            delegate
                            {
                                int liveIdx = points.IndexOf(rowPt);
                                if (liveIdx >= 0) OpenCalibrationRolePopup(liveIdx, roleAnchor);
                            }, null, null, false);
                    }
                }

                if (deleted)
                {
                    CalibrationPoint rowPt = pt;
                    DrawCalibrationIconButton(g, "calRestore" + idx, trashR, "undo", theme.Primary, theme.AccentSoft, theme.Primary, theme.AccentSoft, true,
                        delegate { int liveIdx = points.IndexOf(rowPt); if (liveIdx >= 0) RestoreCalibrationRow(liveIdx); }, canEditPoints);
                }
                else
                {
                    CalibrationPoint rowPt = pt;
                    DrawCalibrationIconButton(g, "calSample" + idx, sampleR, "activity", liveRawOk ? theme.Muted : theme.Disabled, Color.Transparent, theme.Primary, theme.AccentSoft, false,
                        delegate { int liveIdx = points.IndexOf(rowPt); if (liveIdx >= 0) SampleCalibrationRowAdc(liveIdx); }, liveRawOk);
                    if (modified || isNew)
                        DrawCalibrationIconButton(g, "calRevert" + idx, revertR, "undo", theme.Muted, Color.Transparent, theme.Primary, theme.AccentSoft, false,
                            delegate { int liveIdx = points.IndexOf(rowPt); if (liveIdx >= 0) RevertCalibrationPoint(liveIdx); }, canEditPoints);
                    DrawCalibrationIconButton(g, "calTrash" + idx, trashR, "trash", trashInk, Color.Transparent, trashHoverInk, theme.DangerTint, false,
                        delegate { int liveIdx = points.IndexOf(rowPt); if (liveIdx >= 0) SoftDeleteCalibrationPoint(liveIdx); }, canEditPoints);
                }

                if (idx < points.Count - 1)
                    Dp.Line(g, theme.TableRule, row.X + 10f, row.Bottom - 0.5f, row.Right - 10f, row.Bottom - 0.5f, 1f);
            }
            if (points.Count == 0)
                Dp.Text(g, !Fresh ? "连接设备或选择离线演示" : !listReceived ? "等待标定表" : "点右上角补齐首尾端点，或在上方录入标定点",
                    UiFonts.Body, theme.Muted, tableBody, Dp.CenterMidEllipsis);
            g.Restore(ts);

            // 仅表格数据行区域内部滚动条（默认 9 行以内无需滚动）。
            if (points.Count > visRows)
            {
                int maxFirst = Math.Max(0, points.Count - visRows);
                float trackX = table.Right - 10f, trackY = table.Y + 33f, trackW = 6f, trackH = Math.Max(12f, table.Height - 37f);
                calTableScrollTrack = new RectangleF(trackX, trackY, trackW, trackH);
                calTableThumbH = Math.Max(24f, trackH * Math.Min(1f, (float)visRows / points.Count));
                calTableThumbY = trackY + (trackH - calTableThumbH) * (maxFirst <= 0 ? 0f : (float)calFirstRow / maxFirst);
                Dp.FillRound(g, new RectangleF(trackX, calTableThumbY, trackW, calTableThumbH), 3f, CanvasTheme.Alpha(theme.Text, hoverId == "tableScrollDrag" ? 0.36f : 0.20f));
                RectangleF hitR = new RectangleF(trackX - 5f, trackY, 16f, trackH);
                AddRegion("tableScrollDrag", hitR, null, delegate { BeginTableScrollDrag(mouseLogical.Y); }, null, false);
            }
            else calTableScrollTrack = RectangleF.Empty;

            // 底部状态 + 清空/保存操作栏：仅在存在未保存草稿时绘制琥珀色提示，无草稿时静默隐藏。
            if (showSavedBadge)
                Dp.Text(g, "● 有未保存更改", UiFonts.Small, theme.Warning, x + 2f, savedTop, W - 4f, 18f, Dp.LeftMidEllipsis);
            float btnGap = 8f;
            float clearW = (W - btnGap) * 0.30f;
            RectangleF clearR = new RectangleF(x, btnY, clearW, 40f);
            RectangleF saveR = new RectangleF(clearR.Right + btnGap, btnY, W - clearW - btnGap, 40f);
            DrawButton(g, "clearCal", clearR, "清空标定", null, BtnTone.SoftDanger, clearCalEnabled, RequestClearCalibration,
                14f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
            DrawButton(g, "saveCal", saveR, "保存到控制板", null, HasCalibrationChanges ? BtnTone.Primary : BtnTone.Inactive, saveCalEnabled, SaveCalibrationToBoard,
                14f, UiFonts.SmallBold, false, null, false, null, theme.Panel);

            clipRegions = previousClipOn; regionClip = previousClip;
            g.Restore(pageState);
        }

        private void PaintCalibrationHeaderStatus(Graphics g, float x, float titleY, float W)
        {
            if (!Fresh || !listReceived || device == null)
            {
                string hint = !Fresh ? connectionHintText : "正在读取标定表";
                Dp.Text(g, hint, UiFonts.Small, theme.Muted, x + W - 166f, titleY, 166f, 24f, Dp.RightMidEllipsis);
                return;
            }
            bool hasMin = PointAt(0) != null;
            bool hasMax = PointAt(device.Span) != null;
            if (hasMin && hasMax)
            {
                string readyLabel = "首尾端点已就绪";
                float tw = Dp.Measure(g, readyLabel, UiFonts.Small).Width;
                float pillW = tw + 24f;
                RectangleF pill = new RectangleF(x + W - pillW, titleY + 1f, pillW, 22f);
                Dp.FillRound(g, pill, 11f, theme.SuccessTint);
                using (Brush dot = new SolidBrush(theme.Success))
                    g.FillEllipse(dot, pill.X + 8f, pill.Y + (pill.Height - 5.5f) / 2f, 5.5f, 5.5f);
                Dp.Text(g, readyLabel, UiFonts.Small, theme.Success, new RectangleF(pill.X + 17f, pill.Y, pill.Width - 21f, pill.Height), Dp.LeftMid);
                return;
            }
            float rightX = x + W;
            if (!hasMax)
            {
                string maxLabel = "+ 补伸出端 " + Mm(Distance.Mm(device.Span));
                float bw = Math.Min(138f, Dp.Measure(g, maxLabel, UiFonts.Small).Width + 18f);
                RectangleF maxR = new RectangleF(rightX - bw, titleY, bw, 24f);
                DrawButton(g, "calQuickMax", maxR, maxLabel, null, BtnTone.EndpointCapsule, calMaxEnabled,
                    delegate { CapturePoint("CAL_MAX"); }, 12f, UiFonts.Small, false, null, false, null, theme.Panel);
                rightX = maxR.X - 6f;
            }
            if (!hasMin)
            {
                string minLabel = "+ 补缩回端 0.00";
                float bw = Math.Min(130f, Dp.Measure(g, minLabel, UiFonts.Small).Width + 18f);
                RectangleF minR = new RectangleF(rightX - bw, titleY, bw, 24f);
                DrawButton(g, "calQuickMin", minR, minLabel, null, BtnTone.EndpointCapsule, calMinEnabled,
                    delegate { CapturePoint("CAL_MIN"); }, 12f, UiFonts.Small, false, null, false, null, theme.Panel);
            }
        }

        private void PaintCalibrationRoleCapsule(Graphics g, int idx, RectangleF r, string label, bool isEndpoint, bool editable)
        {
            string id = "calRole" + idx;
            float mix = editable ? HoverMix(id) : 0f;
            bool openHere = popupOpen && popupKind == "calRole" && rolePopupRow == idx;
            if (openHere) mix = 1f;
            Color baseFill = isEndpoint
                ? (theme.IsLight ? Color.FromArgb(0xE8, 0xF0, 0xFE) : CanvasTheme.Blend(theme.Field, theme.Primary, 0.17f))
                : (theme.IsLight ? Color.FromArgb(0xF1, 0xF3, 0xF4) : Color.FromArgb(0x2B, 0x2D, 0x31));
            Color hoverFill = isEndpoint
                ? (theme.IsLight ? Color.FromArgb(0xD2, 0xE3, 0xFC) : CanvasTheme.Blend(theme.Field, theme.Primary, 0.28f))
                : theme.ControlHover;
            Color baseLine = isEndpoint
                ? CanvasTheme.Alpha(theme.Primary, theme.IsLight ? 0.28f : 0.34f)
                : CanvasTheme.Alpha(theme.ControlLine, theme.IsLight ? 0.45f : 0.32f);
            Color hoverLine = isEndpoint ? theme.Primary : HoverLineColor(theme.ControlLine);
            Color baseInk = isEndpoint ? theme.Primary : theme.Muted;
            Color hoverInk = isEndpoint ? theme.Primary : theme.Text;

            Color fill = CanvasTheme.Blend(baseFill, hoverFill, mix);
            Color line = CanvasTheme.Blend(baseLine, hoverLine, mix);
            Color ink = CanvasTheme.Blend(baseInk, hoverInk, mix);

            GraphicsState st = BeginButtonTransform(g, id, r, editable, 1.04f);
            Dp.Round(g, r, r.Height / 2f, fill, line, openHere ? 1.3f : 1f);
            if (editable)
            {
                Dp.Text(g, label, UiFonts.Small, ink, new RectangleF(r.X + 8f, r.Y, Math.Max(10f, r.Width - 21f), r.Height), Dp.LeftMidEllipsis);
                float cx = r.Right - 10.5f, cy = r.Y + r.Height / 2f + 0.3f;
                using (Pen cp = new Pen(CanvasTheme.Alpha(ink, 0.90f), 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    g.DrawLines(cp, new PointF[] { new PointF(cx - 2.8f, cy - 1.5f), new PointF(cx, cy + 1.5f), new PointF(cx + 2.8f, cy - 1.5f) });
                }
            }
            else
            {
                Dp.Text(g, label, UiFonts.Small, ink, new RectangleF(r.X + 4f, r.Y, r.Width - 8f, r.Height), Dp.CenterMidEllipsis);
            }
            if (st != null) g.Restore(st);
        }

        private void DrawCalibrationIconButton(Graphics g, string id, RectangleF r, string icon, Color ink, Color fill, Color hoverInk, Color hoverFill, bool alwaysFill, Action onClick, bool enabled)
        {
            float mix = enabled ? HoverMix(id) : 0f;
            Color targetFill = alwaysFill ? CanvasTheme.Blend(fill, hoverFill, 0.35f) : hoverFill;
            Color paintFill;
            if (alwaysFill) paintFill = CanvasTheme.Blend(fill, targetFill, mix);
            else paintFill = mix <= 0f ? Color.Transparent : Color.FromArgb((int)Math.Round(hoverFill.A * mix), hoverFill.R, hoverFill.G, hoverFill.B);
            // 表格内小图标按钮 Hover 平滑放大至 1.08f，按下缩至 0.98f，围绕自身中心做局部矩阵缩放，命中框保持布局原尺寸。
            GraphicsState iconState = BeginButtonTransform(g, id, r, enabled, 1.08f);
            if (paintFill.A > 0) Dp.FillRound(g, r, 8f, paintFill);
            Color paintInk = enabled ? CanvasTheme.Blend(ink, hoverInk, mix) : ink;
            if (icon == "undo")
                Dp.DrawUndoIcon(g, paintInk, r.X + r.Width / 2f, r.Y + r.Height / 2f, 15f, 1.6f);
            else
                Dp.Icon(g, icon, r.X + 4f, r.Y + 4f, 18f, paintInk);
            if (iconState != null) g.Restore(iconState);
            if (enabled && onClick != null) AddRegion(id, r, onClick, null, null, false);
        }

        private void BeginTableScrollDrag(float pointerY)
        {
            int maxFirst = Math.Max(0, points.Count - calVisibleRows);
            if (maxFirst <= 0 || calTableScrollTrack.Height <= 1f) return;
            float trackY = calTableScrollTrack.Y, trackH = calTableScrollTrack.Height, h = calTableThumbH;
            float range = Math.Max(1f, trackH - h);
            float top = Math.Max(0f, Math.Min(range, pointerY - trackY - h / 2f));
            SetCalibrationFirstRow((int)Math.Round(top / range * maxFirst));
            calTableThumbY = trackY + (float)calFirstRow / maxFirst * range;
            scrollDragOffset = pointerY - calTableThumbY;
            dragKind = "tableScroll"; RequestFrame();
        }

        // ---------------- Settings page ----------------
        private void PaintSettings(Graphics g, RectangleF body)
        {
            float x = body.X, W = body.Width;
            float btnY = body.Bottom - 40f;
            float hintTop = btnY - 22f;
            settingsHintRect = new RectangleF(x, hintTop, W, 18f);
            bool hasDraft = HasDraft;
            bool flashDirty = device != null && device.Dirty == 1;
            settingsHintVisible = hasDraft || flashDirty || HasCalibrationChanges;
            if (settingsHintVisible)
                Dp.Text(g, draftHintText, UiFonts.Small, draftHintColor, settingsHintRect, Dp.LeftMidEllipsis);

            // 废除手风琴：3 组固定展开的容器自上而下平铺，均匀填满 Tab 栏与底部按钮栏之间的高度。
            const float groupGap = 11f;
            float groupsTop = body.Y;
            float groupsBottom = hintTop - 6f;
            float groupH = Math.Max(112f, (groupsBottom - groupsTop - groupGap * 2f) / 3f);
            paramTileRects.Clear();
            PaintSettingsGroup(g, new RectangleF(x, groupsTop, W, groupH), 0, "位置参数");
            PaintSettingsGroup(g, new RectangleF(x, groupsTop + groupH + groupGap, W, groupH), 1, "运动参数");
            PaintSettingsGroup(g, new RectangleF(x, groupsTop + (groupH + groupGap) * 2f, W, groupH), 2, "电流保护");

            float gap = 10f, bw = (W - gap) / 2f;
            settingsApplyRect = new RectangleF(x, btnY, bw, 40f);
            settingsSaveRect = new RectangleF(x + bw + gap, btnY, bw, 40f);
            BtnTone applyTone = hasDraft ? BtnTone.SoftPrimary : BtnTone.Inactive;
            BtnTone saveTone = (hasDraft || settingsSaveEmphasized) ? BtnTone.Primary : BtnTone.Inactive;
            DrawButton(g, "applySettings", settingsApplyRect, "应用 (临时生效)", null, applyTone, applyEnabled, ApplySettings,
                14f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
            DrawButton(g, "saveSettings", settingsSaveRect, hasDraft ? "应用并保存" : "保存到控制板", null, saveTone, settingsSaveEnabled, SaveSettings,
                14f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
        }

        private void PaintSettingsGroup(Graphics g, RectangleF r, int index, string title)
        {
            settingsGroupRects[index] = r;
            Color groupFill = theme.IsLight ? Color.FromArgb(0xF8, 0xF9, 0xFA) : Color.FromArgb(0x24, 0x25, 0x28);
            Color groupLine = theme.IsLight ? Color.FromArgb(0xE8, 0xEA, 0xED) : Color.FromArgb(0x35, 0x37, 0x3A);
            Dp.Round(g, r, 14f, groupFill, groupLine, 1f);
            Dp.Text(g, title, UiFonts.SettingsGroup, theme.Text, new RectangleF(r.X + 12f, r.Y + 7f, r.Width - 24f, 22f), Dp.LeftMidEllipsis);

            float padX = 10f, tileGap = 8f;
            float innerW = r.Width - padX * 2f;
            float colW = (innerW - tileGap * 2f) / 3f;
            float tileH = r.Height >= 112f ? 64f : 60f;
            float tileY = r.Y + Math.Min(39f, Math.Max(31f, r.Height - tileH - 8f));
            float x0 = r.X + padX;
            if (index == 0)
            {
                PaintParamTile(g, new RectangleF(x0, tileY, colW, tileH), "span", "实际总行程", spanBox, "mm", false);
                PaintParamTile(g, new RectangleF(x0 + colW + tileGap, tileY, colW, tileH), "nearDistance", "接近距离", nearDistanceBox, "mm", false);
                PaintParamTile(g, new RectangleF(x0 + (colW + tileGap) * 2f, tileY, colW, tileH), "tolerance", "到位容差", toleranceBox, "mm", false);
            }
            else if (index == 1)
            {
                PaintParamTile(g, new RectangleF(x0, tileY, colW, tileH), "speed", "PWM 运行速度", speedBox, "%", false);
                PaintParamTile(g, new RectangleF(x0 + colW + tileGap, tileY, colW, tileH), "nearPwm", "接近 PWM", nearPwmBox, "%", false);
                PaintParamTile(g, new RectangleF(x0 + (colW + tileGap) * 2f, tileY, colW, tileH), "invertToggle", "反转电机伸出方向", null, "", true);
            }
            else
            {
                PaintParamTile(g, new RectangleF(x0, tileY, colW, tileH), "limit", "电流保护阈值估算", limitBox, "mA", false);
                PaintParamTile(g, new RectangleF(x0 + colW + tileGap, tileY, colW, tileH), "startupDelay", "启动过流延时", startupDelayBox, "ms", false);
                PaintParamTile(g, new RectangleF(x0 + (colW + tileGap) * 2f, tileY, colW, tileH), "overCurrentConfirm", "持续过流确认时间", overCurrentConfirmBox, "ms", false);
            }
        }

        private void PaintParamTile(Graphics g, RectangleF r, string id, string label, InputField field, string unit, bool isToggle)
        {
            paramTileRects[id] = r;
            bool enabled = isToggle ? settingsFieldsEnabled : FieldEditable(id);
            bool active = isToggle ? activeField == "invert" : activeField == id;
            bool dirty = SettingTileDirty(isToggle ? "invert" : id);
            float mix = enabled ? HoverMix(id) : 0f;
            Color fill = theme.IsLight ? Color.White : Color.FromArgb(0x30, 0x31, 0x34);
            Color hoverFill = theme.IsLight ? Color.FromArgb(0xF8, 0xF9, 0xFA) : Color.FromArgb(0x3C, 0x40, 0x43);
            Color line = theme.IsLight ? Color.FromArgb(0xDA, 0xDC, 0xE0) : Color.FromArgb(0x3C, 0x40, 0x43);
            if (!enabled)
            {
                fill = CanvasTheme.Blend(theme.Panel, fill, 0.36f);
                line = CanvasTheme.Blend(theme.Panel, line, 0.45f);
            }
            else if (mix > 0f)
            {
                fill = CanvasTheme.Blend(fill, hoverFill, mix);
                line = CanvasTheme.Blend(line, HoverLineColor(line), mix);
            }
            float borderW = 1f;
            if (active && enabled) { line = theme.Primary; borderW = 1.8f; }
            else if (dirty) { line = enabled ? theme.Warning : CanvasTheme.Blend(theme.Panel, theme.Warning, 0.45f); borderW = 1.5f; }

            GraphicsState anim = BeginButtonTransform(g, id, r, enabled, settingsTileHoverScale);
            Dp.Round(g, r, 12f, fill, line, borderW);
            float padX = 12f;
            Dp.Text(g, label, UiFonts.StatLabel, enabled ? theme.Muted : theme.Disabled,
                new RectangleF(r.X + padX, r.Y + 8f, Math.Max(10f, r.Width - padX - 6f), 18f), Dp.LeftMidEllipsis);
            if (dirty)
            {
                using (Brush dot = new SolidBrush(enabled ? theme.Warning : CanvasTheme.Blend(fill, theme.Warning, 0.48f)))
                    g.FillEllipse(dot, r.Right - 15f, r.Y + 10.5f, 6f, 6f);
            }

            if (isToggle)
            {
                float rowCenter = r.Bottom - 18f;
                string state = invertChecked ? "已反转" : "默认正向";
                Dp.Text(g, state, UiFonts.ParamState, enabled ? theme.Text : theme.Disabled,
                    new RectangleF(r.X + padX, rowCenter - 13f, Math.Max(10f, r.Width - padX * 2f - 48f), 26f), Dp.LeftMidEllipsis);
                RectangleF tr = new RectangleF(r.Right - padX - 40f, rowCenter - 11f, 40f, 22f);
                DrawToggle(g, tr, invertChecked, enabled);
            }
            else
            {
                bool hasText = field != null && !String.IsNullOrEmpty(field.Text);
                string text = hasText ? field.Text : "--";
                decimal mm;
                if (hasText && unit == "mm" && (!active || selectAll) && TryNumber(field, 0m, 500m, 3, out mm))
                    text = Mm(mm);
                Font vf = UiFonts.ParamValue;
                float tx = r.X + padX;
                float baselineY = r.Bottom - 11f;
                SizeF ts = Dp.Measure(g, text, vf);
                Color valueInk = hasText && enabled ? theme.Text : theme.Disabled;
                if (active && selectAll && hasText)
                {
                    float selW = Math.Min(r.Width - padX * 2f, ts.Width + 9f);
                    Dp.FillRound(g, new RectangleF(tx - 4f, r.Bottom - 30f, selW, 25f), 5f, SelectionFill());
                    DrawBaselineText(g, text, vf, theme.OnAction, tx, baselineY);
                }
                else
                {
                    DrawBaselineText(g, text, vf, valueInk, tx, baselineY);
                    if (active && paintedCaret)
                    {
                        int cp = Math.Max(0, Math.Min(caretPos, field.Text.Length));
                        float pw = Dp.Measure(g, field.Text.Substring(0, cp), vf).Width;
                        float cx = tx + pw;
                        if (cx < r.Right - padX) Dp.Line(g, theme.Primary, cx, r.Y + 35f, cx, r.Bottom - 10f, 1.4f);
                    }
                }
                if (!String.IsNullOrEmpty(unit))
                {
                    float uw = Dp.Measure(g, unit, UiFonts.ParamUnit).Width;
                    DrawBaselineText(g, unit, UiFonts.ParamUnit, enabled ? theme.Muted : theme.Disabled, r.Right - padX - uw, baselineY);
                }
            }
            if (anim != null) g.Restore(anim);

            if (enabled)
            {
                if (isToggle)
                {
                    AddRegion("invertToggle", r, delegate { SetActiveField("invert"); ToggleInvert(); });
                    focusOrder.Add("invert");
                }
                else
                {
                    string fieldId = id;
                    AddRegion(fieldId, r, null, delegate { SetActiveField(fieldId); }, null, true);
                    focusOrder.Add(fieldId);
                }
            }
        }

        // ---------------- Serial monitor page ----------------
        private void PaintMonitor(Graphics g, RectangleF body)
        {
            float x = body.X, y = body.Y, W = body.Width;
            bool narrowDrawer = W < 368f;
            float exportW = narrowDrawer ? 92f : 110f;
            float pauseW = narrowDrawer ? 72f : 88f;
            float clearW = narrowDrawer ? 52f : 62f;
            float gap = 6f;
            RectangleF pauseR = new RectangleF(x + W - pauseW, y + 1f, pauseW, 28f);
            RectangleF clearR = new RectangleF(pauseR.X - gap - clearW, y + 1f, clearW, 28f);
            RectangleF exportR = new RectangleF(clearR.X - gap - exportW, y + 1f, exportW, 28f);
            float titleW = exportR.X - x - gap;
            if (titleW >= 48f)
                Dp.Text(g, narrowDrawer ? "原始帧" : "串口原始帧", UiFonts.Strong, theme.Text, x, y, titleW, 30f, Dp.LeftMidEllipsis);
            string exportLabel = MotionRunCount > 0 ? ("导出日志 (" + MotionRunCount + ")") : "导出运动日志";
            BtnTone exportTone = MotionRunCount > 0 ? BtnTone.SoftPrimary : BtnTone.Neutral;
            DrawButton(g, "exportMotionLog", exportR, exportLabel, null, exportTone, true, ExportMotionLog, 999f, UiFonts.Small, false, null, false, null, theme.Panel);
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
            g.SetClip(new RectangleF(inner.X - 8f, inner.Y, inner.Width + 16f, inner.Height), CombineMode.Intersect);
            for (int i = 0; i < count; i++)
            {
                string line = raw[start + i];
                Color lc = line.IndexOf("  RX  M,CORR,", StringComparison.Ordinal) >= 0 ? theme.Warning : line.IndexOf("  RX  M,", StringComparison.Ordinal) >= 0 ? theme.Success : line.IndexOf("  RX  ", StringComparison.Ordinal) >= 0 ? theme.Text : line.IndexOf("  TX  ", StringComparison.Ordinal) >= 0 ? theme.Primary : theme.Text;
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

        // 覆盖已有标定点：全窗口半透明遮罩 + 窗口正中央 410×204 双卡对比模态弹窗。
        private void PaintOverwriteModal(Graphics g)
        {
            float w = winW, h = winH;
            Color scrim = theme.IsLight ? Color.FromArgb(90, 32, 33, 36) : Color.FromArgb(145, 0, 0, 0);
            using (Brush sb = new SolidBrush(scrim)) g.FillRectangle(sb, 0f, 0f, w, h);
            AddRegion("modalScrim", new RectangleF(0f, 0f, w, h), null, null, null, false);

            float modalW = 410f, modalH = 204f;
            RectangleF card = new RectangleF((w - modalW) / 2f, (h - modalH) / 2f, modalW, modalH);
            overwriteModalRect = card;

            // 柔和阴影：多层低透明度圆角底影，不引入额外位图；浅色模式最大 Alpha 严格控制在 26 以内。
            int shadowMax = theme.IsLight ? 16 : 24;
            int shadowStep = theme.IsLight ? 3 : 5;
            for (int i = 1; i <= 4; i++)
            {
                float spread = i * 2.2f;
                int alpha = shadowMax - i * shadowStep;
                RectangleF shadow = new RectangleF(card.X - spread, card.Y - spread + 3f + i * 0.8f, card.Width + spread * 2f, card.Height + spread * 2f);
                Dp.FillRound(g, shadow, 18f + spread, Color.FromArgb(alpha, 0, 0, 0));
            }
            Color cardBorder = theme.IsLight ? theme.Line : Color.FromArgb(95, 99, 104);
            Dp.Round(g, card, 18f, theme.Panel, cardBorder, 1f);

            const float pad = 20f;
            // 第 1 层：标题行（琥珀色警示块 + 15pt 加粗标题 + 右侧位置胶囊）。
            RectangleF iconBox = new RectangleF(card.X + pad, card.Y + pad, 28f, 28f);
            Color amberFill = theme.IsLight ? Color.FromArgb(0xFE, 0xF7, 0xE0) : CanvasTheme.Alpha(theme.Warning, 0.20f);
            Dp.FillRound(g, iconBox, 8f, amberFill);
            Color amberInk = theme.Warning;
            float icx = iconBox.X + iconBox.Width / 2f, icy = iconBox.Y + iconBox.Height / 2f;
            using (Pen ep = new Pen(amberInk, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(ep, icx, icy - 6f, icx, icy + 1f);
            using (Brush eb = new SolidBrush(amberInk)) g.FillEllipse(eb, icx - 1.4f, icy + 4.2f, 2.8f, 2.8f);

            string posText = Mm(Distance.Mm(confirmationPositionUm)) + " mm";
            SizeF pillSize = Dp.Measure(g, posText, UiFonts.ModalPill);
            float pillW = pillSize.Width + 24f, pillH = 26f;
            RectangleF pill = new RectangleF(card.Right - pad - pillW, card.Y + pad + 1f, pillW, pillH);
            Dp.FillRound(g, pill, pillH / 2f, theme.AccentSoft);
            Dp.Text(g, posText, UiFonts.ModalPill, theme.Primary, pill, Dp.CenterMid);

            RectangleF titleRect = new RectangleF(iconBox.Right + 10f, card.Y + pad, Math.Max(80f, pill.X - iconBox.Right - 20f), 28f);
            Dp.Text(g, "覆盖已有标定点？", UiFonts.ModalTitle, theme.Text, titleRect, Dp.LeftMidEllipsis);

            // 第 2 层：左右双卡对比区，总高 78px（44% / 12% / 44%）。
            float compareY = card.Y + 58f, compareH = 78f;
            float areaX = card.X + pad, areaW = modalW - pad * 2f;
            float oldW = areaW * 0.44f, midW = areaW * 0.12f, newW = areaW * 0.44f;
            RectangleF oldCard = new RectangleF(areaX, compareY, oldW, compareH);
            RectangleF midRect = new RectangleF(oldCard.Right, compareY, midW, compareH);
            RectangleF newCard = new RectangleF(midRect.Right, compareY, newW, compareH);
            overwriteOldCardRect = oldCard; overwriteNewCardRect = newCard;

            Dp.FillRound(g, oldCard, 12f, theme.IsLight ? Color.FromArgb(0xF1, 0xF3, 0xF4) : Color.FromArgb(0x20, 0x21, 0x24));
            Dp.Text(g, "原标定值 (ADC)", UiFonts.ModalLabel, theme.Muted, new RectangleF(oldCard.X + 12f, oldCard.Y + 9f, oldCard.Width - 24f, 18f), Dp.LeftMid);
            string oldText = confirmationOldAdc.ToString(CultureInfo.InvariantCulture);
            RectangleF oldNumRect = new RectangleF(oldCard.X + 12f, oldCard.Y + 26f, oldCard.Width - 24f, 42f);
            Dp.Text(g, oldText, UiFonts.ModalOldValue, theme.Muted, oldNumRect, Dp.LeftMid);
            SizeF oldTextSize = Dp.Measure(g, oldText, UiFonts.ModalOldValue);
            using (Pen strike = new Pen(theme.Muted, 1f))
            {
                float sw = Math.Min(oldTextSize.Width, oldNumRect.Width);
                float sy = oldNumRect.Y + oldNumRect.Height / 2f - 1f;
                g.DrawLine(strike, oldNumRect.X, sy, oldNumRect.X + sw, sy);
            }

            // 箭头下移对齐左右新旧 ADC 大数字的几何中心（两张数字矩形中心均在 compareY + 47）。
            float acx = midRect.X + midRect.Width / 2f, acy = compareY + 47f;
            using (Pen arrow = new Pen(theme.Muted, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLine(arrow, acx - 8.5f, acy, acx + 8.5f, acy);
                g.DrawLines(arrow, new PointF[]
                {
                    new PointF(acx + 4f, acy - 4.6f),
                    new PointF(acx + 8.5f, acy),
                    new PointF(acx + 4f, acy + 4.6f)
                });
            }

            Dp.Round(g, newCard, 12f, theme.AccentSoft, theme.Primary, 1f);
            int delta = confirmationNewAdc - confirmationOldAdc;
            Dp.Text(g, "新标定值 (ADC)", UiFonts.ModalLabel, theme.Primary, new RectangleF(newCard.X + 12f, newCard.Y + 9f, newCard.Width * 0.6f, 18f), Dp.LeftMid);
            string deltaText = (delta > 0 ? "+" : "") + delta.ToString(CultureInfo.InvariantCulture);
            Dp.Text(g, deltaText, UiFonts.ModalDelta, theme.Primary, new RectangleF(newCard.X + newCard.Width * 0.55f, newCard.Y + 9f, newCard.Width * 0.45f - 12f, 18f), Dp.RightMid);
            Dp.Text(g, confirmationNewAdc.ToString(CultureInfo.InvariantCulture), UiFonts.ModalNewValue, theme.Primary, new RectangleF(newCard.X + 12f, newCard.Y + 24f, newCard.Width - 24f, 46f), Dp.LeftMid);

            // 第 4 层：底部右对齐胶囊按钮（移除辅助说明行后，弹窗总高收紧至 204）。
            float btnY = card.Bottom - pad - 36f;
            RectangleF confirmR = new RectangleF(card.Right - pad - 108f, btnY, 108f, 36f);
            RectangleF cancelR = new RectangleF(confirmR.X - 10f - 84f, btnY, 84f, 36f);
            DrawButton(g, "confirmCancel", cancelR, "取消", null, BtnTone.Neutral, true, CancelCurrentDialog, 999f, UiFonts.ModalButton, false, null, false, null, theme.Panel);
            DrawButton(g, "confirmOk", confirmR, "确认覆盖", null, BtnTone.Primary, confirmEnabled, ConfirmCurrentDialog, 999f, UiFonts.ModalButton, false, null, false, null, theme.Panel);
        }

        // 清空标定：居中遮罩双卡对比模态危险确认弹窗，携带详尽的影响范围与恢复机制说明。
        private void PaintClearCalibrationModal(Graphics g)
        {
            float w = winW, h = winH;
            Color scrim = theme.IsLight ? Color.FromArgb(90, 32, 33, 36) : Color.FromArgb(145, 0, 0, 0);
            using (Brush sb = new SolidBrush(scrim)) g.FillRectangle(sb, 0f, 0f, w, h);
            AddRegion("modalScrim", new RectangleF(0f, 0f, w, h), null, null, null, false);

            float modalW = 446f, modalH = 292f;
            RectangleF card = new RectangleF((w - modalW) / 2f, (h - modalH) / 2f, modalW, modalH);
            clearCalModalRect = card;

            int shadowMax = theme.IsLight ? 16 : 24;
            int shadowStep = theme.IsLight ? 3 : 5;
            for (int i = 1; i <= 4; i++)
            {
                float spread = i * 2.2f;
                int alpha = shadowMax - i * shadowStep;
                RectangleF shadow = new RectangleF(card.X - spread, card.Y - spread + 3f + i * 0.8f, card.Width + spread * 2f, card.Height + spread * 2f);
                Dp.FillRound(g, shadow, 18f + spread, Color.FromArgb(alpha, 0, 0, 0));
            }
            Color cardBorder = theme.IsLight ? theme.Line : Color.FromArgb(95, 99, 104);
            Dp.Round(g, card, 18f, theme.Panel, cardBorder, 1f);

            const float pad = 20f;
            // 第 1 层：红色透镜图标块 + 标题 + 右侧点位数胶囊
            RectangleF iconBox = new RectangleF(card.X + pad, card.Y + pad, 28f, 28f);
            Dp.FillRound(g, iconBox, 8f, theme.DangerTint);
            Dp.Icon(g, "trash", iconBox.X + 5f, iconBox.Y + 5f, 18f, theme.DangerText);

            string pillText = "共 " + confirmationClearPointCount.ToString(CultureInfo.InvariantCulture) + " 个点位";
            SizeF pillSize = Dp.Measure(g, pillText, UiFonts.SmallBold);
            float pillW = pillSize.Width + 22f, pillH = 26f;
            RectangleF pill = new RectangleF(card.Right - pad - pillW, card.Y + pad + 1f, pillW, pillH);
            Dp.Round(g, pill, pillH / 2f, theme.DangerTint, Color.Transparent, 1f);
            Dp.Text(g, pillText, UiFonts.SmallBold, theme.DangerText, pill, Dp.CenterMid);

            RectangleF titleRect = new RectangleF(iconBox.Right + 10f, card.Y + pad - 1f, Math.Max(80f, pill.X - iconBox.Right - 16f), 30f);
            Dp.Text(g, "清空全部标定点？", UiFonts.ModalTitle, theme.Text, titleRect, Dp.LeftMid);

            // 第 2 层：左右双卡对比区（当前有效标定 -> 清空后状态）
            float compareY = card.Y + 56f, compareH = 78f;
            float areaX = card.X + pad, areaW = modalW - pad * 2f;
            float oldW = areaW * 0.44f, midW = areaW * 0.12f, newW = areaW * 0.44f;
            RectangleF oldCard = new RectangleF(areaX, compareY, oldW, compareH);
            RectangleF midRect = new RectangleF(oldCard.Right, compareY, midW, compareH);
            RectangleF newCard = new RectangleF(midRect.Right, compareY, newW, compareH);

            Dp.FillRound(g, oldCard, 12f, theme.IsLight ? Color.FromArgb(0xF1, 0xF3, 0xF4) : Color.FromArgb(0x20, 0x21, 0x24));
            Dp.Text(g, "当前有效标定", UiFonts.ModalLabel, theme.Muted, new RectangleF(oldCard.X + 12f, oldCard.Y + 4f, oldCard.Width - 24f, 24f), Dp.LeftMid);
            string oldNumOnly = confirmationClearPointCount.ToString(CultureInfo.InvariantCulture);
            float baseOldY = oldCard.Y + 47.5f;
            DrawBaselineText(g, oldNumOnly, UiFonts.ModalOldValue, theme.Muted, oldCard.X + 12f, baseOldY);
            float oldNumW = Dp.Measure(g, oldNumOnly, UiFonts.ModalOldValue).Width;
            DrawBaselineText(g, "点", UiFonts.ModalLabel, theme.Muted, oldCard.X + 12f + oldNumW + 4f, baseOldY - 1f);
            using (Pen strike = new Pen(theme.Muted, 1.1f))
            {
                float sw = Math.Min(oldNumW + 18f, oldCard.Width - 24f);
                float sy = oldCard.Y + 38f;
                g.DrawLine(strike, oldCard.X + 11f, sy, oldCard.X + 11f + sw, sy);
            }
            Dp.Text(g, confirmationClearRangeText, UiFonts.GaugeLabel, theme.Disabled, new RectangleF(oldCard.X + 12f, oldCard.Bottom - 23f, oldCard.Width - 24f, 22f), Dp.LeftMid);

            float acx = midRect.X + midRect.Width / 2f, acy = compareY + 40f;
            using (Pen arrow = new Pen(theme.Muted, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLine(arrow, acx - 8.5f, acy, acx + 8.5f, acy);
                g.DrawLines(arrow, new PointF[]
                {
                    new PointF(acx + 4f, acy - 4.6f),
                    new PointF(acx + 8.5f, acy),
                    new PointF(acx + 4f, acy + 4.6f)
                });
            }

            Dp.Round(g, newCard, 12f, theme.DangerTint, CanvasTheme.Alpha(theme.Danger, 0.72f), 1f);
            Dp.Text(g, "清空后草稿", UiFonts.ModalLabel, theme.DangerText, new RectangleF(newCard.X + 12f, newCard.Y + 4f, newCard.Width * 0.56f, 24f), Dp.LeftMid);
            Dp.Text(g, "待保存", UiFonts.SmallBold, theme.DangerText, new RectangleF(newCard.X + newCard.Width * 0.52f, newCard.Y + 4f, newCard.Width * 0.48f - 12f, 24f), Dp.RightMid);
            float baseNewY = newCard.Y + 48f;
            DrawBaselineText(g, "0", UiFonts.ModalNewValue, theme.DangerText, newCard.X + 12f, baseNewY);
            float zeroW = Dp.Measure(g, "0", UiFonts.ModalNewValue).Width;
            DrawBaselineText(g, "点", UiFonts.ModalLabel, theme.DangerText, newCard.X + 12f + zeroW + 5f, baseNewY - 1f);
            Dp.Text(g, "需重新标定首尾端", UiFonts.Small, CanvasTheme.Alpha(theme.DangerText, 0.88f), new RectangleF(newCard.X + 12f, newCard.Bottom - 23f, newCard.Width - 24f, 22f), Dp.LeftMid);

            // 第 3 层：详尽操作影响与恢复说明块（重要危险弹窗专属完整提示）
            RectangleF detailBox = new RectangleF(areaX, compareY + compareH + 10f, areaW, 76f);
            Color detailFill = theme.IsLight ? Color.FromArgb(0xF8, 0xF9, 0xFA) : Color.FromArgb(0x22, 0x24, 0x28);
            Dp.Round(g, detailBox, 10f, detailFill, CanvasTheme.Alpha(theme.Line, 0.85f), 1f);
            string[] lines =
            {
                "• 确认后仅在本地将全部标定点标记为“待删除”，不会立即擦写控制板。",
                "• 未点击“保存到控制板”前，可随时点击任意行右侧撤回图标无损恢复。",
                "• 写入控制板 Flash 后原标定将永久清除，闭环目标定位需重采端点后启用。"
            };
            for (int i = 0; i < lines.Length; i++)
            {
                Dp.Text(g, lines[i], UiFonts.Small, theme.Muted,
                    new RectangleF(detailBox.X + 10f, detailBox.Y + 5f + i * 22f, detailBox.Width - 20f, 22f), Dp.LeftMid);
            }

            // 第 4 层：底部右对齐胶囊按钮
            float btnY = card.Bottom - pad - 36f;
            RectangleF confirmR = new RectangleF(card.Right - pad - 108f, btnY, 108f, 36f);
            RectangleF cancelR = new RectangleF(confirmR.X - 10f - 84f, btnY, 84f, 36f);
            DrawButton(g, "confirmCancel", cancelR, "取消", null, BtnTone.Neutral, true, CancelCurrentDialog, 999f, UiFonts.ModalButton, false, null, false, null, theme.Panel);
            DrawButton(g, "confirmOk", confirmR, "确认清空", null, BtnTone.Danger, confirmEnabled, ConfirmCurrentDialog, 999f, UiFonts.ModalButton, false, null, false, null, theme.Panel);
        }
    }
}