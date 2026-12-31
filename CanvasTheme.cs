using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace StrokeController
{
    internal sealed class CanvasTheme
    {
        public bool IsLight;
        public Color Window, Chrome, Panel, Surface, Field, ControlFill, ControlHover, ControlLine, Line, Text, Muted, Disabled;
        public Color Primary, PrimaryHover, OnAction, AccentSoft, Success, Danger, DangerText, DangerHover, Warning;
        public Color SuccessTint, WarningTint, DangerTint, Selection, SparkBg, TableRule, RowHover, RowSelected, Tooltip;

        public static CanvasTheme Dark()
        {
            return new CanvasTheme
            {
                IsLight = false,
                Window = Rgb(0x202124), Chrome = Rgb(0x202124), Panel = Rgb(0x292a2d), Surface = Rgb(0x35363a),
                Field = Rgb(0x202124), ControlFill = Rgb(0x35363a), ControlHover = Rgb(0x3c4043), ControlLine = Rgb(0x5f6368),
                Line = Rgb(0x3c4043), Text = Rgb(0xe8eaed), Muted = Rgb(0x9aa0a6), Disabled = Rgb(0x71757a),
                Primary = Rgb(0x8ab4f8), PrimaryHover = Rgb(0xaecbfa), OnAction = Rgb(0x202124), AccentSoft = Rgb(0x39404d),
                Success = Rgb(0x81c995), Danger = Rgb(0xd93025), DangerText = Rgb(0xf28b82), DangerHover = Rgb(0xe53935),
                Warning = Rgb(0xfdd663), SuccessTint = Rgb(0x27352c), WarningTint = Rgb(0x3b3524), DangerTint = Rgb(0x3e2a2a),
                Selection = Rgb(0x3d4655), SparkBg = Rgb(0x202124), TableRule = Color.FromArgb(0x33, 0x35, 0x38),
                RowHover = Rgb(0x303134), RowSelected = Rgb(0x3d4655), Tooltip = Rgb(0x3c4043)
            };
        }
        public static CanvasTheme Light()
        {
            return new CanvasTheme
            {
                IsLight = true,
                Window = Rgb(0xf1f3f4), Chrome = Rgb(0xf8f9fa), Panel = Rgb(0xffffff), Surface = Rgb(0xf1f3f4),
                Field = Rgb(0xffffff), ControlFill = Rgb(0xf1f3f4), ControlHover = Rgb(0xe8eaed), ControlLine = Rgb(0xbdc1c6),
                Line = Rgb(0xdadce0), Text = Rgb(0x202124), Muted = Rgb(0x5f6368), Disabled = Rgb(0x80868b),
                Primary = Rgb(0x0b57d0), PrimaryHover = Rgb(0x0842a0), OnAction = Rgb(0xffffff), AccentSoft = Rgb(0xe8f0fe),
                Success = Rgb(0x137333), Danger = Rgb(0xd93025), DangerText = Rgb(0xc5221f), DangerHover = Rgb(0xb31412),
                Warning = Rgb(0xb06000), SuccessTint = Rgb(0xe6f4ea), WarningTint = Rgb(0xfef7e0), DangerTint = Rgb(0xfce8e6),
                Selection = Rgb(0xe8f0fe), SparkBg = Rgb(0xf8f9fa), TableRule = Rgb(0xe8eaed),
                RowHover = Rgb(0xf8f9fa), RowSelected = Rgb(0xe8f0fe), Tooltip = Rgb(0x3c4043)
            };
        }
        private static Color Rgb(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }
        public static Color Blend(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(a.A, (int)Math.Round(a.R + (b.R - a.R) * t), (int)Math.Round(a.G + (b.G - a.G) * t), (int)Math.Round(a.B + (b.B - a.B) * t));
        }
        public static Color Alpha(Color c, float alpha) { return Color.FromArgb((int)Math.Round(Math.Max(0, Math.Min(1, alpha)) * 255), c.R, c.G, c.B); }
    }

    internal static class UiFonts
    {
        private static readonly Dictionary<string, Font> cache = new Dictionary<string, Font>();
        private static Font Get(string family, float size, FontStyle style = FontStyle.Regular)
        {
            string key = family + "|" + size.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "|" + (int)style;
            Font font;
            if (!cache.TryGetValue(key, out font))
            {
                font = new Font(family, size, style, GraphicsUnit.Point);
                cache[key] = font;
            }
            return font;
        }
        public static Font Body { get { return Get("Microsoft YaHei UI", 9f); } }
        public static Font Small { get { return Get("Microsoft YaHei UI", 9f); } }
        public static Font SmallBold { get { return Get("Microsoft YaHei UI", 9f, FontStyle.Bold); } }
        public static Font Strong { get { return Get("Microsoft YaHei UI", 10f, FontStyle.Bold); } }
        public static Font Title { get { return Get("Microsoft YaHei UI", 11f, FontStyle.Bold); } }
        public static Font Brand { get { return Get("Microsoft YaHei UI", 13f, FontStyle.Bold); } }
        public static Font Mono { get { return Get("Consolas", 9.5f); } }
        public static Font MonoSmall { get { return Get("Consolas", 9.5f, FontStyle.Bold); } }
        public static Font MonoValue { get { return Get("Consolas", 11f, FontStyle.Bold); } }
        public static Font Position { get { return Get("Segoe UI", 37f, FontStyle.Bold); } }
        public static Font PositionUnit { get { return Get("Segoe UI", 14f, FontStyle.Regular); } }
        public static Font MeasureValue { get { return Get("Consolas", 18f, FontStyle.Bold); } }
        public static Font StatLabel { get { return Get("Microsoft YaHei UI", 9.5f); } }
        public static Font StatValue { get { return Get("Consolas", 17f, FontStyle.Bold); } }
        public static Font StatUnit { get { return Get("Microsoft YaHei UI", 9.5f); } }
        public static Font HudValue { get { return Get("Consolas", 18.5f, FontStyle.Bold); } }
        public static Font SettingsGroup { get { return Get("Microsoft YaHei UI", 10f, FontStyle.Bold); } }
        public static Font ParamValue { get { return Get("Consolas", 16.5f, FontStyle.Bold); } }
        public static Font ParamUnit { get { return Get("Consolas", 8.5f, FontStyle.Bold); } }
        public static Font ParamBadge { get { return Get("Microsoft YaHei UI", 8.2f, FontStyle.Bold); } }
        public static Font ParamState { get { return Get("Microsoft YaHei UI", 10.5f, FontStyle.Bold); } }
        public static Font GaugeLabel { get { return Get("Consolas", 9f); } }
        public static Font ModalTitle { get { return Get("Microsoft YaHei UI", 15f, FontStyle.Bold); } }
        public static Font ModalPill { get { return Get("Microsoft YaHei UI", 11f, FontStyle.Bold); } }
        public static Font ModalLabel { get { return Get("Microsoft YaHei UI", 9.5f); } }
        public static Font ModalHint { get { return Get("Microsoft YaHei UI", 9.5f); } }
        public static Font ModalOldValue { get { return Get("Consolas", 19f); } }
        public static Font ModalNewValue { get { return Get("Consolas", 21f, FontStyle.Bold); } }
        public static Font ModalDelta { get { return Get("Consolas", 9.5f, FontStyle.Bold); } }
        public static Font ModalButton { get { return Get("Microsoft YaHei UI", 10f, FontStyle.Bold); } }
    }

    internal static class Dp
    {
        public static readonly StringFormat LeftMid = Make(StringAlignment.Near, StringAlignment.Center, false);
        public static readonly StringFormat CenterMid = Make(StringAlignment.Center, StringAlignment.Center, false);
        public static readonly StringFormat RightMid = Make(StringAlignment.Far, StringAlignment.Center, false);
        public static readonly StringFormat LeftTop = Make(StringAlignment.Near, StringAlignment.Near, false);
        public static readonly StringFormat LeftMidEllipsis = Make(StringAlignment.Near, StringAlignment.Center, true);
        public static readonly StringFormat CenterMidEllipsis = Make(StringAlignment.Center, StringAlignment.Center, true);
        public static readonly StringFormat RightMidEllipsis = Make(StringAlignment.Far, StringAlignment.Center, true);
        private static StringFormat Make(StringAlignment a, StringAlignment l, bool ellipsis)
        {
            StringFormat f = new StringFormat(StringFormat.GenericTypographic);
            f.Alignment = a; f.LineAlignment = l; f.FormatFlags |= StringFormatFlags.NoWrap;
            f.Trimming = ellipsis ? StringTrimming.EllipsisCharacter : StringTrimming.None;
            return f;
        }
        public static GraphicsPath Shape(RectangleF b, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float r = Math.Max(0f, Math.Min(radius, Math.Min(b.Width, b.Height) / 2f));
            if (r <= 0.01f) { path.AddRectangle(b); return path; }
            float d = r * 2f;
            path.AddArc(b.X, b.Y, d, d, 180, 90);
            path.AddArc(b.Right - d, b.Y, d, d, 270, 90);
            path.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90);
            path.AddArc(b.X, b.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
        public static void FillRound(Graphics g, RectangleF b, float r, Color fill)
        {
            if (fill.A == 0 || b.Width <= 0 || b.Height <= 0) return;
            using (GraphicsPath p = Shape(b, r)) using (Brush br = new SolidBrush(fill)) g.FillPath(br, p);
        }
        public static void StrokeRound(Graphics g, RectangleF b, float r, Color stroke, float width = 1f)
        {
            if (stroke.A == 0 || b.Width <= 0 || b.Height <= 0) return;
            RectangleF rr = new RectangleF(b.X + width / 2f, b.Y + width / 2f, Math.Max(0, b.Width - width), Math.Max(0, b.Height - width));
            using (GraphicsPath p = Shape(rr, Math.Max(0, r - width / 2f))) using (Pen pen = new Pen(stroke, width)) g.DrawPath(pen, p);
        }
        public static void Round(Graphics g, RectangleF b, float r, Color fill, Color border, float borderWidth = 1f)
        {
            using (GraphicsPath p = Shape(b, r))
            {
                if (fill.A != 0) using (Brush br = new SolidBrush(fill)) g.FillPath(br, p);
                if (border.A != 0)
                {
                    RectangleF rr = new RectangleF(b.X + borderWidth / 2f, b.Y + borderWidth / 2f, Math.Max(0, b.Width - borderWidth), Math.Max(0, b.Height - borderWidth));
                    using (GraphicsPath p2 = Shape(rr, Math.Max(0, r - borderWidth / 2f))) using (Pen pen = new Pen(border, borderWidth)) g.DrawPath(pen, p2);
                }
            }
        }
        public static void Text(Graphics g, string text, Font font, Color color, RectangleF rect, StringFormat format)
        {
            if (String.IsNullOrEmpty(text)) return;
            using (Brush b = new SolidBrush(color)) g.DrawString(text, font, b, rect, format);
        }
        public static void Text(Graphics g, string text, Font font, Color color, float x, float y, float w, float h, StringFormat format)
        {
            Text(g, text, font, color, new RectangleF(x, y, w, h), format);
        }
        public static SizeF Measure(Graphics g, string text, Font font)
        {
            if (String.IsNullOrEmpty(text)) return SizeF.Empty;
            using (StringFormat f = new StringFormat(StringFormat.GenericTypographic))
            { f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap; return g.MeasureString(text, font, 4000, f); }
        }
        public static void Line(Graphics g, Color color, float x1, float y1, float x2, float y2, float width = 1f)
        {
            using (Pen p = new Pen(color, width)) { p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; g.DrawLine(p, x1, y1, x2, y2); }
        }
        public static void Wrapped(Graphics g, string text, Font font, Color color, RectangleF rect)
        {
            if (String.IsNullOrEmpty(text)) return;
            using (StringFormat f = new StringFormat(StringFormat.GenericTypographic))
            {
                f.Alignment = StringAlignment.Near; f.LineAlignment = StringAlignment.Near;
                f.FormatFlags = 0; f.Trimming = StringTrimming.Word;
                using (Brush b = new SolidBrush(color)) g.DrawString(text, font, b, rect, f);
            }
        }
        private static void Path(Graphics g, Pen p, params float[] xy)
        {
            PointF[] pts = new PointF[xy.Length / 2];
            for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(xy[i * 2], xy[i * 2 + 1]);
            g.DrawLines(p, pts);
        }
        public static void Icon(Graphics g, string symbol, float x, float y, float size, Color color)
        {
            if (String.IsNullOrEmpty(symbol)) return;
            GraphicsState state = g.Save();
            g.TranslateTransform(x, y); g.ScaleTransform(size / 24f, size / 24f);
            using (Pen p = new Pen(color, 1.75f))
            {
                p.StartCap = p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                switch (symbol)
                {
                    case "left": Path(g, p, 12, 5, 5, 12, 12, 19); Path(g, p, 5, 12, 19, 12); break;
                    case "right": Path(g, p, 12, 5, 19, 12, 12, 19); Path(g, p, 5, 12, 19, 12); break;
                    case "target": g.DrawEllipse(p, 3, 3, 18, 18); g.DrawEllipse(p, 7, 7, 10, 10); g.DrawEllipse(p, 11, 11, 2, 2); break;
                    case "stop":
                        Path(g, p, 8, 3, 16, 3, 21, 8, 21, 16, 16, 21, 8, 21, 3, 16, 3, 8, 8, 3);
                        Path(g, p, 9, 9, 15, 15); Path(g, p, 15, 9, 9, 15); break;
                    case "up": Path(g, p, 6, 15, 12, 9, 18, 15); break;
                    case "down": Path(g, p, 6, 9, 12, 15, 18, 9); break;
                    case "plus": Path(g, p, 5, 12, 19, 12); Path(g, p, 12, 5, 12, 19); break;
                    case "activity":
                        Round(g, new RectangleF(3, 3, 18, 18), 4, Color.Transparent, color);
                        Path(g, p, 5.5f, 12, 9, 12, 11, 7.5f, 14, 16.5f, 16, 12, 18.5f, 12); break;
                    case "refresh":
                        g.DrawArc(p, 4, 4, 16, 16, 201, 110); g.DrawArc(p, 4, 4, 16, 16, 21, 110);
                        Path(g, p, 20, 5, 20, 11, 14, 11); Path(g, p, 4, 19, 4, 13, 10, 13); break;
                    case "plug":
                        Path(g, p, 9, 3, 9, 7, 15, 7, 15, 3); Path(g, p, 6, 7, 18, 7);
                        Path(g, p, 7, 8, 7, 12, 10, 15, 14, 15, 17, 12, 17, 8); Path(g, p, 12, 15, 12, 21); break;
                    case "sun":
                        g.DrawEllipse(p, 8, 8, 8, 8);
                        for (int i = 0; i < 8; i++)
                        {
                            double t = i * Math.PI / 4;
                            g.DrawLine(p, 12 + 7 * (float)Math.Cos(t), 12 + 7 * (float)Math.Sin(t), 12 + 10 * (float)Math.Cos(t), 12 + 10 * (float)Math.Sin(t));
                        }
                        break;
                    case "moon": DrawCrescentMoon(g, color, 12f, 12f, 8.5f, 1.75f); break;
                    case "trash":
                        Path(g, p, 4, 7, 20, 7);
                        Path(g, p, 9, 4, 15, 4);
                        Path(g, p, 9.5f, 4, 9.5f, 7); Path(g, p, 14.5f, 4, 14.5f, 7);
                        Path(g, p, 6, 7, 7, 20, 17, 20, 18, 7);
                        Path(g, p, 10, 10.5f, 10, 17); Path(g, p, 14, 10.5f, 14, 17);
                        break;
                    case "shield":
                        Path(g, p, 12, 3, 19, 6, 19, 13, 17, 17, 12, 21, 7, 17, 5, 13, 5, 6, 12, 3);
                        Path(g, p, 9, 12, 11, 14, 15, 10); break;
                    case "sliders":
                        Path(g, p, 4, 7, 8, 7); Path(g, p, 8, 4, 8, 10); Path(g, p, 12, 7, 20, 7);
                        Path(g, p, 4, 17, 15, 17); Path(g, p, 15, 14, 15, 20); Path(g, p, 19, 17, 20, 17); break;
                    case "ruler":
                        Path(g, p, 21, 7, 7, 21, 3, 17, 17, 3, 21, 7);
                        Path(g, p, 8, 12, 10, 14); Path(g, p, 11, 9, 13, 11); Path(g, p, 14, 6, 16, 8); break;
                    case "terminal":
                        Round(g, new RectangleF(3, 4, 18, 16), 3, Color.Transparent, color);
                        Path(g, p, 7, 9, 10, 12, 7, 15); Path(g, p, 13, 15, 17, 15); break;
                    case "layers":
                        Path(g, p, 12, 3, 21, 8, 12, 13, 3, 8, 12, 3);
                        Path(g, p, 3, 12, 12, 17, 21, 12); Path(g, p, 3, 16, 12, 21, 21, 16); break;
                    case "dot": using (Brush b = new SolidBrush(color)) g.FillEllipse(b, 7, 7, 10, 10); break;
                    case "min": Path(g, p, 6, 12, 18, 12); break;
                    case "max": g.DrawRectangle(p, 6, 6, 12, 12); break;
                    case "restore": g.DrawRectangle(p, 6, 9, 9, 9); Path(g, p, 9, 9, 9, 6, 18, 6, 18, 15, 15, 15); break;
                    case "close": Path(g, p, 6, 6, 18, 18); Path(g, p, 18, 6, 6, 18); break;
                    case "check": Path(g, p, 5, 12, 10, 17, 19, 7); break;
                    case "chevron": Path(g, p, 7, 10, 12, 15, 17, 10); break;
                    case "folder":
                        Path(g, p, 3, 6.5f, 3, 18.5f, 21, 18.5f, 21, 8.5f, 12, 8.5f, 10, 6f, 3.5f, 6f, 3, 6.5f); break;
                    case "folderOpen":
                        Path(g, p, 3, 18, 3, 6.5f, 9.5f, 6.5f, 11.5f, 8.5f, 19.5f, 8.5f, 19.5f, 11f);
                        Path(g, p, 3, 18.5f, 5.8f, 11.5f, 21.5f, 11.5f, 18.8f, 18.5f, 3, 18.5f); break;
                    case "undo":
                        DrawUndoIcon(g, color, 12f, 12f, 19f, 1.75f); break;
                    case "export":
                        Path(g, p, 4, 15, 4, 19, 20, 19, 20, 15);
                        Path(g, p, 12, 15, 12, 4);
                        Path(g, p, 8, 8, 12, 4, 16, 8); break;
                    case "import":
                        Path(g, p, 4, 15, 4, 19, 20, 19, 20, 15);
                        Path(g, p, 12, 4, 12, 15);
                        Path(g, p, 8, 11, 12, 15, 16, 11); break;
                }
            }
            g.Restore(state);
        }

        internal static string FormatPathMiddle(Graphics g, string path, Font font, float maxWidth)
        {
            if (String.IsNullOrEmpty(path)) return "";
            if (maxWidth <= 0f || Measure(g, path, font).Width <= maxWidth) return path;
            string root = "";
            try { root = System.IO.Path.GetPathRoot(path) ?? ""; } catch { root = ""; }
            string rest = root.Length > 0 && path.Length >= root.Length ? path.Substring(root.Length) : path;
            string[] segments = rest.Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0) return path;
            if (segments.Length == 1)
                return root.Length > 4 ? ("...\\" + segments[0]) : path;
            string prefix = root.Length > 0
                ? (root.EndsWith("\\", StringComparison.Ordinal) || root.EndsWith("/", StringComparison.Ordinal) ? root : root + "\\")
                : "";
            for (int keep = segments.Length - 1; keep >= 1; keep--)
            {
                string tail = String.Join("\\", segments, segments.Length - keep, keep);
                string candidate = prefix + "...\\" + tail;
                if (Measure(g, candidate, font).Width <= maxWidth) return candidate;
            }
            return "...\\" + segments[segments.Length - 1];
        }

        internal static void DrawCrescentMoon(Graphics g, Color color, float cx, float cy, float R, float strokeWidth)
        {
            float r = R * 0.82f;          // 内切圆半径
            float offset = R * 0.56f;     // 内圆向右上偏移距离
            float dx = offset * 0.7071068f, dy = -offset * 0.7071068f;
            float cx2 = cx + dx, cy2 = cy + dy;

            // 余弦定理精确求两圆交点相对连心线(-45度)的张角，确保端点 100% 重合零分叉
            float cosAlpha = (R * R + offset * offset - r * r) / (2f * R * offset);
            float cosBeta = (offset * offset + r * r - R * R) / (2f * offset * r);
            float alphaDeg = (float)(Math.Acos(Math.Max(-1f, Math.Min(1f, cosAlpha))) * 180.0 / Math.PI);
            float betaDeg = (float)(Math.Acos(Math.Max(-1f, Math.Min(1f, cosBeta))) * 180.0 / Math.PI);

            float baseAngle = -45f;
            float outerStart = baseAngle + alphaDeg;
            float outerSweep = 360f - 2f * alphaDeg;
            float innerStart = baseAngle - betaDeg + 360f;
            float innerSweep = -(360f - 2f * betaDeg);

            using (GraphicsPath path = new GraphicsPath())
            using (Pen pen = new Pen(color, strokeWidth))
            {
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                path.AddArc(cx - R, cy - R, R * 2f, R * 2f, outerStart, outerSweep);
                path.AddArc(cx2 - r, cy2 - r, r * 2f, r * 2f, innerStart, innerSweep);
                path.CloseFigure();
                g.DrawPath(pen, path);
            }
        }

        internal static void DrawUndoIcon(Graphics g, Color color, float cx, float cy, float size, float strokeWidth)
        {
            // 基于 24x24 标准网格归一化缩放
            float u = size / 24f;
            float ox = cx - 12f * u;
            float oy = cy - 12f * u;

            using (var pen = new Pen(color, strokeWidth)
            {
                StartCap = System.Drawing.Drawing2D.LineCap.Round,
                EndCap   = System.Drawing.Drawing2D.LineCap.Round,
                LineJoin = System.Drawing.Drawing2D.LineJoin.Round
            })
            {
                // 1. U 型主干：上方水平线 (4,9)->(14.5,9) + 右侧 180 度半圆弧 + 下方水平尾线 (14.5,20)->(9.5,20)
                using (var bodyPath = new System.Drawing.Drawing2D.GraphicsPath())
                {
                    bodyPath.AddLine(ox + 4.5f * u, oy + 9f * u, ox + 14.5f * u, oy + 9f * u);
                    bodyPath.AddArc(ox + 9f * u, oy + 9f * u, 11f * u, 11f * u, -90f, 180f);
                    bodyPath.AddLine(ox + 14.5f * u, oy + 20f * u, ox + 9.5f * u, oy + 20f * u);
                    g.DrawPath(pen, bodyPath);
                }

                // 2. 左侧水平箭头双翼：(8.5, 5) -> (4, 9) -> (8.5, 13)
                PointF[] arrowHead = new PointF[]
                {
                    new PointF(ox + 8.5f * u, oy + 4.8f * u),
                    new PointF(ox + 4.0f * u, oy + 9.0f * u),
                    new PointF(ox + 8.5f * u, oy + 13.2f * u)
                };
                g.DrawLines(pen, arrowHead);
            }
        }
    }
}