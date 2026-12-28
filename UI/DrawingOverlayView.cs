using System;
using System.Collections.Generic;
using Android.Content;
using Android.Graphics;
using Android.Views;

namespace TouShangLaiAirPlay.UI
{
    public enum DrawToolMode
    {
        Pointer,
        Pen,
        Highlighter,
        Eraser
    }

    public sealed class DrawingOverlayView : View
    {
        private sealed class StrokeItem
        {
            public Android.Graphics.Path Path { get; } = new();
            public List<PointF> Points { get; } = new();
            public Color Color { get; init; }
            public float Width { get; init; }
            public bool IsHighlighter { get; init; }
        }

        private readonly List<StrokeItem> _strokes = new();
        private StrokeItem? _currentStroke;
        private readonly Paint _paint = new(PaintFlags.AntiAlias)
        {
            StrokeJoin = Paint.Join.Round
        };

        public DrawToolMode Mode { get; set; } = DrawToolMode.Pointer;
        public Color StrokeColor { get; set; } = Color.Rgb(255, 77, 109);
        public float StrokeWidthPx { get; set; } = 12f;

        public DrawingOverlayView(Context context) : base(context)
        {
            SetBackgroundColor(Color.Transparent);
        }

        public void Undo()
        {
            if (_strokes.Count > 0)
            {
                _strokes.RemoveAt(_strokes.Count - 1);
                Invalidate();
            }
        }

        public void Clear()
        {
            _strokes.Clear();
            _currentStroke = null;
            Invalidate();
        }

        public override bool OnTouchEvent(MotionEvent? e)
        {
            if (e == null || Mode == DrawToolMode.Pointer)
                return false;

            float x = e.GetX();
            float y = e.GetY();

            if (Mode == DrawToolMode.Eraser)
            {
                if (e.ActionMasked == MotionEventActions.Down || e.ActionMasked == MotionEventActions.Move)
                {
                    EraseNear(x, y);
                }
                return true;
            }

            switch (e.ActionMasked)
            {
                case MotionEventActions.Down:
                    _currentStroke = new StrokeItem
                    {
                        Color = Mode == DrawToolMode.Highlighter
                            ? Color.Argb(115, StrokeColor.R, StrokeColor.G, StrokeColor.B)
                            : StrokeColor,
                        Width = Mode == DrawToolMode.Highlighter ? StrokeWidthPx * 2.8f : StrokeWidthPx,
                        IsHighlighter = Mode == DrawToolMode.Highlighter
                    };
                    _currentStroke.Path.MoveTo(x, y);
                    _currentStroke.Points.Add(new PointF(x, y));
                    _strokes.Add(_currentStroke);
                    Invalidate();
                    return true;

                case MotionEventActions.Move:
                    if (_currentStroke != null)
                    {
                        var last = _currentStroke.Points[^1];
                        float midX = (last.X + x) * 0.5f;
                        float midY = (last.Y + y) * 0.5f;
                        _currentStroke.Path.QuadTo(last.X, last.Y, midX, midY);
                        _currentStroke.Points.Add(new PointF(x, y));
                        Invalidate();
                    }
                    return true;

                case MotionEventActions.Up:
                case MotionEventActions.Cancel:
                    if (_currentStroke != null)
                    {
                        _currentStroke.Path.LineTo(x, y);
                        _currentStroke.Points.Add(new PointF(x, y));
                        _currentStroke = null;
                        Invalidate();
                    }
                    return true;
            }

            return true;
        }

        private void EraseNear(float x, float y)
        {
            const float radiusSq = 48f * 48f;
            bool removed = false;
            for (int i = _strokes.Count - 1; i >= 0; i--)
            {
                var pts = _strokes[i].Points;
                for (int j = 0; j < pts.Count; j++)
                {
                    float dx = pts[j].X - x;
                    float dy = pts[j].Y - y;
                    if (dx * dx + dy * dy <= radiusSq)
                    {
                        _strokes.RemoveAt(i);
                        removed = true;
                        break;
                    }
                }
            }
            if (removed) Invalidate();
        }

        protected override void OnDraw(Canvas canvas)
        {
            base.OnDraw(canvas);
            _paint.SetStyle(Paint.Style.Stroke);

            for (int i = 0; i < _strokes.Count; i++)
            {
                var s = _strokes[i];
                _paint.Color = s.Color;
                _paint.StrokeWidth = s.Width;
                _paint.StrokeCap = s.IsHighlighter ? Paint.Cap.Square : Paint.Cap.Round;
                canvas.DrawPath(s.Path, _paint);
            }
        }
    }
}
