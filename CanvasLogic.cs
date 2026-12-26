using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Windows.Forms;

namespace StrokeController
{
    internal sealed class InputField
    {
        internal readonly string Id, Unit;
        internal string Text;
        internal readonly int MaxLength;
        internal InputField(string id, string defaultText, string unit, int maxLength)
        { Id = id; Text = defaultText; Unit = unit; MaxLength = maxLength; }
    }

    internal struct SparkSample
    {
        internal float Position, Current;
        internal bool PositionValid;
    }

    internal sealed partial class MainForm : Form
    {
        private const int DemoCalibrationCapacity = (1024 - 28) / 4;
        private readonly InputField targetBox = new InputField("target", "0.0", "mm", 8);
        private readonly InputField spanBox = new InputField("span", "50", "mm", 8);
        private readonly InputField speedBox = new InputField("speed", "90", "%", 5);
        private readonly InputField nearDistanceBox = new InputField("nearDistance", "3", "mm", 8);
        private readonly InputField nearPwmBox = new InputField("nearPwm", "75", "%", 5);
        private readonly InputField toleranceBox = new InputField("tolerance", "0.5", "mm", 8);
        private readonly InputField limitBox = new InputField("limit", "660", "mA", 6);
        private readonly InputField startupDelayBox = new InputField("startupDelay", "0", "ms", 6);
        private readonly InputField overCurrentConfirmBox = new InputField("overCurrentConfirm", "80", "ms", 6);
        private readonly InputField pointBox = new InputField("point", "10", "mm", 8);
        private readonly InputField pointRawBox = new InputField("pointRaw", "2000", "", 6);
        private readonly InputField measurePositionBox = new InputField("measurePos", "", "mm", 8);
        private bool invertChecked;

        private readonly Timer pollTimer = new Timer(), jogTimer = new Timer();
        private readonly StringBuilder receiveBuffer = new StringBuilder();
        private readonly Queue<PendingCommand> commandQueue = new Queue<PendingCommand>();
        private readonly List<CalibrationPoint> points = new List<CalibrationPoint>();
        // Board baseline captured from CAL_LIST, keyed by working row object. Rows not present here are local additions.
        private readonly Dictionary<CalibrationPoint, CalibrationPoint> calBaseline = new Dictionary<CalibrationPoint, CalibrationPoint>();
        private readonly HashSet<CalibrationPoint> calSoftDeleted = new HashSet<CalibrationPoint>();
        // Demo mode board truth: CAP-style edits/clears only mutate this, and CAL_LIST serves a snapshot from it.
        private readonly List<CalibrationPoint> demoBoard = new List<CalibrationPoint>();
        private readonly List<SparkSample> sparkline = new List<SparkSample>();
        private readonly Queue<string> wireLines = new Queue<string>();
        private SerialPort serial;
        private PendingCommand pending;
        private DateTime pendingAt, lastTelemetryAt;
        private DateTime moveCommandAt, clearFaultAt;
        private Telemetry device;
        private bool protocolMismatch, syncedSettings, needList, listReceived, discardLine, staleStopSent, demo, building = true, moveAckPending, clearFaultPending, serialError;
        private string jogCommand, operation;
        private int demoDirty;
        private decimal demoPosition = 28.4m, demoTarget = -1m;
        private string demoState = "IDLE";
        private DateTime demoSettleAt;
        internal Action<string> TestWrite = null;
        internal Func<string, DialogResult> TestCalibrationConfirm = null;
        internal bool TestConnected;

        // Port selection (canvas popup replaces the native ComboBox).
        internal readonly List<string> portNames = new List<string>();
        internal int selectedPortIndex = -1;
        internal bool popupOpen;
        
        // Drawer / presentation state.
        internal int drawerIndex = 0;
        internal int selectedPoint = 0;
        internal int calFirstRow = 0;
        internal bool monitorPaused;
        private int rxFrames, txFrames, wireChars, wireVersion, shownWireVersion;
        private DateTime lastMonitorPaint = DateTime.MinValue;
        internal string wireSnapshot = "";
        internal string monitorStatusText = "自动跟随最新收发。清空只移除画面上的日志。";

        // Derived presentation strings / colors refreshed in UpdateControls.
        internal string linkText = "未连接", linkMark = "dot";
        internal Color linkColor = Color.Gray, linkPillFill = Color.Gray;
        internal string positionValueText = "—", targetStatText = "— mm", errorStatText = "— mm", rawStatText = "—", currentStatText = "— mA";
        internal string stateText = "未连接", feedbackQualityText = "", statusText = " ", calibrationText = "等待控制板标定表", savedText = "保存状态未知";
        internal string percentText = "—", serialSummaryText = "串口未连接", trafficText = "", sessionBadgeText = "三端协议 V7";
        internal string draftHintText = "等待控制板参数。", connectionHintText = "等待设备", endpointMinText = "等待板上标定", endpointMaxText = "等待板上标定";
        internal string moveText = "移动到目标位置", connectText = "连接实机", feedbackText = "", savedValueText = "保存状态未知";
        internal Color motionColor = Color.Gray, stateColor = Color.Gray, qualityColor = Color.Gray, statusColor = Color.Gray;
        internal Color savedColor = Color.Gray, draftHintColor = Color.Gray, feedbackColor = Color.Gray;
        internal bool feedbackError;
        internal bool targetError;
        internal bool moveEnabled, jogExtendEnabled, jogRetractEnabled, gaugeInteractive = true;
        internal bool stopEnabled, portEnabled = true, refreshEnabled = true, connectEnabled = true, clearFaultEnabled, clearFaultDanger;
        internal bool applyEnabled, saveEnabled, settingsSaveEnabled, applyEmphasized, settingsSaveEmphasized;
        internal bool captureEnabled, calMinEnabled, calMaxEnabled, clearCalEnabled, addPointEnabled, saveCalEnabled;
        internal bool canEditPoints, settingsFieldsEnabled = true, pointFieldsEnabled = true, confirmEnabled = true;
        internal decimal gaugePosition = 0m, gaugeTarget = -1m, gaugeSpan = 50m;
        internal bool gaugeValid, gaugeHasSpan;
        
        // Inline editing / confirmation.
        internal string activeField;
        internal bool selectAll;
        internal int caretPos;
        internal DateTime lastEditTick;
        internal int editTableRow = -1, editTableCol = -1;
        private string confirmationTitle = "", confirmationText = "", confirmationVerb = "确认";
        internal bool confirmationMeasureActive, confirmationDanger;
        private bool confirmationActive;
        private Action<DialogResult> confirmationAnswer;
        private Action<DialogResult, decimal> confirmationMeasureAnswer;
        private int confirmationMeasureRaw, confirmationMeasureLow, confirmationMeasureHigh;
        private decimal confirmationMeasureValue, confirmationMeasureMaxMm = 500m;
        internal string toastText = "";
        internal bool toastError;
        internal DateTime toastUntil = DateTime.MinValue;

        private void InitializeLogic(bool demoMode)
        {
            building = true;
            pollTimer.Interval = 20; pollTimer.Tick += PollSerial; if (!snapshotMode) pollTimer.Start();
            jogTimer.Interval = 100;
            jogTimer.Tick += delegate { if (Fresh && jogCommand != null) WriteCommand(jogCommand, false); else StopJog(); };
            building = false;
            RefreshPorts();
            if (demoMode) SetDemo(true); else UpdateControls();
        }

        private bool Connected { get { return demo || TestConnected || (serial != null && serial.IsOpen); } }
        private bool Fresh { get { return Connected && device != null && !protocolMismatch && (DateTime.UtcNow - lastTelemetryAt).TotalMilliseconds < 1200; } }
        private bool Idle { get { return Fresh && device.State == "IDLE"; } }
        private bool Busy { get { return pending != null || commandQueue.Count > 0; } }
        private bool SpanMatches { get { decimal span; return device != null && TryNumber(spanBox, 1m, 500m, 1, out span) && span == device.Span / 10m; } }
        private bool HasDraft
        {
            get
            {
                if (device == null) return false;
                decimal span, speed, tolerance, limit, nearDistance, nearPwm;
                decimal startupDelay, overCurrentConfirm;
                return !TryNumber(spanBox, 1m, 500m, 1, out span) ||
                       !TryNumber(speedBox, 25m, 100m, 0, out speed) ||
                       !TryNumber(toleranceBox, 0m, 5m, 1, out tolerance) ||
                       !TryNumber(limitBox, 0m, 1200m, 0, out limit) ||
                       !TryNumber(nearDistanceBox, 0.1m, 10m, 1, out nearDistance) ||
                       !TryNumber(nearPwmBox, 25m, 100m, 0, out nearPwm) ||
                       !TryStartupDelay(startupDelayBox, out startupDelay) ||
                       !TryStartupDelay(overCurrentConfirmBox, out overCurrentConfirm) ||
                       span != device.Span / 10m || speed != device.Speed ||
                       tolerance != device.Tolerance / 10m || limit != device.Limit ||
                       nearDistance != device.NearTargetTenth / 10m || nearPwm != device.NearTargetDuty ||
                       startupDelay != device.StartupDelayMs ||
                       overCurrentConfirm != device.OverCurrentConfirmMs ||
                       invertChecked != (device.Invert == 1);
            }
        }
        private static string Mm(decimal value) { return value.ToString("0.0", CultureInfo.InvariantCulture); }
        private static bool TryNumber(InputField box, decimal minimum, decimal maximum, int decimals, out decimal value)
        {
            value = 0m;
            if (box == null || !Decimal.TryParse(box.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) ||
                value < minimum || value > maximum) return false;
            decimal scale = 1m;
            for (int i = 0; i < decimals; i++) scale *= 10m;
            return value * scale == Decimal.Truncate(value * scale);
        }
        private static bool TryStartupDelay(InputField box, out decimal value)
        {
            return TryNumber(box, 0m, 2550m, 0, out value) && value % 10m == 0m;
        }
        private static decimal NumberValue(InputField box, decimal minimum, decimal maximum, int decimals)
        {
            decimal value;
            if (!TryNumber(box, minimum, maximum, decimals, out value)) throw new FormatException("数值超出允许范围");
            return value;
        }
        internal InputField FieldById(string id)
        {
            switch (id)
            {
                case "target": return targetBox;
                case "span": return spanBox;
                case "speed": return speedBox;
                case "nearDistance": return nearDistanceBox;
                case "nearPwm": return nearPwmBox;
                case "tolerance": return toleranceBox;
                case "limit": return limitBox;
                case "startupDelay": return startupDelayBox;
                case "overCurrentConfirm": return overCurrentConfirmBox;
                case "point": return pointBox;
                case "pointRaw": return pointRawBox;
                case "measurePos": return measurePositionBox;
            }
            return null;
        }

