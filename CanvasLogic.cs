using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Windows.Forms;

namespace StrokeController
{
    // 固定容量环形字节流缓冲区：跨 DataReceived 分片完整拼接帧，按 \n 切行，禁止按单次事件截断多点标定帧。
    internal sealed class SerialRingBuffer
    {
        private readonly byte[] buffer;
        private int head, tail, count;
        private bool discardingUntilNewline;
        internal SerialRingBuffer(int capacity)
        {
            if (capacity < 6000) capacity = 6000;
            buffer = new byte[capacity];
        }
        internal int Count { get { return count; } }
        internal void Clear() { head = tail = count = 0; discardingUntilNewline = false; }
        internal void Append(byte[] data, int offset, int length)
        {
            if (data == null || length <= 0) return;
            int end = Math.Min(data.Length, offset + length);
            for (int i = offset; i < end; i++)
            {
                byte b = data[i];
                if (b == 13) continue; // 忽略全部 CR，兼容 CRLF/LF/分片边界
                if (discardingUntilNewline)
                {
                    if (b == 10) discardingUntilNewline = false;
                    continue;
                }
                if (b == 10)
                {
                    if (count >= buffer.Length)
                    {
                        // 环形缓冲满：按整行丢弃最旧帧（推进至首个换行后），避免截断旧帧头部。
                        int drop = -1;
                        for (int k = 0; k < count; k++)
                        {
                            if (buffer[(head + k) % buffer.Length] == 10) { drop = k + 1; break; }
                        }
                        if (drop > 0)
                        {
                            head = (head + drop) % buffer.Length;
                            count -= drop;
                        }
                        else
                        {
                            head = tail; count = 0;
                            continue;
                        }
                    }
                    buffer[tail] = b; tail = (tail + 1) % buffer.Length; count++;
                    continue;
                }
                if (count >= buffer.Length)
                {
                    // 无换行且缓冲溢出：丢弃当前未完成行，等待下一个换行重新同步。
                    head = tail; count = 0; discardingUntilNewline = true;
                    continue;
                }
                buffer[tail] = b; tail = (tail + 1) % buffer.Length; count++;
            }
        }
        // 返回 true 表示已消费一条以 \n 结尾的记录；line 为 null 表示该行超过 4096 上限被整行丢弃。
        internal bool TryReadLine(out string line)
        {
            line = null;
            int newlineIndex = -1;
            for (int i = 0; i < count; i++)
            {
                if (buffer[(head + i) % buffer.Length] == 10) { newlineIndex = i; break; }
            }
            if (newlineIndex < 0)
            {
                if (count > 4096)
                {
                    head = tail; count = 0; discardingUntilNewline = true;
                }
                return false;
            }
            if (newlineIndex > 4096)
            {
                head = (head + newlineIndex + 1) % buffer.Length;
                count -= newlineIndex + 1;
                line = null;
                return true;
            }
            char[] chars = new char[newlineIndex];
            for (int i = 0; i < newlineIndex; i++)
                chars[i] = (char)buffer[(head + i) % buffer.Length];
            head = (head + newlineIndex + 1) % buffer.Length;
            count -= newlineIndex + 1;
            line = new string(chars);
            return true;
        }
    }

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

    internal sealed class MotionCorrectionStep
    {
        internal int Attempt;
        internal int StartElapsedMs;
        internal string Mode; // "P" = 微脉冲寸动, "C" = 连续比例, "T" = 遥测状态推断
        internal int DirectionSign; // +1 伸出, -1 缩回
        internal int DutyPercent;
        internal int PulseMs;
        internal int TriggerPosUm;
        internal int TriggerErrUm;
        internal bool HasSettled;
        internal int SettledElapsedMs;
        internal int SettledPosUm;
        internal int SettledErrUm;
        internal int SettledRaw;
    }

    internal sealed class MotionSampleEntry
    {
        internal int ElapsedMs;
        internal string Kind;
        internal string State;
        internal int PosUm;
        internal int TargetUm;
        internal int ErrUm;
        internal int Raw;
        internal int CurrentMa;
        internal int CorrAttempt;
        internal string CorrMode;
        internal int CorrDir;
        internal int DutyPct;
        internal int PulseMs;
        internal string Detail;
    }

    internal sealed class MotionRunRecord
    {
        internal int RunId;
        internal DateTime StartLocalTime;
        internal DateTime StartUtc;
        internal bool IsDemo;
        internal string PortLabel;
        internal int SpanUm, SpeedPercent, NearTargetUm, NearTargetDuty, ToleranceUm, CurrentLimitMa;
        internal int StartupDelayMs, OverCurrentConfirmMs, Invert, CalPointCount;
        internal int CommandedTargetUm;
        internal int StartPosUm;
        internal int StartRaw;
        internal bool SawFirmwareTrace;
        internal bool SawNear;
        internal int NearElapsedMs, NearPosUm, NearErrUm, NearDuty, NearVelUmPerSec;
        internal bool SawFirstBrake;
        internal int FirstBrakeElapsedMs, FirstBrakePosUm, FirstBrakeErrUm, FirstBrakeLeadUm;
        internal bool HasFirstSettle;
        internal int FirstSettleElapsedMs, FirstSettlePosUm, FirstSettleErrUm, FirstSettleRaw;
        internal bool FirstStopWithinTolerance;
        internal readonly List<MotionCorrectionStep> Corrections = new List<MotionCorrectionStep>();
        internal readonly List<MotionSampleEntry> Timeline = new List<MotionSampleEntry>();
        internal int PeakCurrentMa;
        internal long SumCurrentMa;
        internal int CurrentSamples;
        internal int MinRaw = 4096, MaxRaw = -1;
        internal int DirectionReversals;
        internal string LastTelemetryState = "";
        internal int LastPosUm = -1, LastRaw = -1;
        internal bool SawMotionOnTelemetry;
        internal bool Completed;
        internal int TotalDurationMs;
        internal int FinalPosUm = -1, FinalErrUm, FinalRaw = -1;
        internal string Outcome = "RUNNING";
    }

    internal sealed partial class MainForm : Form
    {
        private const int DemoCalibrationCapacity = (1024 - 28) / 4;
        private readonly InputField targetBox = new InputField("target", "0.00", "mm", 8);
        private readonly InputField spanBox = new InputField("span", "50", "mm", 8);
        private readonly InputField speedBox = new InputField("speed", "90", "%", 5);
        private readonly InputField nearDistanceBox = new InputField("nearDistance", "3", "mm", 8);
        private readonly InputField nearPwmBox = new InputField("nearPwm", "75", "%", 5);
        private readonly InputField toleranceBox = new InputField("tolerance", "0.5", "mm", 8);
        private readonly InputField limitBox = new InputField("limit", "660", "mA", 6);
        private readonly InputField startupDelayBox = new InputField("startupDelay", "0", "ms", 6);
        private readonly InputField overCurrentConfirmBox = new InputField("overCurrentConfirm", "80", "ms", 6);
        private readonly InputField pointBox = new InputField("point", "0.00", "mm", 8);
        private readonly InputField pointRawBox = new InputField("pointRaw", "0", "", 6);
        private readonly InputField measurePositionBox = new InputField("measurePos", "", "mm", 8);
        private bool invertChecked;
        private string suggestedPoint = "0.00", suggestedRaw = "0";
        private bool pointRawManualLock;
        internal int conflictHighlightPosUm = -1;
        internal DateTime conflictHighlightUntil = DateTime.MinValue;
        internal string popupKind = "port";
        internal int rolePopupRow = -1;
        internal RectangleF rolePopupAnchor = RectangleF.Empty;

        private readonly Timer pollTimer = new Timer(), jogTimer = new Timer();
        private readonly object serialRxLock = new object();
        private readonly SerialRingBuffer serialRing = new SerialRingBuffer(16384);
        private int serialSession;
        private readonly Queue<PendingCommand> commandQueue = new Queue<PendingCommand>();
        private readonly List<CalibrationPoint> points = new List<CalibrationPoint>();
        // 板上标定表快照（每次收到完整 CAL_LIST 后更新），与可编辑渲染源 points 解耦，用于自愈补读判断。
        private readonly List<CalibrationPoint> boardPoints = new List<CalibrationPoint>();
        private bool boardListSyncedOnce;
        private readonly List<RectangleF> calRowRectCache = new List<RectangleF>();
        private int lastCalibrationRowCount = -1;
        // Board baseline captured from CAL_LIST, keyed by working row object. Rows not present here are local additions.
        private readonly Dictionary<CalibrationPoint, CalibrationPoint> calBaseline = new Dictionary<CalibrationPoint, CalibrationPoint>();
        private readonly HashSet<CalibrationPoint> calSoftDeleted = new HashSet<CalibrationPoint>();
        private readonly List<CalibrationPoint> calRollbackSnapshot = new List<CalibrationPoint>();
        private bool calSaveActive, calClearAckedInSave;
        private string calRollbackErrorNotice;
        // Demo mode board truth: CAP-style edits/clears only mutate this, and CAL_LIST serves a snapshot from it.
        private readonly List<CalibrationPoint> demoBoard = new List<CalibrationPoint>();
        private readonly List<SparkSample> sparkline = new List<SparkSample>();
        private readonly Queue<string> wireLines = new Queue<string>();
        private SerialPort serial;
        private PendingCommand pending;
        private DateTime pendingAt, lastTelemetryAt;
        private DateTime moveCommandAt, clearFaultAt;
        private Telemetry device;
        private int lastKnownTargetUm = -1;
        private string lastFaultCode = "NONE";
        private bool protocolMismatch, syncedSettings, needList, listReceived, staleStopSent, demo, building = true, moveAckPending, clearFaultPending, serialError;
        // 读取标定表状态机：连接后延迟 100ms 首读；750ms 未收完整回复自动重试最多 4 次（留足 249 点 261ms 传输余量）；遥测自愈补读。
        private const double CalListInitialDelayMs = 100.0;
        private const double CalListRetryIntervalMs = 750.0;
        private const int CalListMaxRetries = 4;
        private const double CalListSelfHealCooldownMs = 1000.0;
        internal const float CalTableRowHeight = 29f;
        private bool calListAwaitingList, calListAutoReadActive;
        private int calListRetryCount;
        private DateTime calListNextSendAt = DateTime.MinValue, calListSentAt = DateTime.MinValue, calListCooldownUntil = DateTime.MinValue;
        internal float tableScrollOffset = 0f;
        internal float tableMaxScroll = 0f;
        private string jogCommand, operation;
        private enum AutoCalStage { None, PrepRetract, PauseBeforePass, SweepExtend, SweepRetract }
        private AutoCalStage autoCalStage = AutoCalStage.None;
        private const int AutoCalTotalPasses = 4;
        private int autoCalPassIndex, autoCalSpanUm, autoCalAdcMin, autoCalAdcMax;
        private DateTime autoCalStageStartedUtc, autoCalPauseUntilUtc;
        private bool autoCalSawMotion;
        private readonly List<List<AutoCalSample>> autoCalExtendPasses = new List<List<AutoCalSample>>();
        private readonly List<List<AutoCalSample>> autoCalRetractPasses = new List<List<AutoCalSample>>();
        private List<AutoCalSample> autoCalCurrentSamples = new List<AutoCalSample>();
        internal bool AutoCalActive { get { return autoCalStage != AutoCalStage.None; } }
        private readonly List<CalibrationPoint> autoCalBackupPoints = new List<CalibrationPoint>();
        private int autoCalBackupSpanUm;
        private string autoCalBackupTimeText = "";
        internal bool HasAutoCalBackup { get { return autoCalBackupPoints.Count >= 2 && (device == null || autoCalBackupSpanUm == device.Span); } }
        internal bool CanRestoreOriginalCalibration { get { return !AutoCalActive && (HasCalibrationChanges || HasAutoCalBackup); } }
        private int demoDirty;
        private decimal demoPosition = 28.4m, demoTarget = -1m;
        private string demoState = "IDLE";
        private DateTime demoSettleAt;
        internal Action<string> TestWrite = null;
        internal Action<Action> TestUiPost = null;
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
        private string cachedWireSnapshotText = null;
        private string[] cachedWireLines = new string[] { "没有真实串口帧。" };
        private int cachedWireLineCount = 1;
        internal string monitorStatusText = "自动跟随最新收发。清空只移除画面上的日志。";
        private readonly List<MotionRunRecord> motionRuns = new List<MotionRunRecord>();
        private MotionRunRecord activeMotionRun;
        private int nextMotionRunId = 1;
        internal string CustomMotionLogExportDir = null;
        internal string UserConfigFilePath = null;
        internal Func<string, string> TestPickExportFolder = null;
        internal Action<string> TestOpenFolder = null;
        internal string LastExportedMotionLogMdPath, LastExportedMotionLogCsvPath;

        // Derived presentation strings / colors refreshed in UpdateControls.
        internal string linkText = "未连接", linkMark = "dot";
        internal Color linkColor = Color.Gray, linkPillFill = Color.Gray;
        internal string positionValueText = "—", targetStatText = "— mm", errorStatText = "— mm", rawStatText = "—", currentStatText = "— mA";
        internal string stateText = "未连接", feedbackQualityText = "", statusText = " ", calibrationText = "等待控制板标定表", savedText = "保存状态未知";
        internal string percentText = "—", serialSummaryText = "未连接设备", trafficText = "", sessionBadgeText = AppInfo.Version;
        internal string draftHintText = "等待控制板参数。", connectionHintText = "等待设备", endpointMinText = "等待板上标定", endpointMaxText = "等待板上标定";
        internal string moveText = "移动到目标位置", connectText = "连接实机", feedbackText = "", savedValueText = "保存状态未知";
        internal Color motionColor = Color.Gray, stateColor = Color.Gray, qualityColor = Color.Gray, statusColor = Color.Gray;
        internal Color savedColor = Color.Gray, draftHintColor = Color.Gray, feedbackColor = Color.Gray;
        internal bool feedbackError;
        internal bool targetError;
        internal bool moveEnabled, jogExtendEnabled, jogRetractEnabled, gaugeInteractive = true;
        internal bool stopEnabled, portEnabled = true, refreshEnabled = true, connectEnabled = true, clearFaultEnabled, clearFaultDanger, clearFaultHidden;
        private bool clearFaultFadeActive, clearFaultSawFaultTelemetryAfterRequest;
        private int clearFaultFadeStarted;
        internal float clearFaultAlpha = 1f, clearFaultOffsetX = 0f;
        internal RectangleF clearFaultRect = RectangleF.Empty;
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
        internal bool confirmationMeasureActive, confirmationDanger, confirmationOverwriteActive, confirmationClearModalActive;
        internal int confirmationClearPointCount;
        internal string confirmationClearRangeText = "";
        internal RectangleF clearCalModalRect = RectangleF.Empty;
        internal bool jogLocked;
        private bool jogSawActiveState;
        internal string jogDraggingId = "";
        internal float jogDragStartX;
        internal float jogSlideProgress;
        internal string jogLockAnimKind = ""; // "lock" | "unlock"
        internal string jogLockAnimId = "";
        internal int jogLockAnimStarted;
        private bool confirmationActive;
        private Action<DialogResult> confirmationAnswer;
        private Action<DialogResult, decimal> confirmationMeasureAnswer;
        private int confirmationMeasureRaw, confirmationMeasureLow, confirmationMeasureHigh;
        private int confirmationPositionUm, confirmationOldAdc, confirmationNewAdc;
        private decimal confirmationMeasureValue, confirmationMeasureMaxMm = 500m;
        private RectangleF overwriteModalRect = RectangleF.Empty, overwriteOldCardRect = RectangleF.Empty, overwriteNewCardRect = RectangleF.Empty;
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
            if (!snapshotMode) LoadUserPreferences();
            RefreshPorts();
            if (demoMode) SetDemo(true); else UpdateControls();
        }

