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
            Dp.Text(g, "标定点录入", UiFonts.Strong, theme.Text, x, inputY, 92f, 28f, Dp.LeftMid);
            RectangleF captureR = new RectangleF(x + W - 156f, inputY, 156f, 28f);
            DrawButton(g, "captureAdc", captureR, pending != null && pending.Expected == "CAL_MEASURED" ? "正在测量…" : "测量该位置 ADC", "activity", BtnTone.PrimaryOutline, captureEnabled, MeasureCalibrationPoint,
                999f, UiFonts.Small, false, null, false, null, theme.Panel);
            if (CanRestoreOriginalCalibration)
            {
                string restoreLabel = "恢复原标定";
                float restoreW = Math.Max(104f, Dp.Measure(g, restoreLabel, UiFonts.Small).Width + 40f);
                float maxRestoreW = Math.Max(0f, captureR.X - (x + 90f) - 10f);
                if (maxRestoreW >= 82f)
                {
                    restoreW = Math.Min(restoreW, maxRestoreW);
                    RectangleF restoreR = new RectangleF(captureR.X - 6f - restoreW, inputY, restoreW, 28f);
                    DrawButton(g, "restoreCalBackup", restoreR, restoreLabel, "undo", BtnTone.Quiet, canEditPoints, RestoreAutoCalBackup,
                        999f, UiFonts.Small, false, null, false, null, theme.Panel);
                }
            }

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
            float btnGap = 6f;
            bool compactBottom = W < 380f;
            float ioW = compactBottom ? 58f : 68f;
            float clearW = compactBottom ? 58f : 86f;
            float saveW = Math.Max(104f, W - ioW * 2f - clearW - btnGap * 3f);
            RectangleF exportR = new RectangleF(x, btnY, ioW, 40f);
            RectangleF importR = new RectangleF(exportR.Right + btnGap, btnY, ioW, 40f);
            RectangleF clearR = new RectangleF(importR.Right + btnGap, btnY, clearW, 40f);
            RectangleF saveR = new RectangleF(clearR.Right + btnGap, btnY, saveW, 40f);
            bool exportCalEnabled = !AutoCalActive && !confirmationActive && EffectivePoints().Count >= 2;
            bool importCalEnabled = canEditPoints && !AutoCalActive && !confirmationActive;
            DrawButton(g, "exportCal", exportR, "导出", "export", BtnTone.Neutral, exportCalEnabled, delegate { ExportCalibrationTable(); },
                14f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
            DrawButton(g, "importCal", importR, "导入", "import", BtnTone.Neutral, importCalEnabled, delegate { ImportCalibrationTable(); },
                14f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
            DrawButton(g, "clearCal", clearR, compactBottom ? "清空" : "清空标定", null, BtnTone.SoftDanger, clearCalEnabled, RequestClearCalibration,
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
                string autoLabel = AutoCalibrationButtonText();
                if (AutoCalActive)
                {
                    float runW = Math.Min(Math.Max(136f, Dp.Measure(g, autoLabel, UiFonts.Small).Width + 46f), Math.Max(120f, W - 70f));
                    RectangleF runR = new RectangleF(x + W - runW, titleY - 1f, runW, 26f);
                    DrawButton(g, "autoCal", runR, autoLabel, "stop", BtnTone.SoftDanger, true, StartOrStopAutoCalibration,
                        999f, UiFonts.Small, false, null, false, null, theme.Panel);
                    return;
                }
                string readyLabel = "首尾端点已就绪";
                float tw = Dp.Measure(g, readyLabel, UiFonts.Small).Width;
                float pillW = tw + 24f;
                RectangleF pill = new RectangleF(x + W - pillW, titleY + 1f, pillW, 22f);
                Dp.FillRound(g, pill, 11f, theme.SuccessTint);
                using (Brush dot = new SolidBrush(theme.Success))
                    g.FillEllipse(dot, pill.X + 8f, pill.Y + (pill.Height - 5.5f) / 2f, 5.5f, 5.5f);
                Dp.Text(g, readyLabel, UiFonts.Small, theme.Success, new RectangleF(pill.X + 17f, pill.Y, pill.Width - 21f, pill.Height), Dp.LeftMid);

                float autoW = Math.Min(Math.Max(96f, Dp.Measure(g, autoLabel, UiFonts.Small).Width + 44f), Math.Max(96f, pill.X - (x + 62f) - 8f));
                RectangleF autoR = new RectangleF(pill.X - 6f - autoW, titleY - 1f, autoW, 25f);
                DrawButton(g, "autoCal", autoR, autoLabel, "refresh", BtnTone.PrimaryOutline, canEditPoints, StartOrStopAutoCalibration,
                    999f, UiFonts.Small, false, null, false, null, theme.Panel);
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
            float hintTop = btnY - 24f;
            settingsHintRect = new RectangleF(x, hintTop, W, 20f);
            bool hasDraft = HasDraft;
            bool flashDirty = device != null && device.Dirty == 1;
            settingsHintVisible = hasDraft || flashDirty || HasCalibrationChanges;
            if (settingsHintVisible)
            {
                bool warn = hasDraft || flashDirty || HasCalibrationChanges;
                Color pillFill = warn
                    ? (theme.IsLight ? theme.WarningTint : CanvasTheme.Alpha(theme.Warning, 0.14f))
                    : theme.Surface;
                Color pillLine = warn
                    ? CanvasTheme.Alpha(theme.Warning, theme.IsLight ? 0.36f : 0.32f)
                    : Color.Transparent;
                Dp.Round(g, settingsHintRect, 10f, pillFill, pillLine, 1f);
                using (Brush dot = new SolidBrush(draftHintColor))
                    g.FillEllipse(dot, settingsHintRect.X + 9f, settingsHintRect.Y + (settingsHintRect.Height - 5.5f) / 2f, 5.5f, 5.5f);
                Dp.Text(g, draftHintText, UiFonts.Small, draftHintColor,
                    new RectangleF(settingsHintRect.X + 19f, settingsHintRect.Y, settingsHintRect.Width - 27f, settingsHintRect.Height), Dp.LeftMidEllipsis);
            }

            // 固定展开 3×3 九宫格参数矩阵：三组色标容器均分纵向空间，融合微胶囊标签、范围胶囊进度条与全圆角胶囊操作栏。
            const float groupGap = 11f;
            float groupsTop = body.Y;
            float groupsBottom = hintTop - 6f;
            float groupH = Math.Max(118f, (groupsBottom - groupsTop - groupGap * 2f) / 3f);
            paramTileRects.Clear();
            PaintSettingsGroup(g, new RectangleF(x, groupsTop, W, groupH), 0, "位置参数", "ruler", "闭环 · µm");
            PaintSettingsGroup(g, new RectangleF(x, groupsTop + groupH + groupGap, W, groupH), 1, "运动参数", "sliders", "PWM · 方向");
            PaintSettingsGroup(g, new RectangleF(x, groupsTop + (groupH + groupGap) * 2f, W, groupH), 2, "电流保护", "shield", "限流 · 延时");

            float gap = 10f, bw = (W - gap) / 2f;
            settingsApplyRect = new RectangleF(x, btnY, bw, 40f);
            settingsSaveRect = new RectangleF(x + bw + gap, btnY, bw, 40f);
            BtnTone applyTone = hasDraft ? BtnTone.SoftPrimary : BtnTone.Inactive;
            BtnTone saveTone = (hasDraft || settingsSaveEmphasized) ? BtnTone.Primary : BtnTone.Inactive;
            DrawButton(g, "applySettings", settingsApplyRect, "应用 (临时生效)", "check", applyTone, applyEnabled, ApplySettings,
                999f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
            DrawButton(g, "saveSettings", settingsSaveRect, hasDraft ? "应用并保存" : "保存到控制板", "layers", saveTone, settingsSaveEnabled, SaveSettings,
                999f, UiFonts.SmallBold, false, null, false, null, theme.Panel);
        }

        private Color SettingsGroupAccent(int index)
        {
            if (index == 0) return theme.Primary;
            if (index == 1) return theme.IsLight ? Color.FromArgb(0x00, 0x7B, 0x83) : Color.FromArgb(0x78, 0xD9, 0xEC);
            return theme.Success;
        }

        private int SettingsGroupDirtyCount(int index)
        {
            if (index == 0)
                return (SettingTileDirty("span") ? 1 : 0) + (SettingTileDirty("nearDistance") ? 1 : 0) + (SettingTileDirty("tolerance") ? 1 : 0);
            if (index == 1)
                return (SettingTileDirty("speed") ? 1 : 0) + (SettingTileDirty("nearPwm") ? 1 : 0) + (SettingTileDirty("invert") ? 1 : 0);
            return (SettingTileDirty("limit") ? 1 : 0) + (SettingTileDirty("startupDelay") ? 1 : 0) + (SettingTileDirty("overCurrentConfirm") ? 1 : 0);
        }

        private void PaintSettingsGroup(Graphics g, RectangleF r, int index, string title, string icon, string domainTag)
        {
            settingsGroupRects[index] = r;
            Color accent = SettingsGroupAccent(index);
            int dirtyCount = SettingsGroupDirtyCount(index);
            Color groupFill = theme.IsLight ? Color.FromArgb(0xF6, 0xF8, 0xFB) : Color.FromArgb(0x22, 0x24, 0x28);
            Color groupLine = dirtyCount > 0
                ? CanvasTheme.Alpha(theme.Warning, theme.IsLight ? 0.42f : 0.40f)
                : (theme.IsLight ? Color.FromArgb(0xE3, 0xE7, 0xEE) : Color.FromArgb(0x34, 0x37, 0x3D));
            Dp.Round(g, r, 15f, groupFill, groupLine, 1f);

            // 分组顶栏：左侧彩色微图标徽章 + 标题，右侧状态/量纲胶囊
            float headY = r.Y + 8f;
            RectangleF iconBadge = new RectangleF(r.X + 10f, headY + 1f, 20f, 20f);
            Color badgeFill = CanvasTheme.Blend(groupFill, accent, theme.IsLight ? 0.14f : 0.18f);
            Dp.FillRound(g, iconBadge, 6.5f, badgeFill);
            Dp.Icon(g, icon, iconBadge.X + 3.5f, iconBadge.Y + 3.5f, 13f, accent);

            string pillText = dirtyCount > 0 ? ("已修改 " + dirtyCount + " 项") : domainTag;
            float pillTextW = Dp.Measure(g, pillText, UiFonts.ParamBadge).Width;
            float pillW = pillTextW + (dirtyCount > 0 ? 22f : 16f);
            float pillH = 19f;
            RectangleF headerPill = new RectangleF(r.Right - 10f - pillW, headY + 1.5f, pillW, pillH);
            Color pillFill = dirtyCount > 0
                ? (theme.IsLight ? theme.WarningTint : CanvasTheme.Alpha(theme.Warning, 0.18f))
                : CanvasTheme.Blend(groupFill, accent, theme.IsLight ? 0.09f : 0.12f);
            Color pillLine = dirtyCount > 0
                ? CanvasTheme.Alpha(theme.Warning, theme.IsLight ? 0.45f : 0.42f)
                : CanvasTheme.Alpha(accent, theme.IsLight ? 0.22f : 0.24f);
            Color pillInk = dirtyCount > 0 ? theme.Warning : CanvasTheme.Blend(theme.Muted, accent, 0.65f);
            Dp.Round(g, headerPill, pillH / 2f, pillFill, pillLine, 1f);
            if (dirtyCount > 0)
            {
                using (Brush dot = new SolidBrush(theme.Warning))
                    g.FillEllipse(dot, headerPill.X + 7f, headerPill.Y + (pillH - 5f) / 2f, 5f, 5f);
                Dp.Text(g, pillText, UiFonts.ParamBadge, pillInk,
                    new RectangleF(headerPill.X + 15f, headerPill.Y, headerPill.Width - 20f, pillH), Dp.LeftMid);
            }
            else
            {
                Dp.Text(g, pillText, UiFonts.ParamBadge, pillInk, headerPill, Dp.CenterMid);
            }

            Dp.Text(g, title, UiFonts.SettingsGroup, theme.Text,
                new RectangleF(iconBadge.Right + 7f, headY, Math.Max(40f, headerPill.X - iconBadge.Right - 12f), 22f), Dp.LeftMidEllipsis);

            float padX = 10f, tileGap = 8f;
            float innerW = r.Width - padX * 2f;
            float colW = (innerW - tileGap * 2f) / 3f;
            float tileTop = r.Y + 35f;
            float tileH = Math.Min(76f, Math.Max(68f, r.Bottom - tileTop - 9f));
            float tileY = r.Bottom - tileH - 9f;
            float x0 = r.X + padX;
            if (index == 0)
            {
                PaintParamTile(g, new RectangleF(x0, tileY, colW, tileH), "span", "实际总行程", spanBox, "mm", false, accent, 1m, 500m);
                PaintParamTile(g, new RectangleF(x0 + colW + tileGap, tileY, colW, tileH), "nearDistance", "接近距离", nearDistanceBox, "mm", false, accent, 0m, 10m);
                PaintParamTile(g, new RectangleF(x0 + (colW + tileGap) * 2f, tileY, colW, tileH), "tolerance", "到位容差", toleranceBox, "mm", false, accent, 0m, 5m);
            }
            else if (index == 1)
            {
                PaintParamTile(g, new RectangleF(x0, tileY, colW, tileH), "speed", "运行 PWM", speedBox, "%", false, accent, 0m, 100m);
                PaintParamTile(g, new RectangleF(x0 + colW + tileGap, tileY, colW, tileH), "nearPwm", "接近 PWM", nearPwmBox, "%", false, accent, 0m, 100m);
                PaintParamTile(g, new RectangleF(x0 + (colW + tileGap) * 2f, tileY, colW, tileH), "invertToggle", "伸出方向", null, "", true, accent, 0m, 1m);
            }
            else
            {
                PaintParamTile(g, new RectangleF(x0, tileY, colW, tileH), "limit", "电流阈值", limitBox, "mA", false, accent, 0m, 1200m);
                PaintParamTile(g, new RectangleF(x0 + colW + tileGap, tileY, colW, tileH), "startupDelay", "启动延时", startupDelayBox, "ms", false, accent, 0m, 2550m);
                PaintParamTile(g, new RectangleF(x0 + (colW + tileGap) * 2f, tileY, colW, tileH), "overCurrentConfirm", "过流确认", overCurrentConfirmBox, "ms", false, accent, 0m, 2550m);
            }
        }

        private bool SettingTileInvalid(string id, InputField field)
        {
            if (field == null || String.IsNullOrEmpty(field.Text)) return true;
            decimal v;
            if (id == "span") return !TryNumber(field, 1m, 500m, 3, out v);
            if (id == "nearDistance") return !TryNumber(field, 0.001m, 10m, 3, out v);
            if (id == "tolerance") return !TryNumber(field, 0m, 5m, 3, out v);
            if (id == "speed" || id == "nearPwm") return !TryNumber(field, 25m, 100m, 0, out v);
            if (id == "limit") return !TryNumber(field, 0m, 1200m, 0, out v);
            if (id == "startupDelay" || id == "overCurrentConfirm") return !TryStartupDelay(field, out v);
            return false;
        }

        private void PaintParamTile(Graphics g, RectangleF r, string id, string label, InputField field, string unit,
            bool isToggle, Color groupAccent, decimal rangeMin, decimal rangeMax)
        {
            paramTileRects[id] = r;
            bool enabled = isToggle ? settingsFieldsEnabled : FieldEditable(id);
            bool active = isToggle ? activeField == "invert" : activeField == id;
            bool dirty = SettingTileDirty(isToggle ? "invert" : id);
            bool invalid = enabled && !isToggle && SettingTileInvalid(id, field);
            float mix = enabled ? HoverMix(id) : 0f;
            Color fill = theme.IsLight ? Color.White : Color.FromArgb(0x2B, 0x2D, 0x31);
            Color hoverFill = theme.IsLight ? Color.FromArgb(0xF8, 0xFA, 0xFE) : Color.FromArgb(0x34, 0x37, 0x3D);
            Color line = theme.IsLight ? Color.FromArgb(0xD8, 0xDD, 0xE6) : Color.FromArgb(0x3D, 0x41, 0x48);
            if (!enabled)
            {
                fill = CanvasTheme.Blend(theme.Panel, fill, 0.36f);
                line = CanvasTheme.Blend(theme.Panel, line, 0.45f);
            }
            else if (mix > 0f)
            {
                fill = CanvasTheme.Blend(fill, hoverFill, mix);
                line = CanvasTheme.Blend(line, CanvasTheme.Blend(line, groupAccent, 0.45f), mix);
            }
            float borderW = 1f;
            if (invalid) { line = theme.Danger; borderW = active ? 1.8f : 1.5f; }
            else if (active && enabled) { line = theme.Primary; borderW = 1.8f; }
            else if (dirty) { line = enabled ? theme.Warning : CanvasTheme.Blend(theme.Panel, theme.Warning, 0.45f); borderW = 1.5f; }

            GraphicsState anim = BeginButtonTransform(g, id, r, enabled, settingsTileHoverScale);
            Dp.Round(g, r, 13f, fill, line, borderW);

            float padX = 11f;
            Color activeAccent = invalid ? theme.Danger : (dirty ? theme.Warning : (active ? theme.Primary : groupAccent));

            // 右上角微胶囊（数值卡显示单位胶囊 mm/%/mA/ms，布尔卡显示 正向/反向 状态胶囊；脏态联动琥珀高亮）
            string pillLabel = isToggle ? (invertChecked ? "反向" : "正向") : unit;
            float pillReserve = 0f;
            if (!String.IsNullOrEmpty(pillLabel))
            {
                Font pf = isToggle ? UiFonts.ParamBadge : UiFonts.ParamUnit;
                float pw = Math.Max(26f, Dp.Measure(g, pillLabel, pf).Width + (dirty ? 21f : 12f));
                float ph = 17f;
                RectangleF uPill = new RectangleF(r.Right - padX + 2f - pw, r.Y + 8f, pw, ph);
                Color uFill = dirty
                    ? (theme.IsLight ? theme.WarningTint : CanvasTheme.Alpha(theme.Warning, 0.20f))
                    : (isToggle && invertChecked)
                        ? CanvasTheme.Blend(fill, groupAccent, theme.IsLight ? 0.16f : 0.22f)
                        : CanvasTheme.Blend(fill, groupAccent, theme.IsLight ? 0.10f : 0.14f);
                Color uLine = dirty
                    ? CanvasTheme.Alpha(theme.Warning, theme.IsLight ? 0.45f : 0.42f)
                    : CanvasTheme.Alpha(groupAccent, theme.IsLight ? 0.20f : 0.24f);
                Color uInk = !enabled ? theme.Disabled
                    : dirty ? theme.Warning
                    : (isToggle && invertChecked) ? groupAccent
                    : CanvasTheme.Blend(theme.Muted, groupAccent, 0.68f);
                Dp.Round(g, uPill, ph / 2f, uFill, uLine, 1f);
                if (dirty)
                {
                    using (Brush dot = new SolidBrush(enabled ? theme.Warning : CanvasTheme.Blend(fill, theme.Warning, 0.48f)))
                        g.FillEllipse(dot, uPill.X + 6f, uPill.Y + (ph - 4.5f) / 2f, 4.5f, 4.5f);
                    Dp.Text(g, pillLabel, pf, uInk, new RectangleF(uPill.X + 13.5f, uPill.Y, uPill.Width - 17f, ph), Dp.LeftMid);
                }
                else
                {
                    Dp.Text(g, pillLabel, pf, uInk, uPill, Dp.CenterMid);
                }
                pillReserve = pw + 4f;
            }

            Dp.Text(g, label, UiFonts.StatLabel, enabled ? theme.Muted : theme.Disabled,
                new RectangleF(r.X + padX, r.Y + 7.5f, Math.Max(10f, r.Width - padX * 2f - pillReserve + 2f), 18f), Dp.LeftMidEllipsis);

            float barY = r.Bottom - 9f;
            float barH = 3f;
            RectangleF barTrack = new RectangleF(r.X + padX, barY, Math.Max(12f, r.Width - padX * 2f), barH);
            Color trackFill = theme.IsLight ? Color.FromArgb(0xE6, 0xEA, 0xF0) : Color.FromArgb(0x1E, 0x20, 0x24);

            if (isToggle)
            {
                float rowCenter = r.Y + 46f;
                string state = invertChecked ? "已反转" : "默认正向";
                Dp.Text(g, state, UiFonts.ParamState, enabled ? theme.Text : theme.Disabled,
                    new RectangleF(r.X + padX, rowCenter - 12f, Math.Max(10f, r.Width - padX * 2f - 42f), 24f), Dp.LeftMidEllipsis);
                RectangleF tr = new RectangleF(r.Right - padX - 38f, rowCenter - 10f, 38f, 20f);
                DrawToggle(g, tr, invertChecked, enabled);

                // 底部统一 3px 胶囊状态条，保持九宫格底边节奏一致
                Dp.FillRound(g, barTrack, barH / 2f, trackFill);
                if (invertChecked || dirty)
                {
                    float fillW = invertChecked ? barTrack.Width : barTrack.Width * 0.35f;
                    Dp.FillRound(g, new RectangleF(barTrack.X, barTrack.Y, fillW, barH), barH / 2f,
                        CanvasTheme.Alpha(activeAccent, enabled ? 0.85f : 0.35f));
                }
            }
            else
            {
                bool hasText = field != null && !String.IsNullOrEmpty(field.Text);
                string text = hasText ? field.Text : (active ? "" : "--");
                decimal parsedNum = 0m;
                bool validNum = hasText && TryNumber(field, 0m, 10000m, 3, out parsedNum);
                decimal mm;
                if (hasText && unit == "mm" && TryNumber(field, 0m, 500m, 3, out mm))
                {
                    if (active && selectAll) text = Distance.Exact(mm);
                    else if (!active) text = (Decimal.Round(mm * 1000m) % 10m != 0m) ? Distance.Exact(mm) : Mm(mm);
                }
                Font vf = UiFonts.ParamValue;
                float tx = r.X + padX;
                float baselineY = r.Bottom - 17.5f;
                SizeF ts = Dp.Measure(g, text, vf);
                Color valueInk = hasText && enabled ? theme.Text : theme.Disabled;
                if (active && selectAll && hasText)
                {
                    float selW = Math.Min(r.Width - padX * 2f, ts.Width + 9f);
                    Dp.FillRound(g, new RectangleF(tx - 4f, baselineY - 21f, selW, 25f), 6f, SelectionFill());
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
                        if (cx < r.Right - padX) Dp.Line(g, theme.Primary, cx, baselineY - 18f, cx, baselineY + 2f, 1.4f);
                    }
                }

                // 底部 3px 圆角参数占比微胶囊条，直观映射参数在允许范围内的水位
                Dp.FillRound(g, barTrack, barH / 2f, trackFill);
                if (validNum && rangeMax > rangeMin)
                {
                    float ratio = (float)((parsedNum - rangeMin) / (rangeMax - rangeMin));
                    ratio = Math.Max(0f, Math.Min(1f, ratio));
                    if (parsedNum > 0m && ratio < 0.06f) ratio = 0.06f;
                    if (ratio > 0f)
                    {
                        float fillW = Math.Max(barH, barTrack.Width * ratio);
                        Dp.FillRound(g, new RectangleF(barTrack.X, barTrack.Y, fillW, barH), barH / 2f,
                            CanvasTheme.Alpha(activeAccent, enabled ? 0.88f : 0.35f));
                    }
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
        private void DrawExportSplitButton(Graphics g, RectangleF totalR, float menuW, string label, BtnTone tone)
        {
            exportSplitRect = totalR;
            exportMainRect = new RectangleF(totalR.X, totalR.Y, Math.Max(40f, totalR.Width - menuW), totalR.Height);
            exportMenuRect = new RectangleF(exportMainRect.Right, totalR.Y, Math.Max(20f, totalR.Right - exportMainRect.Right), totalR.Height);

            Color fill, ink, line;
            StyleButton(tone, false, true, theme.Panel, out fill, out ink, out line);
            Color hoverFill = tone == BtnTone.SoftPrimary
                ? (theme.IsLight ? Color.FromArgb(0xD2, 0xE3, 0xFC) : CanvasTheme.Blend(theme.Panel, theme.Primary, 0.24f))
                : theme.ControlHover;
            Color hoverLine = line.A > 0 ? HoverLineColor(line) : line;

            bool menuOpen = popupOpen && popupKind == "exportLog";
            float mainHover = HoverMix("exportMotionLog");
            float menuHover = HoverMix("exportMotionLogMenu");
            float mainPress = PressAmount("exportMotionLog");
            float menuPress = PressAmount("exportMotionLogMenu");
            float outerHover = Math.Min(1f, mainHover + menuHover);
            float outerPress = Math.Max(mainPress, menuPress);
            float scale = (1f + 0.024f * outerHover) * (1f - 0.018f * outerPress);

            float radius = totalR.Height / 2f;
            GraphicsState st = ApplyButtonScale(g, totalR, scale);
            Dp.FillRound(g, totalR, radius, fill);

            GraphicsState clipSt = g.Save();
            using (GraphicsPath pillPath = Dp.Shape(totalR, radius))
            {
                g.SetClip(pillPath, CombineMode.Intersect);
                if (mainHover > 0f || mainPress > 0f)
                {
                    Color mf = CanvasTheme.Blend(fill, hoverFill, mainHover);
                    if (mainPress > 0f) mf = CanvasTheme.Blend(mf, Color.Black, 0.12f * mainPress);
                    using (Brush mb = new SolidBrush(mf)) g.FillRectangle(mb, exportMainRect);
                }
                if (menuOpen || menuHover > 0f || menuPress > 0f)
                {
                    Color activeMenuFill = menuOpen
                        ? (tone == BtnTone.SoftPrimary
                            ? (theme.IsLight ? Color.FromArgb(0xC2, 0xDA, 0xFB) : CanvasTheme.Blend(theme.Panel, theme.Primary, 0.30f))
                            : theme.AccentSoft)
                        : CanvasTheme.Blend(fill, hoverFill, menuHover);
                    if (menuPress > 0f) activeMenuFill = CanvasTheme.Blend(activeMenuFill, Color.Black, 0.12f * menuPress);
                    using (Brush kb = new SolidBrush(activeMenuFill)) g.FillRectangle(kb, exportMenuRect);
                }
                Color divColor = tone == BtnTone.SoftPrimary
                    ? CanvasTheme.Alpha(ink, theme.IsLight ? 0.26f : 0.32f)
                    : CanvasTheme.Alpha(theme.ControlLine, theme.IsLight ? 0.85f : 0.65f);
                Dp.Line(g, divColor, exportMenuRect.X, totalR.Y + 6f, exportMenuRect.X, totalR.Bottom - 6f, 1f);
            }
            g.Restore(clipSt);

            Color effectiveLine = menuOpen
                ? theme.Primary
                : (outerHover > 0f && (line.A > 0 || hoverLine.A > 0) ? CanvasTheme.Blend(line, hoverLine, outerHover) : line);
            if (effectiveLine.A > 0) Dp.StrokeRound(g, totalR, radius, effectiveLine, menuOpen ? 1.2f : 1f);

            Dp.Text(g, label, UiFonts.Small, ink,
                new RectangleF(exportMainRect.X + 5f, exportMainRect.Y, Math.Max(10f, exportMainRect.Width - 7f), exportMainRect.Height),
                Dp.CenterMidEllipsis);

            Color chevronInk = menuOpen
                ? theme.Primary
                : (HasCustomMotionLogExportDir && tone != BtnTone.SoftPrimary ? theme.Primary : ink);
            float cx = exportMenuRect.X + exportMenuRect.Width * 0.45f;
            float cy = exportMenuRect.Y + exportMenuRect.Height / 2f;
            using (Pen cp = new Pen(chevronInk, 1.55f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (menuOpen)
                {
                    g.DrawLines(cp, new PointF[]
                    {
                        new PointF(cx - 3.3f, cy + 1.5f),
                        new PointF(cx, cy - 1.9f),
                        new PointF(cx + 3.3f, cy + 1.5f)
                    });
                }
                else
                {
                    g.DrawLines(cp, new PointF[]
                    {
                        new PointF(cx - 3.3f, cy - 1.6f),
                        new PointF(cx, cy + 1.8f),
                        new PointF(cx + 3.3f, cy - 1.6f)
                    });
                }
            }
            if (st != null) g.Restore(st);

            AddRegion("exportMotionLog", exportMainRect, ExportMotionLog);
            AddRegion("exportMotionLogMenu", exportMenuRect, ToggleExportPathPopup);
        }

        private void PaintExportPathBar(Graphics g, RectangleF r)
        {
            exportPathBarRect = r;
            bool isCustom = HasCustomMotionLogExportDir;
            float mix = HoverMix("exportPathBar");
            float press = PressAmount("exportPathBar");

            Color baseFill = theme.IsLight ? Color.FromArgb(0xF6, 0xF8, 0xFB) : Color.FromArgb(0x23, 0x25, 0x29);
            Color hoverFill = theme.IsLight ? Color.FromArgb(0xEE, 0xF3, 0xFA) : Color.FromArgb(0x2B, 0x2E, 0x34);
            Color fill = CanvasTheme.Blend(baseFill, hoverFill, mix);
            if (press > 0f) fill = CanvasTheme.Blend(fill, Color.Black, 0.08f * press);

            Color baseLine = isCustom
                ? CanvasTheme.Alpha(theme.Primary, theme.IsLight ? 0.34f : 0.38f)
                : CanvasTheme.Alpha(theme.Line, theme.IsLight ? 0.95f : 0.72f);
            Color line = CanvasTheme.Blend(baseLine, theme.Primary, mix * 0.75f);
            Dp.Round(g, r, 10f, fill, line, 1f);

            Color iconColor = CanvasTheme.Blend(isCustom ? theme.Primary : theme.Muted, theme.Primary, mix);
            Dp.Icon(g, "folder", r.X + 9f, r.Y + (r.Height - 13f) / 2f, 13f, iconColor);

            float labelX = r.X + 27f;
            float labelW = Dp.Measure(g, "导出路径", UiFonts.Small).Width + 2f;
            Dp.Text(g, "导出路径", UiFonts.Small, theme.Muted, new RectangleF(labelX, r.Y, labelW, r.Height), Dp.LeftMid);

            string actionLabel = "更改";
            float actionW = Dp.Measure(g, actionLabel, UiFonts.SmallBold).Width + 4f;
            RectangleF actionR = new RectangleF(r.Right - 9f - actionW, r.Y, actionW, r.Height);
            Color actionInk = CanvasTheme.Blend(CanvasTheme.Alpha(theme.Primary, 0.85f), theme.PrimaryHover, mix);
            Dp.Text(g, actionLabel, UiFonts.SmallBold, actionInk, actionR, Dp.RightMid);

            string badgeText = isCustom ? "自定义" : "默认";
            float badgeW = Math.Max(30f, Dp.Measure(g, badgeText, UiFonts.ParamBadge).Width + 12f);
            float badgeH = 17f;
            RectangleF badgeR = new RectangleF(actionR.X - 7f - badgeW, r.Y + (r.Height - badgeH) / 2f, badgeW, badgeH);
            Color badgeFill = isCustom
                ? theme.AccentSoft
                : (theme.IsLight ? Color.FromArgb(0xEB, 0xEE, 0xF2) : Color.FromArgb(0x31, 0x34, 0x3A));
            Color badgeLine = isCustom ? CanvasTheme.Alpha(theme.Primary, 0.28f) : Color.Transparent;
            Color badgeInk = isCustom ? theme.Primary : theme.Muted;
            Dp.Round(g, badgeR, badgeH / 2f, badgeFill, badgeLine, 1f);
            Dp.Text(g, badgeText, UiFonts.ParamBadge, badgeInk, badgeR, Dp.CenterMid);

            float pathX = labelX + labelW + 7f;
            float pathW = Math.Max(20f, badgeR.X - 7f - pathX);
            string displayPath = Dp.FormatPathMiddle(g, EffectiveMotionLogExportDir, UiFonts.GaugeLabel, pathW);
            Color pathInk = CanvasTheme.Blend(isCustom ? theme.Text : theme.Muted, theme.Text, mix * 0.65f);
            Dp.Text(g, displayPath, UiFonts.GaugeLabel, pathInk, new RectangleF(pathX, r.Y, pathW, r.Height), Dp.LeftMidEllipsis);

            AddRegion("exportPathBar", r, ChooseDefaultMotionLogExportDir);
        }

        private void PaintMonitor(Graphics g, RectangleF body)
        {
            float x = body.X, y = body.Y, W = body.Width;
            bool narrowDrawer = W < 368f;
            float exportMenuW = narrowDrawer ? 24f : 26f;
            float exportMainW = narrowDrawer ? 90f : 104f;
            float exportTotalW = exportMainW + exportMenuW;
            float pauseW = narrowDrawer ? 68f : 84f;
            float clearW = narrowDrawer ? 46f : 54f;
            float gap = 6f;
            RectangleF pauseR = new RectangleF(x + W - pauseW, y + 1f, pauseW, 28f);
            RectangleF clearR = new RectangleF(pauseR.X - gap - clearW, y + 1f, clearW, 28f);
            RectangleF exportR = new RectangleF(clearR.X - gap - exportTotalW, y + 1f, exportTotalW, 28f);
            float titleW = exportR.X - x - gap;
            if (titleW >= 48f)
                Dp.Text(g, narrowDrawer ? "原始帧" : "串口原始帧", UiFonts.Strong, theme.Text, x, y, titleW, 30f, Dp.LeftMidEllipsis);
            string exportLabel = MotionRunCount > 0 ? ("导出日志 (" + MotionRunCount + ")") : "导出运动日志";
            BtnTone exportTone = MotionRunCount > 0 ? BtnTone.SoftPrimary : BtnTone.Neutral;
            DrawExportSplitButton(g, exportR, exportMenuW, exportLabel, exportTone);
            DrawButton(g, "wireClear", clearR, "清空", null, BtnTone.Neutral, true, ClearWire, 999f, UiFonts.Small, false, null, false, null, theme.Panel);
            DrawButton(g, "wirePause", pauseR, monitorPaused ? "恢复跟随" : "暂停滚动", null, BtnTone.Neutral, true, ToggleMonitorPause, 999f, UiFonts.Small, false, null, false, null, theme.Panel);
            float frameTop = y + 38f;
            float statusH = 18f;
            float pathBarH = 26f;
            float pathBarY = body.Bottom - statusH - 4f - pathBarH;
            monitorFrameRect = new RectangleF(x, frameTop, W, Math.Max(40f, pathBarY - 6f - frameTop));
            Dp.Round(g, monitorFrameRect, 12f, theme.Field, Color.FromArgb(theme.IsLight ? 255 : 150, theme.Line), 1f);
            RectangleF inner = new RectangleF(monitorFrameRect.X + 12f, monitorFrameRect.Y + 9f, monitorFrameRect.Width - 24f, monitorFrameRect.Height - 18f);
            string text = wireSnapshot.Length > 0 ? wireSnapshot : "没有真实串口帧。";
            if (!String.Equals(text, cachedWireSnapshotText, StringComparison.Ordinal))
            {
                cachedWireSnapshotText = text;
                cachedWireLines = text.Replace("\r", "").Split('\n');
                int cnt = cachedWireLines.Length;
                while (cnt > 1 && cachedWireLines[cnt - 1].Length == 0) cnt--;
                cachedWireLineCount = cnt;
            }
            string[] raw = cachedWireLines;
            int n = cachedWireLineCount;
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
                float thumbY = trackY + (trackH - thumbH) * (1f - (float)monitorScrollBack / monitorMaxBack);
                Dp.FillRound(g, new RectangleF(trackX, thumbY, 5f, thumbH), 2.5f, CanvasTheme.Alpha(theme.Text, 0.20f));
            }
            PaintExportPathBar(g, new RectangleF(x, pathBarY, W, pathBarH));
            Dp.Text(g, MonitorStatusText, UiFonts.Small, theme.Muted, x, body.Bottom - statusH, W, statusH, Dp.LeftMidEllipsis);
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
            GraphicsState msh1 = g.Save();
            using (GraphicsPath inset = Dp.Shape(new RectangleF(card.X + 2f, card.Y + 2f, card.Width - 4f, card.Height - 4f), 16.5f))
            {
                g.SetClip(inset, CombineMode.Exclude);
                for (int i = 1; i <= 4; i++)
                {
                    float spread = i * 2.2f;
                    int alpha = shadowMax - i * shadowStep;
                    RectangleF shadow = new RectangleF(card.X - spread, card.Y - spread + 3f + i * 0.8f, card.Width + spread * 2f, card.Height + spread * 2f);
                    Dp.FillRound(g, shadow, 18f + spread, Color.FromArgb(alpha, 0, 0, 0));
                }
            }
            g.Restore(msh1);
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
            GraphicsState msh2 = g.Save();
            using (GraphicsPath inset = Dp.Shape(new RectangleF(card.X + 2f, card.Y + 2f, card.Width - 4f, card.Height - 4f), 16.5f))
            {
                g.SetClip(inset, CombineMode.Exclude);
                for (int i = 1; i <= 4; i++)
                {
                    float spread = i * 2.2f;
                    int alpha = shadowMax - i * shadowStep;
                    RectangleF shadow = new RectangleF(card.X - spread, card.Y - spread + 3f + i * 0.8f, card.Width + spread * 2f, card.Height + spread * 2f);
                    Dp.FillRound(g, shadow, 18f + spread, Color.FromArgb(alpha, 0, 0, 0));
                }
            }
            g.Restore(msh2);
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