        private void RefreshPorts()
        {
            string selected = SelectedPortName;
            portNames.Clear();
            string[] names = SerialPort.GetPortNames();
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            portNames.AddRange(names);
            selectedPortIndex = -1;
            if (selected != null)
            {
                int idx = portNames.IndexOf(selected);
                if (idx >= 0) selectedPortIndex = idx;
            }
            if (selectedPortIndex < 0 && portNames.Count > 0) selectedPortIndex = 0;
            if (!building) { CancelField(); UpdateControls(); RequestFrame(); }
        }
        private string SelectedPortName
        {
            get
            {
                if (selectedPortIndex >= 0 && selectedPortIndex < portNames.Count) return portNames[selectedPortIndex];
                return null;
            }
        }
        internal void SelectPort(int index)
        {
            if (index < 0 || index >= portNames.Count) return;
            selectedPortIndex = index;
            if (demo) SetDemo(false);
            UpdateControls(); RequestFrame();
        }
        internal void ToggleConnection()
        {
            if (Connected && !demo) { Disconnect(true); return; }
            if (demo) Disconnect(false);
            serialError = false;
            if (SelectedPortName == null)
            { serialError = true; Feedback("未发现串口：连接 USB-TTL 后点击“刷新”。", true); UpdateControls(); return; }
            try
            {
                serial = new SerialPort(SelectedPortName, 115200, Parity.None, 8, StopBits.One);
                serial.Handshake = Handshake.None; serial.ReadTimeout = 20; serial.WriteTimeout = 100; serial.Open();
                ResetSession(); BeginWireSession(); needList = false;
                if (WriteCommand("PING", true))
                { Feedback("串口已打开，等待控制板状态…", false); Log("已连接 " + serial.PortName + "，115200 8N1。"); }
            }
            catch (Exception ex) { Disconnect(false); serialError = true; Feedback("连接失败：" + ex.Message, true); }
            UpdateControls();
        }
        private void ResetSession()
        {
            FinishConfirmation(DialogResult.Cancel);
            CancelCommands(); device = null; protocolMismatch = false; syncedSettings = false; staleStopSent = false; needList = false;
            moveAckPending = false; clearFaultPending = false;
            receiveBuffer.Length = 0; discardLine = false;
            points.Clear(); calBaseline.Clear(); calSoftDeleted.Clear(); demoBoard.Clear(); listReceived = false; RenderPoints();
            sparkline.Clear(); gaugeValid = false; gaugeHasSpan = false; gaugeTarget = -1m; gaugePosition = 0m;
            editTableRow = editTableCol = -1;
            UpdateControls();
        }
        private void Disconnect(bool stop)
        {
            jogTimer.Stop(); jogCommand = null; CancelCommands(); if (stop && Connected) WriteCommand("STOP", false);
            if (serial != null) { try { serial.Close(); } catch { } serial.Dispose(); serial = null; }
            demo = false; TestConnected = false; serialError = false; ResetSession(); UpdateControls();
        }
        private void UpdateControls()
        {
            if (building) return;
            bool ready = Fresh, idle = Idle, free = !Busy;
            bool noFault = ready && device.Fault == "NONE";
            bool sampleValid = ready && device.Raw >= 0 && device.Raw <= 4095 &&
                device.Status != "ADC_ERROR" && device.Status != "SENSOR_INVALID";
            decimal targetValueMm, spanValueMm, addPositionMm, addRawValue, nearDistanceValue, nearPwmValue, startupDelayValue, overCurrentConfirmValue;
            bool targetValid = TryNumber(targetBox, 0m, device == null ? 500m : device.Span / 10m, 1, out targetValueMm);
            targetError = !targetValid;
            bool spanValid = TryNumber(spanBox, 1m, 500m, 1, out spanValueMm);
            decimal speedValue, toleranceValue, limitValue;
            bool settingsValid = spanValid &&
                TryNumber(speedBox, 25m, 100m, 0, out speedValue) &&
                TryNumber(nearDistanceBox, 0.1m, 10m, 1, out nearDistanceValue) &&
                TryNumber(nearPwmBox, 25m, 100m, 0, out nearPwmValue) &&
                TryNumber(toleranceBox, 0m, 5m, 1, out toleranceValue) &&
                TryNumber(limitBox, 0m, 1200m, 0, out limitValue) &&
                TryStartupDelay(startupDelayBox, out startupDelayValue) &&
                TryStartupDelay(overCurrentConfirmBox, out overCurrentConfirmValue);
            bool addPointValid = device != null &&
                TryNumber(pointBox, 0m, device.Span / 10m, 1, out addPositionMm) &&
                TryNumber(pointRawBox, 0m, 4095m, 0, out addRawValue);
            portEnabled = !Connected || demo;
            refreshEnabled = !Connected;
            bool demoOrTest = demo || TestConnected;
            connectText = Connected && !demoOrTest ? "断开连接" : "连接实机";
            stopEnabled = Connected;
            gaugeInteractive = !confirmationActive;
            moveEnabled = ready && targetValid && noFault && free && SpanMatches && device.Mask == 3 && device.PositionValid && (idle || device.State == "MOVE") && jogCommand == null && !moveAckPending && !confirmationActive;
            bool canStartJog = idle && jogCommand == null;
            bool canHoldJog = ready && noFault && free && device.Status != "ADC_ERROR";
            jogExtendEnabled = canHoldJog && (canStartJog || jogCommand == "JOG EXTEND") && !confirmationActive;
            jogRetractEnabled = canHoldJog && (canStartJog || jogCommand == "JOG RETRACT") && !confirmationActive;
            moveText = moveAckPending ? "等待控制板确认…" :
                ready && !device.PositionValid && device.Status == "SENSOR_INVALID" ? "位置反馈无效，无法定位" :
                ready && device.State == "MOVE" ? "更新目标位置" : "移动到目标位置";
            bool canCapture = idle && noFault && free && sampleValid && SpanMatches;
            calMinEnabled = calMaxEnabled = canCapture && !confirmationActive;
            bool canEditPointsNow = ready && idle && noFault && free && SpanMatches;
            canEditPoints = canEditPointsNow && !confirmationActive;
            int effectiveCount = 0;
            if (device != null) effectiveCount = EffectivePoints().Count;
            addPointEnabled = canEditPoints && addPointValid && device != null && effectiveCount < device.Capacity;
            captureEnabled = canEditPoints && sampleValid &&
                TryNumber(pointBox, 0m, device == null ? 0m : device.Span / 10m, 1, out addPositionMm);
            clearCalEnabled = canEditPoints && points.Count > 0 && calSoftDeleted.Count < points.Count;
            saveCalEnabled = canEditPoints;
            applyEnabled = idle && free;
            applyEmphasized = HasDraft && settingsValid;
            settingsSaveEmphasized = device != null && device.Dirty == 1 && !HasDraft;
            saveEnabled = settingsSaveEnabled = idle && free && !HasDraft;
            clearFaultEnabled = Connected && !clearFaultPending;
            clearFaultDanger = Connected && device != null && device.Fault != "NONE";
            settingsFieldsEnabled = !Busy && (!Connected || idle);
            pointFieldsEnabled = idle && free && !confirmationActive;
            if (protocolMismatch) linkText = "版本不匹配";
            else if (serialError) linkText = "连接异常";
            else if (demo || TestConnected) linkText = demo ? "离线演示" : "界面模拟";
            else linkText = !Connected ? "未连接" : ready ? "已连接" : "等待控制板";
            if (!ready)
            {
                positionValueText = "—"; targetStatText = "— mm"; errorStatText = "— mm"; rawStatText = "—"; currentStatText = "— mA";
                stateText = protocolMismatch ? "固件不匹配" : Connected ? "等待数据" : "未连接";
                feedbackQualityText = "";
                statusText = protocolMismatch ? "需要三端 V7 固件。" : " ";
                calibrationText = "等待控制板标定表"; savedText = "保存状态未知"; savedValueText = "保存状态未知";
                gaugeValid = false; gaugeHasSpan = false; gaugeTarget = -1m;
            }
            UpdatePresentationFields(ready);
            if (ready && device != null)
            {
                bool calDirty = HasCalibrationChanges;
                savedValueText = calDirty ? "● 有未保存更改" : "已保存";
                savedColor = calDirty ? theme.Warning : theme.Muted;
                int shownCount = (listReceived || calDirty) ? points.Count : device.Count;
                calibrationText = shownCount + " / " + device.Capacity;
            }
            else
            {
                savedColor = theme.Muted;
                savedValueText = "保存状态未知";
                calibrationText = "等待控制板标定表";
            }
        }
        private void UpdatePresentationFields(bool ready)
        {
            linkColor = demo || TestConnected || (Connected && !ready) ? theme.Warning : ready ? theme.Success : theme.Muted;
            if (protocolMismatch || serialError) linkColor = theme.DangerText;
            linkPillFill = protocolMismatch || serialError ? theme.DangerTint :
                demo || TestConnected || (Connected && !ready) ? theme.WarningTint : ready ? theme.SuccessTint : theme.Surface;
            linkMark = Connected && !ready && !protocolMismatch && !serialError ? "spinner" : "dot";
            motionColor = !ready ? theme.Muted : device.Fault != "NONE" ? theme.DangerText :
                !device.PositionValid || device.State == "SETTLE" ? theme.Warning : theme.Success;
            stateColor = motionColor;
            bool hasQuality = ready && !String.IsNullOrEmpty(feedbackQualityText);
            qualityColor = !hasQuality ? theme.Disabled : motionColor == theme.Success ? theme.Muted : motionColor;
            statusColor = !ready || motionColor == theme.Success ? theme.Muted : motionColor;
            savedColor = ready && device.Dirty == 1 ? theme.Warning : theme.Muted;
            gaugeHasSpan = ready;
            decimal typed; bool typedValid = TryNumber(targetBox, 0m, device == null ? 500m : device.Span / 10m, 1, out typed);
            decimal boardTarget = device == null || device.Target < 0 ? -1m : device.Target / 10m;
            bool active = device != null && (device.State == "MOVE" || device.State == "SETTLE");
            gaugeTarget = active && boardTarget >= 0 ? boardTarget : typedValid ? typed : boardTarget;
            percentText = gaugeValid && ready ? (gaugePosition / Math.Max(1m, gaugeSpan) * 100m).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "—";
            bool noSerial = demo || TestConnected || !(Connected && serial != null);
            serialSummaryText = demo || TestConnected ? "未连接 · 115200 8N1" : Connected && serial != null ? serial.PortName + " · 115200 8N1" : "串口未连接";
            trafficText = noSerial ? "" : "RX " + rxFrames + "  TX " + txFrames;
            sessionBadgeText = ready ? "V7 · " + lastTelemetryAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) : Connected ? "等待有效遥测" : "三端协议 V7";
            bool hasDraft = HasDraft, dirty = device != null && device.Dirty == 1;
            draftHintText = hasDraft ? "界面有未应用的修改；点“应用（临时生效）”下发。" :
                dirty ? "已应用到控制板内存，尚未写入 Flash；点“保存到控制板”。" :
                device != null ? "参数与 Flash 一致。" : "等待控制板参数。";
            draftHintColor = hasDraft || dirty ? theme.Warning : theme.Muted;
            feedbackColor = feedbackError ? theme.DangerText : theme.Muted;
            int ends = ready ? (device.Mask & 1) + ((device.Mask >> 1) & 1) : 0;
            connectionHintText = ready ? "已采集 " + ends + " / 2" : "等待设备";
            CalibrationPoint first = ready && points.Count > 0 ? points[0] : null, last = ready && points.Count > 0 ? points[points.Count - 1] : null;
            endpointMinText = first != null && first.Position == 0 && (device.Mask & 1) != 0 ? "0.0 mm · " + first.Raw + " ADC" :
                ready ? (device.Mask & 1) != 0 ? "已采集 · 等待读取 ADC" : "尚未采集" : "等待板上标定";
            endpointMaxText = last != null && last.Position == device.Span && (device.Mask & 2) != 0 ? Mm(device.Span / 10m) + " mm · " + last.Raw + " ADC" :
                ready ? (device.Mask & 2) != 0 ? "已采集 · 等待读取 ADC" : Mm(device.Span / 10m) + " mm · 尚未采集" : "等待板上标定";
            RefreshWireView(false);
            if (confirmationActive)
            {
                if (!ready || !Idle) FinishConfirmation(DialogResult.Cancel);
                else confirmEnabled = !Busy && !moveAckPending && jogCommand == null;
            }
        }
        private bool WriteCommand(string command, bool log)
        {
            if (!Connected) return false;
            try
            {
                if (log) Log("> " + command);
                if (TestWrite != null) TestWrite(command);
                else if (demo) DemoCommand(command);
                else { serial.Write(command + "\n"); RecordWire(false, command); }
                return true;
            }
            catch (Exception ex) { Feedback("发送失败：" + ex.Message, true); Disconnect(false); serialError = true; UpdateControls(); return false; }
        }
        private void StartCommands(string title, params PendingCommand[] commands)
        {
            if (!Idle || Busy) { Feedback("请先停止推杆，并等待当前请求完成。", true); return; }
            operation = title; listReceived = false; foreach (PendingCommand c in commands) commandQueue.Enqueue(c); SendNext();
        }
        private void SendNext()
        {
            if (commandQueue.Count == 0)
            {
                pending = null; Feedback(operation + "完成。" + (operation == "应用设置" ? "需要保存到控制板才能掉电保留。" : ""), false);
                if (operation == "应用设置") syncedSettings = false; UpdateControls(); return;
            }
            pending = commandQueue.Dequeue(); pendingAt = DateTime.UtcNow;
            if (pending.Text == "CAL_LIST") listReceived = false;
            Feedback(operation + "：等待控制板确认…", false); WriteCommand(pending.Text, true); UpdateControls();
        }
        private void CancelCommands() { pending = null; commandQueue.Clear(); operation = null; }
        private void CapturePoint(string command)
        {
            if (!Idle || Busy || !SpanMatches || device == null || device.Fault != "NONE") return;
            if (device.Raw < 0 || device.Raw > 4095 || device.Status == "ADC_ERROR" || device.Status == "SENSOR_INVALID")
            { Feedback("ADC 采样尚无效，无法采集端点。", true); return; }
            bool minimum = command != "CAL_MAX";
            int position = minimum ? 0 : device.Span;
            int raw = device.Raw;
            CalibrationPoint existing = points.Find(delegate(CalibrationPoint p) { return p.Position == position; });
            bool isNew = existing == null;
            bool wasDeleted = existing != null && calSoftDeleted.Contains(existing);
            int oldRaw = existing == null ? 0 : existing.Raw;
            if (isNew)
            {
                existing = new CalibrationPoint(position, raw);
                points.Add(existing);
            }
            else
            {
                existing.Raw = raw;
                calSoftDeleted.Remove(existing);
            }
            if (!ValidateEffectiveCalibration())
            {
                if (isNew) points.Remove(existing);
                else
                {
                    existing.Raw = oldRaw;
                    if (wasDeleted) calSoftDeleted.Add(existing);
                }
                Feedback("端点 ADC 与当前标定顺序冲突，采集已撤销。", true);
                UpdateControls(); RequestFrame(); return;
            }
            points.Sort(CompareCalibrationPoints);
            selectedPoint = points.IndexOf(existing);
            CancelTableEdit();
            Feedback((minimum ? "已采集缩回端" : "已采集伸出端") + "；点击“保存到控制板”写入控制板。", false);
            UpdateControls(); RequestFrame();
        }
        private static int CompareCalibrationPoints(CalibrationPoint a, CalibrationPoint b) { return a.Position.CompareTo(b.Position); }

