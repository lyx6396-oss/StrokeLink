using System;
using System.Collections.Generic;
using System.Globalization;

namespace StrokeController
{
    internal sealed class Telemetry
    {
        public int Raw, Position, Target, Current, Mask, Span, Speed, Tolerance, Limit, Invert, Count, Dirty, Capacity, NearTargetTenth, NearTargetDuty, StartupDelayMs, OverCurrentConfirmMs;
        public string State, Status, Fault;
        public bool PositionValid { get { return Raw >= 0 && Mask == 3 && Count >= 2 && Position >= 0 && Position <= Span && (Status == "OK" || Status == "TARGET_REACHED"); } }
        public static bool TryParse(string line, out Telemetry value)
        {
            value = null;
            string[] p = line.Split(',');
            if (p.Length != 22 || p[0] != "T" || p[14] != "7") return false;
            int[] n = new int[17];
            int[] indexes = { 1, 2, 3, 7, 8, 9, 10, 11, 12, 13, 15, 16, 17, 18, 19, 20, 21 };
            for (int i = 0; i < indexes.Length; i++)
                if (!Int32.TryParse(p[indexes[i]], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return false;
            if (n[0] < -1 || n[0] > 4095 || n[1] < -1 || n[1] > 5000 || n[2] < -1 || n[2] > 5000 ||
                n[4] < 0 || n[4] > 3 || n[5] < 10 || n[5] > 5000 || n[6] < 25 || n[6] > 100 ||
                n[7] < 0 || n[7] > 50 || n[8] < 0 || n[8] > 1200 || n[9] < 0 || n[9] > 1 ||
                n[10] < 0 || n[10] > 249 || n[11] < 0 || n[11] > 1 || n[12] < 2 || n[12] > 249 ||
                n[10] > n[12] || n[12] > 249 || n[13] < 1 || n[13] > 100 ||
                n[14] < 25 || n[14] > 100 || n[15] < 0 || n[15] > 2550 || n[15] % 10 != 0 ||
                n[16] < 0 || n[16] > 2550 || n[16] % 10 != 0 ||
                n[3] < 0 || n[1] > n[5] || n[2] > n[5]) return false;
            if (p[4] != "IDLE" && p[4] != "MOVE" && p[4] != "SETTLE" && p[4] != "JOG_EXT" && p[4] != "JOG_RET") return false;
            if (Array.IndexOf(new[] { "OK", "TARGET_REACHED", "UNCALIBRATED", "SENSOR_INVALID", "ADC_ERROR" }, p[5]) < 0 ||
                Array.IndexOf(new[] { "NONE", "OVERCURRENT", "STALL", "MOVE_TIMEOUT", "POSITION_UNSTABLE" }, p[6]) < 0) return false;
            if ((p[5] == "OK" || p[5] == "TARGET_REACHED") && (n[0] < 0 || n[4] != 3 || n[10] < 2 || n[1] < 0)) return false;
            value = new Telemetry
            {
                Raw = n[0], Position = n[1], Target = n[2], Current = n[3], Mask = n[4], Span = n[5],
                Speed = n[6], Tolerance = n[7], Limit = n[8], Invert = n[9], Count = n[10], Dirty = n[11], Capacity = n[12],
                NearTargetTenth = n[13], NearTargetDuty = n[14], StartupDelayMs = n[15], OverCurrentConfirmMs = n[16],
                State = p[4], Status = p[5], Fault = p[6]
            };
            return true;
        }
    }

    internal sealed class CalibrationPoint
    {
        public int Position, Raw;
        public CalibrationPoint(int position, int raw) { Position = position; Raw = raw; }
        public static bool TryParseList(string line, int span, int capacity, out List<CalibrationPoint> points)
        {
            points = new List<CalibrationPoint>();
            string[] p = line.Split(','); int count, sign = 0;
            if (p.Length < 2 || p[0] != "C" || !Int32.TryParse(p[1], out count) || count < 0 || count > capacity || p.Length != 2 + count * 2) return false;
            for (int i = 0; i < count; i++)
            {
                int pos, raw;
                if (!Int32.TryParse(p[2 + i * 2], out pos) || !Int32.TryParse(p[3 + i * 2], out raw) || pos < 0 || pos > span || raw < 0 || raw > 4095) return false;
                if (i > 0)
                {
                    int delta = raw - points[i - 1].Raw;
                    if (pos - points[i - 1].Position < 5 || Math.Abs(delta) < 8 || (sign != 0 && Math.Sign(delta) != sign)) return false;
                    sign = Math.Sign(delta);
                }
                points.Add(new CalibrationPoint(pos, raw));
            }
            if (points.Count > 1 && points[0].Position == 0 && points[points.Count - 1].Position == span && Math.Abs(points[points.Count - 1].Raw - points[0].Raw) < 100) return false;
            return true;
        }
    }

    internal sealed class PendingCommand
    {
        public string Text, Expected;
        public PendingCommand(string text, string expected) { Text = text; Expected = expected; }
    }
}