        private bool Connected { get { return demo || TestConnected || (serial != null && serial.IsOpen); } }
        private bool Fresh { get { return Connected && device != null && !protocolMismatch && (DateTime.UtcNow - lastTelemetryAt).TotalMilliseconds < 1200; } }
        private bool Idle { get { return Fresh && device.State == "IDLE"; } }
        private bool Busy { get { return pending != null || commandQueue.Count > 0; } }
        private bool SpanMatches { get { decimal span; return device != null && TryNumber(spanBox, 1m, 500m, 3, out span) && span == Distance.Mm(device.Span); } }
        private bool HasDraft
        {
            get
            {
                if (device == null) return false;
                decimal span, speed, tolerance, limit, nearDistance, nearPwm;
                decimal startupDelay, overCurrentConfirm;
                return !TryNumber(spanBox, 1m, 500m, 3, out span) ||
                       !TryNumber(speedBox, 25m, 100m, 0, out speed) ||
                       !TryNumber(toleranceBox, 0m, 5m, 3, out tolerance) ||
                       !TryNumber(limitBox, 0m, 1200m, 0, out limit) ||
                       !TryNumber(nearDistanceBox, 0.001m, 10m, 3, out nearDistance) ||
                       !TryNumber(nearPwmBox, 25m, 100m, 0, out nearPwm) ||
                       !TryStartupDelay(startupDelayBox, out startupDelay) ||
                       !TryStartupDelay(overCurrentConfirmBox, out overCurrentConfirm) ||
                       span != Distance.Mm(device.Span) || speed != device.Speed ||
                       tolerance != Distance.Mm(device.Tolerance) || limit != device.Limit ||
                       nearDistance != Distance.Mm(device.NearTargetUm) || nearPwm != device.NearTargetDuty ||
                       startupDelay != device.StartupDelayMs ||
                       overCurrentConfirm != device.OverCurrentConfirmMs ||
                       invertChecked != (device.Invert == 1);
            }
        }
        private static string Mm(decimal value) { return Distance.Display(value); }
        internal bool SettingTileDirty(string id)
        {
            if (device == null) return false;
            decimal value;
            switch (id)
            {
                case "span": return !TryNumber(spanBox, 1m, 500m, 3, out value) || value != Distance.Mm(device.Span);
                case "nearDistance": return !TryNumber(nearDistanceBox, 0.001m, 10m, 3, out value) || value != Distance.Mm(device.NearTargetUm);
                case "tolerance": return !TryNumber(toleranceBox, 0m, 5m, 3, out value) || value != Distance.Mm(device.Tolerance);
                case "speed": return !TryNumber(speedBox, 25m, 100m, 0, out value) || value != device.Speed;
                case "nearPwm": return !TryNumber(nearPwmBox, 25m, 100m, 0, out value) || value != device.NearTargetDuty;
                case "invert": return invertChecked != (device.Invert == 1);
                case "limit": return !TryNumber(limitBox, 0m, 1200m, 0, out value) || value != device.Limit;
                case "startupDelay": return !TryStartupDelay(startupDelayBox, out value) || value != device.StartupDelayMs;
                case "overCurrentConfirm": return !TryStartupDelay(overCurrentConfirmBox, out value) || value != device.OverCurrentConfirmMs;
            }
            return false;
        }
        private static bool TryNumber(InputField box, decimal minimum, decimal maximum, int decimals, out decimal value)
        {
            value = 0m;
            if (box == null || !Decimal.TryParse(box.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) ||
                value < minimum || value > maximum) return false;
            int dot = box.Text.IndexOf('.');
            return dot < 0 || box.Text.Length - dot - 1 <= decimals;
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
                serial.Handshake = Handshake.None; serial.ReadTimeout = 20; serial.WriteTimeout = 100;
                ResetSession(); BeginWireSession(); needList = false;
                serial.DataReceived += OnSerialDataReceived;
                serial.Open();
                if (WriteCommand("PING", true))
                { Feedback("串口已打开，等待控制板状态…", false); Log("已连接 " + serial.PortName + "，115200 8N1。"); }
            }
            catch (Exception ex) { Disconnect(false); serialError = true; Feedback("连接失败：" + ex.Message, true); }
            UpdateControls();
        }
        private void ResetSession()
        {
            FinalizeActiveMotionRun("DISCONNECTED", -1);
            FinishConfirmation(DialogResult.Cancel);
            CancelCommands(); device = null; lastKnownTargetUm = -1; lastFaultCode = "NONE"; protocolMismatch = false; syncedSettings = false; staleStopSent = false;
            StopCalibrationListAutoRead();
            calListCooldownUntil = DateTime.MinValue;
            jogLocked = false; jogSawActiveState = false; jogDraggingId = ""; jogSlideProgress = 0f; jogLockAnimKind = ""; jogLockAnimId = "";
            moveAckPending = false; clearFaultPending = false; clearFaultHidden = false; clearFaultFadeActive = false; clearFaultSawFaultTelemetryAfterRequest = false;
            clearFaultAlpha = 1f; clearFaultOffsetX = 0f; clearFaultRect = RectangleF.Empty;
            lock (serialRxLock) { serialSession++; serialRing.Clear(); }
            pointBox.Text = suggestedPoint = "0.00"; pointRawBox.Text = suggestedRaw = "0";
            pointRawManualLock = false; conflictHighlightPosUm = -1; conflictHighlightUntil = DateTime.MinValue;
            ClosePopup();
            boardPoints.Clear(); boardListSyncedOnce = false;
            points.Clear(); calBaseline.Clear(); calSoftDeleted.Clear(); demoBoard.Clear(); listReceived = false;
            tableScrollOffset = 0f; tableMaxScroll = 0f; calRowRectCache.Clear(); lastCalibrationRowCount = -1;
            RenderPoints();
            sparkline.Clear(); gaugeValid = false; gaugeHasSpan = false; gaugeTarget = -1m; gaugePosition = 0m;
            editTableRow = editTableCol = -1;
            UpdateControls();
        }
        private void Disconnect(bool stop)
        {
            ResetAutoCalibrationState(); jogTimer.Stop(); jogCommand = null; jogSawActiveState = false; CancelCommands(); if (stop && Connected) WriteCommand("STOP", false);
            SerialPort sp;
            lock (serialRxLock) { sp = serial; serial = null; }
            if (sp != null)
            {
                try { sp.DataReceived -= OnSerialDataReceived; } catch { }
                try { sp.Close(); } catch { }
                try { sp.Dispose(); } catch { }
            }
            demo = false; TestConnected = false; serialError = false; ResetSession(); UpdateControls();
        }
        private void SyncClearFaultAnimation()
        {
            if (!Connected || device == null || device.Fault == "NONE")
            {
                clearFaultFadeActive = false;
                clearFaultHidden = false;
                clearFaultAlpha = 1f;
                clearFaultOffsetX = 0f;
                return;
            }
            if (clearFaultHidden)
            {
                clearFaultFadeActive = false;
                clearFaultAlpha = 0f;
                clearFaultOffsetX = 8f;
                return;
            }
            if (!clearFaultFadeActive)
            {
                clearFaultAlpha = 1f;
                clearFaultOffsetX = 0f;
                return;
            }
            float t = 1f;
            if (motionEnabled)
            {
                uint elapsed = unchecked((uint)(Environment.TickCount - clearFaultFadeStarted));
                t = Math.Max(0f, Math.Min(1f, elapsed / 320f));
            }
            if (t >= 1f)
            {
                clearFaultFadeActive = false;
                clearFaultHidden = true;
                clearFaultAlpha = 0f;
                clearFaultOffsetX = 8f;
                return;
            }
            // 320ms EaseOutCubic：整体透明度 1 -> 0，同时向右微移 8px。
            float ease = 1f - (1f - t) * (1f - t) * (1f - t);
            clearFaultAlpha = 1f - ease;
            clearFaultOffsetX = 8f * ease;
        }
        private void UpdateControls()
        {
            if (building) return;
            SyncClearFaultAnimation();
            bool ready = Fresh, idle = Idle, free = !Busy;
            bool noFault = ready && device.Fault == "NONE";
            bool sampleValid = ready && device.Raw >= 0 && device.Raw <= 4095 &&
                device.Status != "ADC_ERROR" && device.Status != "SENSOR_INVALID";
            decimal targetValueMm, spanValueMm, addPositionMm = 0m, addRawValue, nearDistanceValue, nearPwmValue, startupDelayValue, overCurrentConfirmValue;
            bool targetValid = TryNumber(targetBox, 0m, device == null ? 500m : Distance.Mm(device.Span), 3, out targetValueMm);
            targetError = !targetValid;
            bool spanValid = TryNumber(spanBox, 1m, 500m, 3, out spanValueMm);
            decimal speedValue, toleranceValue, limitValue;
            bool settingsValid = spanValid &&
                TryNumber(speedBox, 25m, 100m, 0, out speedValue) &&
                TryNumber(nearDistanceBox, 0.001m, 10m, 3, out nearDistanceValue) &&
                TryNumber(nearPwmBox, 25m, 100m, 0, out nearPwmValue) &&
                TryNumber(toleranceBox, 0m, 5m, 3, out toleranceValue) &&
                TryNumber(limitBox, 0m, 1200m, 0, out limitValue) &&
                TryStartupDelay(startupDelayBox, out startupDelayValue) &&
                TryStartupDelay(overCurrentConfirmBox, out overCurrentConfirmValue);
            // C4: Decouple position & ADC live-follow so typing a caliper position never freezes live ADC tracking.
            if (sampleValid)
            {
                if (activeField != "point" && pointBox.Text == suggestedPoint)
                    pointBox.Text = suggestedPoint = Distance.Exact(Distance.Mm(EstimatePositionUm(device.Raw)));
                if (activeField != "pointRaw" && !pointRawManualLock && pointRawBox.Text == suggestedRaw)
                    pointRawBox.Text = suggestedRaw = device.Raw.ToString(CultureInfo.InvariantCulture);
            }
            bool addPointValid = device != null &&
                TryNumber(pointBox, 0m, Distance.Mm(device.Span), 3, out addPositionMm) &&
                TryNumber(pointRawBox, 0m, 4095m, 0, out addRawValue);
            portEnabled = !Connected || demo;
            refreshEnabled = !Connected;
            bool demoOrTest = demo || TestConnected;
            connectText = Connected && !demoOrTest ? "断开连接" : "连接实机";
            stopEnabled = Connected;
            gaugeInteractive = !confirmationActive;
            moveEnabled = !AutoCalActive && ready && targetValid && noFault && free && SpanMatches && device.Mask == 3 && device.PositionValid && (idle || device.State == "MOVE") && jogCommand == null && !moveAckPending && !confirmationActive;
            bool canStartJog = !AutoCalActive && idle && jogCommand == null;
            bool canHoldJog = !AutoCalActive && ready && noFault && free && device.Status != "ADC_ERROR";
            jogExtendEnabled = canHoldJog && (canStartJog || jogCommand == "JOG EXTEND") && !confirmationActive;
            jogRetractEnabled = canHoldJog && (canStartJog || jogCommand == "JOG RETRACT") && !confirmationActive;
            moveText = moveAckPending ? "等待控制板确认…" :
                ready && !device.PositionValid && device.Status == "SENSOR_INVALID" ? "位置反馈无效，无法定位" :
                ready && device.State == "MOVE" ? "更新目标位置" : "移动到目标位置";
            canEditPoints = !AutoCalActive && idle && noFault && free && SpanMatches && listReceived && !moveAckPending && !confirmationActive;
            calMinEnabled = calMaxEnabled = canEditPoints && sampleValid;
            int effectiveCount = points.Count - calSoftDeleted.Count;
            addPointEnabled = canEditPoints && addPointValid &&
                (effectiveCount < device.Capacity || PointForUpdate(Distance.Um(addPositionMm)) != null);
            captureEnabled = canEditPoints && sampleValid;
            clearCalEnabled = canEditPoints && points.Count > 0 && calSoftDeleted.Count < points.Count;
            saveCalEnabled = canEditPoints;
            applyEnabled = idle && free;
            applyEmphasized = HasDraft && settingsValid;
            settingsSaveEmphasized = device != null && device.Dirty == 1 && !HasDraft;
            saveEnabled = idle && free && !HasDraft;
            settingsSaveEnabled = idle && free && settingsValid && !HasCalibrationChanges && (HasDraft || device.Dirty == 1);
            clearFaultDanger = Connected && device != null && device.Fault != "NONE" && !clearFaultHidden;
            clearFaultEnabled = Connected && clearFaultDanger && !clearFaultPending && !clearFaultFadeActive;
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
                statusText = protocolMismatch ? "需要匹配控制板的三端固件。" : " ";
                calibrationText = "等待控制板标定表"; savedText = "保存状态未知"; savedValueText = "保存状态未知";
                gaugeValid = false; gaugeHasSpan = false; gaugeTarget = -1m;
            }
            UpdatePresentationFields(ready);
            if (ready && device != null)
            {
                bool calDirty = HasCalibrationChanges;
                savedValueText = calDirty ? "● 有未保存更改" : "已保存";
                savedColor = calDirty ? theme.Warning : theme.Muted;
                // 标定表标题右侧不再显示任何 N / 249 计数文本。
                calibrationText = "";
            }
            else
            {
                savedColor = theme.Muted;
                savedValueText = "保存状态未知";
                calibrationText = "等待控制板标定表";
            }
            // 数据源行数变化时重新计算最大滚动高度并钳制偏移量，防止旧偏移把少量标定点顶出可视裁剪区。
            if (points.Count != lastCalibrationRowCount)
            {
                lastCalibrationRowCount = points.Count;
                ClampTableScroll(tableScrollOffset, false);
                RecalculateCanvasLayout();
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
            decimal typed; bool typedValid = TryNumber(targetBox, 0m, device == null ? 500m : Distance.Mm(device.Span), 3, out typed);
            int effTargetUm = EffectiveTargetUm(device);
            decimal boardTarget = effTargetUm < 0 ? -1m : Distance.Mm(effTargetUm);
            bool active = device != null && (device.State == "MOVE" || device.State == "SETTLE" || device.Fault != "NONE");
            gaugeTarget = active && boardTarget >= 0 ? boardTarget : typedValid ? typed : boardTarget;
            percentText = gaugeValid && ready ? (gaugePosition / Math.Max(1m, gaugeSpan) * 100m).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "—";
            bool noSerial = demo || TestConnected || !(Connected && serial != null);
            serialSummaryText = demo ? "本地仿真" : (Connected && serial != null) ? (serial.PortName + " · 115200") : Connected ? "设备在线" : "未连接设备";
            trafficText = noSerial ? "" : "RX " + rxFrames + "  TX " + txFrames;
            sessionBadgeText = ready ? AppInfo.Version + " · " + lastTelemetryAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : Connected ? AppInfo.Version + " · 等待遥测" : AppInfo.Version;
            bool hasDraft = HasDraft, dirty = device != null && device.Dirty == 1;
            draftHintText = HasCalibrationChanges ? "标定表还有草稿。请先保存或撤销标定修改，再保存参数。" :
                hasDraft ? "有未应用的修改，可临时试用或直接保存。" :
                dirty ? "已应用到控制板内存，尚未写入 Flash；点“保存到控制板”。" :
                device != null ? "参数与 Flash 一致。" : "等待控制板参数。";
            draftHintColor = hasDraft || dirty ? theme.Warning : theme.Muted;
            feedbackColor = feedbackError ? theme.DangerText : theme.Muted;
            CalibrationPoint first = ready ? PointAt(0) : null, last = ready ? PointAt(device.Span) : null;
            connectionHintText = !ready ? "等待设备" : !listReceived ? "正在读取标定表" : "";
            endpointMinText = !ready ? "等待板上标定" : "0.00 mm · " + (first == null ? "未采集" : "ADC " + first.Raw);
            endpointMaxText = !ready ? "等待板上标定" : Mm(Distance.Mm(device.Span)) + " mm · " + (last == null ? "未采集" : "ADC " + last.Raw);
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
            StopCalibrationListAutoRead();
            operation = title; foreach (PendingCommand c in commands) commandQueue.Enqueue(c); SendNext();
        }
        private void SendNext()
        {
            if (commandQueue.Count == 0)
            {
                pending = null;
                if (operation == "回滚控制板标定缓存")
                {
                    string notice = calRollbackErrorNotice;
                    operation = null;
                    calRollbackErrorNotice = null;
                    Feedback((String.IsNullOrEmpty(notice) ? "保存标定失败；本地标定修改仍保留。" : notice) + "（已自动恢复控制板原内存标定。）", true);
                    UpdateControls();
                    return;
                }
                Feedback(operation + "完成。" + (operation == "应用设置" ? "需要保存到控制板才能掉电保留。" : ""), false);
                if (operation == "应用设置" || operation == "应用并保存设置") syncedSettings = false;
                UpdateControls(); return;
            }
            pending = commandQueue.Dequeue(); pendingAt = DateTime.UtcNow;
            if (pending.Text == "CAL_LIST") listReceived = false;
            if (operation == "回滚控制板标定缓存")
            {
                if (!String.IsNullOrEmpty(calRollbackErrorNotice))
                    Feedback(calRollbackErrorNotice + "（正在自动恢复控制板内存标定表…）", true);
            }
            else
            {
                Feedback(operation + "：等待控制板确认…", false);
            }
            WriteCommand(pending.Text, true); UpdateControls();
        }
        private void CancelCommands()
        {
            pending = null; commandQueue.Clear(); operation = null;
            calSaveActive = false; calClearAckedInSave = false;
            calRollbackSnapshot.Clear(); calRollbackErrorNotice = null;
        }
        private void CaptureCalibrationRollbackSnapshot()
        {
            calRollbackSnapshot.Clear();
            if (boardPoints.Count > 0)
            {
                for (int i = 0; i < boardPoints.Count; i++)
                    calRollbackSnapshot.Add(new CalibrationPoint(boardPoints[i].Position, boardPoints[i].Raw));
            }
            else
            {
                foreach (CalibrationPoint origin in calBaseline.Values)
                    calRollbackSnapshot.Add(new CalibrationPoint(origin.Position, origin.Raw));
            }
            calRollbackSnapshot.Sort(CompareCalibrationPoints);
        }
        private bool TryBeginCalibrationRamRollback(string errorMessage)
        {
            bool shouldRollback = calSaveActive && calClearAckedInSave && Connected && !protocolMismatch && !serialError;
            calSaveActive = false;
            calClearAckedInSave = false;
            if (!shouldRollback)
            {
                calRollbackSnapshot.Clear();
                calRollbackErrorNotice = null;
                return false;
            }
            pending = null;
            commandQueue.Clear();
            calRollbackErrorNotice = errorMessage;
            operation = "回滚控制板标定缓存";
            commandQueue.Enqueue(new PendingCommand("CAL_CLEAR", "CAL_CLEARED"));
            for (int i = 0; i < calRollbackSnapshot.Count; i++)
            {
                CalibrationPoint p = calRollbackSnapshot[i];
                commandQueue.Enqueue(new PendingCommand(
                    "CAL_SET " + Distance.Exact(Distance.Mm(p.Position)) + " " + p.Raw.ToString(CultureInfo.InvariantCulture),
                    "CAL_SET"));
            }
            calRollbackSnapshot.Clear();
            pending = commandQueue.Dequeue();
            pendingAt = DateTime.UtcNow;
            Feedback(errorMessage + "（正在自动恢复控制板内存标定表…）", true);
            if (!WriteCommand(pending.Text, true))
            {
                CancelCommands();
                Feedback(errorMessage + "（自动恢复控制板内存标定指令发送失败，请重新连接后核对。）", true);
                return false;
            }
            UpdateControls();
            return true;
        }
        private static int CompareCalibrationPoints(CalibrationPoint a, CalibrationPoint b) { return a.Position.CompareTo(b.Position); }

        private CalibrationPoint PointAt(int position)
        {
            return points.Find(delegate(CalibrationPoint p) { return p.Position == position && !calSoftDeleted.Contains(p); });
        }
        private CalibrationPoint PointForUpdate(int position)
        {
            // Retyping the displayed hundredths should retain the existing hidden micrometres.
            // The 500 um spacing rule makes a displayed position unique.
            if (position % 10 != 0) return PointAt(position);
            return points.Find(delegate(CalibrationPoint p)
            {
                return (p.Position + 5) / 10 == position / 10 && !calSoftDeleted.Contains(p);
            });
        }
        private bool HaveEndpoints
        {
            get { return device != null && PointAt(0) != null && PointAt(device.Span) != null; }
        }
        // Use full piecewise-linear interpolation across effective calibration points (matching firmware RefreshPosition),
        // including unsaved captures/edits; fall back to two endpoints when intermediate points are not monotone.
        private int EstimatePositionUm(int raw)
        {
            if (device == null) return 0;
            CalibrationPoint first = PointAt(0), last = PointAt(device.Span);
            if (first == null || last == null || first.Raw == last.Raw) return 0;
            List<CalibrationPoint> effective = EffectivePoints();
            effective.Sort(CompareCalibrationPoints);
            if (effective.Count >= 2 && effective[0].Position == 0 &&
                effective[effective.Count - 1].Position == device.Span)
            {
                bool ascending = effective[0].Raw < effective[effective.Count - 1].Raw;
                bool monotone = true;
                for (int k = 1; k < effective.Count; k++)
                {
                    if (ascending ? effective[k].Raw <= effective[k - 1].Raw : effective[k].Raw >= effective[k - 1].Raw)
                    { monotone = false; break; }
                }
                if (monotone)
                {
                    int i = 1;
                    while (i < effective.Count - 1 &&
                           (ascending ? raw > effective[i].Raw : raw < effective[i].Raw))
                    {
                        i++;
                    }
                    CalibrationPoint left = effective[i - 1], right = effective[i];
                    long rawOffset = ascending ? (long)raw - left.Raw : (long)left.Raw - raw;
                    long rawGap = ascending ? (long)right.Raw - left.Raw : (long)left.Raw - right.Raw;
                    if (rawOffset <= 0L) return left.Position;
                    if (rawOffset >= rawGap) return right.Position;
                    long distance = (long)right.Position - left.Position;
                    return left.Position + (int)((rawOffset * distance + rawGap / 2L) / rawGap);
                }
            }
            decimal position = (decimal)(raw - first.Raw) * device.Span / (last.Raw - first.Raw);
            return (int)Math.Round(Math.Max(0m, Math.Min(device.Span, position)), MidpointRounding.AwayFromZero);
        }
        private void CapturePoint(string command)
        {
            if (!canEditPoints || !Idle || Busy || !SpanMatches || device.Fault != "NONE") return;
            if (device.Raw < 0 || device.Raw > 4095 || device.Status == "ADC_ERROR" || device.Status == "SENSOR_INVALID")
            { Feedback("ADC 采样无效，无法采集端点。", true); return; }
            bool minimum = command != "CAL_MAX";
            int position = minimum ? 0 : device.Span;
            StagePoint(position, device.Raw, PointAt(position), minimum ? "已采集缩回端" : "已采集伸出端");
        }
        private void AddCalibrationPointFromEditor()
        {
            if (!canEditPoints || !Idle || Busy || !SpanMatches || device.Fault != "NONE") return;
            decimal positionValue, rawValue;
            if (!TryNumber(pointBox, 0m, Distance.Mm(device.Span), 3, out positionValue))
            { ShowInputNotice(pointBox, "位置须在行程范围内，最多 3 位小数。"); return; }
            if (!TryNumber(pointRawBox, 0m, 4095m, 0, out rawValue))
            { ShowInputNotice(pointRawBox, "ADC 须为 0 到 4095 的整数。"); return; }
            RequestPoint(Distance.Um(positionValue), (int)rawValue);
        }
        // Both manual entry and measured samples come through this confirmation.
        private void RequestPoint(int position, int raw)
        {
            if (!Idle || Busy || !SpanMatches || device.Fault != "NONE" || confirmationActive) return;
            CalibrationPoint existing = PointForUpdate(position);
            if (existing == null)
            {
                StagePoint(position, raw, null, "已添加标定点");
                return;
            }
            position = existing.Position;
            int originalRaw = existing.Raw;
            if (raw == originalRaw)
            {
                // 新旧 ADC 相同：保持原记录，不弹出覆盖确认框，仅在底部状态栏提示。
                Feedback("位置 " + Mm(Distance.Mm(position)) + " mm 标定值未变化（" + raw.ToString(CultureInfo.InvariantCulture) + " ADC）", false);
                UpdateControls(); RequestFrame();
                return;
            }
            int originalSpan = device.Span;
            string message = Mm(Distance.Mm(position)) + " mm：原标定值 " + originalRaw + " ADC → 新标定值 " + raw + " ADC。";
            AskOverwriteConfirmation(position, originalRaw, raw, message, delegate(DialogResult answer)
            {
                if (answer != DialogResult.OK) { Feedback("已取消更新，原标定点未改变。", false); return; }
                if (device == null || device.Span != originalSpan || existing.Raw != originalRaw || PointAt(position) != existing)
                { Feedback("标定表已变化，请重新选择标定点。", true); return; }
                StagePoint(position, raw, existing, "已更新标定点");
            });
        }
        internal static string FmtCalMm(int um) { return Distance.Exact(Distance.Mm(um)); }
        internal bool PointRawFollowsLive
        {
            get { return !pointRawManualLock && pointRawBox.Text == suggestedRaw; }
        }
        internal void MarkPointRawManualEdit()
        {
            pointRawManualLock = true;
        }
        internal void SyncPointRawToLive()
        {
            pointRawManualLock = false;
            if (Fresh && device != null && device.Raw >= 0 && device.Raw <= 4095 &&
                device.Status != "ADC_ERROR" && device.Status != "SENSOR_INVALID")
            {
                pointRawBox.Text = suggestedRaw = device.Raw.ToString(CultureInfo.InvariantCulture);
                Feedback("ADC 输入框已恢复实时跟随当前采样 (" + device.Raw + ")。", false);
            }
            UpdateControls(); RequestFrame();
        }
        private void EnsureCalibrationRowVisible(int rowIdx)
        {
            if (rowIdx < 0 || rowIdx >= points.Count) return;
            int vis = EffectiveCalibrationVisibleRows();
            int targetFirst = calFirstRow;
            if (rowIdx < targetFirst) targetFirst = rowIdx;
            else if (rowIdx >= targetFirst + vis) targetFirst = rowIdx - vis + 1;
            SetCalibrationFirstRow(targetFirst);
        }
        private void MarkCalibrationConflict(int conflictPosUm)
        {
            if (conflictPosUm >= 0)
            {
                conflictHighlightPosUm = conflictPosUm;
                conflictHighlightUntil = DateTime.UtcNow.AddMilliseconds(2200);
            }
        }
        internal bool TryValidateEffectiveCalibration(out string errorReason, out int conflictPosUm)
        {
            errorReason = null;
            conflictPosUm = -1;
            if (device == null) { errorReason = "等待控制板连接。"; return false; }
            List<CalibrationPoint> effective = EffectivePoints();
            effective.Sort(CompareCalibrationPoints);
            if (effective.Count > device.Capacity)
            {
                errorReason = "标定表已超出容量上限（最多 " + device.Capacity + " 点）。";
                return false;
            }
            int sign = 0;
            for (int i = 0; i < effective.Count; i++)
            {
                CalibrationPoint cur = effective[i];
                if (cur.Position < 0 || cur.Position > device.Span)
                {
                    conflictPosUm = cur.Position;
                    errorReason = "点位 " + FmtCalMm(cur.Position) + " mm 超出当前总行程 0.00–" + FmtCalMm(device.Span) + " mm。";
                    return false;
                }
                if (cur.Raw < 0 || cur.Raw > 4095)
                {
                    conflictPosUm = cur.Position;
                    errorReason = "点位 " + FmtCalMm(cur.Position) + " mm 的 ADC 值 (" + cur.Raw + ") 超出 0–4095 范围。";
                    return false;
                }
                if (i > 0)
                {
                    CalibrationPoint prev = effective[i - 1];
                    int posGap = cur.Position - prev.Position;
                    if (posGap == 0)
                    {
                        conflictPosUm = prev.Position;
                        errorReason = "位置 " + FmtCalMm(cur.Position) + " mm 存在重复标定点，请直接修改已有行。";
                        return false;
                    }
                    if (posGap < Distance.MinimumSpacing)
                    {
                        conflictPosUm = prev.Position;
                        errorReason = "点位 " + FmtCalMm(prev.Position) + " mm 与 " + FmtCalMm(cur.Position) + " mm 仅相隔 " + FmtCalMm(posGap) + " mm（相邻点至少间隔 0.50 mm）。";
                        return false;
                    }
                    int delta = cur.Raw - prev.Raw;
                    if (sign != 0 && delta != 0 && Math.Sign(delta) != sign)
                    {
                        conflictPosUm = prev.Position;
                        errorReason = "点位 " + FmtCalMm(cur.Position) + " mm (ADC " + cur.Raw + ") 破坏单调" + (sign > 0 ? "递增" : "递减") + "顺序（相邻点 " + FmtCalMm(prev.Position) + " mm 为 ADC " + prev.Raw + "）。";
                        return false;
                    }
                    if (Math.Abs(delta) < 8)
                    {
                        conflictPosUm = prev.Position;
                        errorReason = "点位 " + FmtCalMm(prev.Position) + " mm (ADC " + prev.Raw + ") 与 " + FmtCalMm(cur.Position) + " mm (ADC " + cur.Raw + ") 仅差 " + Math.Abs(delta) + " 码（相邻点至少相差 8 码）。";
                        return false;
                    }
                    if (sign == 0) sign = Math.Sign(delta);
                }
            }
            if (effective.Count > 1 && effective[0].Position == 0 && effective[effective.Count - 1].Position == device.Span)
            {
                int spanAdc = Math.Abs(effective[effective.Count - 1].Raw - effective[0].Raw);
                if (spanAdc < 100)
                {
                    conflictPosUm = 0;
                    errorReason = "缩回端 (ADC " + effective[0].Raw + ") 与伸出端 (ADC " + effective[effective.Count - 1].Raw + ") 总跨度仅 " + spanAdc + " 码（首尾至少相差 100 码）。";
                    return false;
                }
            }
            StringBuilder line = new StringBuilder("C," + effective.Count);
            foreach (CalibrationPoint p in effective) line.Append("," + p.Position + "," + p.Raw);
            List<CalibrationPoint> validated;
            if (!CalibrationPoint.TryParseList(line.ToString(), device.Span, device.Capacity, out validated))
            {
                errorReason = "标定点顺序或间距无效。";
                return false;
            }
            return true;
        }
        private void StagePoint(int position, int raw, CalibrationPoint existing, string success)
        {
            if (!Idle || Busy || !SpanMatches || device.Fault != "NONE" || !listReceived || confirmationActive) return;
            if (existing == null && points.Count - calSoftDeleted.Count >= device.Capacity)
            { Feedback("标定表已满，请先删除一个点。", true); return; }
            // Reuse a deleted row at the same position to keep its original baseline and undo action.
            CalibrationPoint point = existing ?? points.Find(delegate(CalibrationPoint p) { return p.Position == position; });
            bool added = point == null;
            if (added) { point = new CalibrationPoint(position, raw); points.Add(point); }
            int oldRaw = point.Raw;
            bool wasDeleted = calSoftDeleted.Remove(point);
            point.Raw = raw;
            string conflictReason; int conflictUm;
            if (!TryValidateEffectiveCalibration(out conflictReason, out conflictUm))
            {
                if (added) points.Remove(point);
                else { point.Raw = oldRaw; if (wasDeleted) calSoftDeleted.Add(point); }
                MarkCalibrationConflict(conflictUm);
                Feedback(conflictReason, true);
                UpdateControls(); RequestFrame(); return;
            }
            conflictHighlightPosUm = -1;
            points.Sort(CompareCalibrationPoints);
            selectedPoint = points.IndexOf(point);
            EnsureCalibrationRowVisible(selectedPoint);
            CancelTableEdit();
            Feedback(HasCalibrationChanges ? success + "，保存后写入控制板。" : "标定点与板上数据一致。", false);
            UpdateControls(); RequestFrame();
        }
        private void MeasureCalibrationPoint()
        {
            if (!captureEnabled || !Idle || Busy || !SpanMatches || device.Fault != "NONE") return;
            // The command only tags the sample. Recompute from the returned average before confirmation.
            string estimate = Distance.Exact(Distance.Mm(EstimatePositionUm(device.Raw)));
            StartCommands("测量点位 ADC", new PendingCommand("CAL_MEASURE " + estimate, "CAL_MEASURED"));
        }
        internal void SampleCalibrationRowAdc(int row)
        {
            if (!canEditPoints || !Idle || Busy || device == null || !SpanMatches || device.Fault != "NONE") return;
            if (row < 0 || row >= points.Count) return;
            if (device.Raw < 0 || device.Raw > 4095 || device.Status == "ADC_ERROR" || device.Status == "SENSOR_INVALID")
            { Feedback("当前 ADC 采样无效，无法更新该点位。", true); return; }
            CalibrationPoint pt = points[row];
            if (calSoftDeleted.Contains(pt)) return;
            CancelTableEdit();
            ClosePopup();
            int liveRaw = device.Raw;
            if (pt.Raw == liveRaw)
            {
                selectedPoint = row;
                Feedback("点位 " + FmtCalMm(pt.Position) + " mm 的 ADC 未变化（" + liveRaw + "）。", false);
                UpdateControls(); RequestFrame();
                return;
            }
            int oldRaw = pt.Raw;
            pt.Raw = liveRaw;
            string conflictReason; int conflictUm;
            if (!TryValidateEffectiveCalibration(out conflictReason, out conflictUm))
            {
                pt.Raw = oldRaw;
                MarkCalibrationConflict(conflictUm);
                Feedback(conflictReason, true);
                UpdateControls(); RequestFrame();
                return;
            }
            conflictHighlightPosUm = -1;
            selectedPoint = row;
            Feedback("已将点位 " + FmtCalMm(pt.Position) + " mm 更新为当前实时 ADC " + liveRaw + "；保存后生效。", false);
            UpdateControls(); RequestFrame();
        }
        internal void OpenCalibrationRolePopup(int row, RectangleF anchor)
        {
            if (!canEditPoints || row < 0 || row >= points.Count || calSoftDeleted.Contains(points[row])) return;
            if (popupOpen && popupKind == "calRole" && rolePopupRow == row)
            {
                ClosePopup();
                RequestFrame();
                return;
            }
            if (activeField == "tableCell") CommitCalibrationEdit();
            else if (activeField != null) CancelField();
            selectedPoint = row;
            popupKind = "calRole";
            rolePopupRow = row;
            rolePopupAnchor = anchor;
            popupOpen = true;
            RequestFrame();
        }
        internal void ApplyCalibrationPointRole(int row, int targetRole)
        {
            ClosePopup();
            if (!canEditPoints || !Idle || Busy || device == null || !SpanMatches || device.Fault != "NONE") return;
            if (row < 0 || row >= points.Count) return;
            CalibrationPoint pt = points[row];
            if (calSoftDeleted.Contains(pt)) return;
            int currentRole = pt.Position == 0 ? 0 : (pt.Position == device.Span ? 2 : 1);
            if (targetRole == 1)
            {
                selectedPoint = row;
                BeginCalibrationEdit(row, 0);
                if (currentRole != 1)
                    Feedback("请输入该中间点的实际位置 (mm)，按回车确认。", false);
                RequestFrame();
                return;
            }
            int targetPos = targetRole == 0 ? 0 : device.Span;
            string roleName = targetRole == 0 ? "缩回端" : "伸出端";
            if (pt.Position == targetPos)
            {
                selectedPoint = row;
                UpdateControls(); RequestFrame();
                return;
            }
            CalibrationPoint existingActive = PointAt(targetPos);
            if (existingActive != null && existingActive != pt)
            {
                int originalSpan = device.Span;
                int oldTargetRaw = existingActive.Raw;
                int newTargetRaw = pt.Raw;
                string message = FmtCalMm(targetPos) + " mm（" + roleName + "）：原标定值 " + oldTargetRaw + " ADC → 新标定值 " + newTargetRaw + " ADC。";
                AskOverwriteConfirmation(targetPos, oldTargetRaw, newTargetRaw, message, delegate(DialogResult answer)
                {
                    if (answer != DialogResult.OK) { Feedback("已取消切换点位角色，原端点未改变。", false); return; }
                    if (device == null || device.Span != originalSpan || PointAt(targetPos) != existingActive || !points.Contains(pt))
                    { Feedback("标定表已变化，请重新操作。", true); return; }
                    bool ptIsBaseline = calBaseline.ContainsKey(pt);
                    int ptIndexBefore = points.IndexOf(pt);
                    existingActive.Raw = newTargetRaw;
                    if (ptIsBaseline) calSoftDeleted.Add(pt);
                    else points.Remove(pt);
                    string err; int conflictUm;
                    if (!TryValidateEffectiveCalibration(out err, out conflictUm))
                    {
                        existingActive.Raw = oldTargetRaw;
                        if (ptIsBaseline) calSoftDeleted.Remove(pt);
                        else if (ptIndexBefore >= 0 && ptIndexBefore <= points.Count) points.Insert(ptIndexBefore, pt);
                        else points.Add(pt);
                        points.Sort(CompareCalibrationPoints);
                        MarkCalibrationConflict(conflictUm);
                        Feedback(err, true);
                        UpdateControls(); RequestFrame();
                        return;
                    }
                    conflictHighlightPosUm = -1;
                    points.Sort(CompareCalibrationPoints);
                    selectedPoint = points.IndexOf(existingActive);
                    EnsureCalibrationRowVisible(selectedPoint);
                    Feedback("已将该行合并设为" + roleName + " (" + FmtCalMm(targetPos) + " mm · ADC " + newTargetRaw + ")；保存后生效。", false);
                    UpdateControls(); RequestFrame();
                });
                return;
            }
            // No active point at targetPos; check if a soft-deleted baseline row already occupies targetPos.
            CalibrationPoint softAtTarget = points.Find(delegate(CalibrationPoint p) { return p != pt && p.Position == targetPos; });
            if (softAtTarget != null)
            {
                int prevSoftRaw = softAtTarget.Raw;
                bool ptIsBaseline = calBaseline.ContainsKey(pt);
                int ptIndexBefore = points.IndexOf(pt);
                calSoftDeleted.Remove(softAtTarget);
                softAtTarget.Raw = pt.Raw;
                if (ptIsBaseline) calSoftDeleted.Add(pt);
                else points.Remove(pt);
                string err; int conflictUm;
                if (!TryValidateEffectiveCalibration(out err, out conflictUm))
                {
                    softAtTarget.Raw = prevSoftRaw;
                    calSoftDeleted.Add(softAtTarget);
                    if (ptIsBaseline) calSoftDeleted.Remove(pt);
                    else if (ptIndexBefore >= 0 && ptIndexBefore <= points.Count) points.Insert(ptIndexBefore, pt);
                    else points.Add(pt);
                    points.Sort(CompareCalibrationPoints);
                    MarkCalibrationConflict(conflictUm);
                    Feedback(err, true);
                    UpdateControls(); RequestFrame();
                    return;
                }
                conflictHighlightPosUm = -1;
                points.Sort(CompareCalibrationPoints);
                selectedPoint = points.IndexOf(softAtTarget);
                EnsureCalibrationRowVisible(selectedPoint);
                Feedback("已设为" + roleName + " (" + FmtCalMm(targetPos) + " mm)；保存后生效。", false);
                UpdateControls(); RequestFrame();
                return;
            }
            int oldPos = pt.Position;
            pt.Position = targetPos;
            points.Sort(CompareCalibrationPoints);
            string conflictMsg; int cUm;
            if (!TryValidateEffectiveCalibration(out conflictMsg, out cUm))
            {
                pt.Position = oldPos;
                points.Sort(CompareCalibrationPoints);
                MarkCalibrationConflict(cUm);
                Feedback(conflictMsg, true);
                UpdateControls(); RequestFrame();
                return;
            }
            conflictHighlightPosUm = -1;
            selectedPoint = points.IndexOf(pt);
            EnsureCalibrationRowVisible(selectedPoint);
            Feedback("已设为" + roleName + " (" + FmtCalMm(targetPos) + " mm)；点击“保存到控制板”写入控制板。", false);
            UpdateControls(); RequestFrame();
        }
        internal void BeginCalibrationEdit(int row, int col)
        {
            if (row < 0 || row >= points.Count || (col != 0 && col != 1)) return;
            if (!canEditPoints || calSoftDeleted.Contains(points[row])) return;
            ClosePopup();
            selectedPoint = row;
            editTableRow = row; editTableCol = col;
            string text = col == 0 ? Distance.Exact(Distance.Mm(points[row].Position)) : points[row].Raw.ToString(CultureInfo.InvariantCulture);
            if (col == 0) activeInput = new InputField("tableCell", text, "", 8);
            else activeInput = new InputField("tableCell", text, "", 6);
            activeField = "tableCell"; selectAll = true; caretPos = text.Length; lastEditTick = DateTime.UtcNow;
            RequestFrame();
        }
        private bool TryCommitCalibrationEdit()
        {
            if (editTableRow < 0 || editTableRow >= points.Count) { CancelTableEdit(); return false; }
            int row = editTableRow, col = editTableCol;
            InputField edited = activeField == "tableCell" ? activeInput : null;
            string text = edited == null ? "" : edited.Text.Trim();
            CancelTableEdit();
            if (!Idle || Busy || device == null || !SpanMatches || device.Fault != "NONE") return false;
            CalibrationPoint point = points[row];
            if (calSoftDeleted.Contains(point)) { UpdateControls(); RequestFrame(); return false; }
            int oldPosition = point.Position, oldRaw = point.Raw;
            decimal oldPositionMm = Distance.Mm(oldPosition);
            decimal newPosition = oldPositionMm;
            int raw = oldRaw;
            if (col == 0)
            {
                if (!TryNumber(edited, 0m, Distance.Mm(device.Span), 3, out newPosition))
                { Feedback("位置须为 0.00 mm 到行程上限，最多 3 位小数", true); RenderPoints(); UpdateControls(); RequestFrame(); return false; }
            }
            else
            {
                if (!Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out raw) || raw < 0 || raw > 4095)
                { Feedback("ADC须为0到4095", true); RenderPoints(); UpdateControls(); RequestFrame(); return false; }
            }
            if (newPosition == oldPositionMm && raw == oldRaw) { UpdateControls(); RequestFrame(); return true; }
            point.Position = Distance.Um(newPosition); point.Raw = raw;
            points.Sort(CompareCalibrationPoints);
            string conflictReason; int conflictUm;
            if (!TryValidateEffectiveCalibration(out conflictReason, out conflictUm))
            {
                point.Position = oldPosition; point.Raw = oldRaw;
                points.Sort(CompareCalibrationPoints);
                MarkCalibrationConflict(conflictUm);
                Feedback(conflictReason, true); RenderPoints(); UpdateControls(); RequestFrame(); return false;
            }
            conflictHighlightPosUm = -1;
            selectedPoint = points.IndexOf(point);
            EnsureCalibrationRowVisible(selectedPoint);
            Feedback("已修改标定点；点击“保存到控制板”写入控制板。", false);
            UpdateControls(); RequestFrame();
            return true;
        }
        internal void CommitCalibrationEdit()
        {
            TryCommitCalibrationEdit();
        }
        internal void StepCalibrationTableEdit(int step, bool sameColumnVertical)
        {
            if (activeField != "tableCell" || editTableRow < 0 || editTableRow >= points.Count) return;
            int curCol = editTableCol;
            CalibrationPoint curPt = points[editTableRow];
            if (!TryCommitCalibrationEdit()) return;
            int resolvedRow = points.IndexOf(curPt);
            if (resolvedRow < 0) return;
            List<int> editableRows = new List<int>();
            for (int i = 0; i < points.Count; i++)
                if (!calSoftDeleted.Contains(points[i])) editableRows.Add(i);
            if (editableRows.Count == 0) return;
            int rowSlot = editableRows.IndexOf(resolvedRow);
            if (rowSlot < 0) rowSlot = 0;
            int nextRow, nextCol;
            if (sameColumnVertical)
            {
                int nextSlot = (rowSlot + step + editableRows.Count) % editableRows.Count;
                nextRow = editableRows[nextSlot];
                nextCol = curCol;
            }
            else
            {
                int totalCells = editableRows.Count * 2;
                int cellIndex = rowSlot * 2 + (curCol == 1 ? 1 : 0);
                int nextCell = (cellIndex + step + totalCells) % totalCells;
                nextRow = editableRows[nextCell / 2];
                nextCol = nextCell % 2;
            }
            EnsureCalibrationRowVisible(nextRow);
            BeginCalibrationEdit(nextRow, nextCol);
        }
        internal void CancelTableEdit()
        {
            editTableRow = editTableCol = -1;
            if (activeField == "tableCell") { activeField = null; activeInput = null; selectAll = false; }
        }
        internal void SoftDeleteCalibrationPoint(int row)
        {
            if (!canEditPoints || row < 0 || row >= points.Count) return;
            CalibrationPoint point = points[row];
            if (calSoftDeleted.Contains(point)) return;
            ClosePopup();
            calSoftDeleted.Add(point);
            selectedPoint = row;
            if (editTableRow == row) CancelTableEdit();
            Feedback("已标记待删除：点击该行右侧撤回图标可恢复，保存到控制板后生效。", false);
            UpdateControls(); RequestFrame();
        }
        internal void RestoreCalibrationRow(int row)
        {
            if (!canEditPoints || row < 0 || row >= points.Count) return;
            CalibrationPoint point = points[row];
            if (!calSoftDeleted.Remove(point)) return;
            string conflictReason; int conflictUm;
            if (!TryValidateEffectiveCalibration(out conflictReason, out conflictUm))
            {
                calSoftDeleted.Add(point);
                MarkCalibrationConflict(conflictUm);
                Feedback("无法撤销删除：" + conflictReason, true); RequestFrame(); return;
            }
            conflictHighlightPosUm = -1;
            selectedPoint = row;
            Feedback("已撤销删除，该点将在保存时按当前值保留。", false);
            UpdateControls(); RequestFrame();
        }
        internal void RevertCalibrationPoint(int row)
        {
            if (!canEditPoints || row < 0 || row >= points.Count) return;
            ClosePopup();
            CalibrationPoint point = points[row];
            if (calSoftDeleted.Contains(point)) { RestoreCalibrationRow(row); return; }
            CalibrationPoint origin;
            if (!calBaseline.TryGetValue(point, out origin))
            {
                points.Remove(point);
                bool hasAnyNew = false;
                for (int i = 0; i < points.Count; i++) { if (!calBaseline.ContainsKey(points[i])) { hasAnyNew = true; break; } }
                if ((!hasAnyNew && calBaseline.Count > points.Count) || (points.Count == 0 && calBaseline.Count > 0))
                {
                    RestoreFromBoardBaseline();
                    Feedback("已移除全部未保存新增点，并自动还原控制板原标定表。", false);
                    UpdateControls(); RequestFrame(); return;
                }
                if (selectedPoint >= points.Count) selectedPoint = points.Count - 1;
                if (selectedPoint < 0) selectedPoint = points.Count > 0 ? 0 : -1;
                ClampTableScroll(tableScrollOffset, false);
                CancelTableEdit();
                Feedback("已移除未保存的新增点（如需一键还原原标定表，可点上方“恢复原标定”）。", false);
                UpdateControls(); RequestFrame(); return;
            }
            int oldPosition = point.Position, oldRaw = point.Raw;
            point.Position = origin.Position; point.Raw = origin.Raw;
            points.Sort(CompareCalibrationPoints);
            string conflictReason; int conflictUm;
            if (!TryValidateEffectiveCalibration(out conflictReason, out conflictUm))
            {
                point.Position = oldPosition; point.Raw = oldRaw;
                points.Sort(CompareCalibrationPoints);
                MarkCalibrationConflict(conflictUm);
                Feedback("无法恢复原值：" + conflictReason, true);
                UpdateControls(); RequestFrame(); return;
            }
            conflictHighlightPosUm = -1;
            selectedPoint = points.IndexOf(point);
            Feedback("已恢复为板上原值。", false);
            UpdateControls(); RequestFrame();
        }
        internal void RequestClearCalibration()
        {
            if (!canEditPoints || points.Count == 0) return;
            ClosePopup();
            List<CalibrationPoint> eff = EffectivePoints();
            eff.Sort(CompareCalibrationPoints);
            string range = eff.Count == 0
                ? "无有效点"
                : eff.Count == 1
                    ? (FmtCalMm(eff[0].Position) + " mm")
                    : (FmtCalMm(eff[0].Position) + " – " + FmtCalMm(eff[eff.Count - 1].Position) + " mm");
            AskClearCalibrationModal(eff.Count, range,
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
            string err; int cUm;
            return TryValidateEffectiveCalibration(out err, out cUm);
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
        private int EffectiveCalibrationVisibleRows()
        {
            if (calVisibleRows > 0) return calVisibleRows;
            if (calTableRect.Height > 31f) return Math.Max(1, (int)((calTableRect.Height - 31f) / CalTableRowHeight));
            return 6;
        }
        // 滚动偏移量强制钳制：maxScroll = max(0, totalRowsHeight - viewportHeight)；首次读取直接归零。
        private void ClampTableScroll(float requestedOffset, bool resetToTop)
        {
            int visRows = EffectiveCalibrationVisibleRows();
            float viewportHeight = Math.Max(CalTableRowHeight, visRows * CalTableRowHeight);
            float totalRowsHeight = points.Count * CalTableRowHeight;
            float maxScroll = Math.Max(0f, totalRowsHeight - viewportHeight);
            tableMaxScroll = maxScroll;
            float offset = resetToTop ? 0f : Math.Max(0f, Math.Min(requestedOffset, maxScroll));
            int maxFirst = Math.Max(0, points.Count - visRows);
            int first = (int)Math.Round(offset / CalTableRowHeight);
            if (first < 0) first = 0;
            if (first > maxFirst) first = maxFirst;
            calFirstRow = first;
            tableScrollOffset = Math.Max(0f, Math.Min(calFirstRow * CalTableRowHeight, maxScroll));
        }
        private void SetCalibrationFirstRow(int first)
        {
            int visRows = EffectiveCalibrationVisibleRows();
            int maxFirst = Math.Max(0, points.Count - visRows);
            calFirstRow = Math.Max(0, Math.Min(maxFirst, first));
            tableScrollOffset = Math.Max(0f, Math.Min(calFirstRow * CalTableRowHeight, tableMaxScroll));
        }
        private void RebuildCalibrationRowCache(int visRows, RectangleF tableBody)
        {
            calRowRectCache.Clear();
            if (tableBody.Width <= 0f || tableBody.Height <= 0f) return;
            for (int r = 0; r < visRows; r++)
            {
                int idx = calFirstRow + r;
                if (idx >= points.Count) break;
                calRowRectCache.Add(new RectangleF(tableBody.X, tableBody.Y + r * CalTableRowHeight, tableBody.Width, CalTableRowHeight));
            }
        }
        // 单画布布局重算：更新表格行 RectangleF 缓存并立即标脏触发重绘，防止数据已到内存但画布未重算行坐标导致空白。
        private void RecalculateCanvasLayout()
        {
            int visRows = EffectiveCalibrationVisibleRows();
            if (calVisibleRows <= 0) calVisibleRows = visRows;
            ClampTableScroll(tableScrollOffset, false);
            RectangleF tableBody = calTableBodyRect;
            if (tableBody.Width <= 0f || tableBody.Height <= 0f)
            {
                RectangleF table = calTableRect;
                if (table.Width > 0f)
                {
                    tableBody = new RectangleF(table.X + 1f, table.Y + 29f, table.Width - 2f, Math.Max(10f, table.Height - 30f));
                    calTableBodyRect = tableBody;
                }
            }
            if (tableBody.Width > 0f && tableBody.Height > 0f)
            {
                RebuildCalibrationRowCache(visRows, tableBody);
            }
            else
            {
                calRowRectCache.Clear();
                int count = Math.Min(visRows, Math.Max(0, points.Count - calFirstRow));
                for (int r = 0; r < count; r++) calRowRectCache.Add(RectangleF.Empty);
            }
            frameDirty = true;
            RequestFrame();
        }
        internal bool HasUnsavedDraft { get { return HasCalibrationChanges; } }
        internal int BoardPointCount { get { return boardPoints.Count; } }
        internal int RenderedCalibrationRowCount { get { return calRowRectCache.Count; } }
        internal bool BoardListSynced { get { return boardListSyncedOnce; } }
        private void ApplyBoardCalibrationList(List<CalibrationPoint> parsed)
        {
            if (parsed == null) return;
            // 仅在无未保存本地草稿（或保存/读取流程已明确接管）时允许板上快照覆盖渲染源。
            bool hasLocalDraft = HasCalibrationChanges;
            bool readOrSaveFlow = operation == "读取标定表" || operation == "保存标定到控制板";
            if (hasLocalDraft && !readOrSaveFlow && !(pending != null && pending.Text == "CAL_LIST"))
            {
                UpdateControls(); RequestFrame(); return;
            }
            bool firstSync = !boardListSyncedOnce;
            // 板上快照单独保留完整克隆，后续草稿编辑不污染板上真值。
            boardPoints.Clear();
            for (int i = 0; i < parsed.Count; i++)
                boardPoints.Add(new CalibrationPoint(parsed[i].Position, parsed[i].Raw));
            // 强同步：把 boardPoints 完整克隆为当前渲染/草稿工作列表。
            points.Clear();
            for (int i = 0; i < boardPoints.Count; i++)
                points.Add(new CalibrationPoint(boardPoints[i].Position, boardPoints[i].Raw));
            calBaseline.Clear();
            calSoftDeleted.Clear();
            foreach (CalibrationPoint p in points)
                calBaseline[p] = new CalibrationPoint(p.Position, p.Raw);
            if (device != null && points.Count > 2 && !HasAutoCalBackup)
                SaveAutoCalBackupFromCurrent();
            selectedPoint = points.Count > 0 ? 0 : -1;
            float previousOffset = firstSync ? 0f : tableScrollOffset;
            if (firstSync) calFirstRow = 0;
            CancelTableEdit();
            listReceived = true;
            StopCalibrationListAutoRead();
            calListCooldownUntil = DateTime.UtcNow.AddMilliseconds(CalListRetryIntervalMs);
            boardListSyncedOnce = true;
            boardListSyncCount++;
            lastCalibrationRowCount = points.Count;
            ClampTableScroll(previousOffset, firstSync);
            RecalculateCanvasLayout();
            UpdateControls();
            RequestFrame();
        }
        private int boardListSyncCount;
        private void FinalizeCalibrationSave()
        {
            points.RemoveAll(delegate(CalibrationPoint p) { return calSoftDeleted.Contains(p); });
            calSoftDeleted.Clear();
            // 保存后板上快照等待随后的 CAL_LIST 重新填充；若该回复丢失，遥测自愈会补读。
            boardPoints.Clear();
            calBaseline.Clear();
            foreach (CalibrationPoint p in points)
                calBaseline[p] = new CalibrationPoint(p.Position, p.Raw);
            if (selectedPoint < 0 || selectedPoint >= points.Count) selectedPoint = points.Count > 0 ? 0 : -1;
            CancelTableEdit();
            lastCalibrationRowCount = points.Count;
            ClampTableScroll(tableScrollOffset, false);
            RecalculateCanvasLayout();
            UpdateControls(); RequestFrame();
        }
        internal void SaveCalibrationToBoard()
        {
            if (!Idle || Busy || device == null || device.Fault != "NONE" || !SpanMatches)
            { Feedback("请先停止推杆，并等待当前请求完成。", true); return; }
            if (activeField == "tableCell") CommitCalibrationEdit();
            List<CalibrationPoint> effective = EffectivePoints();
            effective.Sort(CompareCalibrationPoints);
            string saveErr; int saveConflictUm;
            if (calBaseline.Count > 2 && effective.Count <= 2)
                SaveAutoCalBackupFromCurrent();
            if (!TryValidateEffectiveCalibration(out saveErr, out saveConflictUm))
            { MarkCalibrationConflict(saveConflictUm); Feedback(saveErr, true); UpdateControls(); RequestFrame(); return; }
            if (!HasCalibrationChanges)
            {
                Feedback("标定表已保存，无需重复写入控制板。", false);
                return;
            }
            List<PendingCommand> commands = new List<PendingCommand>();
            commands.Add(new PendingCommand("CAL_CLEAR", "CAL_CLEARED"));
            foreach (CalibrationPoint p in effective)
                commands.Add(new PendingCommand("CAL_SET " + Distance.Exact(Distance.Mm(p.Position)) + " " + p.Raw.ToString(CultureInfo.InvariantCulture), "CAL_SET"));
            commands.Add(new PendingCommand("SAVE", "SAVED"));
            commands.Add(new PendingCommand("CAL_LIST", "CAL_LIST"));
            CaptureCalibrationRollbackSnapshot();
            calSaveActive = true;
            calClearAckedInSave = false;
            calRollbackErrorNotice = null;
            StartCommands("保存标定到控制板", commands.ToArray());
        }
        private void ApplySettings() { SendSettings(false); }
        private void SaveSettings()
        {
            if (!settingsSaveEnabled || HasCalibrationChanges) return;
            if (HasDraft) SendSettings(true);
            else StartCommands("保存到 Flash", new PendingCommand("SAVE", "SAVED"));
        }
        private void SendSettings(bool persist)
        {
            if (!Idle || Busy) return;
            decimal span, speed, tolerance, limit, nearDistance, nearPwm;
            if (!TryNumber(spanBox, 1m, 500m, 3, out span))
            { ShowInputNotice(spanBox, "总行程范围为 1.00–500.00 mm，最多 3 位小数。"); return; }
            if (!TryNumber(speedBox, 25m, 100m, 0, out speed))
            { ShowInputNotice(speedBox, "运行 PWM 范围为 25–100%。"); return; }
            if (!TryNumber(nearDistanceBox, 0.001m, 10m, 3, out nearDistance))
            { ShowInputNotice(nearDistanceBox, "接近距离须大于 0 且不超过 10.00 mm，最多 3 位小数。"); return; }
            if (!TryNumber(nearPwmBox, 25m, 100m, 0, out nearPwm))
            { ShowInputNotice(nearPwmBox, "接近 PWM 范围为 25–100%。"); return; }
            if (!TryNumber(toleranceBox, 0m, 5m, 3, out tolerance))
            { ShowInputNotice(toleranceBox, "到位容差范围为 0.00–5.00 mm，最多 3 位小数。"); return; }
            if (!TryNumber(limitBox, 0m, 1200m, 0, out limit))
            { ShowInputNotice(limitBox, "电流保护阈值范围为 0–1200 mA。"); return; }
            decimal startupDelay;
            if (!TryStartupDelay(startupDelayBox, out startupDelay))
            { ShowInputNotice(startupDelayBox, "启动过流延时范围为 0–2550 ms，按 10 ms 步进。"); return; }
            decimal overCurrentConfirm;
            if (!TryStartupDelay(overCurrentConfirmBox, out overCurrentConfirm))
            { ShowInputNotice(overCurrentConfirmBox, "过流确认时间范围为 0–2550 ms，按 10 ms 步进；0 表示首个过流采样即触发。"); return; }
            StringBuilder zeroWarnings = new StringBuilder();
            if (tolerance == 0m) zeroWarnings.Append("容差为 0.00 mm 时，位置必须精确到目标值才会判定到位。");
            if (limit == 0m)
            {
                if (zeroWarnings.Length > 0) zeroWarnings.Append(" ");
                zeroWarnings.Append("阈值为 0 mA 时，任何有效电流采样都会触发过流停机。");
            }
            else if (limit > 825m)
            {
                if (zeroWarnings.Length > 0) zeroWarnings.Append(" ");
                zeroWarnings.Append("当前电流 ADC 满量程估算约 825 mA，超过 825 mA 将在采样饱和时强制触发过流保护。");
            }
            if (zeroWarnings.Length > 0) Notify(zeroWarnings.ToString(), true);
            if (!HasDraft)
            {
                Feedback("设置没有变化。", false);
                return;
            }
            // Only touch changed parameters. Reloading an unchanged calibration table would erase local edits.
            bool newSpan = Distance.Um(span) != device.Span;
            List<PendingCommand> changes = new List<PendingCommand>();
            if (newSpan) changes.Add(new PendingCommand("SET SPAN " + Distance.Exact(span), "SPAN_SET|SPAN_SET_CAL_CLEARED"));
            if (speed != device.Speed) changes.Add(new PendingCommand("SET SPEED " + speed.ToString("0", CultureInfo.InvariantCulture), "SPEED_SET"));
            if (Distance.Um(nearDistance) != device.NearTargetUm || nearPwm != device.NearTargetDuty)
                changes.Add(new PendingCommand("SET APPROACH " + Distance.Exact(nearDistance) + " " + nearPwm.ToString("0", CultureInfo.InvariantCulture), "APPROACH_SET"));
            if (Distance.Um(tolerance) != device.Tolerance) changes.Add(new PendingCommand("SET TOL " + Distance.Exact(tolerance), "TOL_SET"));
            if (limit != device.Limit) changes.Add(new PendingCommand("SET LIMIT " + limit.ToString("0", CultureInfo.InvariantCulture), "LIMIT_SET"));
            if (startupDelay != device.StartupDelayMs) changes.Add(new PendingCommand("SET STARTUP_DELAY " + startupDelay.ToString("0", CultureInfo.InvariantCulture), "STARTUP_DELAY_SET"));
            if (overCurrentConfirm != device.OverCurrentConfirmMs) changes.Add(new PendingCommand("SET OVERCURRENT_CONFIRM " + overCurrentConfirm.ToString("0", CultureInfo.InvariantCulture), "OVERCURRENT_CONFIRM_SET"));
            if (invertChecked != (device.Invert == 1)) changes.Add(new PendingCommand("SET INVERT " + (invertChecked ? "1" : "0"), "INVERT_SET"));
            if (newSpan) changes.Add(new PendingCommand("CAL_LIST", "CAL_LIST"));
            if (persist) changes.Add(new PendingCommand("SAVE", "SAVED"));
            string title = persist ? "应用并保存设置" : "应用设置";
            if (newSpan && (device.Count > 0 || points.Count > 0 || !listReceived))
            {
                int originalSpan = device.Span;
                string warning = "行程将改为 " + Mm(span) + " mm，并清空当前标定表和本地标定草稿。" +
                    (persist ? "保存后原标定将从控制板永久删除。继续吗？" : "重新标定后才能定位。继续应用吗？");
                AskInDrawer("改变行程", warning, persist ? "清空并保存" : "应用并清除", true,
                    delegate(DialogResult answer) {
                        if (answer == DialogResult.OK && Idle && device.Span == originalSpan) StartCommands(title, changes.ToArray());
                    });
                return;
            }
            StartCommands(title, changes.ToArray());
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
            decimal targetMm = NumberValue(targetBox, 0m, Distance.Mm(device.Span), 3);
            string target = Distance.Exact(targetMm);
            lastKnownTargetUm = Distance.Um(targetMm);
            BeginMotionRun(lastKnownTargetUm);
            moveAckPending = true; moveCommandAt = DateTime.UtcNow;
            if (!WriteCommand("MOVE " + target, true)) { moveAckPending = false; FinalizeActiveMotionRun("SEND_FAILED", -1); return; }
            if (moveAckPending)
                Feedback(demo ? "离线模拟：位置变化仅供界面演示，不驱动电机。" : "目标已发送，等待控制板确认…", false);
            UpdateControls();
        }
        internal void StartJogLockAnimation(string paddleId, string kind)
        {
            jogLockAnimId = paddleId ?? "";
            jogLockAnimKind = kind ?? "";
            jogLockAnimStarted = Environment.TickCount;
            RequestFrame();
        }
        internal float JogLockAnimProgress(string paddleId, string expectedKind, int durationMs)
        {
            if (jogLockAnimId != paddleId || jogLockAnimKind != expectedKind) return -1f;
            if (!motionEnabled) return 1f;
            uint elapsed = unchecked((uint)(Environment.TickCount - jogLockAnimStarted));
            if (elapsed >= (uint)durationMs) return 1f;
            RequestFrame();
            return (float)elapsed / durationMs;
        }
        internal void EngageJogLock(string paddleId)
        {
            if (jogCommand == null || !Connected) return;
            jogLocked = true;
            jogHeld = false;
            jogDraggingId = "";
            jogSlideProgress = 1f;
            StartJogLockAnimation(paddleId, "lock");
            Feedback((paddleId == "jogExtend" ? "已上锁连续伸出" : "已上锁连续缩回") + "：点击按钮锁扣或按 Esc 键即可解锁停止。", false);
            UpdateControls();
            RequestFrame();
        }
        internal void UnlockJog()
        {
            if (!jogLocked && jogCommand == null) return;
            string lockedId = jogCommand == "JOG EXTEND" ? "jogExtend" : "jogRetract";
            bool wasLocked = jogLocked;
            jogLocked = false;
            jogHeld = false;
            jogDraggingId = "";
            jogSlideProgress = 0f;
            if (wasLocked) StartJogLockAnimation(lockedId, "unlock");
            StopJog();
            if (wasLocked) Feedback("已解锁点动，推杆已停止。", false);
            RequestFrame();
        }
        private void ResetAutoCalibrationState()
        {
            autoCalStage = AutoCalStage.None;
            autoCalPassIndex = 0;
            autoCalSawMotion = false;
            autoCalExtendPasses.Clear();
            autoCalRetractPasses.Clear();
            autoCalCurrentSamples = new List<AutoCalSample>();
        }

        private bool HasEndpointDraftChanges()
        {
            if (device == null) return true;
            CalibrationPoint pMin = PointAt(0);
            CalibrationPoint pMax = PointAt(device.Span);
            if (pMin == null || pMax == null) return true;
            if (IsCalibrationRowSoftDeleted(pMin) || IsCalibrationRowSoftDeleted(pMax)) return true;
            if (IsCalibrationPointModified(pMin) || IsCalibrationPointNew(pMin)) return true;
            if (IsCalibrationPointModified(pMax) || IsCalibrationPointNew(pMax)) return true;
            return false;
        }

        internal string AutoCalibrationButtonText()
        {
            if (!AutoCalActive) return "一键校准";
            if (autoCalStage == AutoCalStage.PrepRetract) return "归位中 · 点击停止";
            int shown = Math.Min(AutoCalTotalPasses, autoCalPassIndex + 1);
            return "校准 " + shown + "/" + AutoCalTotalPasses + " · 停止";
        }

        private void RestoreFromBoardBaseline()
        {
            calSoftDeleted.Clear();
            points.Clear();
            foreach (KeyValuePair<CalibrationPoint, CalibrationPoint> kv in calBaseline)
            {
                kv.Key.Position = kv.Value.Position;
                kv.Key.Raw = kv.Value.Raw;
                points.Add(kv.Key);
            }
            points.Sort(CompareCalibrationPoints);
            selectedPoint = points.Count > 0 ? 0 : -1;
            calFirstRow = 0;
            tableScrollOffset = 0f;
            CancelTableEdit();
        }

        internal void SaveAutoCalBackupFromCurrent()
        {
            if (device == null) return;
            // Prefer the board's real saved baseline over a partially edited draft.
            List<CalibrationPoint> source = new List<CalibrationPoint>();
            if (calBaseline.Count >= 2)
            {
                foreach (CalibrationPoint origin in calBaseline.Values)
                    source.Add(new CalibrationPoint(origin.Position, origin.Raw));
            }
            else
            {
                List<CalibrationPoint> eff = EffectivePoints();
                for (int i = 0; i < eff.Count; i++)
                    source.Add(new CalibrationPoint(eff[i].Position, eff[i].Raw));
            }
            source.Sort(CompareCalibrationPoints);
            if (source.Count < 2) return;
            // Never overwrite an existing multi-point backup (>2 points) with a 2-endpoint-only table!
            if (HasAutoCalBackup && autoCalBackupPoints.Count > 2 && source.Count <= 2) return;
            autoCalBackupPoints.Clear();
            for (int i = 0; i < source.Count; i++)
                autoCalBackupPoints.Add(source[i]);
            autoCalBackupSpanUm = device.Span;
            autoCalBackupTimeText = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            PersistAutoCalBackup();
        }

        internal void RestoreAutoCalBackup()
        {
            if (!canEditPoints || (!HasCalibrationChanges && !HasAutoCalBackup))
            {
                Feedback("当前没有可恢复的原标定表。", true);
                return;
            }
            // If unsaved draft exists and the board still holds a richer (>2) table, restore directly from board baseline in 1 click.
            if (HasCalibrationChanges && calBaseline.Count > 2 &&
                (!HasAutoCalBackup || calBaseline.Count >= autoCalBackupPoints.Count))
            {
                RestoreFromBoardBaseline();
                Feedback("已一键恢复控制板原有的 " + points.Count + " 个标定点。", false);
                UpdateControls();
                RequestFrame();
                return;
            }
            if (!HasAutoCalBackup)
            {
                RestoreFromBoardBaseline();
                Feedback("已一键恢复控制板原有的 " + points.Count + " 个标定点。", false);
                UpdateControls();
                RequestFrame();
                return;
            }
            CancelTableEdit();
            calSoftDeleted.Clear();
            points.Clear();
            // Re-attach original calBaseline object references when matching so unchanged board points stay clean
            List<CalibrationPoint> usedBaseline = new List<CalibrationPoint>();
            for (int i = 0; i < autoCalBackupPoints.Count; i++)
            {
                CalibrationPoint bp = autoCalBackupPoints[i];
                CalibrationPoint matched = null;
                foreach (KeyValuePair<CalibrationPoint, CalibrationPoint> kv in calBaseline)
                {
                    if (!usedBaseline.Contains(kv.Key) && kv.Value.Position == bp.Position)
                    {
                        matched = kv.Key;
                        usedBaseline.Add(matched);
                        break;
                    }
                }
                if (matched != null)
                {
                    matched.Position = bp.Position;
                    matched.Raw = bp.Raw;
                    points.Add(matched);
                }
                else
                {
                    points.Add(new CalibrationPoint(bp.Position, bp.Raw));
                }
            }
            points.Sort(CompareCalibrationPoints);
            selectedPoint = points.Count > 0 ? 0 : -1;
            calFirstRow = 0;
            tableScrollOffset = 0f;
            Feedback("已一键恢复原标定表（" + points.Count + " 个标定点" +
                (String.IsNullOrEmpty(autoCalBackupTimeText) ? "" : ("，备份于 " + autoCalBackupTimeText)) + "）" +
                (HasCalibrationChanges ? "；请点击“保存到控制板”写回控制板。" : "，与控制板当前数据一致。"), false);
            UpdateControls();
            RequestFrame();
        }

        private string lastCalibrationFileDir = null;

        private string ResolveDefaultCalibrationFileDir()
        {
            if (!String.IsNullOrEmpty(lastCalibrationFileDir) && Directory.Exists(lastCalibrationFileDir))
                return lastCalibrationFileDir;
            try
            {
                string backupPath = ResolveAutoCalBackupPath();
                if (!String.IsNullOrEmpty(backupPath))
                {
                    string dir = Path.GetDirectoryName(backupPath);
                    if (!String.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
                }
            }
            catch { }
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!String.IsNullOrEmpty(desktop) && Directory.Exists(desktop)) return desktop;
            }
            catch { }
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        internal bool ExportCalibrationTable()
        {
            if (activeField == "tableCell") CommitCalibrationEdit();
            List<CalibrationPoint> effective = EffectivePoints();
            if (effective.Count < 2)
            {
                Feedback("当前标定表有效点位不足 2 个，无法导出。", true);
                return false;
            }
            string defaultName = "StrokeLink_Cal_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".txt";
            bool cancelled;
            string targetPath = PickCalibrationExportFile(defaultName, ResolveDefaultCalibrationFileDir(), out cancelled);
            if (cancelled || String.IsNullOrWhiteSpace(targetPath)) return false;
            return ExportCalibrationTableToFile(targetPath);
        }

        internal bool ExportCalibrationTableToFile(string path)
        {
            if (String.IsNullOrWhiteSpace(path))
            {
                Feedback("导出路径无效。", true);
                return false;
            }
            if (activeField == "tableCell") CommitCalibrationEdit();
            List<CalibrationPoint> effective = EffectivePoints();
            effective.Sort(CompareCalibrationPoints);
            if (effective.Count < 2)
            {
                Feedback("当前标定表有效点位不足 2 个，无法导出。", true);
                return false;
            }
            int spanUm = device != null && device.Span >= 1000
                ? device.Span
                : effective[effective.Count - 1].Position;
            string timeText = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            bool isCsv = path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!String.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                StringBuilder sb = new StringBuilder();
                if (isCsv)
                {
                    sb.AppendLine("# StrokeLink Calibration Table");
                    sb.AppendLine("# SPAN=" + spanUm.ToString(CultureInfo.InvariantCulture));
                    sb.AppendLine("# TIME=" + timeText);
                    sb.AppendLine("Position_mm,Raw_ADC");
                    for (int i = 0; i < effective.Count; i++)
                    {
                        string mmText = Distance.Exact(Distance.Mm(effective[i].Position));
                        sb.AppendLine(mmText + "," + effective[i].Raw.ToString(CultureInfo.InvariantCulture));
                    }
                }
                else
                {
                    sb.AppendLine("SPAN=" + spanUm.ToString(CultureInfo.InvariantCulture));
                    sb.AppendLine("TIME=" + timeText);
                    for (int i = 0; i < effective.Count; i++)
                    {
                        sb.AppendLine(effective[i].Position.ToString(CultureInfo.InvariantCulture) + "," +
                            effective[i].Raw.ToString(CultureInfo.InvariantCulture));
                    }
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                if (!String.IsNullOrEmpty(dir)) lastCalibrationFileDir = dir;
                Feedback("已导出 " + effective.Count + " 个标定点到 " + Path.GetFileName(path) + "。", false);
                return true;
            }
            catch (Exception ex)
            {
                Feedback("导出标定表失败：" + ex.Message, true);
                return false;
            }
        }

        internal static bool ParseCalibrationFileContent(string content, int fallbackSpanUm, out int parsedSpanUm, out List<CalibrationPoint> parsedPoints, out string error)
        {
            parsedSpanUm = fallbackSpanUm;
            parsedPoints = new List<CalibrationPoint>();
            error = null;
            if (String.IsNullOrWhiteSpace(content))
            {
                error = "文件内容为空。";
                return false;
            }
            string[] lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int fileSpan = 0;
            bool headerIndicatesMm = false;
            bool anyDecimalPos = false;
            decimal maxPosVal = 0m;
            List<decimal> rawPosVals = new List<decimal>();
            List<int> rawAdcVals = new List<int>();

            for (int i = 0; i < lines.Length; i++)
            {
                string line = (lines[i] ?? "").Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#", StringComparison.Ordinal))
                {
                    string comment = line.Substring(1).Trim();
                    if (comment.StartsWith("SPAN=", StringComparison.OrdinalIgnoreCase))
                        Int32.TryParse(comment.Substring(5).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out fileSpan);
                    continue;
                }
                if (line.StartsWith("SPAN=", StringComparison.OrdinalIgnoreCase))
                {
                    Int32.TryParse(line.Substring(5).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out fileSpan);
                    continue;
                }
                if (line.StartsWith("TIME=", StringComparison.OrdinalIgnoreCase))
                    continue;

                string[] parts = line.Split(new char[] { ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                    parts = line.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;

                string pStr = parts[0].Trim();
                string aStr = parts[1].Trim();
                decimal pDec;
                int adc;
                if (!Decimal.TryParse(pStr, NumberStyles.Float, CultureInfo.InvariantCulture, out pDec) ||
                    !Int32.TryParse(aStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out adc))
                {
                    if (pStr.IndexOf("mm", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        pStr.IndexOf("位置", StringComparison.Ordinal) >= 0 ||
                        pStr.IndexOf("pos", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (pStr.IndexOf("um", StringComparison.OrdinalIgnoreCase) < 0)
                            headerIndicatesMm = true;
                    }
                    continue;
                }
                if (pStr.IndexOf('.') >= 0) anyDecimalPos = true;
                if (pDec > maxPosVal) maxPosVal = pDec;
                rawPosVals.Add(pDec);
                rawAdcVals.Add(adc);
            }

            if (rawPosVals.Count < 2)
            {
                error = "未在文件中识别到至少 2 个有效标定点（支持 TXT/CSV 两列格式）。";
                return false;
            }
            if (fileSpan >= 1000) parsedSpanUm = fileSpan;
            bool treatAsMm = headerIndicatesMm || anyDecimalPos || (maxPosVal > 0m && maxPosVal <= 500m);
            for (int i = 0; i < rawPosVals.Count; i++)
            {
                int posUm = treatAsMm
                    ? (int)Math.Round(rawPosVals[i] * 1000m, MidpointRounding.AwayFromZero)
                    : (int)Math.Round(rawPosVals[i], MidpointRounding.AwayFromZero);
                parsedPoints.Add(new CalibrationPoint(posUm, rawAdcVals[i]));
            }
            parsedPoints.Sort(CompareCalibrationPoints);
            return true;
        }

        internal bool ImportCalibrationTable()
        {
            if (!canEditPoints || AutoCalActive || confirmationActive)
            {
                Feedback("请确保设备已连接且处于待机状态后再导入标定表。", true);
                return false;
            }
            bool cancelled;
            string sourcePath = PickCalibrationImportFile(ResolveDefaultCalibrationFileDir(), out cancelled);
            if (cancelled || String.IsNullOrWhiteSpace(sourcePath)) return false;
            return ImportCalibrationTableFromFile(sourcePath);
        }

        internal bool ImportCalibrationTableFromFile(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                Feedback("找不到要导入的标定文件。", true);
                return false;
            }
            if (!canEditPoints || AutoCalActive || confirmationActive)
            {
                Feedback("请确保设备已连接且处于待机状态后再导入标定表。", true);
                return false;
            }
            string content;
            try
            {
                content = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Feedback("读取标定文件失败：" + ex.Message, true);
                return false;
            }

            int parsedSpanUm;
            List<CalibrationPoint> imported;
            string parseErr;
            if (!ParseCalibrationFileContent(content, device != null ? device.Span : 0, out parsedSpanUm, out imported, out parseErr))
            {
                Feedback("导入失败：" + parseErr, true);
                return false;
            }

            // Protect existing calibration table in backup before replacing.
            SaveAutoCalBackupFromCurrent();
            CancelTableEdit();

            // Snapshot current editor state so validation failure rolls back cleanly.
            List<CalibrationPoint> prevPoints = new List<CalibrationPoint>(points.Count);
            Dictionary<CalibrationPoint, int> prevPos = new Dictionary<CalibrationPoint, int>();
            Dictionary<CalibrationPoint, int> prevRaw = new Dictionary<CalibrationPoint, int>();
            for (int i = 0; i < points.Count; i++)
            {
                prevPoints.Add(points[i]);
                prevPos[points[i]] = points[i].Position;
                prevRaw[points[i]] = points[i].Raw;
            }
            HashSet<CalibrationPoint> prevSoftDeleted = new HashSet<CalibrationPoint>(calSoftDeleted);

            calSoftDeleted.Clear();
            points.Clear();
            List<CalibrationPoint> usedBaseline = new List<CalibrationPoint>();
            for (int i = 0; i < imported.Count; i++)
            {
                CalibrationPoint ip = imported[i];
                CalibrationPoint matched = null;
                foreach (KeyValuePair<CalibrationPoint, CalibrationPoint> kv in calBaseline)
                {
                    if (!usedBaseline.Contains(kv.Key) && kv.Value.Position == ip.Position)
                    {
                        matched = kv.Key;
                        usedBaseline.Add(matched);
                        break;
                    }
                }
                if (matched != null)
                {
                    matched.Position = ip.Position;
                    matched.Raw = ip.Raw;
                    points.Add(matched);
                }
                else
                {
                    points.Add(new CalibrationPoint(ip.Position, ip.Raw));
                }
            }
            points.Sort(CompareCalibrationPoints);

            string valErr;
            int conflictUm;
            if (!TryValidateEffectiveCalibration(out valErr, out conflictUm))
            {
                // Roll back cleanly to pre-import table
                points.Clear();
                for (int i = 0; i < prevPoints.Count; i++)
                {
                    CalibrationPoint oldPt = prevPoints[i];
                    oldPt.Position = prevPos[oldPt];
                    oldPt.Raw = prevRaw[oldPt];
                    points.Add(oldPt);
                }
                calSoftDeleted.Clear();
                foreach (CalibrationPoint sd in prevSoftDeleted) calSoftDeleted.Add(sd);
                Feedback("导入失败：" + valErr, true);
                UpdateControls();
                RequestFrame();
                return false;
            }

            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!String.IsNullOrEmpty(dir)) lastCalibrationFileDir = dir;
            }
            catch { }

            selectedPoint = points.Count > 0 ? 0 : -1;
            calFirstRow = 0;
            tableScrollOffset = 0f;
            Feedback("已导入 " + points.Count + " 个标定点（" + Path.GetFileName(path) + "）" +
                (HasCalibrationChanges ? "；请点击“保存到控制板”写入控制板。" : "，与控制板当前数据一致。"), false);
            UpdateControls();
            RequestFrame();
            return true;
        }

        internal void StartOrStopAutoCalibration()
        {
            if (AutoCalActive)
            {
                AbortAutoCalibration("已手动停止一键校准，原有标定表保持不变。", false);
                return;
            }
            if (!Fresh || device == null || device.Fault != "NONE" || Busy || !Idle || jogCommand != null || confirmationActive)
            {
                Feedback("请确保设备空闲、无故障且已连接后再启动一键校准。", true);
                return;
            }
            CalibrationPoint pMin = PointAt(0);
            CalibrationPoint pMax = PointAt(device.Span);
            if (pMin == null || pMax == null || IsCalibrationRowSoftDeleted(pMin) || IsCalibrationRowSoftDeleted(pMax))
            {
                Feedback("请先标定缩回端 (0.00 mm) 与伸出端 (" + Mm(Distance.Mm(device.Span)) + " mm) 两个首尾端点。", true);
                return;
            }
            if (device.Mask != 3 || HasEndpointDraftChanges())
            {
                Feedback("请先点击底部“保存到控制板”写入首尾端点，再执行一键校准。", true);
                return;
            }

            CancelField();
            SaveAutoCalBackupFromCurrent();
            ResetAutoCalibrationState();
            autoCalSpanUm = device.Span;
            autoCalAdcMin = pMin.Raw;
            autoCalAdcMax = pMax.Raw;
            autoCalStageStartedUtc = DateTime.UtcNow;

            if (device.PositionValid && device.Position <= 500)
            {
                autoCalStage = AutoCalStage.PauseBeforePass;
                autoCalPauseUntilUtc = DateTime.UtcNow.AddMilliseconds(350);
                Feedback("一键校准已启动：准备进行 2 往返（4 趟）匀速双向扫描…", false);
            }
            else
            {
                autoCalStage = AutoCalStage.PrepRetract;
                autoCalSawMotion = false;
                jogCommand = "JOG RETRACT";
                WriteCommand(jogCommand, true);
                jogTimer.Start();
                Feedback("一键校准已启动：正在归位至缩回端 (0.00 mm)…", false);
            }
            UpdateControls();
            RequestFrame();
        }

        private void AbortAutoCalibration(string reason, bool isError)
        {
            ResetAutoCalibrationState();
            jogTimer.Stop();
            jogCommand = null;
            jogSawActiveState = false;
            if (Connected) WriteCommand("STOP", true);
            Feedback(reason, isError);
            UpdateControls();
            RequestFrame();
        }

        private void TickAutoCalibration(Telemetry next)
        {
            if (next.Fault != "NONE" || !next.PositionValid)
            {
                AbortAutoCalibration("检测到保护故障或位置反馈异常，已安全中止一键校准。", true);
                return;
            }
            DateTime now = DateTime.UtcNow;
            if ((now - autoCalStageStartedUtc).TotalSeconds > 45.0)
            {
                AbortAutoCalibration("一键校准单程超时，已停止驱动并保留原标定表。", true);
                return;
            }

            if (autoCalStage == AutoCalStage.PrepRetract)
            {
                if (next.State == "JOG_RET") autoCalSawMotion = true;
                bool reachedStart = (autoCalSawMotion && next.State == "IDLE") || next.Position <= 400;
                if (reachedStart)
                {
                    jogTimer.Stop(); jogCommand = null; WriteCommand("STOP", false);
                    autoCalStage = AutoCalStage.PauseBeforePass;
                    autoCalStageStartedUtc = now;
                    autoCalPauseUntilUtc = now.AddMilliseconds(450);
                    Feedback("已到达缩回端，正在稳定后开始第 1/4 趟扫描…", false);
                    RequestFrame();
                }
                return;
            }

            if (autoCalStage == AutoCalStage.PauseBeforePass)
            {
                if (now >= autoCalPauseUntilUtc)
                {
                    bool isExtend = (autoCalPassIndex % 2) == 0;
                    autoCalStage = isExtend ? AutoCalStage.SweepExtend : AutoCalStage.SweepRetract;
                    autoCalStageStartedUtc = now;
                    autoCalSawMotion = false;
                    autoCalCurrentSamples = new List<AutoCalSample>();
                    autoCalCurrentSamples.Add(new AutoCalSample { TimeMs = 0.0, RawAdc = next.Raw });
                    jogCommand = isExtend ? "JOG EXTEND" : "JOG RETRACT";
                    WriteCommand(jogCommand, true);
                    jogTimer.Start();
                    Feedback("一键校准进行中：第 " + (autoCalPassIndex + 1) + "/" + AutoCalTotalPasses + " 趟（" + (isExtend ? "匀速伸出" : "匀速缩回") + "）…", false);
                    RequestFrame();
                }
                return;
            }

            if (autoCalStage == AutoCalStage.SweepExtend || autoCalStage == AutoCalStage.SweepRetract)
            {
                bool isExtend = autoCalStage == AutoCalStage.SweepExtend;
                double elapsedMs = (now - autoCalStageStartedUtc).TotalMilliseconds;
                autoCalCurrentSamples.Add(new AutoCalSample { TimeMs = elapsedMs, RawAdc = next.Raw });
                if (isExtend && next.State == "JOG_EXT") autoCalSawMotion = true;
                if (!isExtend && next.State == "JOG_RET") autoCalSawMotion = true;

                bool arrived = (autoCalSawMotion && next.State == "IDLE") ||
                               (isExtend && next.Position >= autoCalSpanUm - 350 && elapsedMs > 300.0) ||
                               (!isExtend && next.Position <= 350 && elapsedMs > 300.0);
                if (arrived)
                {
                    jogTimer.Stop(); jogCommand = null; WriteCommand("STOP", false);
                    if (isExtend) autoCalExtendPasses.Add(autoCalCurrentSamples);
                    else autoCalRetractPasses.Add(autoCalCurrentSamples);
                    autoCalPassIndex++;
                    if (autoCalPassIndex < AutoCalTotalPasses)
                    {
                        autoCalStage = AutoCalStage.PauseBeforePass;
                        autoCalStageStartedUtc = now;
                        autoCalPauseUntilUtc = now.AddMilliseconds(450);
                        Feedback("已完成第 " + autoCalPassIndex + "/" + AutoCalTotalPasses + " 趟，稳态停顿后换向…", false);
                        RequestFrame();
                    }
                    else
                    {
                        CompleteAutoCalibration();
                    }
                }
            }
        }

        private void CompleteAutoCalibration()
        {
            AutoCalResult result = AutoCalibrationBuilder.BuildTable(
                autoCalSpanUm, autoCalAdcMin, autoCalAdcMax,
                autoCalExtendPasses, autoCalRetractPasses, 1000);
            ResetAutoCalibrationState();
            if (result == null || result.Points == null || result.Points.Count < 3)
            {
                Feedback("一键校准采样不足，未能生成有效标定表；原有标定表保持不变。", true);
                UpdateControls();
                RequestFrame();
                return;
            }
            // Keep existing board endpoint object references so endpoints stay anchored in calBaseline
            CalibrationPoint existingMin = PointAt(0);
            CalibrationPoint existingMax = PointAt(autoCalSpanUm);
            calSoftDeleted.Clear();
            points.Clear();
            for (int i = 0; i < result.Points.Count; i++)
            {
                CalibrationPoint rp = result.Points[i];
                if (i == 0 && existingMin != null && existingMin.Position == 0)
                {
                    existingMin.Raw = rp.Raw;
                    points.Add(existingMin);
                }
                else if (i == result.Points.Count - 1 && existingMax != null && existingMax.Position == autoCalSpanUm)
                {
                    existingMax.Raw = rp.Raw;
                    points.Add(existingMax);
                }
                else
                {
                    points.Add(rp);
                }
            }
            selectedPoint = 0;
            calFirstRow = 0;
            tableScrollOffset = 0f;
            Feedback(
                "一键校准完成（" + result.ExtendPassCount + "伸/" + result.RetractPassCount + "缩融合，按 1.00 mm 生成 " +
                result.Points.Count + " 点，已自动备份原标定表）；满意请点“保存到控制板”，否则可点上方“恢复原标定”一键还原。", false);
            UpdateControls();
            RequestFrame();
        }

        private void BeginJog(string command)
        {
            if (jogLocked) { UnlockJog(); return; }
            if (!Idle || Busy || device.Fault != "NONE" || device.Status == "ADC_ERROR" || jogCommand != null || confirmationActive) return;
            lastKnownTargetUm = -1;
            jogSawActiveState = false;
            jogCommand = command; WriteCommand(command, true);
            if (jogCommand != null) jogTimer.Start(); UpdateControls();
        }
        private void StopJog()
        {
            jogTimer.Stop();
            jogSawActiveState = false;
            if (jogLocked)
            {
                string lid = jogCommand == "JOG EXTEND" ? "jogExtend" : "jogRetract";
                jogLocked = false;
                jogDraggingId = "";
                jogSlideProgress = 0f;
                StartJogLockAnimation(lid, "unlock");
            }
            if (jogCommand == null) return;
            jogCommand = null;
            WriteCommand("STOP", true);
            UpdateControls();
        }
        internal void EmergencyStop()
        {
            jogSawActiveState = false;
            if (jogLocked)
            {
                string lid = jogCommand == "JOG EXTEND" ? "jogExtend" : "jogRetract";
                jogLocked = false;
                jogHeld = false;
                jogDraggingId = "";
                jogSlideProgress = 0f;
                StartJogLockAnimation(lid, "unlock");
            }
            bool wasAutoCal = AutoCalActive;
            ResetAutoCalibrationState();
            jogTimer.Stop(); jogCommand = null; moveAckPending = false; lastKnownTargetUm = -1; CancelCommands(); ClosePopup();
            bool sent = Connected && WriteCommand("STOP", true);
            if (activeMotionRun != null && !activeMotionRun.Completed && !activeMotionRun.SawFirmwareTrace)
                FinalizeActiveMotionRun("STOPPED", -1);
            FinishConfirmation(DialogResult.Cancel);
            CancelField();
            if (wasAutoCal) Feedback("已中止一键校准并停止驱动，原有标定表保持不变。", false);
            else if (sent) Feedback("停止请求已发出，等待控制板确认。", false);
            UpdateControls();
        }
        private void ClearFaultNow()
        {
            if (!Connected || clearFaultPending || clearFaultFadeActive) return;
            FinishConfirmation(DialogResult.Cancel);
            ResetAutoCalibrationState(); jogTimer.Stop(); jogCommand = null; moveAckPending = false; CancelCommands();
            clearFaultPending = true; clearFaultAt = DateTime.UtcNow;
            clearFaultSawFaultTelemetryAfterRequest = false;
            clearFaultHidden = false; clearFaultFadeActive = false; clearFaultAlpha = 1f; clearFaultOffsetX = 0f;
            WriteCommand("STOP", true);
            if (WriteCommand("CLEAR_FAULT", true))
                Feedback(device != null && device.Fault != "NONE"
                    ? "已请求清除保护故障，等待控制板确认。"
                    : "已发送清除故障请求；若没有锁存故障，控制板会保持停止并确认。", false);
            else
            { clearFaultPending = false; clearFaultSawFaultTelemetryAfterRequest = false; }
            UpdateControls();
        }
        private void PollSerial(object sender, EventArgs e)
        {
            if (demo) DemoTick();
            // 真实串口由 DataReceived 后台线程按环形字节流拼包，再 BeginInvoke 回 UI 线程解析；
            // 这里只负责超时/重试状态机与界面刷新，绝不按单次读事件截断多点标定帧。
            CheckTimeouts();
            PumpBoardCalibrationRead();
            UpdateControls();
        }
        private void OnSerialDataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            SerialPort sp = sender as SerialPort;
            if (sp == null) return;
            int session;
            lock (serialRxLock)
            {
                if (!ReferenceEquals(sp, serial)) return;
                session = serialSession;
            }
            try
            {
                List<string> lines = new List<string>();
                byte[] chunk = new byte[2048];
                int guard = 0;
                while (sp.IsOpen && guard++ < 16)
                {
                    int available = sp.BytesToRead;
                    if (available <= 0) break;
                    int read = sp.Read(chunk, 0, Math.Min(chunk.Length, available));
                    if (read <= 0) break;
                    lock (serialRxLock)
                    {
                        if (!ReferenceEquals(sp, serial) || session != serialSession) return;
                        serialRing.Append(chunk, 0, read);
                        string line;
                        while (serialRing.TryReadLine(out line))
                        {
                            if (line != null) lines.Add(line);
                        }
                    }
                    if (available <= chunk.Length) break;
                }
                for (int i = 0; i < lines.Count; i++) DispatchSerialLine(lines[i], session);
            }
            catch (TimeoutException) { }
            catch (InvalidOperationException) { }
            catch (System.IO.IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        // 后台线程只拼包，完整帧通过 BeginInvoke 封送回 UI 主线程后再解析并更新渲染集合。
        private void DispatchSerialLine(string line, int session)
        {
            if (IsDisposed) return;
            Action deliver = delegate { HandleSerialLineOnUi(line, session); };
            if (TestUiPost != null) { TestUiPost(deliver); return; }
            if (InvokeRequired)
            {
                try { BeginInvoke((MethodInvoker)delegate { deliver(); }); }
                catch (InvalidOperationException) { }
                return;
            }
            deliver();
        }
        private void HandleSerialLineOnUi(string line, int session)
        {
            if (session != serialSession) return;
            if (line.Length > 0 && serial != null && serial.IsOpen) RecordWire(true, line);
            HandleLine(line);
        }
        internal void ProcessSerialInput(string incoming)
        {
            if (String.IsNullOrEmpty(incoming)) return;
            byte[] bytes = Encoding.UTF8.GetBytes(incoming);
            List<string> lines = new List<string>();
            lock (serialRxLock)
            {
                serialRing.Append(bytes, 0, bytes.Length);
                string line;
                while (serialRing.TryReadLine(out line))
                {
                    if (line != null) lines.Add(line);
                }
            }
            for (int i = 0; i < lines.Count; i++) HandleSerialLineOnUi(lines[i], serialSession);
        }
        // 供单元测试模拟 DataReceived 后台分片：完整拼包后经 DispatchSerialLine（生产路径 BeginInvoke / 测试队列）封送 UI。
        internal void ProcessSerialChunkForTest(string chunk)
        {
            if (String.IsNullOrEmpty(chunk)) return;
            int session;
            lock (serialRxLock) { session = serialSession; }
            byte[] bytes = Encoding.UTF8.GetBytes(chunk);
            List<string> lines = new List<string>();
            lock (serialRxLock)
            {
                serialRing.Append(bytes, 0, bytes.Length);
                string line;
                while (serialRing.TryReadLine(out line))
                {
                    if (line != null) lines.Add(line);
                }
            }
            for (int i = 0; i < lines.Count; i++) DispatchSerialLine(lines[i], session);
        }
        // 串口握手/BOOT 后安排延迟 100ms 的首读，避开 DTR/RTS 抖动与上电首波遥测洪峰。
        private void ArmBoardCalibrationRead(double delayMs)
        {
            if (HasCalibrationChanges) { needList = false; calListAutoReadActive = false; return; }
            needList = true;
            calListAwaitingList = false;
            calListAutoReadActive = true;
            calListRetryCount = 0;
            DateTime due = DateTime.UtcNow.AddMilliseconds(delayMs);
            calListNextSendAt = due;
            calListCooldownUntil = due;
        }
        private void StopCalibrationListAutoRead()
        {
            needList = false;
            calListAwaitingList = false;
            calListAutoReadActive = false;
            calListRetryCount = 0;
        }
        private void SendCalibrationListRequest(int retryIndex)
        {
            DateTime now = DateTime.UtcNow;
            commandQueue.Clear();
            operation = "读取标定表";
            pending = new PendingCommand("CAL_LIST", "CAL_LIST");
            pendingAt = now;
            listReceived = false;
            calListSentAt = now;
            calListAwaitingList = true;
            calListAutoReadActive = true;
            calListCooldownUntil = now.AddMilliseconds(CalListRetryIntervalMs);
            Feedback(retryIndex <= 0 ? "读取标定表：等待控制板确认…"
                : "读取标定表：350 ms 未收到完整回复，正在自动重试（" + retryIndex + "/" + CalListMaxRetries + "）…", false);
            WriteCommand("CAL_LIST", true);
            UpdateControls();
        }
        // 读取标定表状态机：首读延迟到期发送；已发送后 350ms 未收到完整回复自动重试，最多 4 次。
        private void PumpBoardCalibrationRead()
        {
            if (demo || !Connected) return;
            DateTime now = DateTime.UtcNow;
            if (needList)
            {
                if (HasCalibrationChanges) { needList = false; calListAutoReadActive = false; return; }
                if (now < calListNextSendAt || !Idle || Busy) return;
                needList = false;
                SendCalibrationListRequest(0);
                return;
            }
            if (!calListAwaitingList) return;
            if (HasCalibrationChanges || listReceived) { StopCalibrationListAutoRead(); return; }
            if ((now - calListSentAt).TotalMilliseconds < CalListRetryIntervalMs) return;
            if (calListRetryCount < CalListMaxRetries)
            {
                calListRetryCount++;
                SendCalibrationListRequest(calListRetryCount);
                return;
            }
            StopCalibrationListAutoRead();
            CancelCommands();
            calListCooldownUntil = now.AddMilliseconds(CalListSelfHealCooldownMs);
            Feedback("读取标定表超时（已重试 " + CalListMaxRetries + " 次），请检查串口连接后重新连接。", true);
            UpdateControls();
        }
        // 遥测自愈：控制板明确报告已有有效标定/位置反馈有效，但上位机板上标定快照为空且不在冷却期时，自动补发一次读取请求。
        private void MaybeSelfHealBoardCalibration(Telemetry next)
        {
            if (demo || next == null) return;
            bool boardHasValidCalibration = next.PositionValid || next.Mask == 3 || (next.Count >= 2 && next.Mask != 0);
            if (!boardHasValidCalibration) return;
            if (boardPoints.Count != 0) return;
            if (HasCalibrationChanges) return;
            if (needList || calListAwaitingList || Busy) return;
            DateTime now = DateTime.UtcNow;
            if (now < calListCooldownUntil) return;
            needList = true;
            calListRetryCount = 0;
            calListNextSendAt = now;
            calListCooldownUntil = now;
            calListAutoReadActive = true;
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
                clearFaultPending = false; clearFaultSawFaultTelemetryAfterRequest = false;
                Feedback("清除故障未收到控制板确认；检查串口后可重试。", true);
            }
            if (pending != null && (DateTime.UtcNow - pendingAt).TotalMilliseconds > 1800)
            {
                string text = pending.Text;
                string timedOutOp = operation;
                string timeoutMsg = "未收到确认：" + text + (timedOutOp == "保存标定到控制板" ? "；本地标定修改仍保留，可修正后重试。" : "。后续命令已取消，请检查通信后重试。");
                if (timedOutOp == "保存标定到控制板" && TryBeginCalibrationRamRollback(timeoutMsg))
                {
                    UpdateControls();
                    return;
                }
                CancelCommands();
                Feedback(timeoutMsg, true);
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
                if (next.Target >= 0 && next.Target <= next.Span)
                    lastKnownTargetUm = next.Target;
                if (next.Fault != "NONE")
                {
                    if (jogLocked || jogCommand != null || jogHeld)
                    {
                        string lid = jogCommand == "JOG EXTEND" ? "jogExtend" : "jogRetract";
                        bool wasLocked = jogLocked;
                        jogTimer.Stop(); jogCommand = null; jogHeld = false; jogLocked = false; jogSawActiveState = false;
                        jogDraggingId = ""; jogSlideProgress = 0f;
                        if (wasLocked) StartJogLockAnimation(lid, "unlock");
                    }
                    if (lastFaultCode != next.Fault)
                    {
                        moveAckPending = false;
                        Feedback("保护停机（" + FaultShortName(next.Fault) + "）：" + Explain(next.Fault), true);
                    }
                    if (clearFaultFadeActive || clearFaultHidden)
                    {
                        // 应答清除后若下位机仍反馈硬件故障：中止渐隐，按钮恢复显示并在状态栏提示。
                        clearFaultFadeActive = false; clearFaultHidden = false; clearFaultAlpha = 1f; clearFaultOffsetX = 0f;
                        Feedback("下位机反馈硬件故障仍未解除，请检查原因后重试。", true);
                    }
                }
                else
                {
                    if (clearFaultPending) clearFaultSawFaultTelemetryAfterRequest = false;
                    if (jogLocked)
                    {
                        if (next.State == "JOG_EXT" || next.State == "JOG_RET")
                        {
                            jogSawActiveState = true;
                        }
                        else if (jogSawActiveState && next.State == "IDLE")
                        {
                            string lid = jogCommand == "JOG EXTEND" ? "jogExtend" : "jogRetract";
                            jogTimer.Stop(); jogCommand = null; jogHeld = false; jogLocked = false; jogSawActiveState = false;
                            jogDraggingId = ""; jogSlideProgress = 0f;
                            StartJogLockAnimation(lid, "unlock");
                            Feedback("已到达点动限位，连续点动已自动解除。", false);
                        }
                    }
                }
                lastFaultCode = next.Fault;
                if (AutoCalActive) TickAutoCalibration(next);
                if (moveAckPending && (next.State == "MOVE" || next.State == "SETTLE"))
                { moveAckPending = false; Feedback("控制板已进入目标运动流程，正在根据位置反馈闭环控制。", false); }
                if (!syncedSettings)
                {
                    syncedSettings = true; spanBox.Text = Distance.Exact(Distance.Mm(next.Span)); speedBox.Text = next.Speed.ToString(CultureInfo.InvariantCulture);
                    nearDistanceBox.Text = Distance.Exact(Distance.Mm(next.NearTargetUm)); nearPwmBox.Text = next.NearTargetDuty.ToString(CultureInfo.InvariantCulture);
                    toleranceBox.Text = Distance.Exact(Distance.Mm(next.Tolerance)); limitBox.Text = next.Limit.ToString(CultureInfo.InvariantCulture);
                    startupDelayBox.Text = next.StartupDelayMs.ToString(CultureInfo.InvariantCulture);
                    overCurrentConfirmBox.Text = next.OverCurrentConfirmMs.ToString(CultureInfo.InvariantCulture);
                    invertChecked = next.Invert == 1;
                }
                int effectiveTarget = EffectiveTargetUm(next);
                positionValueText = next.PositionValid ? Mm(Distance.Mm(next.Position)) : "—";
                targetStatText = effectiveTarget >= 0 ? Mm(Distance.Mm(effectiveTarget)) + " mm" : "— mm";
                errorStatText = (effectiveTarget >= 0 && next.PositionValid ? Distance.Mm(effectiveTarget - next.Position).ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) : "—") + " mm";
                rawStatText = next.Raw >= 0 ? next.Raw.ToString(CultureInfo.InvariantCulture) : "—";
                currentStatText = next.Current + " mA";
                stateText = StateText(next);
                // 位置反馈正常时完全隐藏该标签；仅在反馈无效/异常时显示警示胶囊。
                feedbackQualityText = next.PositionValid ? "" : "位置反馈无效";
                string status = next.Fault != "NONE" ? Explain(next.Fault) : StatusText(next.Status);
                if (next.Fault == "NONE" && next.PositionValid && next.State == "SETTLE")
                    status = "驱动已暂停；复核位置，必要时自动纠偏。";
                else if (next.Fault == "NONE" && next.PositionValid && (next.State == "JOG_EXT" || next.State == "JOG_RET"))
                    status = "";
                if ((next.State == "JOG_EXT" || next.State == "JOG_RET") && !next.PositionValid) status = "退化点动：位置不可用，保留电流保护。";
                else if (next.Status == "SENSOR_INVALID") status = "位置反馈无效";
                if (status == "位置反馈有效") status = "";
                statusText = status;
                savedText = next.Dirty == 1 ? "未保存" : "已保存";
                gaugePosition = Distance.Mm(next.Position); gaugeTarget = effectiveTarget < 0 ? -1m : Distance.Mm(effectiveTarget);
                gaugeSpan = Distance.Mm(next.Span); gaugeValid = next.PositionValid;
                PushSpark(next.PositionValid ? (float)(Distance.Mm(next.Position)) : Single.NaN, next.Current, next.PositionValid, (float)Distance.Mm(next.Span), Math.Max(1, next.Limit));
                RecordMotionTelemetry(next);
                MaybeSelfHealBoardCalibration(next);
                UpdateControls(); return;
            }
            if (line.StartsWith("C,", StringComparison.Ordinal))
            {
                if (protocolMismatch) return;
                bool autoRead = operation == "读取标定表";
                if (HasCalibrationChanges && (autoRead || pending == null || pending.Text != "CAL_LIST"))
                {
                    // 存在未保存本地草稿时严禁自动读取覆盖；保存流程由 FinalizeCalibrationSave 清稿后再接管。
                    if (autoRead) StopCalibrationListAutoRead();
                    return;
                }
                List<CalibrationPoint> parsed;
                if (device != null && CalibrationPoint.TryParseList(line, device.Span, device.Capacity, out parsed))
                { listReceived = true; ApplyBoardCalibrationList(parsed); }
                else
                {
                    listReceived = false;
                    Feedback("标定表数据不完整或无效；已保留当前列表，可重新连接后再读。", true);
                    if (!calListAwaitingList) StopCalibrationListAutoRead();
                    UpdateControls();
                }
                return;
            }
            if (line.StartsWith("A,", StringComparison.Ordinal)) { HandleAck(line); return; }
            if (IsOlderFirmwareTelemetry(line) || line.StartsWith("POS_ADC_RAW=", StringComparison.Ordinal) || line.StartsWith("BOOT,SERIAL_TEST", StringComparison.Ordinal))
            { protocolMismatch = true; CancelCommands(); StopJog(); Feedback("固件版本不匹配：需要匹配控制板的三端固件。", true); UpdateControls(); return; }
            if (line.StartsWith("T,", StringComparison.Ordinal))
            {
                device = null; CancelCommands(); jogTimer.Stop(); jogCommand = null;
                if (!demo) WriteCommand("STOP", true);
                Feedback(demo ? "离线模拟数据无效。" : "遥测内容无效，已请求停止；等待有效状态。", true);
                UpdateControls(); return;
            }
            if (line.StartsWith("M,", StringComparison.Ordinal))
            {
                HandleMotionTraceLine(line);
                Log("< " + line);
                return;
            }
            if (line.Length > 0) Log("< " + line);
        }
        private static bool IsOlderFirmwareTelemetry(string line)
        {
            if (!line.StartsWith("T,", StringComparison.Ordinal)) return false;
            string[] fields = line.Split(',');
            return fields.Length == 14 || (fields.Length > 14 && fields[14] != "8");
        }
        private void HandleAck(string line)
        {
            string[] p = line.Split(','); if (p.Length < 3) return; string result = p[1], detail = p[2];
            if (detail != "JOG_EXTEND" && detail != "JOG_RETRACT") Log("< " + line);
            if (detail == "BOOT")
            {
                CancelCommands(); syncedSettings = false; lastKnownTargetUm = -1; lastFaultCode = "NONE"; clearFaultPending = false; clearFaultHidden = false; clearFaultFadeActive = false;
                clearFaultSawFaultTelemetryAfterRequest = false; clearFaultAlpha = 1f; clearFaultOffsetX = 0f; device = null;
                boardPoints.Clear(); boardListSyncedOnce = false; listReceived = false;
                points.Clear(); calBaseline.Clear(); calSoftDeleted.Clear();
                tableScrollOffset = 0f; tableMaxScroll = 0f; calRowRectCache.Clear(); lastCalibrationRowCount = 0;
                RenderPoints(); ArmBoardCalibrationRead(CalListInitialDelayMs);
                Feedback("控制板已重启，正在重新读取。", false); UpdateControls(); return;
            }
            if (result == "ERR")
            {
                string failedOperation = operation;
                bool failedClear = clearFaultPending;
                string priorRollbackNotice = calRollbackErrorNotice;
                moveAckPending = false; clearFaultPending = false; StopJog();
                if (failedOperation == "读取标定表" || calListAwaitingList)
                {
                    StopCalibrationListAutoRead();
                    calListCooldownUntil = DateTime.UtcNow.AddMilliseconds(CalListSelfHealCooldownMs);
                }
                if (failedClear) { clearFaultSawFaultTelemetryAfterRequest = false; clearFaultFadeActive = false; clearFaultHidden = false; clearFaultAlpha = 1f; clearFaultOffsetX = 0f; }
                string errMsg = "控制板拒绝：" + Explain(detail) + (failedOperation == "保存标定到控制板" ? "；本地标定修改仍保留，可修正后重试。" : "");
                if (failedOperation == "保存标定到控制板" && TryBeginCalibrationRamRollback(errMsg))
                {
                    return;
                }
                CancelCommands();
                Feedback(failedOperation == "回滚控制板标定缓存" && !String.IsNullOrEmpty(priorRollbackNotice)
                    ? priorRollbackNotice + "（自动恢复控制板内存标定未完成，请重新连接后重试。）"
                    : errMsg, true);
                UpdateControls(); return;
            }
            if (result != "OK") return;
            if (detail == "READY_3PIN_V8") { ArmBoardCalibrationRead(CalListInitialDelayMs); UpdateControls(); return; }
            if (detail.StartsWith("READY_", StringComparison.Ordinal))
            {
                protocolMismatch = true; StopCalibrationListAutoRead(); CancelCommands(); StopJog();
                Feedback("固件版本不匹配，请升级控制板固件后重连。", true); UpdateControls(); return;
            }
            if (detail == "STOPPED")
            {
                moveAckPending = false;
                if (!clearFaultPending) lastKnownTargetUm = -1;
                Feedback("控制板已确认停止。", false);
            }
            if (detail == "FAULT_CLEARED")
            {
                bool sawFaultTelemetry = clearFaultSawFaultTelemetryAfterRequest;
                clearFaultPending = false;
                clearFaultSawFaultTelemetryAfterRequest = false;
                bool stillFault = device != null && device.Fault != "NONE" && sawFaultTelemetry;
                if (stillFault)
                {
                    // 下位机在清除请求之后仍回报硬件故障：不隐藏按钮，在状态栏提示。
                    clearFaultFadeActive = false; clearFaultHidden = false; clearFaultAlpha = 1f; clearFaultOffsetX = 0f;
                    Feedback("下位机反馈硬件故障仍未解除，请检查原因后重试。", true);
                }
                else
                {
                    // 清除故障后保留上次目标位置与剩余偏差供核对（与正常停稳一致），直至下发新目标/点动/急停。
                    lastFaultCode = "NONE";
                    clearFaultHidden = false;
                    if (motionEnabled)
                    {
                        clearFaultFadeActive = true;
                        clearFaultFadeStarted = Environment.TickCount;
                        clearFaultAlpha = 1f;
                        clearFaultOffsetX = 0f;
                    }
                    else
                    {
                        clearFaultFadeActive = false;
                        clearFaultHidden = true;
                        clearFaultAlpha = 0f;
                        clearFaultOffsetX = 8f;
                    }
                    Feedback("故障已清除；请先点动确认方向与运行状态，再执行目标位置命令。", false);
                }
                UpdateControls();
                return;
            }
            if (detail == "CAL_MEASURED")
            {
                int position, raw, low, high;
                if (pending == null || !pending.Text.StartsWith("CAL_MEASURE ", StringComparison.Ordinal)) return;
                if (p.Length != 7 ||
                    !Int32.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out position) ||
                    !Int32.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out raw) ||
                    !Int32.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out low) ||
                    !Int32.TryParse(p[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out high) ||
                    device == null || position < 0 || position > device.Span ||
                    position != Distance.Um(Decimal.Parse(pending.Text.Substring(12), CultureInfo.InvariantCulture)) ||
                    raw < 0 || raw > 4095 || low < 0 || high > 4095 || low > raw || raw > high)
                {
                    CancelCommands();
                    Feedback("采样结果格式无效，请重新读取状态后再测。", true);
                    UpdateControls();
                    return;
                }
                pending = null;
                operation = null;
                int originalSpan = device.Span;
                Feedback("测量完成，请核对标定位置。", false);
                AskMeasurementConfirmation(EstimatePositionUm(raw), raw, low, high, delegate(DialogResult answer, decimal positionMm) {
                    if (answer == DialogResult.OK && Idle && !Busy && device.Span == originalSpan)
                        RequestPoint(Distance.Um(positionMm), raw);
                    else Feedback("已取消加入标定点。", false);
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
            if (calSaveActive && detail == "CAL_CLEARED") calClearAckedInSave = true;
            if (detail == "CAL_LIST" && !listReceived)
            {
                if (calListAutoReadActive || calListAwaitingList)
                {
                    // 自动读取流程：收到确认但没有完整标定帧，清除本拍 pending，等待 350ms 状态机自动重试。
                    pending = null; commandQueue.Clear(); operation = "读取标定表";
                    Feedback("控制板已确认但未取得完整标定表，将自动重试…", false);
                    UpdateControls(); return;
                }
                CancelCommands(); Feedback("收到确认但未取得完整标定表，请重新连接后再试。", true); UpdateControls(); return;
            }
            if (pending.Text.StartsWith("SET SPAN ", StringComparison.Ordinal) && device != null)
                device.Span = Distance.Um(Decimal.Parse(pending.Text.Substring(9), CultureInfo.InvariantCulture));
            if (pending.Text.StartsWith("SET STARTUP_DELAY ", StringComparison.Ordinal) && device != null)
                device.StartupDelayMs = Int32.Parse(pending.Text.Substring(18), CultureInfo.InvariantCulture);
            if (pending.Text.StartsWith("SET OVERCURRENT_CONFIRM ", StringComparison.Ordinal) && device != null)
                device.OverCurrentConfirmMs = Int32.Parse(pending.Text.Substring(24), CultureInfo.InvariantCulture);
            if (detail == "SPAN_SET_CAL_CLEARED")
            {
                pointBox.Text = suggestedPoint = "0.00"; pointRawBox.Text = suggestedRaw = "0"; pointRawManualLock = false; lastKnownTargetUm = -1;
                points.Clear(); calBaseline.Clear(); calSoftDeleted.Clear(); boardPoints.Clear(); listReceived = false;
                tableScrollOffset = 0f; calFirstRow = 0; lastCalibrationRowCount = 0;
                // Do not re-enable moves on the previous calibration while awaiting the next T frame.
                device.Mask = device.Count = 0; gaugeValid = false; gaugeSpan = Distance.Mm(device.Span);
                sparkline.Clear(); RenderPoints(); RecalculateCanvasLayout(); UpdateControls();
            }
            bool saved = detail == "SAVED";
            if (saved && operation == "保存标定到控制板")
            {
                calSaveActive = false; calClearAckedInSave = false; calRollbackSnapshot.Clear(); calRollbackErrorNotice = null;
                FinalizeCalibrationSave();
            }
            string completedOperation = operation;
            pending = null; SendNext();
            if (saved) Feedback(completedOperation == "保存标定到控制板" ? "标定表已保存到控制板；正在同步列表…" : "参数与标定表已保存到控制板 Flash。", false);
        }
        internal void RenderPoints()
        {
            if (selectedPoint < 0 || selectedPoint >= points.Count) selectedPoint = points.Count > 0 ? 0 : -1;
            CancelTableEdit();
            ClampTableScroll(tableScrollOffset, false);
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
        internal int EffectiveTargetUm(Telemetry t)
        {
            if (t == null) return -1;
            if (t.Target >= 0 && t.Target <= t.Span) return t.Target;
            if (lastKnownTargetUm >= 0 && lastKnownTargetUm <= t.Span)
                return lastKnownTargetUm;
            return -1;
        }
        internal static string FaultShortName(string fault)
        {
            switch (fault)
            {
                case "OVERCURRENT": return "过流保护";
                case "STALL": return "机械堵转";
                case "MOVE_TIMEOUT": return "定位超时";
                case "POSITION_UNSTABLE": return "纠偏未稳";
                default: return String.IsNullOrEmpty(fault) || fault == "NONE" ? "" : fault;
            }
        }
        internal static string FaultDashboardHint(string fault)
        {
            switch (fault)
            {
                case "OVERCURRENT": return "过流保护 · 驱动已切断";
                case "STALL": return "机械堵转 · 驱动已切断";
                case "MOVE_TIMEOUT": return "定位超时 · 驱动已停止";
                case "POSITION_UNSTABLE": return "多次纠偏未稳 · 驱动已停止";
                default: return "保护停机 · 驱动已切断";
            }
        }
        private static string StateText(Telemetry t)
        {
            if (t.Fault != "NONE") return "保护停机 · " + FaultShortName(t.Fault);
            if (t.State == "SETTLE") return "停稳复核中";
            if (t.State == "MOVE") return t.Target > t.Position ? "正在伸出" : "正在缩回";
            if (t.State == "JOG_EXT") return "手动伸出"; if (t.State == "JOG_RET") return "手动缩回";
            return t.Status == "TARGET_REACHED" ? "已到位 · 驱动已停止" : "待机";
        }
        private string MoveDisabledReason(bool ready, bool idle, bool free, bool noFault)
        {
            if (demo) return "离线演示只模拟位置，不连接串口或驱动电机。";
            if (!Connected) return "请先连接控制板。";
            if (!ready) return protocolMismatch ? "固件协议不匹配，请升级控制板固件。" : "等待控制板数据。";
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
                case "SPAN_RANGE_1_TO_500_MM": return "实际总行程应在 1.00–500.00 mm 范围内。";
                case "SPEED_RANGE_25_TO_100": return "PWM 速度应在 25–100% 范围内。";
                case "APPROACH_RANGE_0_001_TO_10_MM_PWM_25_TO_100": return "接近距离须大于 0 且不超过 10.00 mm，接近 PWM 应为 25–100%。";
                case "TOL_RANGE_0_TO_5_MM": return "到位容差应在 0.00–5.00 mm 范围内。";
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
            demoBoard.Add(new CalibrationPoint(0, 1390)); demoBoard.Add(new CalibrationPoint(10000, 1910)); demoBoard.Add(new CalibrationPoint(20000, 2370));
            demoBoard.Add(new CalibrationPoint(30000, 2760)); demoBoard.Add(new CalibrationPoint(40000, 3090)); demoBoard.Add(new CalibrationPoint(50000, 3355));
            targetBox.Text = "35.00";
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
                if (Math.Abs(delta) <= 0.2m)
                {
                    demoPosition = demoTarget; demoState = "SETTLE"; demoSettleAt = DateTime.UtcNow;
                    int raw = (int)(1390 + demoPosition * 1965 / (device == null ? 50m : Distance.Mm(device.Span)));
                    int posUm = Distance.Um(demoPosition);
                    int elapsed = activeMotionRun == null ? 180 : Math.Max(10, (int)(DateTime.UtcNow - activeMotionRun.StartUtc).TotalMilliseconds);
                    HandleLine(String.Format(CultureInfo.InvariantCulture, "M,BRAKE,{0},0,{1},0,40", elapsed, posUm));
                    HandleLine(String.Format(CultureInfo.InvariantCulture, "M,SETTLE,{0},0,{1},0,{2}", elapsed + 160, posUm, raw));
                }
                else demoPosition += Math.Sign(delta) * Math.Min(0.10m, Math.Abs(delta));
            }
            else if (demoState == "SETTLE" && (DateTime.UtcNow - demoSettleAt).TotalMilliseconds >= 350)
            {
                demoState = "IDLE";
                int posUm = Distance.Um(demoPosition);
                int elapsed = activeMotionRun == null ? 530 : Math.Max(260, (int)(DateTime.UtcNow - activeMotionRun.StartUtc).TotalMilliseconds);
                HandleLine(String.Format(CultureInfo.InvariantCulture, "M,DONE,{0},{1},0,0,REACHED", elapsed, posUm));
            }
            else if (demoState == "JOG_EXT") demoPosition = Math.Min((device == null ? 50 : Distance.Mm(device.Span)), demoPosition + 0.06m);
            else if (demoState == "JOG_RET") demoPosition = Math.Max(0, demoPosition - 0.06m);
            DemoTelemetry();
        }
        private void DemoTelemetry()
        {
            int span = device == null ? 50000 : device.Span, speed = device == null ? 90 : device.Speed;
            int tolerance = device == null ? 500 : device.Tolerance, limit = device == null ? 660 : device.Limit, invert = device == null ? 0 : device.Invert;
            int startupDelay = device == null ? 0 : device.StartupDelayMs;
            int overCurrentConfirm = device == null ? 80 : device.OverCurrentConfirmMs;
            int nearTargetUm = device == null ? 3000 : device.NearTargetUm;
            int nearTargetDuty = device == null ? 75 : device.NearTargetDuty;
            bool min = demoBoard.Exists(delegate(CalibrationPoint p) { return p.Position == 0; }), max = demoBoard.Exists(delegate(CalibrationPoint p) { return p.Position == span; });
            int mask = (min ? 1 : 0) | (max ? 2 : 0); string status = mask != 3 ? "UNCALIBRATED" : demoTarget >= 0 && demoState == "IDLE" ? "TARGET_REACHED" : "OK";
            string frame = String.Format(CultureInfo.InvariantCulture, "T,{0},{1},{2},{3},{4},NONE,{5},{6},{7},{8},{9},{10},{11},8,{12},{13},{14},{15},{16},{17},{18}",
                (int)(1390 + demoPosition * 1965 / (Distance.Mm(span))), mask == 3 ? Distance.Um(demoPosition) : -1, demoTarget < 0 ? -1 : Distance.Um(demoTarget), demoState,
                status, demoState == "MOVE" || demoState.StartsWith("JOG", StringComparison.Ordinal) ? 238 : 0, mask, span, speed, tolerance, limit, invert, demoBoard.Count, demoDirty, DemoCalibrationCapacity, nearTargetUm, nearTargetDuty, startupDelay, overCurrentConfirm);
            Telemetry parsed;
            if (!Telemetry.TryParse(frame, out parsed)) Log("离线模拟遥测无效：" + frame);
            HandleLine(frame);
        }
        private void DemoCommand(string command)
        {
            string ack = ""; decimal number;
            if (command == "STOP") { demoState = "IDLE"; demoTarget = -1; ack = "STOPPED"; }
            else if (command.StartsWith("MOVE ", StringComparison.Ordinal))
            {
                demoTarget = Decimal.Parse(command.Substring(5), CultureInfo.InvariantCulture);
                demoState = "MOVE";
                DemoTelemetry();
                HandleLine("A,OK,MOVE_ACCEPTED");
                int startUm = Distance.Um(demoPosition), targetUm = Distance.Um(demoTarget);
                int startRaw = (int)(1390 + demoPosition * 1965 / (device == null ? 50m : Distance.Mm(device.Span)));
                HandleLine(String.Format(CultureInfo.InvariantCulture, "M,START,0,{0},{1},{2},{3}", startUm, targetUm, targetUm - startUm, startRaw));
                return;
            }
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
                int positionUm = Distance.Um(Decimal.Parse(command.Substring(12), CultureInfo.InvariantCulture));
                int raw = device == null ? 2000 : device.Raw;
                HandleLine(String.Format(CultureInfo.InvariantCulture, "A,OK,CAL_MEASURED,{0},{1},{2},{3}",
                    positionUm, raw, Math.Max(0, raw - 2), Math.Min(4095, raw + 2)));
                return;
            }
            else if (command == "CAL_CLEAR") { demoBoard.Clear(); demoDirty = 1; ack = "CAL_CLEARED"; }
            else if (command.StartsWith("SET ", StringComparison.Ordinal))
            {
                string[] parts = command.Split(' '); number = Decimal.Parse(parts[2], CultureInfo.InvariantCulture);
                if (parts[1] == "SPAN") { int span = Distance.Um(number); bool changed = device.Span != span; device.Span = span; if (changed) { demoBoard.Clear(); demoPosition = Math.Min(demoPosition, number); demoTarget = -1m; } ack = changed ? "SPAN_SET_CAL_CLEARED" : "SPAN_SET"; }
                if (parts[1] == "SPEED") { device.Speed = (int)number; ack = "SPEED_SET"; }
                if (parts[1] == "APPROACH") { device.NearTargetUm = Distance.Um(number); device.NearTargetDuty = Int32.Parse(parts[3], CultureInfo.InvariantCulture); ack = "APPROACH_SET"; }
                if (parts[1] == "TOL") { device.Tolerance = Distance.Um(number); ack = "TOL_SET"; }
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
                int oldPosition = edit ? Distance.Um(Decimal.Parse(args[1], CultureInfo.InvariantCulture)) : 0;
                int pos = command == "CAL_MIN" ? 0 : command == "CAL_MAX" ? device.Span :
                    Distance.Um(Decimal.Parse(args[delete || set ? 1 : edit ? 2 : 1], CultureInfo.InvariantCulture));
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
            else if (command == "PING" || command == "STATUS") ack = "READY_3PIN_V8";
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
            if (id == "invert")
            {
                if (activeField == "tableCell") CommitCalibrationEdit();
                activeField = "invert"; activeInput = null; selectAll = false; caretPos = 0; lastEditTick = DateTime.UtcNow;
                RequestFrame();
                return;
            }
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
        internal void ClosePopup()
        {
            popupOpen = false;
            popupKind = "port";
            rolePopupRow = -1;
        }
        internal void SwitchDrawer(int index)
        {
            if (confirmationActive) return;
            if (index < 0 || index > 2) return;
            ClosePopup();
            if (activeField == "tableCell") CommitCalibrationEdit();
            else if (activeField != null && activeField != "measurePos" && activeField != "target") CancelField();
            drawerIndex = index;
            if (index == 2) RefreshWireView(true);
            RequestFrame();
        }

        // ---------------- Confirmation state ----------------
        internal bool IsModalConfirmation { get { return confirmationOverwriteActive || confirmationClearModalActive; } }
        internal bool ConfirmationIsClearModal { get { return confirmationClearModalActive; } }
        private void AskInDrawer(string title, string text, string verb, bool danger, Action<DialogResult> answer)
        {
            if (confirmationActive) FinishConfirmation(DialogResult.Cancel);
            ClosePopup();
            confirmationActive = true; confirmationMeasureActive = false; confirmationOverwriteActive = false; confirmationClearModalActive = false;
            confirmationTitle = title; confirmationText = text; confirmationVerb = verb; confirmationDanger = danger;
            confirmationAnswer = answer; confirmationMeasureAnswer = null;
            if (activeField != null) CancelField();
            UpdateControls(); RequestFrame();
        }
        // “清空标定”使用与“覆盖已有标定点”一致的居中遮罩双卡对比模态弹窗，保留底层标定表。
        private void AskClearCalibrationModal(int effectiveCount, string rangeText, Action<DialogResult> answer)
        {
            if (confirmationActive) FinishConfirmation(DialogResult.Cancel);
            ClosePopup();
            confirmationActive = true; confirmationMeasureActive = false; confirmationOverwriteActive = false; confirmationClearModalActive = true;
            confirmationClearPointCount = effectiveCount;
            confirmationClearRangeText = rangeText ?? "";
            confirmationTitle = "清空标定";
            confirmationText = "清空后标定表所有点将标记为待删除；点击底部“保存到控制板”后才会真正写入控制板。";
            confirmationVerb = "确认清空";
            confirmationDanger = true;
            confirmationAnswer = answer; confirmationMeasureAnswer = null;
            if (activeField != null) CancelField();
            UpdateControls(); RequestFrame();
        }
        // “覆盖已有标定点”使用居中遮罩模态弹窗，不占用/清空右侧标定页。
        private void AskOverwriteConfirmation(int position, int oldAdc, int newAdc, string text, Action<DialogResult> answer)
        {
            if (confirmationActive) FinishConfirmation(DialogResult.Cancel);
            ClosePopup();
            confirmationActive = true; confirmationMeasureActive = false; confirmationOverwriteActive = true; confirmationClearModalActive = false;
            confirmationPositionUm = position; confirmationOldAdc = oldAdc; confirmationNewAdc = newAdc;
            confirmationTitle = "覆盖已有标定点？"; confirmationText = text; confirmationVerb = "确认覆盖"; confirmationDanger = false;
            confirmationAnswer = answer; confirmationMeasureAnswer = null;
            if (activeField != null) CancelField();
            UpdateControls(); RequestFrame();
        }
        private void AskMeasurementConfirmation(int measuredUm, int raw, int low, int high, Action<DialogResult, decimal> answer)
        {
            if (confirmationActive) FinishConfirmation(DialogResult.Cancel);
            ClosePopup();
            confirmationActive = true;
            confirmationOverwriteActive = false;
            confirmationClearModalActive = false;
            confirmationTitle = "确认标定点"; confirmationText = ""; confirmationVerb = "加入标定点"; confirmationDanger = false;
            confirmationMeasureRaw = raw; confirmationMeasureLow = low; confirmationMeasureHigh = high;
            confirmationMeasureMaxMm = device == null ? 500m : Distance.Mm(device.Span);
            confirmationMeasureValue = Distance.Mm(measuredUm);
            confirmationMeasureActive = true;
            measurePositionBox.Text = Distance.Exact(confirmationMeasureValue);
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
            confirmationActive = false; confirmationMeasureActive = false; confirmationOverwriteActive = false; confirmationClearModalActive = false;
            confirmationAnswer = null; confirmationMeasureAnswer = null;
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
            if (text.IndexOf('.') >= 0 && text.Length - text.IndexOf('.') - 1 > 3) return "位置最多保留 3 位小数。";
            if (value < 0m || value > confirmationMeasureMaxMm) return "位置范围为 0.00–" + Mm(confirmationMeasureMaxMm) + " mm。";
            return null;
        }
        internal string MeasureHintText(out bool error)
        {
            decimal value; string err = MeasurePositionError(out value);
            error = err != null;
            if (error) return err;
            if (PointForUpdate(Distance.Um(value)) != null) return "该位置已有标定点，下一步将确认是否更新。";
            return HaveEndpoints ? "已按当前标定曲线分段估算位置，可直接输入实测值。" : "尚未标定两端，默认 0.00 mm。可输入实测值。";
        }
        internal bool HasConfirmation { get { return confirmationActive; } }
        internal bool ConfirmationIsMeasure { get { return confirmationMeasureActive; } }
        internal bool ConfirmationIsOverwrite { get { return confirmationOverwriteActive; } }
        internal int ConfirmationPositionUm { get { return confirmationPositionUm; } }
        internal int ConfirmationOldAdc { get { return confirmationOldAdc; } }
        internal int ConfirmationNewAdc { get { return confirmationNewAdc; } }
        internal RectangleF OverwriteModalRect { get { return overwriteModalRect; } }
        internal RectangleF OverwriteOldCardRect { get { return overwriteOldCardRect; } }
        internal RectangleF OverwriteNewCardRect { get { return overwriteNewCardRect; } }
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

        // ---------------- Push-rod motion diagnostic logger & exporter ----------------
        internal int MotionRunCount { get { return motionRuns.Count; } }
        internal IList<MotionRunRecord> MotionRuns { get { return motionRuns; } }
        internal void ClearMotionRuns()
        {
            motionRuns.Clear();
            activeMotionRun = null;
            nextMotionRunId = 1;
            RequestFrame();
        }

        private MotionRunRecord EnsureActiveMotionRun(int targetUm, int startPosUm, int startRaw)
        {
            if (activeMotionRun != null && !activeMotionRun.Completed)
            {
                if (targetUm >= 0) activeMotionRun.CommandedTargetUm = targetUm;
                return activeMotionRun;
            }
            MotionRunRecord run = new MotionRunRecord
            {
                RunId = nextMotionRunId++,
                StartLocalTime = DateTime.Now,
                StartUtc = DateTime.UtcNow,
                IsDemo = demo,
                PortLabel = demo ? "离线演示" : (serial != null && serial.IsOpen ? serial.PortName : (TestConnected ? "TEST_UART" : "串口")),
                SpanUm = device != null ? device.Span : 50000,
                SpeedPercent = device != null ? device.Speed : 90,
                NearTargetUm = device != null ? device.NearTargetUm : 3000,
                NearTargetDuty = device != null ? device.NearTargetDuty : 60,
                ToleranceUm = device != null ? device.Tolerance : 500,
                CurrentLimitMa = device != null ? device.Limit : 660,
                StartupDelayMs = device != null ? device.StartupDelayMs : 0,
                OverCurrentConfirmMs = device != null ? device.OverCurrentConfirmMs : 80,
                Invert = device != null ? device.Invert : 0,
                CalPointCount = device != null ? device.Count : points.Count,
                CommandedTargetUm = targetUm,
                StartPosUm = startPosUm,
                StartRaw = startRaw,
                LastPosUm = startPosUm,
                LastRaw = startRaw
            };
            if (startRaw >= 0) { run.MinRaw = startRaw; run.MaxRaw = startRaw; }
            motionRuns.Add(run);
            while (motionRuns.Count > 500) motionRuns.RemoveAt(0);
            activeMotionRun = run;
            return run;
        }

        private void BeginMotionRun(int targetUm)
        {
            if (activeMotionRun != null && !activeMotionRun.Completed)
                FinalizeActiveMotionRun("SUPERSEDED", -1);
            int startPos = device != null && device.PositionValid ? device.Position : -1;
            int startRaw = device != null ? device.Raw : -1;
            MotionRunRecord run = EnsureActiveMotionRun(targetUm, startPos, startRaw);
            AppendMotionSample(run, 0, "CMD", device != null ? device.State : "IDLE",
                startPos, targetUm, (startPos >= 0 && targetUm >= 0) ? (targetUm - startPos) : 0,
                startRaw, device != null ? device.Current : 0, 0, "", 0, 0, 0,
                "上位机下发目标指令 MOVE " + Distance.Exact(Distance.Mm(targetUm)) + " mm");
        }

        private static void AppendMotionSample(MotionRunRecord run, int elapsedMs, string kind, string state,
            int posUm, int targetUm, int errUm, int raw, int currentMa,
            int corrAttempt, string corrMode, int corrDir, int dutyPct, int pulseMs, string detail)
        {
            if (run == null || run.Timeline.Count >= 1600) return;
            run.Timeline.Add(new MotionSampleEntry
            {
                ElapsedMs = Math.Max(0, elapsedMs),
                Kind = kind ?? "",
                State = state ?? "",
                PosUm = posUm,
                TargetUm = targetUm,
                ErrUm = errUm,
                Raw = raw,
                CurrentMa = currentMa,
                CorrAttempt = corrAttempt,
                CorrMode = corrMode ?? "",
                CorrDir = corrDir,
                DutyPct = dutyPct,
                PulseMs = pulseMs,
                Detail = detail ?? ""
            });
        }

        private void FinalizeActiveMotionRun(string outcome, int firmwareElapsedMs)
        {
            if (activeMotionRun == null || activeMotionRun.Completed) { activeMotionRun = null; return; }
            MotionRunRecord run = activeMotionRun;
            run.Completed = true;
            run.Outcome = String.IsNullOrEmpty(outcome) ? "DONE" : outcome;
            int wallElapsed = Math.Max(0, (int)(DateTime.UtcNow - run.StartUtc).TotalMilliseconds);
            run.TotalDurationMs = firmwareElapsedMs >= 0 ? firmwareElapsedMs : wallElapsed;
            if (run.FinalPosUm < 0)
            {
                run.FinalPosUm = device != null && device.PositionValid ? device.Position : run.LastPosUm;
                run.FinalRaw = device != null ? device.Raw : run.LastRaw;
            }
            if (run.FinalPosUm >= 0 && run.CommandedTargetUm >= 0)
                run.FinalErrUm = run.CommandedTargetUm - run.FinalPosUm;
            if (!run.HasFirstSettle && run.FinalPosUm >= 0)
            {
                run.HasFirstSettle = true;
                run.FirstSettleElapsedMs = run.TotalDurationMs;
                run.FirstSettlePosUm = run.FinalPosUm;
                run.FirstSettleErrUm = run.FinalErrUm;
                run.FirstSettleRaw = run.FinalRaw;
                run.FirstStopWithinTolerance = Math.Abs(run.FinalErrUm) <= run.ToleranceUm;
            }
            activeMotionRun = null;
        }

        private void HandleMotionTraceLine(string line)
        {
            // Firmware M-trace frames:
            // M,START,elapsed,start_um,target_um,err_um,raw
            // M,NEAR,elapsed,pos_um,err_um,duty,vel_um_s
            // M,BRAKE,elapsed,attempt,pos_um,err_um,lead_um
            // M,SETTLE,elapsed,attempt,pos_um,err_um,raw
            // M,CORR,elapsed,attempt,P|C,dir,duty,pulse_ms,pos_um,err_um
            // M,DONE,elapsed,pos_um,err_um,corr_count,reason
            string[] p = line.Split(',');
            if (p.Length < 4 || p[0] != "M") return;
            string tag = p[1];
            int elapsed;
            if (!Int32.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out elapsed)) return;

            if (tag == "START" && p.Length >= 7)
            {
                int startUm, targetUm, errUm, raw;
                if (!Int32.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out startUm) ||
                    !Int32.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out targetUm) ||
                    !Int32.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out errUm) ||
                    !Int32.TryParse(p[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out raw)) return;
                if (activeMotionRun != null && !activeMotionRun.Completed && activeMotionRun.SawFirmwareTrace)
                    FinalizeActiveMotionRun("SUPERSEDED", -1);
                MotionRunRecord run = EnsureActiveMotionRun(targetUm, startUm, raw);
                if (targetUm >= 0) lastKnownTargetUm = targetUm;
                run.SawFirmwareTrace = true;
                run.StartPosUm = startUm;
                run.CommandedTargetUm = targetUm;
                run.StartRaw = raw;
                run.LastPosUm = startUm;
                run.LastRaw = raw;
                if (raw >= 0) { run.MinRaw = Math.Min(run.MinRaw, raw); run.MaxRaw = Math.Max(run.MaxRaw, raw); }
                AppendMotionSample(run, elapsed, "START", "MOVE", startUm, targetUm, errUm, raw,
                    device != null ? device.Current : 0, 0, "", Math.Sign(errUm), run.SpeedPercent, 0,
                    String.Format(CultureInfo.InvariantCulture, "控制板启动闭环运动: {0} mm -> {1} mm (初始误差 {2} mm)",
                        FmtMm3(startUm), FmtMm3(targetUm), FmtSignedMm3(errUm)));
                return;
            }

            MotionRunRecord cur = activeMotionRun;
            if (cur == null || cur.Completed) return;
            if (!cur.SawFirmwareTrace && moveAckPending) return;
            cur.SawFirmwareTrace = true;

            if (tag == "NEAR" && p.Length >= 7)
            {
                int posUm, errUm, duty, velUmS;
                if (!Int32.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out posUm) ||
                    !Int32.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out errUm) ||
                    !Int32.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out duty) ||
                    !Int32.TryParse(p[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out velUmS)) return;
                cur.SawNear = true;
                cur.NearElapsedMs = elapsed;
                cur.NearPosUm = posUm;
                cur.NearErrUm = errUm;
                cur.NearDuty = duty;
                cur.NearVelUmPerSec = velUmS;
                cur.LastPosUm = posUm;
                AppendMotionSample(cur, elapsed, "NEAR", "MOVE", posUm, cur.CommandedTargetUm, errUm, cur.LastRaw,
                    device != null ? device.Current : 0, cur.Corrections.Count, "", Math.Sign(errUm), duty, 0,
                    String.Format(CultureInfo.InvariantCulture, "进入接近比例减速区: 位置 {0} mm, 剩余 {1} mm, 减速起始 PWM {2}%, 速度 {3:0.0} mm/s",
                        FmtMm3(posUm), FmtSignedMm3(errUm), duty, velUmS / 1000.0));
            }
            else if (tag == "BRAKE" && p.Length >= 7)
            {
                int attempt, posUm, errUm, leadUm;
                if (!Int32.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out attempt) ||
                    !Int32.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out posUm) ||
                    !Int32.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out errUm) ||
                    !Int32.TryParse(p[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out leadUm)) return;
                if (attempt == 0 && !cur.SawFirstBrake)
                {
                    cur.SawFirstBrake = true;
                    cur.FirstBrakeElapsedMs = elapsed;
                    cur.FirstBrakePosUm = posUm;
                    cur.FirstBrakeErrUm = errUm;
                    cur.FirstBrakeLeadUm = leadUm;
                }
                cur.LastPosUm = posUm;
                AppendMotionSample(cur, elapsed, "BRAKE", "SETTLE", posUm, cur.CommandedTargetUm, errUm, cur.LastRaw,
                    device != null ? device.Current : 0, attempt, "", 0, 0, 0,
                    String.Format(CultureInfo.InvariantCulture, "{0}断电并投入 H 桥双高短接制动: 位置 {1} mm, 瞬时偏差 {2} mm, PD 制动提前量 {3} mm",
                        attempt == 0 ? "首次接近" : ("第 " + attempt + " 次纠偏"), FmtMm3(posUm), FmtSignedMm3(errUm), FmtMm3(leadUm)));
            }
            else if (tag == "SETTLE" && p.Length >= 7)
            {
                int attempt, posUm, errUm, raw;
                if (!Int32.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out attempt) ||
                    !Int32.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out posUm) ||
                    !Int32.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out errUm) ||
                    !Int32.TryParse(p[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out raw)) return;
                cur.LastPosUm = posUm;
                cur.LastRaw = raw;
                if (raw >= 0) { cur.MinRaw = Math.Min(cur.MinRaw, raw); cur.MaxRaw = Math.Max(cur.MaxRaw, raw); }
                bool inTol = Math.Abs(errUm) <= cur.ToleranceUm;
                if (attempt == 0)
                {
                    cur.HasFirstSettle = true;
                    cur.FirstSettleElapsedMs = elapsed;
                    cur.FirstSettlePosUm = posUm;
                    cur.FirstSettleErrUm = errUm;
                    cur.FirstSettleRaw = raw;
                    cur.FirstStopWithinTolerance = inTol;
                }
                else
                {
                    for (int i = cur.Corrections.Count - 1; i >= 0; i--)
                    {
                        if (cur.Corrections[i].Attempt == attempt)
                        {
                            cur.Corrections[i].HasSettled = true;
                            cur.Corrections[i].SettledElapsedMs = elapsed;
                            cur.Corrections[i].SettledPosUm = posUm;
                            cur.Corrections[i].SettledErrUm = errUm;
                            cur.Corrections[i].SettledRaw = raw;
                            break;
                        }
                    }
                }
                AppendMotionSample(cur, elapsed, "SETTLE", "SETTLE", posUm, cur.CommandedTargetUm, errUm, raw,
                    device != null ? device.Current : 0, attempt, "", 0, 0, 0,
                    String.Format(CultureInfo.InvariantCulture, "{0}停稳复核: 位置 {1} mm (ADC {2}), 偏差 {3} mm ({4})",
                        attempt == 0 ? "首次制动" : ("第 " + attempt + " 次纠偏后"),
                        FmtMm3(posUm), raw, FmtSignedMm3(errUm),
                        inTol ? "已入容差" : "超出容差，待纠偏"));
            }
            else if (tag == "CORR" && p.Length >= 10)
            {
                int attempt, dir, duty, pulseMs, posUm, errUm;
                string mode = p[4];
                if (!Int32.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out attempt) ||
                    !Int32.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out dir) ||
                    !Int32.TryParse(p[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out duty) ||
                    !Int32.TryParse(p[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out pulseMs) ||
                    !Int32.TryParse(p[8], NumberStyles.Integer, CultureInfo.InvariantCulture, out posUm) ||
                    !Int32.TryParse(p[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out errUm)) return;
                if (cur.Corrections.Count > 0 && cur.Corrections[cur.Corrections.Count - 1].DirectionSign != 0 &&
                    dir != 0 && cur.Corrections[cur.Corrections.Count - 1].DirectionSign != dir)
                {
                    cur.DirectionReversals++;
                }
                else if (cur.Corrections.Count == 0 && cur.StartPosUm >= 0)
                {
                    int mainDir = Math.Sign(cur.CommandedTargetUm - cur.StartPosUm);
                    if (mainDir != 0 && dir != 0 && mainDir != dir) cur.DirectionReversals++;
                }
                cur.Corrections.Add(new MotionCorrectionStep
                {
                    Attempt = attempt,
                    StartElapsedMs = elapsed,
                    Mode = mode,
                    DirectionSign = dir,
                    DutyPercent = duty,
                    PulseMs = pulseMs,
                    TriggerPosUm = posUm,
                    TriggerErrUm = errUm
                });
                AppendMotionSample(cur, elapsed, "CORR", "MOVE", posUm, cur.CommandedTargetUm, errUm, cur.LastRaw,
                    device != null ? device.Current : 0, attempt, mode, dir, duty, pulseMs,
                    String.Format(CultureInfo.InvariantCulture, "启动第 {0} 次纠偏 [{1}]: {2}, PWM {3}%{4}, 起始 {5} mm, 待纠偏差 {6} mm",
                        attempt, mode == "P" ? "微脉冲步进" : "连续比例", dir >= 0 ? "伸出(+)" : "缩回(-)",
                        duty, pulseMs > 0 ? (", 脉宽 " + pulseMs + " ms") : "", FmtMm3(posUm), FmtSignedMm3(errUm)));
            }
            else if (tag == "DONE" && p.Length >= 7)
            {
                int posUm, errUm, corrCount;
                string reason = p[6].Trim();
                if (!Int32.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out posUm) ||
                    !Int32.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out errUm) ||
                    !Int32.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out corrCount)) return;
                cur.FinalPosUm = posUm;
                cur.FinalErrUm = errUm;
                cur.FinalRaw = cur.LastRaw;
                AppendMotionSample(cur, elapsed, "DONE", "IDLE", posUm, cur.CommandedTargetUm, errUm, cur.LastRaw,
                    device != null ? device.Current : 0, corrCount, "", 0, 0, 0,
                    String.Format(CultureInfo.InvariantCulture, "行程控制结束 [{0}]: 最终位置 {1} mm, 最终偏差 {2} mm, 累计纠偏 {3} 次",
                        OutcomeLabel(reason), FmtMm3(posUm), FmtSignedMm3(errUm), corrCount));
                FinalizeActiveMotionRun(reason, elapsed);
            }
        }

        private void RecordMotionTelemetry(Telemetry t)
        {
            if (t == null) return;
            // Auto-attach if board is already in MOVE with a valid target when host connects
            if (activeMotionRun == null && (t.State == "MOVE" || t.State == "SETTLE") && t.Target >= 0)
                EnsureActiveMotionRun(t.Target, t.Position, t.Raw);
            MotionRunRecord run = activeMotionRun;
            if (run == null || run.Completed) return;

            int elapsed = Math.Max(0, (int)(DateTime.UtcNow - run.StartUtc).TotalMilliseconds);
            if (run.StartPosUm < 0 && t.PositionValid) { run.StartPosUm = t.Position; run.StartRaw = t.Raw; }
            if (t.PositionValid) run.LastPosUm = t.Position;
            if (t.Raw >= 0)
            {
                run.LastRaw = t.Raw;
                run.MinRaw = Math.Min(run.MinRaw, t.Raw);
                run.MaxRaw = Math.Max(run.MaxRaw, t.Raw);
            }
            if (t.Current > run.PeakCurrentMa) run.PeakCurrentMa = t.Current;
            if (t.State == "MOVE" || t.State == "SETTLE")
            {
                run.SumCurrentMa += t.Current;
                run.CurrentSamples++;
                run.SawMotionOnTelemetry = true;
            }

            int errUm = (t.PositionValid && run.CommandedTargetUm >= 0) ? (run.CommandedTargetUm - t.Position) : 0;
            AppendMotionSample(run, elapsed, "TELEM", t.State, t.Position,
                t.Target >= 0 ? t.Target : run.CommandedTargetUm, errUm, t.Raw, t.Current,
                run.Corrections.Count, "", 0, 0, 0,
                t.Fault != "NONE" ? ("故障=" + t.Fault) : t.Status);

            // Fallback state-transition reconstruction when M,* firmware trace is disabled or on older firmware
            if (!run.SawFirmwareTrace)
            {
                if (run.LastTelemetryState == "MOVE" && t.State == "SETTLE" && t.PositionValid)
                {
                    if (!run.HasFirstSettle)
                    {
                        run.HasFirstSettle = true;
                        run.FirstSettleElapsedMs = elapsed;
                        run.FirstSettlePosUm = t.Position;
                        run.FirstSettleErrUm = errUm;
                        run.FirstSettleRaw = t.Raw;
                        run.FirstStopWithinTolerance = Math.Abs(errUm) <= run.ToleranceUm;
                    }
                    else if (run.Corrections.Count > 0)
                    {
                        MotionCorrectionStep step = run.Corrections[run.Corrections.Count - 1];
                        step.HasSettled = true;
                        step.SettledElapsedMs = elapsed;
                        step.SettledPosUm = t.Position;
                        step.SettledErrUm = errUm;
                        step.SettledRaw = t.Raw;
                    }
                }
                else if (run.LastTelemetryState == "SETTLE" && t.State == "MOVE" && t.PositionValid)
                {
                    int dir = Math.Sign(errUm);
                    if (run.Corrections.Count > 0 && run.Corrections[run.Corrections.Count - 1].DirectionSign != 0 &&
                        dir != 0 && run.Corrections[run.Corrections.Count - 1].DirectionSign != dir)
                        run.DirectionReversals++;
                    run.Corrections.Add(new MotionCorrectionStep
                    {
                        Attempt = run.Corrections.Count + 1,
                        StartElapsedMs = elapsed,
                        Mode = "T",
                        DirectionSign = dir,
                        DutyPercent = t.NearTargetDuty,
                        PulseMs = 0,
                        TriggerPosUm = t.Position,
                        TriggerErrUm = errUm
                    });
                }

                if (t.Fault != "NONE")
                {
                    run.FinalPosUm = t.Position; run.FinalRaw = t.Raw; run.FinalErrUm = errUm;
                    FinalizeActiveMotionRun(t.Fault, -1);
                    return;
                }
                if (t.State == "IDLE" && t.Status == "TARGET_REACHED" &&
                    (run.SawMotionOnTelemetry || (!moveAckPending && t.Target == run.CommandedTargetUm && elapsed >= 150)))
                {
                    run.FinalPosUm = t.Position; run.FinalRaw = t.Raw; run.FinalErrUm = errUm;
                    FinalizeActiveMotionRun("REACHED", -1);
                    return;
                }
                if (run.SawMotionOnTelemetry && t.State == "IDLE" && t.Target < 0 && t.Status != "TARGET_REACHED")
                {
                    run.FinalPosUm = t.Position; run.FinalRaw = t.Raw; run.FinalErrUm = errUm;
                    FinalizeActiveMotionRun(t.Status == "SENSOR_INVALID" || t.Status == "ADC_ERROR" ? "SENSOR_LOST" : "STOPPED", -1);
                    return;
                }
            }
            else if (t.Fault != "NONE")
            {
                run.FinalPosUm = t.Position; run.FinalRaw = t.Raw; run.FinalErrUm = errUm;
                FinalizeActiveMotionRun(t.Fault, -1);
                return;
            }
            run.LastTelemetryState = t.State;
        }

        private static string FmtMm3(int um)
        {
            return um < 0 ? "—" : (um / 1000m).ToString("0.000", CultureInfo.InvariantCulture);
        }
        private static string FmtSignedMm3(int um)
        {
            return (um / 1000m).ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture);
        }
        private static string OutcomeLabel(string code)
        {
            switch (code)
            {
                case "REACHED": return "到位停稳 (TARGET_REACHED)";
                case "STOPPED": return "人工急停 (STOPPED)";
                case "OVERCURRENT": return "过流保护停机 (OVERCURRENT)";
                case "STALL": return "堵转保护停机 (STALL)";
                case "MOVE_TIMEOUT": return "运动超时停机 (MOVE_TIMEOUT)";
                case "POSITION_UNSTABLE": return "反复纠偏未稳停机 (POSITION_UNSTABLE)";
                case "SENSOR_LOST": return "位置传感器反馈丢失 (SENSOR_LOST)";
                case "SUPERSEDED": return "被新目标指令接替 (SUPERSEDED)";
                case "DISCONNECTED": return "连接断开中止 (DISCONNECTED)";
                case "RUNNING": return "正在运行中 (RUNNING)";
                default: return code ?? "未知";
            }
        }
        private static string CsvCell(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            return value;
        }

        private const string PrefKeyMotionLogExportDir = "motion_log_export_dir";

        internal static string DefaultMotionLogExportDir
        {
            get
            {
                string raw = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                string normalized;
                return TryNormalizeExportDirectoryPath(raw, out normalized) ? normalized : raw;
            }
        }

        internal bool HasCustomMotionLogExportDir
        {
            get { return !String.IsNullOrWhiteSpace(CustomMotionLogExportDir); }
        }

        internal string EffectiveMotionLogExportDir
        {
            get
            {
                if (!String.IsNullOrWhiteSpace(CustomMotionLogExportDir))
                {
                    string normalized;
                    if (TryNormalizeExportDirectoryPath(CustomMotionLogExportDir, out normalized))
                        return normalized;
                    return CustomMotionLogExportDir.Trim();
                }
                return DefaultMotionLogExportDir;
            }
        }

        private const int MaxExportDirLength = 215;

        private static bool IsReservedWindowsDeviceName(string segment)
        {
            if (String.IsNullOrEmpty(segment)) return false;
            string s = segment.TrimEnd(' ', '.');
            int dot = s.IndexOf('.');
            if (dot >= 0) s = s.Substring(0, dot);
            if (s.Length < 3 || s.Length > 4) return false;
            string upper = s.ToUpperInvariant();
            if (upper == "CON" || upper == "PRN" || upper == "AUX" || upper == "NUL") return true;
            if (upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)))
            {
                char d = upper[3];
                if (d >= '1' && d <= '9') return true;
            }
            return false;
        }

        private static bool IsValidDirectorySegment(string segment, char[] invalidFileChars)
        {
            if (String.IsNullOrWhiteSpace(segment)) return false;
            if (segment.Trim('.').Length == 0) return false;
            if (segment.IndexOfAny(invalidFileChars) >= 0) return false;
            if (IsReservedWindowsDeviceName(segment)) return false;
            return true;
        }

        internal static bool TryNormalizeExportDirectoryPath(string raw, out string normalized)
        {
            normalized = null;
            if (String.IsNullOrWhiteSpace(raw)) return false;
            string trimmed = raw.Trim();
            if (trimmed.IndexOf('\r') >= 0 || trimmed.IndexOf('\n') >= 0 || trimmed.IndexOf('\0') >= 0) return false;
            if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
            if (trimmed.IndexOf('*') >= 0 || trimmed.IndexOf('?') >= 0) return false;

            bool isDrive = trimmed.Length >= 3
                && ((trimmed[0] >= 'A' && trimmed[0] <= 'Z') || (trimmed[0] >= 'a' && trimmed[0] <= 'z'))
                && trimmed[1] == ':'
                && (trimmed[2] == '\\' || trimmed[2] == '/');
            bool isUnc = trimmed.StartsWith("\\\\", StringComparison.Ordinal) && !trimmed.StartsWith("\\\\\\", StringComparison.Ordinal);
            if (!isDrive && !isUnc) return false;
            if (isDrive && trimmed.IndexOf(':', 2) >= 0) return false;
            char[] invalidFileChars = Path.GetInvalidFileNameChars();
            string rawBody = isDrive ? trimmed.Substring(3) : trimmed.Substring(2);
            string[] rawSegs = rawBody.Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < rawSegs.Length; i++)
            {
                string rs = rawSegs[i];
                if (String.IsNullOrWhiteSpace(rs)) return false;
                if (rs == "." || rs == "..") continue;
                if (!IsValidDirectorySegment(rs, invalidFileChars)) return false;
            }
            if (isUnc)
            {
                if (trimmed.IndexOf(':') >= 0) return false;
                if (trimmed.Length >= 4 && (trimmed[2] == '.' || trimmed[2] == '?') && (trimmed[3] == '\\' || trimmed[3] == '/'))
                    return false;
                if (rawSegs.Length < 2) return false;
                if (!IsValidDirectorySegment(rawSegs[0], invalidFileChars) || !IsValidDirectorySegment(rawSegs[1], invalidFileChars))
                    return false;
            }

            try
            {
                string full = Path.GetFullPath(trimmed);
                if (full.StartsWith("\\\\\\", StringComparison.Ordinal)
                    || full.StartsWith("\\\\.\\", StringComparison.Ordinal)
                    || full.StartsWith("\\\\?\\", StringComparison.Ordinal))
                    return false;
                string root = Path.GetPathRoot(full) ?? "";
                while (full.Length > root.Length && (full.EndsWith("\\", StringComparison.Ordinal) || full.EndsWith("/", StringComparison.Ordinal)))
                    full = full.Substring(0, full.Length - 1);
                if (String.IsNullOrWhiteSpace(full) || full.Length > MaxExportDirLength) return false;
                if (isUnc)
                {
                    if (!root.StartsWith("\\\\", StringComparison.Ordinal) || root.StartsWith("\\\\\\", StringComparison.Ordinal)) return false;
                    string[] rootParts = root.Substring(2).Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                    if (rootParts.Length < 2
                        || !IsValidDirectorySegment(rootParts[0], invalidFileChars)
                        || !IsValidDirectorySegment(rootParts[1], invalidFileChars))
                        return false;
                }
                string rest = full.Length > root.Length ? full.Substring(root.Length) : "";
                if (rest.Length > 0)
                {
                    string[] segs = rest.Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < segs.Length; i++)
                    {
                        if (!IsValidDirectorySegment(segs[i], invalidFileChars)) return false;
                    }
                }
                normalized = full;
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static string ResolveExistingAncestorDirectory(string path)
        {
            if (!String.IsNullOrWhiteSpace(path))
            {
                string current = path.Trim();
                try
                {
                    for (int depth = 0; depth < 32 && !String.IsNullOrEmpty(current); depth++)
                    {
                        if (Directory.Exists(current)) return current;
                        string parent = Path.GetDirectoryName(current);
                        if (String.IsNullOrEmpty(parent) || String.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                            break;
                        current = parent;
                    }
                }
                catch { }
            }
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!String.IsNullOrEmpty(baseDir) && Directory.Exists(baseDir)) return baseDir;
            try
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (!String.IsNullOrEmpty(docs) && Directory.Exists(docs)) return docs;
            }
            catch { }
            return "";
        }

        private string ResolveUserConfigPath()
        {
            if (!String.IsNullOrWhiteSpace(UserConfigFilePath)) return UserConfigFilePath.Trim();
            if (snapshotMode) return null;
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!String.IsNullOrWhiteSpace(localAppData))
                    return Path.Combine(Path.Combine(localAppData, "StrokeLink"), "settings.ini");
            }
            catch { }
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "StrokeLink.settings.ini");
        }

        private string ResolveAutoCalBackupPath()
        {
            if (snapshotMode) return null;
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!String.IsNullOrWhiteSpace(localAppData))
                    return Path.Combine(Path.Combine(localAppData, "StrokeLink"), "calibration_backup.txt");
            }
            catch { }
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "StrokeLink.calibration_backup.txt");
        }

        private void PersistAutoCalBackup()
        {
            string path = ResolveAutoCalBackupPath();
            if (String.IsNullOrEmpty(path) || autoCalBackupPoints.Count < 2) return;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!String.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("SPAN=" + autoCalBackupSpanUm.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("TIME=" + autoCalBackupTimeText);
                for (int i = 0; i < autoCalBackupPoints.Count; i++)
                    sb.AppendLine(autoCalBackupPoints[i].Position.ToString(CultureInfo.InvariantCulture) + "," + autoCalBackupPoints[i].Raw.ToString(CultureInfo.InvariantCulture));
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (!MoveFileEx(tmp, path, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
                {
                    File.Copy(tmp, path, true);
                    try { File.Delete(tmp); } catch { }
                }
            }
            catch { }
        }

        private void LoadAutoCalBackup()
        {
            string path = ResolveAutoCalBackupPath();
            if (String.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                int span = 0;
                string timeTxt = "";
                List<CalibrationPoint> loaded = new List<CalibrationPoint>();
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = (lines[i] ?? "").Trim();
                    if (line.StartsWith("SPAN=", StringComparison.Ordinal))
                        Int32.TryParse(line.Substring(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out span);
                    else if (line.StartsWith("TIME=", StringComparison.Ordinal))
                        timeTxt = line.Substring(5).Trim();
                    else if (line.IndexOf(',') > 0)
                    {
                        string[] parts = line.Split(',');
                        int pUm, raw;
                        if (parts.Length == 2 &&
                            Int32.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out pUm) &&
                            Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out raw))
                        {
                            loaded.Add(new CalibrationPoint(pUm, raw));
                        }
                    }
                }
                if (span >= 1000 && loaded.Count >= 2)
                {
                    autoCalBackupSpanUm = span;
                    autoCalBackupTimeText = timeTxt;
                    autoCalBackupPoints.Clear();
                    autoCalBackupPoints.AddRange(loaded);
                }
            }
            catch { }
        }

        internal void LoadUserPreferences()
        {
            LoadAutoCalBackup();
            string cfgPath = ResolveUserConfigPath();
            if (String.IsNullOrEmpty(cfgPath)) return;
            try
            {
                if (!File.Exists(cfgPath)) return;
                string[] lines = File.ReadAllLines(cfgPath, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (String.IsNullOrWhiteSpace(line)) continue;
                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("#", StringComparison.Ordinal) || trimmed.StartsWith(";", StringComparison.Ordinal)) continue;
                    int eq = trimmed.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = trimmed.Substring(0, eq).Trim();
                    string val = trimmed.Substring(eq + 1).Trim();
                    if (String.Equals(key, PrefKeyMotionLogExportDir, StringComparison.OrdinalIgnoreCase))
                    {
                        string normalized;
                        if (String.IsNullOrEmpty(val))
                        {
                            CustomMotionLogExportDir = null;
                        }
                        else if (TryNormalizeExportDirectoryPath(val, out normalized) && !File.Exists(normalized))
                        {
                            CustomMotionLogExportDir = String.Equals(normalized, DefaultMotionLogExportDir, StringComparison.OrdinalIgnoreCase)
                                ? null
                                : normalized;
                        }
                        else
                        {
                            CustomMotionLogExportDir = null;
                        }
                    }
                }
            }
            catch
            {
                // Ignore corrupted/unreadable config files and keep safe defaults.
            }
        }

        internal bool SaveUserPreferences(out string error)
        {
            error = null;
            string cfgPath = ResolveUserConfigPath();
            if (String.IsNullOrEmpty(cfgPath)) return true;
            string tmpPath = null;
            try
            {
                string cfgDir = Path.GetDirectoryName(cfgPath);
                if (!String.IsNullOrEmpty(cfgDir)) Directory.CreateDirectory(cfgDir);

                List<string> lines = new List<string>();
                bool updated = false;
                string storedVal = HasCustomMotionLogExportDir ? EffectiveMotionLogExportDir : "";
                if (File.Exists(cfgPath))
                {
                    string[] existing = File.ReadAllLines(cfgPath, Encoding.UTF8);
                    for (int i = 0; i < existing.Length; i++)
                    {
                        string line = existing[i];
                        string trimmed = line.Trim();
                        int eq = trimmed.IndexOf('=');
                        if (eq > 0 && !trimmed.StartsWith("#", StringComparison.Ordinal) && !trimmed.StartsWith(";", StringComparison.Ordinal))
                        {
                            string key = trimmed.Substring(0, eq).Trim();
                            if (String.Equals(key, PrefKeyMotionLogExportDir, StringComparison.OrdinalIgnoreCase))
                            {
                                if (!updated)
                                {
                                    lines.Add(PrefKeyMotionLogExportDir + "=" + storedVal);
                                    updated = true;
                                }
                                continue;
                            }
                        }
                        lines.Add(line);
                    }
                }
                if (lines.Count == 0) lines.Add("# StrokeLink user preferences");
                if (!updated) lines.Add(PrefKeyMotionLogExportDir + "=" + storedVal);

                tmpPath = cfgPath + ".tmp." + Guid.NewGuid().ToString("N");
                File.WriteAllLines(tmpPath, lines.ToArray(), new UTF8Encoding(false));
                if (!MoveFileEx(tmpPath, cfgPath, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
                {
                    File.Copy(tmpPath, cfgPath, true);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (!String.IsNullOrEmpty(tmpPath))
                {
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                }
            }
        }

        internal void ToggleExportPathPopup()
        {
            if (confirmationActive) return;
            if (popupOpen && popupKind == "exportLog") ClosePopup();
            else { popupKind = "exportLog"; rolePopupRow = -1; popupOpen = true; }
            RequestFrame();
        }

        internal bool SetDefaultMotionLogExportDir(string directory)
        {
            string normalized;
            if (!TryNormalizeExportDirectoryPath(directory, out normalized))
            {
                Feedback("默认导出路径无效，请选择有效的本地或网络文件夹。", true);
                Notify("导出路径无效", true);
                RequestFrame();
                return false;
            }
            if (File.Exists(normalized))
            {
                Feedback("所选路径是文件而非文件夹，请重新选择目录。", true);
                Notify("所选路径不是文件夹", true);
                RequestFrame();
                return false;
            }
            bool isDefault = String.Equals(normalized, DefaultMotionLogExportDir, StringComparison.OrdinalIgnoreCase);
            CustomMotionLogExportDir = isDefault ? null : normalized;
            string saveErr;
            if (!SaveUserPreferences(out saveErr))
            {
                Feedback("已更新本次会话的默认导出路径，但写入配置失败：" + saveErr, true);
                Notify("路径已生效（配置保存失败）", true);
            }
            else if (isDefault)
            {
                Feedback("已恢复默认日志导出路径：" + DefaultMotionLogExportDir, false);
                Notify("已使用默认导出路径 (logs)", false);
            }
            else
            {
                Feedback("已设置默认日志导出路径：" + CustomMotionLogExportDir, false);
                Notify("默认导出路径已保存", false);
            }
            RequestFrame();
            return true;
        }

        internal void ResetDefaultMotionLogExportDir()
        {
            if (confirmationActive) return;
            ClosePopup();
            if (!HasCustomMotionLogExportDir)
            {
                Feedback("当前已是默认日志导出路径：" + DefaultMotionLogExportDir, false);
                RequestFrame();
                return;
            }
            CustomMotionLogExportDir = null;
            string saveErr;
            if (!SaveUserPreferences(out saveErr))
            {
                Feedback("已恢复本次会话的默认导出路径，但写入配置失败：" + saveErr, true);
                Notify("已恢复默认路径（配置保存失败）", true);
            }
            else
            {
                Feedback("已恢复默认日志导出路径：" + DefaultMotionLogExportDir, false);
                Notify("已恢复默认导出路径 (logs)", false);
            }
            RequestFrame();
        }

        internal void ChooseDefaultMotionLogExportDir()
        {
            if (confirmationActive) return;
            ClosePopup();
            FlushWindowFrameImmediately();
            string initialDir = ResolveExistingAncestorDirectory(EffectiveMotionLogExportDir);
            string picked;
            bool cancelled = false;
            string pickError = null;
            if (TestPickExportFolder != null)
            {
                picked = TestPickExportFolder(initialDir);
                cancelled = picked == null;
            }
            else
            {
                picked = PickFolderNative(initialDir, "选择运动日志默认导出路径", out cancelled, out pickError);
            }
            if (picked == null)
            {
                if (!cancelled && !String.IsNullOrEmpty(pickError))
                {
                    Feedback(pickError, true);
                    Notify("导出路径无效", true);
                }
                RequestFrame();
                return;
            }
            SetDefaultMotionLogExportDir(picked);
        }

        internal void OpenDefaultMotionLogExportDir()
        {
            if (confirmationActive) return;
            ClosePopup();
            FlushWindowFrameImmediately();
            string dir = EffectiveMotionLogExportDir;
            try
            {
                if (File.Exists(dir)) throw new IOException("目标路径是文件而非文件夹。");
                Directory.CreateDirectory(dir);
                if (TestOpenFolder != null)
                {
                    TestOpenFolder(dir);
                }
                else
                {
                    string target = dir.EndsWith("\\", StringComparison.Ordinal) ? dir : (dir + "\\");
                    using (Process proc = Process.Start(new ProcessStartInfo { FileName = target, Verb = "open", UseShellExecute = true })) { }
                }
                Feedback("已打开日志导出目录：" + dir, false);
            }
            catch (Exception ex)
            {
                Feedback("无法打开日志导出目录：" + ex.Message, true);
                Notify("打开导出目录失败", true);
            }
            RequestFrame();
        }

        internal void ExportMotionLog()
        {
            if (confirmationActive) return;
            if (popupOpen && popupKind == "exportLog") ClosePopup();
            ExportMotionLogToDirectory(CustomMotionLogExportDir);
        }

        internal string ExportMotionLogToDirectory(string directory)
        {
            if (motionRuns.Count == 0)
            {
                Feedback("尚无推杆目标运动记录；请先执行至少一次“移动到目标位置”后再导出。", false);
                Notify("尚无目标运动记录可导出", false);
                return null;
            }
            try
            {
                bool useDefault = String.IsNullOrWhiteSpace(directory);
                string dir = useDefault ? DefaultMotionLogExportDir : directory.Trim();
                Directory.CreateDirectory(dir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                string stem = "StrokeLink_MotionLog_" + stamp;
                string mdPath = Path.Combine(dir, stem + ".md");
                string csvPath = Path.Combine(dir, stem + ".csv");
                int suffix = 1;
                while (File.Exists(mdPath) || File.Exists(csvPath))
                {
                    string nextStem = stem + "_" + suffix++;
                    mdPath = Path.Combine(dir, nextStem + ".md");
                    csvPath = Path.Combine(dir, nextStem + ".csv");
                }

                UTF8Encoding utf8Bom = new UTF8Encoding(true);
                File.WriteAllText(mdPath, BuildMotionLogMarkdown(Path.GetFileName(csvPath)), utf8Bom);
                File.WriteAllText(csvPath, BuildMotionLogCsv(), utf8Bom);
                LastExportedMotionLogMdPath = mdPath;
                LastExportedMotionLogCsvPath = csvPath;

                string dirLabel = useDefault ? "logs" : dir;
                string msg = "已导出 " + motionRuns.Count + " 次推杆运行日志：" + Path.Combine(dirLabel, Path.GetFileName(mdPath)) + "（含配套 CSV 轨迹表）";
                Feedback(msg, false);
                Notify("已导出运行日志：" + Path.GetFileName(mdPath), false);
                return mdPath;
            }
            catch (Exception ex)
            {
                Feedback("导出运动日志失败：" + ex.Message, true);
                Notify("导出失败：" + ex.Message, true);
                return null;
            }
        }

        private string BuildMotionLogMarkdown(string companionCsvName)
        {
            StringBuilder sb = new StringBuilder(8192);
            int completed = 0, failed = 0, firstHit = 0, totalCorr = 0, maxAbsFinalErr = 0;
            for (int i = 0; i < motionRuns.Count; i++)
            {
                MotionRunRecord r = motionRuns[i];
                if (r.Completed && r.Outcome == "REACHED")
                {
                    completed++;
                    if (r.FirstStopWithinTolerance && r.Corrections.Count == 0) firstHit++;
                    totalCorr += r.Corrections.Count;
                    int absErr = Math.Abs(r.FinalErrUm);
                    if (absErr > maxAbsFinalErr) maxAbsFinalErr = absErr;
                }
                else if (r.Completed && r.Outcome != "SUPERSEDED" && r.Outcome != "STOPPED")
                {
                    failed++;
                }
            }

            sb.AppendLine("# StrokeLink 推杆行程闭环控制运行诊断日志");
            sb.AppendLine();
            sb.AppendLine("- **导出时间**：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine("- **上位机版本**：StrokeLink " + AppInfo.Version + "（Protocol Rev 8 · 1 µm 精度）");
            sb.AppendLine("- **配套轨迹数据表**：`" + companionCsvName + "`（可直接用 Excel / Python / VOFA+ 打开绘制位移-误差-电流曲线）");
            sb.AppendLine("- **累计记录行程数**：" + motionRuns.Count + " 次（成功到位 " + completed + " 次，失败/未稳 " + failed + " 次，一次制动即入容差 " + firstHit +
                " 次，成功均纠偏 " + (completed > 0 ? ((double)totalCorr / completed).ToString("0.00", CultureInfo.InvariantCulture) : "0.00") +
                " 次，到位最大剩余偏差 " + FmtMm3(maxAbsFinalErr) + " mm）");
            sb.AppendLine();

            for (int i = 0; i < motionRuns.Count; i++)
            {
                MotionRunRecord r = motionRuns[i];
                int travelUm = (r.StartPosUm >= 0 && r.CommandedTargetUm >= 0) ? (r.CommandedTargetUm - r.StartPosUm) : 0;
                int avgCurrent = r.CurrentSamples > 0 ? (int)(r.SumCurrentMa / r.CurrentSamples) : 0;
                sb.AppendLine("## 运行 #" + r.RunId + " — 目标 " + FmtMm3(r.CommandedTargetUm) + " mm（" + OutcomeLabel(r.Outcome) + "）");
                sb.AppendLine();
                sb.AppendLine("- **启动时刻 / 数据源**：" + r.StartLocalTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) +
                    " · " + r.PortLabel + (r.SawFirmwareTrace ? "（含固件 10 ms 级 `M,*` 实时伺服埋点）" : "（100 ms `T` 遥测重建）"));
                sb.AppendLine("- **控制参数快照**：总行程 `" + FmtMm3(r.SpanUm) + " mm` | 运行 PWM `" + r.SpeedPercent +
                    "%` | 接近减速区 `" + FmtMm3(r.NearTargetUm) + " mm @ " + r.NearTargetDuty + "%` | 到位容差 `" +
                    FmtMm3(r.ToleranceUm) + " mm (" + r.ToleranceUm + " µm)` | 限流 `" + r.CurrentLimitMa + " mA` | 标定点数 `" + r.CalPointCount + "`");
                sb.AppendLine("- **1. 启动状态**：起始位置 `" + FmtMm3(r.StartPosUm) + " mm`（ADC `" + (r.StartRaw >= 0 ? r.StartRaw.ToString(CultureInfo.InvariantCulture) : "—") +
                    "`）→ 目标位置 `" + FmtMm3(r.CommandedTargetUm) + " mm`（计划位移 `" + FmtSignedMm3(travelUm) + " mm`，方向：**" +
                    (travelUm >= 0 ? "伸出" : "缩回") + "**）");

                if (r.SawNear)
                {
                    sb.AppendLine("- **2. 靠近减速**：`+" + r.NearElapsedMs + " ms` 进入接近区，位置 `" + FmtMm3(r.NearPosUm) +
                        " mm`，剩余误差 `" + FmtSignedMm3(r.NearErrUm) + " mm`，比例减速起始 PWM `" + r.NearDuty + "%`，接近速度 `" +
                        (r.NearVelUmPerSec / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " mm/s`");
                }
                else
                {
                    sb.AppendLine("- **2. 靠近减速**：起始点已在接近减速区内（直接按比例斜坡/微步驱动）");
                }

                if (r.SawFirstBrake)
                {
                    sb.AppendLine("- **3. 首次制动点**：`+" + r.FirstBrakeElapsedMs + " ms` 切断驱动并投入 H 桥短接制动，触发位置 `" +
                        FmtMm3(r.FirstBrakePosUm) + " mm`，瞬时误差 `" + FmtSignedMm3(r.FirstBrakeErrUm) + " mm`，PD 速度制动提前量 `" +
                        FmtMm3(r.FirstBrakeLeadUm) + " mm`");
                }

                if (r.HasFirstSettle)
                {
                    sb.AppendLine("- **4. 首次停稳结果**：`+" + r.FirstSettleElapsedMs + " ms` 停稳于 **`" + FmtMm3(r.FirstSettlePosUm) +
                        " mm`**（ADC `" + r.FirstSettleRaw + "`），初停误差 **`" + FmtSignedMm3(r.FirstSettleErrUm) + " mm`（`" +
                        r.FirstSettleErrUm + " µm`）** → " +
                        (r.FirstStopWithinTolerance ? "**一次停准（已在设定容差内）**" : "**首次未停准（超出容差，进入微脉冲纠偏）**"));
                }

                if (r.Corrections.Count > 0)
                {
                    sb.AppendLine("- **5. 纠偏全过程明细**（共 **" + r.Corrections.Count + "** 次纠偏，正反向换向 **" + r.DirectionReversals + "** 次）：");
                    sb.AppendLine();
                    sb.AppendLine("| 纠偏序号 | 触发时刻 | 模式 | 方向 | PWM | 脉宽 | 纠偏前位置 | 纠偏前误差 | 纠偏停稳位置 | 纠偏后剩余误差 | 单步实际位移 |");
                    sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
                    for (int c = 0; c < r.Corrections.Count; c++)
                    {
                        MotionCorrectionStep s = r.Corrections[c];
                        string modeName = s.Mode == "P" ? "微脉冲" : s.Mode == "C" ? "连续比例" : "遥测推断";
                        string settledPos = s.HasSettled ? (FmtMm3(s.SettledPosUm) + " mm") : "—";
                        string settledErr = s.HasSettled ? (FmtSignedMm3(s.SettledErrUm) + " mm") : "—";
                        string stepMove = s.HasSettled ? (FmtSignedMm3(s.SettledPosUm - s.TriggerPosUm) + " mm") : "—";
                        sb.AppendLine(String.Format(CultureInfo.InvariantCulture,
                            "| #{0} | +{1} ms | {2} | {3} | {4}% | {5} | {6} mm | {7} mm | {8} | {9} | {10} |",
                            s.Attempt, s.StartElapsedMs, modeName, s.DirectionSign >= 0 ? "伸出(+)" : "缩回(-)",
                            s.DutyPercent, s.PulseMs > 0 ? (s.PulseMs + " ms") : "连续",
                            FmtMm3(s.TriggerPosUm), FmtSignedMm3(s.TriggerErrUm), settledPos, settledErr, stepMove));
                    }
                    sb.AppendLine();
                }
                else
                {
                    sb.AppendLine("- **5. 纠偏全过程明细**：0 次纠偏（一次制动直接停稳到位）");
                }

                sb.AppendLine("- **6. 最终结果与电控指标**：最终位置 **`" + FmtMm3(r.FinalPosUm) + " mm`** | 最终误差 **`" +
                    FmtSignedMm3(r.FinalErrUm) + " mm`（`" + r.FinalErrUm + " µm`）** | 总耗时 `" + r.TotalDurationMs +
                    " ms` | 峰值/平均电流 `" + r.PeakCurrentMa + " / " + avgCurrent + " mA` | ADC 变化区间 `" +
                    (r.MaxRaw >= 0 ? (r.MinRaw + " .. " + r.MaxRaw) : "—") + "`");

                // Automated engineering tuning hint based on measured run physics
                sb.AppendLine("- **算法调参诊断建议**：" + BuildRunDiagnosticAdvice(r, travelUm));
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private static string BuildRunDiagnosticAdvice(MotionRunRecord r, int travelUm)
        {
            List<string> notes = new List<string>();
            int singleCodeUm = Math.Max(10, r.SpanUm / 2000);
            if (r.ToleranceUm < singleCodeUm / 2)
                notes.Add("当前到位容差 (" + FmtMm3(r.ToleranceUm) + " mm) 小于机械单步微脉冲分辨率，建议实机将到位容差设为 0.015–0.030 mm 以兼顾精度与停稳速度。");
            if (r.HasFirstSettle && travelUm != 0 && Math.Sign(r.FirstSettleErrUm) != 0 &&
                Math.Sign(r.FirstSettleErrUm) != Math.Sign(travelUm) && Math.Abs(r.FirstSettleErrUm) > Math.Max(80, r.ToleranceUm))
            {
                notes.Add("首次停稳沿原运动方向过冲了 " + FmtMm3(Math.Abs(r.FirstSettleErrUm)) +
                    " mm，说明机构高速惯性较大；可适当增大【接近距离】（如 +1.0 mm）或降低【接近 PWM】（如 -10%）。");
            }
            if (r.DirectionReversals >= 2)
                notes.Add("纠偏阶段出现 " + r.DirectionReversals + " 次正反向换向，建议降低【接近 PWM】或检查丝母/齿轮机械回差。");
            bool sawStiction = false;
            for (int i = 0; i < r.Corrections.Count; i++)
            {
                if (r.Corrections[i].HasSettled && Math.Abs(r.Corrections[i].SettledPosUm - r.Corrections[i].TriggerPosUm) < 8)
                { sawStiction = true; break; }
            }
            if (sawStiction)
                notes.Add("检测到部分微脉冲位移 < 0.008 mm（静摩擦死区或换向空程吃掉脉冲），固件自适应增益已自动抬升后续脉宽破除静摩擦。");
            if (r.Outcome == "REACHED" && notes.Count == 0)
                notes.Add("本次减速、短接制动与停稳收敛理想，无往复振荡，参数匹配良好。");
            else if (r.Outcome != "REACHED" && notes.Count == 0)
                notes.Add("本次未以正常到位结束（状态：" + OutcomeLabel(r.Outcome) + "），请结合上方轨迹与电流峰值排查负载或线束接触。");
            return String.Join(" ", notes.ToArray());
        }

        private string BuildMotionLogCsv()
        {
            StringBuilder sb = new StringBuilder(16384);
            sb.AppendLine("RunId,StartTime,ElapsedMs,EventType,State,StartMm,TargetMm,PositionMm,PositionUm,ErrorMm,ErrorUm,ToleranceMm,RawAdc,CurrentMa,CorrAttempt,CorrMode,CorrDir,DutyPct,PulseMs,Outcome,Detail");
            for (int i = 0; i < motionRuns.Count; i++)
            {
                MotionRunRecord r = motionRuns[i];
                string startStr = r.StartLocalTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                string startMm = r.StartPosUm >= 0 ? FmtMm3(r.StartPosUm) : "";
                string targetMm = r.CommandedTargetUm >= 0 ? FmtMm3(r.CommandedTargetUm) : "";
                string tolMm = FmtMm3(r.ToleranceUm);
                for (int j = 0; j < r.Timeline.Count; j++)
                {
                    MotionSampleEntry e = r.Timeline[j];
                    sb.Append(r.RunId.ToString(CultureInfo.InvariantCulture)).Append(',');
                    sb.Append(CsvCell(startStr)).Append(',');
                    sb.Append(e.ElapsedMs.ToString(CultureInfo.InvariantCulture)).Append(',');
                    sb.Append(CsvCell(e.Kind)).Append(',');
                    sb.Append(CsvCell(e.State)).Append(',');
                    sb.Append(startMm).Append(',');
                    sb.Append(targetMm).Append(',');
                    sb.Append(e.PosUm >= 0 ? FmtMm3(e.PosUm) : "").Append(',');
                    sb.Append(e.PosUm.ToString(CultureInfo.InvariantCulture)).Append(',');
                    sb.Append(e.PosUm >= 0 && e.TargetUm >= 0 ? FmtSignedMm3(e.ErrUm) : "").Append(',');
                    sb.Append(e.ErrUm.ToString(CultureInfo.InvariantCulture)).Append(',');
                    sb.Append(tolMm).Append(',');
                    sb.Append(e.Raw.ToString(CultureInfo.InvariantCulture)).Append(',');
                    sb.Append(e.CurrentMa.ToString(CultureInfo.InvariantCulture)).Append(',');
                    sb.Append(e.CorrAttempt.ToString(CultureInfo.InvariantCulture)).Append(',');
                    sb.Append(CsvCell(e.CorrMode)).Append(',');
                    sb.Append(e.CorrDir.ToString(CultureInfo.InvariantCulture)).Append(',');
                    sb.Append(e.DutyPct.ToString(CultureInfo.InvariantCulture)).Append(',');
                    sb.Append(e.PulseMs.ToString(CultureInfo.InvariantCulture)).Append(',');
                    sb.Append(CsvCell(r.Outcome)).Append(',');
                    sb.AppendLine(CsvCell(e.Detail));
                }
            }
            return sb.ToString();
        }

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