        private void AddCalibrationPointFromEditor()
        {
            if (!Idle || Busy || device == null || !SpanMatches || device.Fault != "NONE") return;
            decimal positionValue, rawValue;
            if (!TryNumber(pointBox, 0m, device.Span / 10m, 1, out positionValue) ||
                !TryNumber(pointRawBox, 0m, 4095m, 0, out rawValue))
            { Feedback("检查新增点数值", true); return; }
            int position = (int)(positionValue * 10m);
            int raw = (int)rawValue;
            if (EffectivePoints().Exists(delegate(CalibrationPoint p) { return p.Position == position; }))
            { Feedback("该位置已有标定点", true); return; }
            if (EffectivePoints().Count >= device.Capacity)
            { Feedback("标定表已满", true); return; }
            CalibrationPoint added = new CalibrationPoint(position, raw);
            points.Add(added);
            if (!ValidateEffectiveCalibration())
            {
                points.Remove(added);
                Feedback("标定点顺序或间距无效", true);
                return;
            }
            points.Sort(CompareCalibrationPoints);
            selectedPoint = points.IndexOf(added);
            CancelTableEdit();
            Feedback("已添加标定点；点击“保存到控制板”写入控制板。", false);
            UpdateControls(); RequestFrame();
        }
        private void StageMeasuredPoint(int position, int raw)
        {
            if (device == null) return;
            if (EffectivePoints().Exists(delegate(CalibrationPoint p) { return p.Position == position; }))
            { Feedback("该位置已有标定点", true); UpdateControls(); RequestFrame(); return; }
            if (EffectivePoints().Count >= device.Capacity)
            { Feedback("标定表已满", true); UpdateControls(); RequestFrame(); return; }
            CalibrationPoint added = new CalibrationPoint(position, raw);
            points.Add(added);
            if (!ValidateEffectiveCalibration())
            {
                points.Remove(added);
                Feedback("标定点顺序或间距无效", true); UpdateControls(); RequestFrame(); return;
            }
            points.Sort(CompareCalibrationPoints);
            selectedPoint = points.IndexOf(added);
            CancelTableEdit();
            Feedback("已添加测量点；点击“保存到控制板”写入控制板。", false);
            UpdateControls(); RequestFrame();
        }
        private void MeasureCalibrationPoint()
        {
            if (!Idle || Busy || !SpanMatches || device == null || device.Fault != "NONE") return;
            decimal position;
            if (!TryNumber(pointBox, 0m, device.Span / 10m, 1, out position))
            {
                ShowInputNotice(pointBox, "位置须在 0.0 mm 与总行程之间。");
                return;
            }
            StartCommands("测量点位 ADC", new PendingCommand("CAL_MEASURE " + Mm(position), "CAL_MEASURED"));
        }
        internal void BeginCalibrationEdit(int row, int col)
        {
            if (row < 0 || row >= points.Count || (col != 0 && col != 1)) return;
            if (!canEditPoints || calSoftDeleted.Contains(points[row])) return;
            editTableRow = row; editTableCol = col;
            string text = col == 0 ? Mm(points[row].Position / 10m) : points[row].Raw.ToString(CultureInfo.InvariantCulture);
            BeginField("tableCell", text, true);
            if (col == 0) activeInput = new InputField("tableCell", text, "", 8);
            else activeInput = new InputField("tableCell", text, "", 6);
            activeField = "tableCell"; selectAll = true;
            RequestFrame();
        }
        internal void CommitCalibrationEdit()
        {
            if (editTableRow < 0 || editTableRow >= points.Count) { CancelTableEdit(); return; }
            int row = editTableRow, col = editTableCol;
            string text = activeField == "tableCell" ? activeInput.Text.Trim() : "";
            CancelTableEdit();
            if (!Idle || Busy || device == null || !SpanMatches || device.Fault != "NONE") return;
            CalibrationPoint point = points[row];
            if (calSoftDeleted.Contains(point)) { UpdateControls(); RequestFrame(); return; }
            int oldPosition = point.Position, oldRaw = point.Raw;
            decimal oldPositionMm = oldPosition / 10m;
            decimal newPosition = oldPositionMm;
            int raw = oldRaw;
            if (col == 0)
            {
                if (!Decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out newPosition) ||
                    newPosition < 0m || newPosition > device.Span / 10m || newPosition * 10m != Decimal.Truncate(newPosition * 10m))
                { Feedback("位置须为0.0到行程上限", true); RenderPoints(); UpdateControls(); RequestFrame(); return; }
            }
            else
            {
                if (!Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out raw) || raw < 0 || raw > 4095)
                { Feedback("ADC须为0到4095", true); RenderPoints(); UpdateControls(); RequestFrame(); return; }
            }
            if (newPosition == oldPositionMm && raw == oldRaw) { UpdateControls(); RequestFrame(); return; }
            point.Position = (int)(newPosition * 10m); point.Raw = raw;
            points.Sort(CompareCalibrationPoints);
            if (!ValidateEffectiveCalibration())
            {
                point.Position = oldPosition; point.Raw = oldRaw;
                points.Sort(CompareCalibrationPoints);
                Feedback("标定点顺序或间距无效", true); RenderPoints(); UpdateControls(); RequestFrame(); return;
            }
            selectedPoint = points.IndexOf(point);
            Feedback("已修改标定点；点击“保存到控制板”写入控制板。", false);
            UpdateControls(); RequestFrame();
        }
        internal void CancelTableEdit()
        {
            editTableRow = editTableCol = -1;
            if (activeField == "tableCell") { activeField = null; selectAll = false; }
        }
        internal void SoftDeleteCalibrationPoint(int row)
        {
            if (!canEditPoints || row < 0 || row >= points.Count) return;
            CalibrationPoint point = points[row];
            if (calSoftDeleted.Contains(point)) return;
            calSoftDeleted.Add(point);
            selectedPoint = row;
            if (editTableRow == row) CancelTableEdit();
            Feedback("已标记待删除；点击右侧 ↺ 可撤销，保存到控制板后才真正删除。", false);
            UpdateControls(); RequestFrame();
        }
        internal void RestoreCalibrationRow(int row)
        {
            if (!canEditPoints || row < 0 || row >= points.Count) return;
            CalibrationPoint point = points[row];
            if (!calSoftDeleted.Remove(point)) return;
            selectedPoint = row;
            Feedback("已撤销删除，该点将在保存时按当前值保留。", false);
            UpdateControls(); RequestFrame();
        }
        internal void RevertCalibrationPoint(int row)
        {
            if (!canEditPoints || row < 0 || row >= points.Count) return;
            CalibrationPoint point = points[row];
            if (calSoftDeleted.Contains(point)) { RestoreCalibrationRow(row); return; }
            CalibrationPoint origin;
            if (!calBaseline.TryGetValue(point, out origin))
            {
                points.Remove(point);
                if (selectedPoint >= points.Count) selectedPoint = points.Count - 1;
                if (selectedPoint < 0) selectedPoint = points.Count > 0 ? 0 : -1;
                if (calFirstRow > Math.Max(0, points.Count - 1)) calFirstRow = Math.Max(0, points.Count - 1);
                CancelTableEdit();
                Feedback("已移除未保存的新增点。", false);
                UpdateControls(); RequestFrame(); return;
            }
            int oldPosition = point.Position, oldRaw = point.Raw;
            point.Position = origin.Position; point.Raw = origin.Raw;
            points.Sort(CompareCalibrationPoints);
            if (!ValidateEffectiveCalibration())
            {
                point.Position = oldPosition; point.Raw = oldRaw;
                points.Sort(CompareCalibrationPoints);
                Feedback("无法恢复原值：与其他本地修改冲突。", true);
                UpdateControls(); RequestFrame(); return;
            }
            selectedPoint = points.IndexOf(point);
            Feedback("已恢复为板上原值。", false);
            UpdateControls(); RequestFrame();
        }
        internal void RequestClearCalibration()
        {
            if (!canEditPoints || points.Count == 0) return;
            AskInDrawer("清空标定", "清空后标定表所有点将标记为待删除；点击底部“保存到控制板”后才会真正写入控制板。继续清空？", "确认清空", true,
                delegate(DialogResult answer)
                {
                    if (answer != DialogResult.OK) return;
                    if (!Idle || Busy || device == null || device.Fault != "NONE" || !SpanMatches) return;
                    foreach (CalibrationPoint p in points) calSoftDeleted.Add(p);
                    CancelTableEdit();
                    Feedback("已标记清空；点击“保存到控制板”写入控制板。", false);
                    UpdateControls(); RequestFrame();
                });
        }
        private List<CalibrationPoint> EffectivePoints()
        {
            return points.FindAll(delegate(CalibrationPoint p) { return !calSoftDeleted.Contains(p); });
        }
        private bool ValidateEffectiveCalibration()
        {
            if (device == null) return false;
            List<CalibrationPoint> effective = EffectivePoints();
            effective.Sort(CompareCalibrationPoints);
            StringBuilder line = new StringBuilder("C," + effective.Count);
            foreach (CalibrationPoint p in effective) line.Append("," + p.Position + "," + p.Raw);
            List<CalibrationPoint> validated;
            return CalibrationPoint.TryParseList(line.ToString(), device.Span, device.Capacity, out validated);
        }
        internal bool HasCalibrationChanges
        {
            get
            {
                if (calSoftDeleted.Count > 0) return true;
                if (points.Count != calBaseline.Count) return true;
                foreach (CalibrationPoint p in points)
                {
                    CalibrationPoint origin;
                    if (!calBaseline.TryGetValue(p, out origin) || origin.Position != p.Position || origin.Raw != p.Raw) return true;
                }
                return false;
            }
        }
        internal bool IsCalibrationRowSoftDeleted(CalibrationPoint point) { return calSoftDeleted.Contains(point); }
        internal bool IsCalibrationPointModified(CalibrationPoint point)
        {
            CalibrationPoint origin;
            return calBaseline.TryGetValue(point, out origin) && (origin.Position != point.Position || origin.Raw != point.Raw);
        }
        internal bool IsCalibrationPointNew(CalibrationPoint point) { return !calBaseline.ContainsKey(point); }
        private void ApplyBoardCalibrationList(List<CalibrationPoint> parsed)
        {
            points.Clear();
            points.AddRange(parsed);
            calBaseline.Clear();
            calSoftDeleted.Clear();
            foreach (CalibrationPoint p in points)
                calBaseline[p] = new CalibrationPoint(p.Position, p.Raw);
            selectedPoint = points.Count > 0 ? 0 : -1;
            calFirstRow = 0;
            CancelTableEdit();
            UpdateControls(); RequestFrame();
        }
        private void FinalizeCalibrationSave()
        {
            points.RemoveAll(delegate(CalibrationPoint p) { return calSoftDeleted.Contains(p); });
            calSoftDeleted.Clear();
            calBaseline.Clear();
            foreach (CalibrationPoint p in points)
                calBaseline[p] = new CalibrationPoint(p.Position, p.Raw);
            if (selectedPoint < 0 || selectedPoint >= points.Count) selectedPoint = points.Count > 0 ? 0 : -1;
            int maxFirst = Math.Max(0, points.Count - 1);
            if (calFirstRow > maxFirst) calFirstRow = maxFirst;
            if (calFirstRow < 0) calFirstRow = 0;
            CancelTableEdit();
            UpdateControls(); RequestFrame();
        }
        internal void SaveCalibrationToBoard()
        {
            if (!Idle || Busy || device == null || device.Fault != "NONE" || !SpanMatches)
            { Feedback("请先停止推杆，并等待当前请求完成。", true); return; }
            if (activeField == "tableCell") CommitCalibrationEdit();
            List<CalibrationPoint> effective = EffectivePoints();
            effective.Sort(CompareCalibrationPoints);
            if (!ValidateEffectiveCalibration())
            { Feedback("标定点顺序或间距无效，无法保存。", true); UpdateControls(); RequestFrame(); return; }
            if (!HasCalibrationChanges)
            {
                Feedback("标定表已保存，无需重复写入控制板。", false);
                return;
            }
            List<PendingCommand> commands = new List<PendingCommand>();
            commands.Add(new PendingCommand("CAL_CLEAR", "CAL_CLEARED"));
            foreach (CalibrationPoint p in effective)
                commands.Add(new PendingCommand("CAL_SET " + Mm(p.Position / 10m) + " " + p.Raw.ToString(CultureInfo.InvariantCulture), "CAL_SET"));
            commands.Add(new PendingCommand("SAVE", "SAVED"));
            commands.Add(new PendingCommand("CAL_LIST", "CAL_LIST"));
            StartCommands("保存标定到控制板", commands.ToArray());
        }
        private void ApplySettings()
        {
            if (!Idle || Busy) return;
            decimal span, speed, tolerance, limit, nearDistance, nearPwm;
            if (!TryNumber(spanBox, 1m, 500m, 1, out span))
            { ShowInputNotice(spanBox, "总行程范围为 1.0–500.0 mm。"); return; }
            if (!TryNumber(speedBox, 25m, 100m, 0, out speed))
            { ShowInputNotice(speedBox, "运行 PWM 范围为 25–100%。"); return; }
            if (!TryNumber(nearDistanceBox, 0.1m, 10m, 1, out nearDistance))
            { ShowInputNotice(nearDistanceBox, "接近距离范围为 0.1–10.0 mm。"); return; }
            if (!TryNumber(nearPwmBox, 25m, 100m, 0, out nearPwm))
            { ShowInputNotice(nearPwmBox, "接近 PWM 范围为 25–100%。"); return; }
            if (!TryNumber(toleranceBox, 0m, 5m, 1, out tolerance))
            { ShowInputNotice(toleranceBox, "到位容差范围为 0.0–5.0 mm，精度为 0.1 mm；不能输入 0.01 mm。"); return; }
            if (!TryNumber(limitBox, 0m, 1200m, 0, out limit))
            { ShowInputNotice(limitBox, "电流保护阈值范围为 0–1200 mA。"); return; }
            decimal startupDelay;
            if (!TryStartupDelay(startupDelayBox, out startupDelay))
            { ShowInputNotice(startupDelayBox, "启动过流延时范围为 0–2550 ms，按 10 ms 步进。"); return; }
            decimal overCurrentConfirm;
            if (!TryStartupDelay(overCurrentConfirmBox, out overCurrentConfirm))
            { ShowInputNotice(overCurrentConfirmBox, "过流确认时间范围为 0–2550 ms，按 10 ms 步进；0 表示首个过流采样即触发。"); return; }
            StringBuilder zeroWarnings = new StringBuilder();
            if (tolerance == 0m) zeroWarnings.Append("容差为 0.0 mm 时，位置必须精确到目标值才会判定到位。");
            if (limit == 0m)
            {
                if (zeroWarnings.Length > 0) zeroWarnings.Append(" ");
                zeroWarnings.Append("阈值为 0 mA 时，任何有效电流采样都会触发过流停机。");
            }
            if (zeroWarnings.Length > 0) Notify(zeroWarnings.ToString(), true);
            if (!HasDraft)
            {
                Feedback("设置没有变化。", false);
                return;
            }
            PendingCommand[] changes = { new PendingCommand("SET SPAN " + Mm(span), "SPAN_SET|SPAN_SET_CAL_CLEARED"),
                new PendingCommand("SET SPEED " + speed.ToString("0", CultureInfo.InvariantCulture), "SPEED_SET"),
                new PendingCommand("SET APPROACH " + Mm(nearDistance) + " " + nearPwm.ToString("0", CultureInfo.InvariantCulture), "APPROACH_SET"),
                new PendingCommand("SET TOL " + Mm(tolerance), "TOL_SET"),
                new PendingCommand("SET LIMIT " + limit.ToString("0", CultureInfo.InvariantCulture), "LIMIT_SET"),
                new PendingCommand("SET STARTUP_DELAY " + startupDelay.ToString("0", CultureInfo.InvariantCulture), "STARTUP_DELAY_SET"),
                new PendingCommand("SET OVERCURRENT_CONFIRM " + overCurrentConfirm.ToString("0", CultureInfo.InvariantCulture), "OVERCURRENT_CONFIRM_SET"),
                new PendingCommand("SET INVERT " + (invertChecked ? "1" : "0"), "INVERT_SET"), new PendingCommand("CAL_LIST", "CAL_LIST") };
            if (TestWrite == null && !demo && device != null && span != device.Span / 10m)
            {
                int originalSpan = device.Span;
                AskInDrawer("改变行程", "新行程为 " + Mm(span) + " mm。改变行程会清除标定点。继续应用？", "应用并清除", true,
                    delegate(DialogResult answer) {
                        if (answer == DialogResult.OK && Idle && device.Span == originalSpan) StartCommands("应用设置", changes);
                    });
                return;
            }
            StartCommands("应用设置", changes);
        }
        private void ShowInputNotice(InputField control, string text)
        {
            Feedback(text, true);
            RevealInput(control);
            Notify(text, true);
            UpdateControls();
        }
        private void RevealInput(InputField field)
        {
            if (field == null) return;
            if (field == spanBox || field == nearDistanceBox || field == toleranceBox || field == speedBox || field == nearPwmBox) drawerIndex = 1;
            else if (field == limitBox || field == startupDelayBox || field == overCurrentConfirmBox) drawerIndex = 1;
            else if (field == pointBox || field == pointRawBox) drawerIndex = 0;
            if (drawerIndex == 1)
            {
                if (field == spanBox || field == nearDistanceBox || field == toleranceBox) settingsOpenGroup = 0;
                else if (field == speedBox || field == nearPwmBox) settingsOpenGroup = 1;
                else if (field == limitBox || field == startupDelayBox || field == overCurrentConfirmBox) settingsOpenGroup = 2;
            }
            if (confirmationActive) return;
            BeginField(field.Id, field.Text, true);
        }
        private void MoveToTarget()
        {
            if (!moveEnabled || !Fresh) return;
            string target = Mm(NumberValue(targetBox, 0m, device.Span / 10m, 1));
            moveAckPending = true; moveCommandAt = DateTime.UtcNow;
            if (!WriteCommand("MOVE " + target, true)) { moveAckPending = false; return; }
            if (moveAckPending)
                Feedback(demo ? "离线模拟：位置变化仅供界面演示，不驱动电机。" : "已发送 MOVE " + target + " mm，等待控制板确认…", false);
            UpdateControls();
        }
        private void BeginJog(string command)
        {
            if (!Idle || Busy || device.Fault != "NONE" || device.Status == "ADC_ERROR" || jogCommand != null || confirmationActive) return;
            jogCommand = command; WriteCommand(command, true);
            if (jogCommand != null) jogTimer.Start(); UpdateControls();
        }
        private void StopJog() { jogTimer.Stop(); if (jogCommand == null) return; jogCommand = null; WriteCommand("STOP", true); UpdateControls(); }
        internal void EmergencyStop()
        {
            jogTimer.Stop(); jogCommand = null; moveAckPending = false; CancelCommands(); popupOpen = false;
            bool sent = Connected && WriteCommand("STOP", true);
            FinishConfirmation(DialogResult.Cancel);
            CancelField();
            if (sent) Feedback("停止请求已发出，等待控制板确认。", false);
            UpdateControls();
        }
        private void ClearFaultNow()
        {
            if (!Connected || clearFaultPending) return;
            FinishConfirmation(DialogResult.Cancel);
            jogTimer.Stop(); jogCommand = null; moveAckPending = false; CancelCommands();
            clearFaultPending = true; clearFaultAt = DateTime.UtcNow;
            WriteCommand("STOP", true);
            if (WriteCommand("CLEAR_FAULT", true))
                Feedback(device != null && device.Fault != "NONE"
                    ? "已请求清除保护故障，等待控制板确认。"
                    : "已发送清除故障请求；若没有锁存故障，控制板会保持停止并确认。", false);
            else
                clearFaultPending = false;
            UpdateControls();
        }
        private void PollSerial(object sender, EventArgs e)
        {
            if (demo) DemoTick();
            else if (serial != null && serial.IsOpen)
            {
                try
                {
                    string incoming = serial.ReadExisting();
                    ProcessSerialInput(incoming);
                }
                catch (Exception ex) { Disconnect(false); serialError = true; Feedback("串口中断：" + ex.Message, true); }
            }
            CheckTimeouts();
            if (Idle && needList && !Busy) { needList = false; StartCommands("读取标定表", new PendingCommand("CAL_LIST", "CAL_LIST")); }
            UpdateControls();
        }
        internal void ProcessSerialInput(string incoming)
        {
            foreach (char ch in incoming)
            {
                if (ch == '\r') continue;
                if (ch == '\n')
                {
                    string line = discardLine ? null : receiveBuffer.ToString();
                    receiveBuffer.Length = 0; discardLine = false;
                    if (line != null)
                    {
                        if (line.Length > 0 && serial != null && serial.IsOpen) RecordWire(true, line);
                        HandleLine(line);
                    }
                }
                else if (!discardLine && receiveBuffer.Length < 4096) receiveBuffer.Append(ch);
                else { discardLine = true; receiveBuffer.Length = 0; }
            }
        }
        private void CheckTimeouts()
        {
            if (moveAckPending && (DateTime.UtcNow - moveCommandAt).TotalMilliseconds > 1800)
            {
                moveAckPending = false;
                if (Connected) WriteCommand("STOP", true);
                Feedback("移动命令 1.8 秒未收到控制板确认，已请求停止。检查板上固件、TX/RX 交叉、共地和 115200 8N1。", true);
            }
            if (clearFaultPending && (DateTime.UtcNow - clearFaultAt).TotalMilliseconds > 1800)
            {
                clearFaultPending = false;
                Feedback("清除故障未收到控制板确认；检查串口后可重试。", true);
            }
            if (pending != null && (DateTime.UtcNow - pendingAt).TotalMilliseconds > 1800)
            {
                string text = pending.Text; CancelCommands();
                Feedback("未收到确认：" + text + "。后续命令已取消，请检查通信后重试。", true);
            }
            if (Connected && device != null && !Fresh && !staleStopSent)
            {
                staleStopSent = true; jogTimer.Stop(); jogCommand = null; CancelCommands(); WriteCommand("STOP", true);
                Feedback("超过 1.2 秒没有有效遥测，已请求停止。恢复通信前禁止运动与标定。", true);
            }
            UpdateControls();
        }
        internal void HandleLine(string line)
        {
            HandleLineCore(line);
            // 每次收到新帧/应答都标脏，由 33ms 帧定时器合并后统一重绘，位置、进度条和波形才会实时跟随。
            RequestFrame();
        }
        private void HandleLineCore(string line)
        {
            Telemetry next;
            if (Telemetry.TryParse(line, out next))
            {
                device = next; protocolMismatch = false; lastTelemetryAt = DateTime.UtcNow; staleStopSent = false;
                if (moveAckPending && (next.State == "MOVE" || next.State == "SETTLE" || next.Status == "TARGET_REACHED"))
                { moveAckPending = false; Feedback("控制板已进入目标运动流程，正在根据位置反馈闭环控制。", false); }
                if (!syncedSettings)
                {
                    syncedSettings = true; spanBox.Text = Mm(next.Span / 10m); speedBox.Text = next.Speed.ToString(CultureInfo.InvariantCulture);
                    nearDistanceBox.Text = Mm(next.NearTargetTenth / 10m); nearPwmBox.Text = next.NearTargetDuty.ToString(CultureInfo.InvariantCulture);
                    toleranceBox.Text = Mm(next.Tolerance / 10m); limitBox.Text = next.Limit.ToString(CultureInfo.InvariantCulture);
                    startupDelayBox.Text = next.StartupDelayMs.ToString(CultureInfo.InvariantCulture);
                    overCurrentConfirmBox.Text = next.OverCurrentConfirmMs.ToString(CultureInfo.InvariantCulture);
                    invertChecked = next.Invert == 1;
                }
                positionValueText = next.PositionValid ? Mm(next.Position / 10m) : "—";
                targetStatText = next.Target >= 0 ? Mm(next.Target / 10m) + " mm" : "— mm";
                errorStatText = (next.Target >= 0 && next.PositionValid ? ((next.Target - next.Position) / 10m).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) : "—") + " mm";
                rawStatText = next.Raw >= 0 ? next.Raw.ToString(CultureInfo.InvariantCulture) : "—";
                currentStatText = next.Current + " mA";
                stateText = StateText(next);
                // 位置反馈正常时完全隐藏该标签；仅在反馈无效/异常时显示警示胶囊。
                feedbackQualityText = next.PositionValid ? "" : "位置反馈无效";
                string status = next.Fault != "NONE" ? Explain(next.Fault) : StatusText(next.Status);
                if (next.Fault == "NONE" && next.PositionValid && next.State == "SETTLE")
                    status = "驱动已暂停；复核位置，必要时自动纠偏。";
                else if (next.Fault == "NONE" && next.PositionValid && next.State != "IDLE")
                    status = next.State == "MOVE" ? "接近目标后减速，停稳复核后确认到位。" : "按住运动，松开停止；标定请先停稳。";
                if ((next.State == "JOG_EXT" || next.State == "JOG_RET") && !next.PositionValid) status = "退化点动：位置不可用，保留电流保护。";
                else if (next.Status == "SENSOR_INVALID") status = "位置反馈无效";
                if (status == "位置反馈有效") status = "";
                statusText = status;
                savedText = next.Dirty == 1 ? "未保存" : "已保存";
                gaugePosition = next.Position / 10m; gaugeTarget = next.Target < 0 ? -1m : next.Target / 10m;
                gaugeSpan = next.Span / 10m; gaugeValid = next.PositionValid;
                PushSpark(next.PositionValid ? (float)(next.Position / 10m) : Single.NaN, next.Current, next.PositionValid, next.Span / 10f, Math.Max(1, next.Limit));
                UpdateControls(); return;
            }
            if (line.StartsWith("C,", StringComparison.Ordinal))
            {
                List<CalibrationPoint> parsed;
                if (device != null && CalibrationPoint.TryParseList(line, device.Span, device.Capacity, out parsed))
                { listReceived = true; ApplyBoardCalibrationList(parsed); }
                else { listReceived = false; Feedback("标定表数据不完整或无效；已保留当前列表，可重新连接后再读。", true); UpdateControls(); }
                return;
            }
            if (line.StartsWith("A,", StringComparison.Ordinal)) { HandleAck(line); return; }
            if (IsOlderFirmwareTelemetry(line) || line.StartsWith("POS_ADC_RAW=", StringComparison.Ordinal) || line.StartsWith("BOOT,SERIAL_TEST", StringComparison.Ordinal))
            { protocolMismatch = true; CancelCommands(); StopJog(); Feedback("固件版本不匹配：需要三端 V7 固件。", true); UpdateControls(); return; }
            if (line.StartsWith("T,", StringComparison.Ordinal))
            {
                device = null; CancelCommands(); jogTimer.Stop(); jogCommand = null;
                if (!demo) WriteCommand("STOP", true);
                Feedback(demo ? "离线模拟数据无效。" : "遥测内容无效，已请求停止；等待有效状态。", true);
                UpdateControls(); return;
            }
            if (line.Length > 0) Log("< " + line);
        }
        private static bool IsOlderFirmwareTelemetry(string line)
        {
            if (!line.StartsWith("T,", StringComparison.Ordinal)) return false;
            string[] fields = line.Split(',');
            return fields.Length == 14 || (fields.Length > 14 && fields[14] != "7");
        }
        private void HandleAck(string line)
        {
            string[] p = line.Split(','); if (p.Length < 3) return; string result = p[1], detail = p[2];
            if (detail != "JOG_EXTEND" && detail != "JOG_RETRACT") Log("< " + line);
            if (detail == "BOOT") { CancelCommands(); syncedSettings = false; needList = true; clearFaultPending = false; device = null; points.Clear(); calBaseline.Clear(); calSoftDeleted.Clear(); listReceived = false; RenderPoints(); Feedback("控制板已重启，正在重新读取。", false); UpdateControls(); return; }
            if (result == "ERR")
            {
                string failedOperation = operation;
                moveAckPending = false; clearFaultPending = false; CancelCommands(); StopJog();
                Feedback("控制板拒绝：" + Explain(detail) + (failedOperation == "保存标定到控制板" ? "；本地标定修改仍保留，可修正后重试。" : ""), true);
                UpdateControls(); return;
            }
            if (result != "OK") return;
            if (detail == "READY_3PIN_V7") { needList = true; UpdateControls(); return; }
            if (detail == "STOPPED") { moveAckPending = false; Feedback("控制板已确认停止。", false); }
            if (detail == "FAULT_CLEARED")
            {
                clearFaultPending = false;
                Feedback("故障已清除；请先点动确认方向与运行状态，再执行目标位置命令。", false);
                UpdateControls();
                return;
            }
            if (detail == "CAL_MEASURED")
            {
                int position, raw, low, high;
                if (pending == null || !pending.Text.StartsWith("CAL_MEASURE ", StringComparison.Ordinal) ||
                    p.Length != 7 ||
                    !Int32.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out position) ||
                    !Int32.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out raw) ||
                    !Int32.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out low) ||
                    !Int32.TryParse(p[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out high) ||
                    raw < 0 || raw > 4095 || low < 0 || high > 4095 || low > raw || raw > high)
                {
                    CancelCommands();
                    Feedback("采样结果格式无效，请重新读取状态后再测。", true);
                    UpdateControls();
                    return;
                }
                pending = null;
                operation = null;
                string message = String.Format(CultureInfo.InvariantCulture,
                    "位置：{0} mm\n50 次采样，去除一个最高值和最低值后取平均。\n结果：ADC {1}\n采样范围：{2}–{3}\n\n加入这个标定点？",
                    Mm(position / 10m), raw, low, high);
                Action<decimal> addPoint = delegate(decimal positionMm)
                {
                    StageMeasuredPoint((int)(positionMm * 10m), raw);
                };
                if (TestCalibrationConfirm != null)
                {
                    if (TestCalibrationConfirm(message) == DialogResult.OK && Idle && !Busy) addPoint(position / 10m);
                    else { Feedback("已取消加入标定点。", false); UpdateControls(); }
                }
                else AskMeasurementConfirmation(position, raw, low, high, delegate(DialogResult answer, decimal positionMm) {
                    if (answer == DialogResult.OK && Idle && !Busy) addPoint(positionMm);
                    else { Feedback("已取消加入标定点。", false); UpdateControls(); }
                });
                return;
            }
            if (detail == "MOVE_ACCEPTED")
            {
                moveAckPending = false;
                Feedback(demo ? "离线模拟：目标指令流程已演示，未连接控制板或电机。" :
                    "目标已接受；控制板正在闭环执行，停稳后再确认到位。", false);
                UpdateControls();
            }
            if (pending == null || Array.IndexOf(pending.Expected.Split('|'), detail) < 0) return;
            if (detail == "CAL_LIST" && !listReceived) { CancelCommands(); Feedback("收到确认但未取得完整标定表，请重新连接后再试。", true); UpdateControls(); return; }
            if (pending.Text.StartsWith("SET SPAN ", StringComparison.Ordinal) && device != null)
                device.Span = (int)(Decimal.Parse(pending.Text.Substring(9), CultureInfo.InvariantCulture) * 10m);
            if (pending.Text.StartsWith("SET STARTUP_DELAY ", StringComparison.Ordinal) && device != null)
                device.StartupDelayMs = Int32.Parse(pending.Text.Substring(18), CultureInfo.InvariantCulture);
            if (pending.Text.StartsWith("SET OVERCURRENT_CONFIRM ", StringComparison.Ordinal) && device != null)
                device.OverCurrentConfirmMs = Int32.Parse(pending.Text.Substring(24), CultureInfo.InvariantCulture);
            if (detail == "SPAN_SET_CAL_CLEARED") { points.Clear(); calBaseline.Clear(); calSoftDeleted.Clear(); listReceived = false; RenderPoints(); UpdateControls(); }
            bool saved = detail == "SAVED";
            if (saved && operation == "保存标定到控制板") FinalizeCalibrationSave();
            string completedOperation = operation;
            pending = null; SendNext();
            if (saved) Feedback(completedOperation == "保存标定到控制板" ? "标定表已保存到控制板；正在同步列表…" : "参数与标定表已保存到控制板 Flash。", false);
        }
        internal void RenderPoints()
        {
            if (selectedPoint < 0 || selectedPoint >= points.Count) selectedPoint = points.Count > 0 ? 0 : -1;
            int visible = 1;
            int maxFirst = Math.Max(0, points.Count - visible);
            if (calFirstRow > maxFirst) calFirstRow = maxFirst;
            if (calFirstRow < 0) calFirstRow = 0;
            CancelTableEdit();
        }
        private static string StatusQuality(Telemetry t)
        {
            if (t == null) return "";
            if (t.Status == "SENSOR_INVALID" || (t.Status == "OK" && !t.PositionValid)) return "位置反馈无效";
            if (t.Status == "ADC_ERROR") return "ADC 采样异常";
            if (t.Status == "UNCALIBRATED") return "尚未完成标定";
            if (t.Status == "OK" || t.Status == "TARGET_REACHED") return "位置反馈有效";
            return t.Fault != "NONE" && t.PositionValid ? "位置反馈有效" : "";
        }
        private static string StateText(Telemetry t)
        {
            if (t.Fault != "NONE") return "保护停机";
            if (t.State == "SETTLE") return "停稳复核中";
            if (t.State == "MOVE") return t.Target > t.Position ? "正在伸出" : "正在缩回";
            if (t.State == "JOG_EXT") return "手动伸出"; if (t.State == "JOG_RET") return "手动缩回";
            return t.Status == "TARGET_REACHED" ? "已到位 · 驱动已停止" : "待机";
        }
        private string MoveDisabledReason(bool ready, bool idle, bool free, bool noFault)
        {
            if (demo) return "离线演示只模拟位置，不连接串口或驱动电机。";
            if (!Connected) return "请先连接控制板。";
            if (!ready) return protocolMismatch ? "固件协议不匹配，请使用三端 V7 固件。" : "等待控制板数据。";
            if (!noFault) return "控制板处于保护故障；先检查原因并清除故障。";
            if (!SpanMatches) return "界面行程与控制板参数不一致；先应用并保存行程。";
            if (device.Mask != 3 || device.Count < 2) return "需要有效的缩回端、伸出端及标定数据。";
            if (!device.PositionValid) return device.Status == "SENSOR_INVALID"
                ? "位置反馈无效；检查传感器、线束和滑片接触后再定位。"
                : "位置反馈无效；目标位置运动需要有效的毫米位置。";
            if (moveAckPending) return "已发送目标命令，等待控制板确认。";
            if (!free) return "等待当前控制板请求完成。";
            if (!idle && device.State != "MOVE") return "推杆停稳后才能开始目标位置运动。";
            return "输入目标位置后，控制板将根据位置反馈闭环运行。";
        }
        private static string StatusText(string status)
        {
            if (status == "OK") return "位置反馈有效"; if (status == "TARGET_REACHED") return "已在设定容差内停稳";
            if (status == "UNCALIBRATED") return "先采集 0 mm 与总行程端点，再补中间点。";
            if (status == "SENSOR_INVALID") return "位置反馈无效；只能使用受保护点动。";
            if (status == "ADC_ERROR") return "ADC 采样错误，停止运行并检查连接。"; return status;
        }
        private static string Explain(string error)
        {
            switch (error)
            {
                case "OVERCURRENT": return "电流估算超过阈值，已停止；排查负载后清除故障。";
                case "STALL": return "疑似堵转，已停止；检查机械卡滞与传感器。";
                case "MOVE_TIMEOUT": return "目标运动超时，已停止；检查方向、速度和机械负载。";
                case "POSITION_UNSTABLE": return "多次纠偏仍未停稳，已停止；检查回差、抖动及容差。";
                case "STOP_BEFORE_CONFIG": case "STOP_BEFORE_SAVE": return "请先停止推杆，再修改配置或标定。";
                case "SENSOR_OR_MOTION": return "请停止推杆并确认位置 ADC 有效。";
                case "SENSOR_UNSTABLE": case "RAW_NOT_STABLE": return "请保持推杆停止、待读数稳定后重试。";
                case "CAL_NON_MONOTONIC": return "ADC 与位置顺序不一致；核对尺量值或重新采点。";
                case "CAL_SPACING": return "相邻点过近；位置至少间隔 0.5 mm，ADC 至少间隔 8 码。";
                case "CAL_TABLE_FULL": return "控制板 Flash 标定区已满；删除一个点后再新增。";
                case "CAL_POINT_EXISTS": return "该位置已有标定点；请修改原点或选择其他位置。";
                case "CAL_POINT_NOT_FOUND": return "板上没有此点，请重新读取标定表。";
                case "CAL_MEASURE_BUSY": return "正在采集位置样本，请稍候完成后再操作。";
                case "CAL_POINT_RANGE": case "TARGET_RANGE": return "位置超出控制板已应用的总行程。";
                case "POSITION_UNCALIBRATED_OR_INVALID": return "需要有效位置反馈与两端标定才能控制目标。";
                case "FAULT_LATCHED": return "保护故障尚未解除；排查后清除故障。";
                case "FLASH_SAVE": return "Flash 保存失败，请保持停止并重试。";
                case "ENDPOINT_SPAN_TOO_SMALL": return "两端 ADC 差值不足 100 码；确认已到真实端点并检查传感器。";
                case "UART_RX_OVERFLOW": return "串口接收拥塞；请停止连续发送，重新读取控制板状态后重试。";
                case "LINE_TOO_LONG": return "命令长度超限；请检查串口指令格式后重试。";
                case "ADC_ERROR": return "ADC 采样错误；停止运行并检查传感器连接。";
                case "SPAN_RANGE_1_TO_500_MM": return "实际总行程应在 1.0–500.0 mm 范围内。";
                case "SPEED_RANGE_25_TO_100": return "PWM 速度应在 25–100% 范围内。";
                case "APPROACH_RANGE_0_1_TO_10_MM_PWM_25_TO_100": return "接近距离应为 0.1–10 mm，接近 PWM 应为 25–100%。";
                case "TOL_RANGE_0_TO_5_MM": return "到位容差应在 0.0–5.0 mm 范围内。";
                case "LIMIT_RANGE_0_TO_1200_MA": return "电流保护阈值应在 0–1200 mA 范围内；0 会导致任何电流采样都触发保护。";
                case "STARTUP_DELAY_RANGE_0_TO_2550_STEP_10_MS": return "启动过流延时应为0–2550ms，且以10ms为步进。";
                case "OVERCURRENT_CONFIRM_RANGE_0_TO_2550_STEP_10_MS": return "过流确认时间应为0–2550ms，且以10ms为步进。";
                case "INVERT_REQUIRES_0_OR_1": return "方向设置只接受 0 或 1；请重新应用设置。";
                case "UNKNOWN_COMMAND": return "控制板不支持此命令；检查上位机与固件版本是否配套。";
                default: return error;
            }
        }
        internal void Feedback(string text, bool error)
        {
            feedbackText = text; feedbackError = error; feedbackColor = error ? theme.DangerText : theme.Muted;
            RequestFrame();
        }
        internal void Notify(string text, bool error)
        {
            toastText = text; toastError = error; toastUntil = DateTime.UtcNow.AddMilliseconds(4200);
            RequestFrame();
        }
        private readonly List<string> debugLog = new List<string>();
        private void Log(string line)
        {
            debugLog.Add(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + line);
            if (debugLog.Count > 400) debugLog.RemoveRange(0, 200);
        }
        private void PushSpark(float position, int current, bool valid, float span, int limit)
        {
            sparkline.Add(new SparkSample { Position = position, Current = current, PositionValid = valid });
            if (sparkline.Count > 96) sparkline.RemoveAt(0);
            sparkSpan = Math.Max(1f, span); sparkLimit = Math.Max(1, limit);
        }
        private float sparkSpan = 50f; private int sparkLimit = 660;
        internal IList<SparkSample> SparkSamples { get { return sparkline; } }
        internal float SparkSpan { get { return sparkSpan; } }
        internal float SparkLimit { get { return sparkLimit; } }
        private void SetDemo(bool enabled)
        {
            if (serial != null) return; Disconnect(false); if (!enabled) { UpdateControls(); return; }
            demo = true; demoDirty = 0; demoPosition = 28.4m; demoTarget = -1m; demoState = "IDLE";
            syncedSettings = false; listReceived = false;
            demoBoard.Clear();
            demoBoard.Add(new CalibrationPoint(0, 1390)); demoBoard.Add(new CalibrationPoint(100, 1910)); demoBoard.Add(new CalibrationPoint(200, 2370));
            demoBoard.Add(new CalibrationPoint(300, 2760)); demoBoard.Add(new CalibrationPoint(400, 3090)); demoBoard.Add(new CalibrationPoint(500, 3355));
            targetBox.Text = "35.0";
            DemoTelemetry(); RenderPoints();
            // 离线演示初始化同样走一次自动读取板上标定，确保列表与基线来自“板载”快照。
            if (Idle && !Busy) StartCommands("读取标定表", new PendingCommand("CAL_LIST", "CAL_LIST"));
            Feedback("离线演示已开启：仅模拟位置，不驱动电机。", false);
            UpdateControls();
        }
        internal void EnterDemo() { if (!Connected) SetDemo(true); }
        internal void ExitDemo() { if (demo) SetDemo(false); }
        private void DemoTick()
        {
            if (demoState == "MOVE")
            {
                decimal delta = demoTarget - demoPosition;
                if (Math.Abs(delta) <= 0.2m) { demoPosition = demoTarget; demoState = "SETTLE"; demoSettleAt = DateTime.UtcNow; }
                else demoPosition += Math.Sign(delta) * Math.Min(0.10m, Math.Abs(delta));
            }
            else if (demoState == "SETTLE" && (DateTime.UtcNow - demoSettleAt).TotalMilliseconds >= 350) demoState = "IDLE";
            else if (demoState == "JOG_EXT") demoPosition = Math.Min((device == null ? 50 : device.Span / 10m), demoPosition + 0.06m);
            else if (demoState == "JOG_RET") demoPosition = Math.Max(0, demoPosition - 0.06m);
            DemoTelemetry();
        }
        private void DemoTelemetry()
        {
            int span = device == null ? 500 : device.Span, speed = device == null ? 90 : device.Speed;
            int tolerance = device == null ? 5 : device.Tolerance, limit = device == null ? 660 : device.Limit, invert = device == null ? 0 : device.Invert;
            int startupDelay = device == null ? 0 : device.StartupDelayMs;
            int overCurrentConfirm = device == null ? 80 : device.OverCurrentConfirmMs;
            int nearTargetTenth = device == null ? 30 : device.NearTargetTenth;
            int nearTargetDuty = device == null ? 75 : device.NearTargetDuty;
            bool min = demoBoard.Exists(delegate(CalibrationPoint p) { return p.Position == 0; }), max = demoBoard.Exists(delegate(CalibrationPoint p) { return p.Position == span; });
            int mask = (min ? 1 : 0) | (max ? 2 : 0); string status = mask != 3 ? "UNCALIBRATED" : demoTarget >= 0 && demoState == "IDLE" ? "TARGET_REACHED" : "OK";
            string frame = String.Format(CultureInfo.InvariantCulture, "T,{0},{1},{2},{3},{4},NONE,{5},{6},{7},{8},{9},{10},{11},7,{12},{13},{14},{15},{16},{17},{18}",
                (int)(1390 + demoPosition * 1965 / (span / 10m)), mask == 3 ? (int)(demoPosition * 10) : -1, demoTarget < 0 ? -1 : (int)(demoTarget * 10), demoState,
                status, demoState == "MOVE" || demoState.StartsWith("JOG", StringComparison.Ordinal) ? 238 : 0, mask, span, speed, tolerance, limit, invert, demoBoard.Count, demoDirty, DemoCalibrationCapacity, nearTargetTenth, nearTargetDuty, startupDelay, overCurrentConfirm);
            Telemetry parsed;
            if (!Telemetry.TryParse(frame, out parsed)) Log("离线模拟遥测无效：" + frame);
            HandleLine(frame);
        }
        private void DemoCommand(string command)
        {
            string ack = ""; decimal number;
            if (command == "STOP") { demoState = "IDLE"; demoTarget = -1; ack = "STOPPED"; }
            else if (command.StartsWith("MOVE ", StringComparison.Ordinal)) { demoTarget = Decimal.Parse(command.Substring(5), CultureInfo.InvariantCulture); demoState = "MOVE"; ack = "MOVE_ACCEPTED"; }
            else if (command.StartsWith("JOG ", StringComparison.Ordinal)) { demoState = command == "JOG EXTEND" ? "JOG_EXT" : "JOG_RET"; demoTarget = -1; ack = command == "JOG EXTEND" ? "JOG_EXTEND" : "JOG_RETRACT"; }
            else if (command == "CAL_LIST")
            {
                StringBuilder line = new StringBuilder("C," + demoBoard.Count); foreach (CalibrationPoint p in demoBoard) line.Append("," + p.Position + "," + p.Raw);
                HandleLine(line.ToString()); ack = "CAL_LIST";
            }
            else if (command == "SAVE") { demoDirty = 0; ack = "SAVED"; }
            else if (command == "CLEAR_FAULT") ack = "FAULT_CLEARED";
            else if (command.StartsWith("CAL_MEASURE ", StringComparison.Ordinal))
            {
                int positionTenth = (int)(Decimal.Parse(command.Substring(12), CultureInfo.InvariantCulture) * 10m);
                int raw = device == null ? 2000 : device.Raw;
                HandleLine(String.Format(CultureInfo.InvariantCulture, "A,OK,CAL_MEASURED,{0},{1},{2},{3}",
                    positionTenth, raw, Math.Max(0, raw - 2), Math.Min(4095, raw + 2)));
                return;
            }
            else if (command == "CAL_CLEAR") { demoBoard.Clear(); demoDirty = 1; ack = "CAL_CLEARED"; }
            else if (command.StartsWith("SET ", StringComparison.Ordinal))
            {
                string[] parts = command.Split(' '); number = Decimal.Parse(parts[2], CultureInfo.InvariantCulture);
                if (parts[1] == "SPAN") { int span = (int)(number * 10); bool changed = device.Span != span; device.Span = span; if (changed) { demoBoard.Clear(); demoPosition = Math.Min(demoPosition, number); } ack = changed ? "SPAN_SET_CAL_CLEARED" : "SPAN_SET"; }
                if (parts[1] == "SPEED") { device.Speed = (int)number; ack = "SPEED_SET"; }
                if (parts[1] == "APPROACH") { device.NearTargetTenth = (int)(number * 10); device.NearTargetDuty = Int32.Parse(parts[3], CultureInfo.InvariantCulture); ack = "APPROACH_SET"; }
                if (parts[1] == "TOL") { device.Tolerance = (int)(number * 10); ack = "TOL_SET"; }
                if (parts[1] == "LIMIT") { device.Limit = (int)number; ack = "LIMIT_SET"; }
                if (parts[1] == "STARTUP_DELAY") { device.StartupDelayMs = (int)number; ack = "STARTUP_DELAY_SET"; }
                if (parts[1] == "OVERCURRENT_CONFIRM") { device.OverCurrentConfirmMs = (int)number; ack = "OVERCURRENT_CONFIRM_SET"; }
                if (parts[1] == "INVERT") { device.Invert = (int)number; ack = "INVERT_SET"; } demoDirty = 1;
            }
            else if (command == "CAL_MIN" || command == "CAL_MAX" || command.StartsWith("CAL_POINT ", StringComparison.Ordinal) ||
                     command.StartsWith("CAL_SET ", StringComparison.Ordinal) || command.StartsWith("CAL_EDIT ", StringComparison.Ordinal) ||
                     command.StartsWith("CAL_DELETE ", StringComparison.Ordinal))
            {
                string[] args = command.Split(' ');
                bool delete = command.StartsWith("CAL_DELETE ", StringComparison.Ordinal);
                bool edit = command.StartsWith("CAL_EDIT ", StringComparison.Ordinal);
                bool set = command.StartsWith("CAL_SET ", StringComparison.Ordinal);
                int oldPosition = edit ? (int)(Decimal.Parse(args[1], CultureInfo.InvariantCulture) * 10) : 0;
                int pos = command == "CAL_MIN" ? 0 : command == "CAL_MAX" ? device.Span :
                    (int)(Decimal.Parse(args[delete || set ? 1 : edit ? 2 : 1], CultureInfo.InvariantCulture) * 10);
                int raw = set ? Int32.Parse(args[2], CultureInfo.InvariantCulture) :
                    edit ? Int32.Parse(args[3], CultureInfo.InvariantCulture) : device.Raw;
                List<CalibrationPoint> candidate = new List<CalibrationPoint>(demoBoard);
                candidate.RemoveAll(delegate(CalibrationPoint p) { return p.Position == (edit ? oldPosition : pos); });
                if (!delete) candidate.Add(new CalibrationPoint(pos, raw));
                candidate.Sort(CompareCalibrationPoints);
                StringBuilder line = new StringBuilder("C," + candidate.Count); foreach (CalibrationPoint p in candidate) line.Append("," + p.Position + "," + p.Raw);
                List<CalibrationPoint> validated;
                if (!CalibrationPoint.TryParseList(line.ToString(), device.Span, device.Capacity, out validated)) { HandleLine("A,ERR,CAL_SPACING"); return; }
                demoBoard.Clear(); demoBoard.AddRange(candidate); demoDirty = 1;
                ack = delete ? "CAL_DELETED" : edit ? "CAL_EDITED" : set ? "CAL_SET" :
                    command.StartsWith("CAL_POINT", StringComparison.Ordinal) ? "CAL_POINT" : command;
            }
            else if (command == "PING" || command == "STATUS") ack = "READY_3PIN_V7";
            DemoTelemetry(); if (ack.Length > 0) HandleLine("A,OK," + ack);
        }

        // ---------------- Canvas field editing model ----------------
        private InputField activeInput;
        internal void BeginField(string id, string initialText, bool selectAllText)
        {
            activeInput = FieldById(id);
            if (activeInput == null) { activeField = null; return; }
            if (initialText != null) activeInput.Text = initialText;
            activeField = id; selectAll = selectAllText; caretPos = activeInput.Text.Length; lastEditTick = DateTime.UtcNow;
            RequestFrame();
        }
        internal void SetActiveField(string id)
        {
            InputField f = FieldById(id);
            if (f == null) { CancelField(); return; }
            if (activeField == "tableCell") CommitCalibrationEdit();
            activeField = id; activeInput = f; selectAll = true; caretPos = f.Text.Length; lastEditTick = DateTime.UtcNow;
            RequestFrame();
        }
        internal void CancelField()
        {
            if (activeField == "tableCell") { CancelTableEdit(); return; }
            activeField = null; activeInput = null; selectAll = false;
            RequestFrame();
        }
        internal bool FieldEditable(string id)
        {
            if (id == "target") return !confirmationActive;
            if (id == "measurePos") return confirmationActive && confirmationMeasureActive;
            if (id == "point" || id == "pointRaw") return pointFieldsEnabled;
            if (id == "span" || id == "speed" || id == "nearDistance" || id == "nearPwm" || id == "tolerance" || id == "limit" || id == "startupDelay" || id == "overCurrentConfirm") return settingsFieldsEnabled;
            return false;
        }
        internal void ReplaceFieldText(InputField field, string text)
        {
            field.Text = text; selectAll = false; caretPos = text.Length; lastEditTick = DateTime.UtcNow;
            UpdateControls();
        }
        internal void SwitchDrawer(int index)
        {
            if (confirmationActive) return;
            if (index < 0 || index > 2) return;
            if (activeField == "tableCell") CommitCalibrationEdit();
            else if (activeField != null && activeField != "measurePos" && activeField != "target") CancelField();
            drawerIndex = index;
            if (index == 2) RefreshWireView(true);
            RequestFrame();
        }

        // ---------------- Confirmation state ----------------
        private void AskInDrawer(string title, string text, string verb, bool danger, Action<DialogResult> answer)
        {
            if (confirmationActive) FinishConfirmation(DialogResult.Cancel);
            confirmationActive = true; confirmationMeasureActive = false;
            confirmationTitle = title; confirmationText = text; confirmationVerb = verb; confirmationDanger = danger;
            confirmationAnswer = answer; confirmationMeasureAnswer = null;
            if (activeField != null) CancelField();
            UpdateControls(); RequestFrame();
        }
        private void AskMeasurementConfirmation(int measuredTenth, int raw, int low, int high, Action<DialogResult, decimal> answer)
        {
            if (confirmationActive) FinishConfirmation(DialogResult.Cancel);
            confirmationActive = true;
            confirmationTitle = "确认标定点"; confirmationText = ""; confirmationVerb = "加入标定点"; confirmationDanger = false;
            confirmationMeasureRaw = raw; confirmationMeasureLow = low; confirmationMeasureHigh = high;
            confirmationMeasureMaxMm = device == null ? 500m : device.Span / 10m;
            confirmationMeasureValue = measuredTenth / 10m;
            confirmationMeasureActive = true;
            measurePositionBox.Text = Mm(measuredTenth / 10m);
            confirmationAnswer = null;
            confirmationMeasureAnswer = answer;
            BeginField("measurePos", measurePositionBox.Text, true);
            UpdateControls(); RequestFrame();
        }
        private void FinishConfirmation(DialogResult result)
        {
            if (!confirmationActive) return;
            Action<DialogResult> answer = confirmationAnswer;
            Action<DialogResult, decimal> measureAnswer = confirmationMeasureAnswer;
            bool wasMeasure = confirmationMeasureActive;
            confirmationActive = false; confirmationMeasureActive = false; confirmationAnswer = null; confirmationMeasureAnswer = null;
            if (activeField == "measurePos") CancelField();
            if (result == DialogResult.OK && (!Idle || Busy || moveAckPending || jogCommand != null)) result = DialogResult.Cancel;
            if (result == DialogResult.OK)
            {
                if (wasMeasure && measureAnswer != null) { decimal v; if (MeasurePositionError(out v) == null) confirmationMeasureValue = v; else result = DialogResult.Cancel; }
            }
            if (wasMeasure && measureAnswer != null) measureAnswer(result, confirmationMeasureValue);
            else if (answer != null) answer(result);
            UpdateControls(); RequestFrame();
        }
        internal string MeasurePositionError(out decimal value)
        {
            value = 0m;
            string text = measurePositionBox == null ? "" : (measurePositionBox.Text ?? "").Trim();
            if (!Decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
                return "请输入数字，例如 12.5。";
            if (value * 10m != Decimal.Truncate(value * 10m)) return "位置最多保留 1 位小数。";
            if (value < 0m || value > confirmationMeasureMaxMm) return "位置范围为 0.0–" + Mm(confirmationMeasureMaxMm) + " mm。";
            int tenths = (int)(value * 10m);
            if (EffectivePoints().Exists(delegate(CalibrationPoint p) { return p.Position == tenths; })) return "该位置已有标定点，请手动键入其他位置。";
            return null;
        }
        internal string MeasureHintText(out bool error)
        {
            decimal value; string err = MeasurePositionError(out value);
            error = err != null;
            return err ?? "可手动键入位置 · 范围 0.0–" + Mm(confirmationMeasureMaxMm) + " mm，最多 1 位小数";
        }
        internal bool HasConfirmation { get { return confirmationActive; } }
        internal bool ConfirmationIsMeasure { get { return confirmationMeasureActive; } }
        internal string ConfirmationTitle { get { return confirmationTitle; } }
        internal string ConfirmationText { get { return confirmationText; } }
        internal string ConfirmationVerb { get { return confirmationVerb; } }
        internal bool ConfirmationDanger { get { return confirmationDanger; } }
        internal int ConfirmationRaw { get { return confirmationMeasureRaw; } }
        internal int ConfirmationLow { get { return confirmationMeasureLow; } }
        internal int ConfirmationHigh { get { return confirmationMeasureHigh; } }
        internal bool MeasurePositionValid { get { decimal v; return MeasurePositionError(out v) == null; } }
        internal void ConfirmCurrentDialog()
        {
            if (!confirmationActive || !confirmEnabled) return;
            if (confirmationMeasureActive)
            {
                decimal position;
                if (MeasurePositionError(out position) != null) { Feedback(MeasurePositionError(out position), true); BeginField("measurePos", measurePositionBox.Text, true); return; }
                confirmationMeasureValue = position;
            }
            FinishConfirmation(DialogResult.OK);
        }
        internal void CancelCurrentDialog() { FinishConfirmation(DialogResult.Cancel); }

        // ---------------- Wire monitor ----------------
        private void RecordWire(bool receive, string text)
        {
            if (receive) rxFrames++; else txFrames++;
            string line = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + (receive ? "  RX  " : "  TX  ") + text + Environment.NewLine;
            wireLines.Enqueue(line); wireChars += line.Length;
            while (wireLines.Count > 240 || wireChars > 48000) wireChars -= wireLines.Dequeue().Length;
            wireVersion++;
        }
        private void BeginWireSession()
        {
            rxFrames = txFrames = 0; wireLines.Clear(); wireChars = 0; wireVersion++; wireSnapshot = "";
        }
        private void RefreshWireView(bool force)
        {
            monitorStatusText = monitorPaused ? "已暂停显示，串口继续收发。" : demo || TestConnected ? "离线演示不产生真实串口帧。" :
                Fresh ? "上次有效遥测 " + lastTelemetryAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " · 自动跟随" :
                "自动跟随最新收发。清空只移除画面上的日志。";
            if (drawerIndex != 2 || (!force && (monitorPaused || shownWireVersion == wireVersion ||
                (DateTime.UtcNow - lastMonitorPaint).TotalMilliseconds < 220))) return;
            StringBuilder contents = new StringBuilder(wireChars);
            foreach (string line in wireLines) contents.Append(line);
            wireSnapshot = contents.Length > 0 ? contents.ToString() :
                (Connected && !demo && !TestConnected ? "等待真实串口帧…" : "没有真实串口帧。");
            shownWireVersion = wireVersion; lastMonitorPaint = DateTime.UtcNow;
        }
        internal void ClearWire() { wireLines.Clear(); wireChars = 0; wireVersion++; RefreshWireView(true); RequestFrame(); }
        internal void ToggleMonitorPause() { monitorPaused = !monitorPaused; RefreshWireView(!monitorPaused); RequestFrame(); }
        internal string MonitorStatusText { get { return monitorStatusText; } }
        internal bool MonitorPaused { get { return monitorPaused; } }

        internal bool DemoMode { get { return demo; } }
        internal int PointCount { get { return points.Count; } }
        internal IList<CalibrationPoint> Points { get { return points; } }
        internal int EffectivePointCount { get { return EffectivePoints().Count; } }
        internal bool IsConfirmActive { get { return confirmationActive; } }
        internal bool MoveEnabled { get { return moveEnabled; } }
        internal bool JogEnabled { get { return jogExtendEnabled && jogRetractEnabled; } }
        internal CalibrationPoint FirstPoint { get { return points.Count > 0 ? points[0] : null; } }
    }
}