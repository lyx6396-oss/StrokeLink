using System;
using System.Collections.Generic;
using System.Globalization;

namespace StrokeController
{
    // Protocol revision 8: position fields in T, C and CAL_MEASURED are integer micrometres.
    // Commands use decimal millimetres. Only round when painting the UI.
    internal static class Distance
    {
        public const int UmPerMm = 1000;
        public const int MaxSpan = 500 * UmPerMm;
        public const int MinimumSpacing = UmPerMm / 2;
        public static decimal Mm(int um) { return (decimal)um / UmPerMm; }
        public static int Um(decimal mm) { return (int)Math.Round(mm * UmPerMm, MidpointRounding.AwayFromZero); }
        public static string Exact(decimal mm) { return mm.ToString("0.00#", CultureInfo.InvariantCulture); }
        public static string Display(decimal mm) { return mm.ToString("0.00", CultureInfo.InvariantCulture); }
    }

    internal sealed class Telemetry
    {
        public int Raw, Position, Target, Current, Mask, Span, Speed, Tolerance, Limit, Invert, Count, Dirty, Capacity, NearTargetUm, NearTargetDuty, StartupDelayMs, OverCurrentConfirmMs;
        public string State, Status, Fault;
        public bool PositionValid { get { return Raw >= 0 && Mask == 3 && Count >= 2 && Position >= 0 && Position <= Span && (Status == "OK" || Status == "TARGET_REACHED"); } }
        public static bool TryParse(string line, out Telemetry value)
        {
            value = null;
            string[] p = line.Split(',');
            if (p.Length != 22 || p[0] != "T" || p[14] != "8") return false;
            int[] n = new int[17];
            int[] indexes = { 1, 2, 3, 7, 8, 9, 10, 11, 12, 13, 15, 16, 17, 18, 19, 20, 21 };
            for (int i = 0; i < indexes.Length; i++)
                if (!Int32.TryParse(p[indexes[i]], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return false;
            if (n[0] < -1 || n[0] > 4095 || n[1] < -1 || n[1] > Distance.MaxSpan || n[2] < -1 || n[2] > Distance.MaxSpan ||
                n[4] < 0 || n[4] > 3 || n[5] < Distance.UmPerMm || n[5] > Distance.MaxSpan || n[6] < 25 || n[6] > 100 ||
                n[7] < 0 || n[7] > 5 * Distance.UmPerMm || n[8] < 0 || n[8] > 1200 || n[9] < 0 || n[9] > 1 ||
                n[10] < 0 || n[10] > 249 || n[11] < 0 || n[11] > 1 || n[12] < 2 || n[12] > 249 ||
                n[10] > n[12] || n[13] < 1 || n[13] > 10 * Distance.UmPerMm ||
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
                NearTargetUm = n[13], NearTargetDuty = n[14], StartupDelayMs = n[15], OverCurrentConfirmMs = n[16],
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
            if (p.Length < 2 || p[0] != "C" || !Int32.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count < 0 || count > capacity || p.Length != 2 + count * 2) return false;
            for (int i = 0; i < count; i++)
            {
                int pos, raw;
                if (!Int32.TryParse(p[2 + i * 2], NumberStyles.Integer, CultureInfo.InvariantCulture, out pos) || !Int32.TryParse(p[3 + i * 2], NumberStyles.Integer, CultureInfo.InvariantCulture, out raw) || pos < 0 || pos > span || raw < 0 || raw > 4095) return false;
                if (i > 0)
                {
                    int delta = raw - points[i - 1].Raw;
                    if (pos - points[i - 1].Position < Distance.MinimumSpacing || Math.Abs(delta) < 8 || (sign != 0 && Math.Sign(delta) != sign)) return false;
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

    internal struct AutoCalSample
    {
        internal double TimeMs;
        internal int RawAdc;
    }

    internal sealed class AutoCalResult
    {
        internal List<CalibrationPoint> Points;
        internal int ExtendPassCount;
        internal int RetractPassCount;
        internal int MaxBidirectionalDiffAdc;
        internal double MaxNonlinearityMm;
    }

    internal static class AutoCalibrationBuilder
    {
        private const int FirmwareMinPosStepUm = 500;
        private const int FirmwareMinAdcStep = 8;
        private const double FirmwareJogMarginUm = 200.0;

        internal static AutoCalResult BuildTable(
            int spanUm,
            int adcMin,
            int adcMax,
            IList<List<AutoCalSample>> extendPasses,
            IList<List<AutoCalSample>> retractPasses,
            int targetSegments)
        {
            if (spanUm < 1000) return null;
            int totalAdcSpan = Math.Abs(adcMax - adcMin);
            if (totalAdcSpan < FirmwareMinAdcStep * 2) return null;

            bool ascending = adcMax > adcMin;
            int maxByPos = Math.Max(2, spanUm / 600);
            int maxByAdc = Math.Max(2, totalAdcSpan / 16);
            int seg = Math.Max(2, Math.Min(Math.Max(2, targetSegments), Math.Min(maxByPos, maxByAdc)));
            double uMargin = Math.Min(0.05, FirmwareJogMarginUm / Math.Max(1000.0, (double)spanUm));

            List<double[]> extResampled = new List<double[]>();
            if (extendPasses != null)
            {
                for (int i = 0; i < extendPasses.Count; i++)
                {
                    double[] arr = ResamplePass(extendPasses[i], seg, uMargin, false);
                    if (arr != null) extResampled.Add(arr);
                }
            }
            List<double[]> retResampled = new List<double[]>();
            if (retractPasses != null)
            {
                for (int i = 0; i < retractPasses.Count; i++)
                {
                    double[] arr = ResamplePass(retractPasses[i], seg, uMargin, true);
                    if (arr != null) retResampled.Add(arr);
                }
            }
            if (extResampled.Count == 0 && retResampled.Count == 0) return null;

            double[] fused = new double[seg + 1];
            fused[0] = adcMin;
            fused[seg] = adcMax;
            int maxBiDiff = 0;
            double maxNonlinAdc = 0.0;

            for (int k = 1; k < seg; k++)
            {
                bool hasExt = extResampled.Count > 0;
                bool hasRet = retResampled.Count > 0;
                double extVal = hasExt ? MedianAt(extResampled, k) : 0.0;
                double retVal = hasRet ? MedianAt(retResampled, k) : 0.0;
                double val;
                if (hasExt && hasRet)
                {
                    val = 0.5 * (extVal + retVal);
                    int diff = (int)Math.Round(Math.Abs(extVal - retVal));
                    if (diff > maxBiDiff) maxBiDiff = diff;
                }
                else
                {
                    val = hasExt ? extVal : retVal;
                }
                fused[k] = val;

                double linearAdc = adcMin + (adcMax - adcMin) * (k / (double)seg);
                double nonlin = Math.Abs(val - linearAdc);
                if (nonlin > maxNonlinAdc) maxNonlinAdc = nonlin;
            }

            // Enforce monotonicity & endpoint bounds using bidirectional isotonic clamp
            int[] rawInt = new int[seg + 1];
            rawInt[0] = adcMin;
            rawInt[seg] = adcMax;
            int lowBound = Math.Min(adcMin, adcMax);
            int highBound = Math.Max(adcMin, adcMax);
            for (int k = 1; k < seg; k++)
            {
                int r = (int)Math.Round(fused[k]);
                if (r < lowBound) r = lowBound;
                if (r > highBound) r = highBound;
                rawInt[k] = r;
            }

            // Build strictly valid CalibrationPoint list obeying >= 500 um and >= 8 ADC spacing
            List<CalibrationPoint> points = new List<CalibrationPoint>();
            points.Add(new CalibrationPoint(0, adcMin));
            int lastPos = 0;
            int lastRaw = adcMin;

            for (int k = 1; k < seg; k++)
            {
                int posUm = (int)Math.Round(spanUm * (k / (double)seg));
                if (posUm - lastPos < FirmwareMinPosStepUm || spanUm - posUm < FirmwareMinPosStepUm)
                    continue;
                int raw = rawInt[k];
                if (ascending)
                {
                    if (raw < lastRaw + FirmwareMinAdcStep) continue;
                    if (adcMax - raw < FirmwareMinAdcStep) continue;
                }
                else
                {
                    if (raw > lastRaw - FirmwareMinAdcStep) continue;
                    if (raw - adcMax < FirmwareMinAdcStep) continue;
                }
                points.Add(new CalibrationPoint(posUm, raw));
                lastPos = posUm;
                lastRaw = raw;
            }
            points.Add(new CalibrationPoint(spanUm, adcMax));

            double adcPerMm = totalAdcSpan / Math.Max(1.0, spanUm / 1000.0);
            return new AutoCalResult
            {
                Points = points,
                ExtendPassCount = extResampled.Count,
                RetractPassCount = retResampled.Count,
                MaxBidirectionalDiffAdc = maxBiDiff,
                MaxNonlinearityMm = adcPerMm > 0.1 ? (maxNonlinAdc / adcPerMm) : 0.0
            };
        }

        private static double[] ResamplePass(List<AutoCalSample> samples, int seg, double uMargin, bool reversed)
        {
            if (samples == null || samples.Count < 4) return null;
            int startRaw = samples[0].RawAdc;
            int endRaw = samples[samples.Count - 1].RawAdc;
            if (Math.Abs(endRaw - startRaw) < FirmwareMinAdcStep * 2) return null;

            int i0 = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                if (Math.Abs(samples[i].RawAdc - startRaw) >= 6)
                {
                    i0 = Math.Max(0, i - 1);
                    break;
                }
            }
            int i1 = samples.Count - 1;
            for (int i = samples.Count - 2; i >= i0; i--)
            {
                if (Math.Abs(samples[i].RawAdc - endRaw) >= 6)
                {
                    i1 = Math.Min(samples.Count - 1, i + 1);
                    break;
                }
            }
            if (i1 <= i0 + 1) return null;
            double t0 = samples[i0].TimeMs;
            double t1 = samples[i1].TimeMs;
            double dur = t1 - t0;
            if (dur < 250.0) return null;

            double activeSpan = Math.Max(0.5, 1.0 - 2.0 * uMargin);
            double[] grid = new double[seg + 1];
            for (int k = 1; k < seg; k++)
            {
                double u = k / (double)seg;
                double s = reversed ? ((1.0 - u) - uMargin) / activeSpan : (u - uMargin) / activeSpan;
                if (s < 0.0) s = 0.0;
                if (s > 1.0) s = 1.0;
                double targetT = t0 + s * dur;
                grid[k] = InterpolateAtTime(samples, i0, i1, targetT);
            }
            return grid;
        }

        private static double InterpolateAtTime(List<AutoCalSample> samples, int i0, int i1, double t)
        {
            if (t <= samples[i0].TimeMs) return samples[i0].RawAdc;
            if (t >= samples[i1].TimeMs) return samples[i1].RawAdc;
            int lo = i0, hi = i1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (samples[mid].TimeMs <= t) lo = mid;
                else hi = mid;
            }
            double dt = samples[hi].TimeMs - samples[lo].TimeMs;
            if (dt <= 1e-6) return samples[lo].RawAdc;
            double frac = (t - samples[lo].TimeMs) / dt;
            return samples[lo].RawAdc + (samples[hi].RawAdc - samples[lo].RawAdc) * frac;
        }

        private static double MedianAt(List<double[]> arrays, int idx)
        {
            int n = arrays.Count;
            if (n == 1) return arrays[0][idx];
            if (n == 2) return 0.5 * (arrays[0][idx] + arrays[1][idx]);
            double[] tmp = new double[n];
            for (int i = 0; i < n; i++) tmp[i] = arrays[i][idx];
            Array.Sort(tmp);
            return (n % 2 == 1) ? tmp[n / 2] : 0.5 * (tmp[n / 2 - 1] + tmp[n / 2]);
        }
    }
}
