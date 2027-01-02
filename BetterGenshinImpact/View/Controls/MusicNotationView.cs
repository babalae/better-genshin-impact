using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.GameTask.Music.Service;

namespace BetterGenshinImpact.View.Controls;

public enum MusicNotationMode
{
    None,
    Numbered,
    Staff
}

/// <summary>
/// 状态面板上键位方块与下方乐谱共用的尺寸计算，保证两行使用同一套横向坐标。
/// </summary>
internal static class MusicChipMetrics
{
    public const double MeasureBarWidth = 14d;
    public const double PressBoxSize = 48d;
    public const double ArrowSlotWidth = 22d;

    public static double GetPressFontSize(string text)
    {
        return text.Length switch
        {
            <= 2 => 19d,
            <= 5 => 15d,
            _ => 13d
        };
    }

    public static double MeasurePressBoxWidth(string text, double pixelsPerDip)
    {
        if (text.Length <= 2)
        {
            // 单键保持严格 1:1 正方形（48x48）
            return PressBoxSize;
        }

        var typeface = new Typeface(
            new FontFamily("Segoe UI"),
            FontStyles.Normal,
            FontWeights.Bold,
            FontStretches.Normal);
        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            GetPressFontSize(text),
            Brushes.White,
            pixelsPerDip);
        var textWidth = Math.Ceiling(formatted.WidthIncludingTrailingWhitespace);
        return Math.Max(PressBoxSize, textWidth + 24d);
    }

    public static double MeasurePressWidth(string text, double pixelsPerDip)
    {
        return MeasurePressBoxWidth(text, pixelsPerDip) + ArrowSlotWidth;
    }
}

/// <summary>
/// 练习模式覆盖层上的简谱/五线谱渲染控件。
/// 单行横向排布并固定垂直基准：五线谱以从上往下第 2 间作为中央 do（C4），
/// 简谱同样以 C4 为无点的中音 1，切换段落时不会上下跳动。
/// </summary>
public sealed class MusicNotationView : FrameworkElement
{
    private const double StaffLineSpacing = 10d;
    private const double StaffHalfSpace = 5d;
    private const double StaffBottomLineStep = 30d; // E4
    private const double StaffTopLineStep = 38d;    // F5
    private const double StaffHeight = 172d;
    private const double StaffTop = 88d;
    private const double NumberedHeight = 96d;
    private const double NumberedBaseCenterY = 46d;
    private const double LayoutLeft = 6d;
    private const double TupletLineY = 16d;

    // 让输出键位 C4（A 键）落在高音谱表从上往下第 2 间（标准 C5 的位置，diatonic step 35）。
    private const int StaffCentralDoOffset = 7;

    private static readonly Brush PreviewBrush = CreateBrush(0x99, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RestBrush = CreateBrush(0xB3, 0xFF, 0xFF, 0xFF);
    private static readonly Brush PendingBrush = CreateBrush(0xFF, 0x00, 0xC8, 0xFF);
    private static readonly Brush ActiveBrush = CreateBrush(0xFF, 0x00, 0xE5, 0xFF);
    private static readonly Brush SatisfiedBrush = CreateBrush(0xFF, 0x3D, 0xDC, 0x84);
    private static readonly Brush HistoryBrush = CreateBrush(0xB3, 0x3D, 0xDC, 0x84);
    private static readonly Brush ErrorBrush = CreateBrush(0xFF, 0xFF, 0x3B, 0x30);
    private static readonly Brush StaffLineBrush = CreateBrush(0x66, 0xFF, 0xFF, 0xFF);
    private static readonly Brush StaffBarBrush = CreateBrush(0xB3, 0xFF, 0xFF, 0xFF);
    private static readonly Brush TupletBrush = CreateBrush(0xCC, 0xFF, 0xFF, 0xFF);
    private static readonly Brush HollowFillBrush = CreateBrush(0xE6, 0x1C, 0x1F, 0x24);
    private static readonly Brush ActiveGlowBrush = CreateBrush(0x33, 0x00, 0xC8, 0xFF);
    private static readonly Brush ErrorGlowBrush = CreateBrush(0x33, 0xFF, 0x3B, 0x30);

    private static readonly Pen StaffLinePen = CreatePen(StaffLineBrush, 1d);
    private static readonly Pen StaffBarPen = CreatePen(StaffBarBrush, 1.2d);
    private static readonly Pen TupletPen = CreatePen(TupletBrush, 1.2d);

    private readonly HashSet<int> _satisfiedPressIndices = [];
    private readonly List<MusicGuidedNotationNote> _notes = [];
    private IReadOnlyList<MusicGuidedNotationNote> _incomingNotes = Array.Empty<MusicGuidedNotationNote>();
    private IReadOnlyDictionary<char, int> _keyMidiNotes = new Dictionary<char, int>();
    private MusicNotationMode _mode = MusicNotationMode.None;
    private int _firstPressIndex;
    private int _currentPressCount;
    private int _activePressIndex = -1;
    private int _errorPressStart;
    private int _errorPressEndExclusive;
    private double _scrollOffsetX;
    private double _newNotesEntryOffsetX;
    private int _entryStartIndex = -1;
    private LayoutResult? _layout;
    private double _pixelsPerDip = 1d;

    /// <summary>内容横向滚动偏移（负数表示向左滚）；五线谱横线保持固定，仅音符与符干跟着滚动</summary>
    public double ScrollOffsetX
    {
        get => _scrollOffsetX;
        set
        {
            if (Math.Abs(_scrollOffsetX - value) < 0.001d)
            {
                return;
            }

            _scrollOffsetX = value;
            InvalidateVisual();
        }
    }

    /// <summary>新追加到右侧的音符额外向右偏移的距离，由外层动画收敛到 0 实现从右侧滑入</summary>
    public double NewNotesEntryOffsetX
    {
        get => _newNotesEntryOffsetX;
        set
        {
            if (Math.Abs(_newNotesEntryOffsetX - value) < 0.001d)
            {
                return;
            }

            _newNotesEntryOffsetX = value;
            InvalidateVisual();
        }
    }

    public void SetState(
        MusicNotationMode mode,
        IReadOnlyList<MusicGuidedNotationNote> notes,
        IReadOnlyDictionary<char, int> keyMidiNotes,
        int firstPressIndex,
        int currentPressCount,
        IReadOnlySet<int> satisfiedPressIndices,
        int activePressIndex,
        int errorPressStart,
        int errorPressEndExclusive)
    {
        var baseChanged = _mode != mode || !ReferenceEquals(_keyMidiNotes, keyMidiNotes);
        _mode = mode;
        _keyMidiNotes = keyMidiNotes;
        _firstPressIndex = firstPressIndex;
        _currentPressCount = currentPressCount;
        _activePressIndex = activePressIndex;
        _errorPressStart = errorPressStart;
        _errorPressEndExclusive = errorPressEndExclusive;
        _satisfiedPressIndices.Clear();
        foreach (var index in satisfiedPressIndices)
        {
            _satisfiedPressIndices.Add(index);
        }

        if (baseChanged)
        {
            _incomingNotes = notes;
            RebuildNotes(notes);
            InvalidateMeasure();
        }
        else if (!ReferenceEquals(_incomingNotes, notes))
        {
            _incomingNotes = notes;
            SyncNotes(notes);
        }

        InvalidateVisual();
    }

    public void Clear()
    {
        SetState(MusicNotationMode.None, [], new Dictionary<char, int>(), 0, 0, new HashSet<int>(), -1, 0, 0);
        ScrollOffsetX = 0;
    }

    public bool TryGetPressCenterX(int pressIndex, out double centerX)
    {
        if (TryFindPressItem(pressIndex, out var item))
        {
            centerX = item.X + item.Width / 2d;
            return true;
        }

        centerX = 0d;
        return false;
    }

    public bool TryGetMeasureBarCenterX(int measureIndex, out double barX)
    {
        EnsureLayout();
        if (_layout != null && _layout.MeasureBars.TryGetValue(measureIndex, out barX))
        {
            return true;
        }

        barX = 0d;
        return false;
    }

    private bool TryFindPressItem(int pressIndex, out PlacedNote item)
    {
        EnsureLayout();
        if (_layout != null)
        {
            foreach (var candidate in _layout.Items)
            {
                if (candidate.Note.PressIndex == pressIndex)
                {
                    item = candidate;
                    return true;
                }
            }
        }

        item = null!;
        return false;
    }

    /// <summary>返回让指定按键落在视口左侧基准位置所需的横向滚动偏移</summary>
    public bool TryGetPressScrollOffsetX(int pressIndex, out double scrollOffset)
    {
        if (TryFindPressItem(pressIndex, out var item))
        {
            scrollOffset = LayoutLeft - item.X;
            return true;
        }

        scrollOffset = 0d;
        return false;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_mode == MusicNotationMode.None || _notes.Count == 0)
        {
            return new Size(0, 0);
        }

        EnsureLayout();
        var explicitWidth = !double.IsNaN(Width) && Width > 0 ? Width : 0d;
        var availableWidth = double.IsInfinity(availableSize.Width) ? 720d : availableSize.Width;
        var width = Math.Max(120d, explicitWidth > 0 ? explicitWidth : availableWidth);
        return new Size(width, GetFixedHeight());
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        EnsureLayout();
        if (_mode == MusicNotationMode.None || _layout == null || _notes.Count == 0)
        {
            return;
        }

        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        LayoutResult layout = _layout;
        if (_mode == MusicNotationMode.Staff)
        {
            RenderStaff(dc, layout);
        }
        else
        {
            RenderNumbered(dc, layout);
        }
    }

    private double GetFixedHeight()
    {
        return _mode == MusicNotationMode.Staff ? StaffHeight : NumberedHeight;
    }

    private void EnsureLayout()
    {
        if (_mode == MusicNotationMode.None || _notes.Count == 0)
        {
            _layout = null;
            return;
        }

        if (_layout == null)
        {
            RebuildNotes(_incomingNotes);
        }
    }

    private void RebuildNotes(IReadOnlyList<MusicGuidedNotationNote> incoming)
    {
        _notes.Clear();
        _layout = null;
        _entryStartIndex = -1;
        _newNotesEntryOffsetX = 0d;
        if (_mode == MusicNotationMode.None || incoming.Count == 0)
        {
            return;
        }

        _layout = new LayoutResult();
        AppendNotes(incoming, 0);
    }

    private void SyncNotes(IReadOnlyList<MusicGuidedNotationNote> incoming)
    {
        if (_mode == MusicNotationMode.None || incoming.Count == 0)
        {
            RebuildNotes(incoming);
            InvalidateMeasure();
            return;
        }

        if (_layout == null || _notes.Count == 0)
        {
            RebuildNotes(incoming);
            InvalidateMeasure();
            return;
        }

        var trimCount = -1;
        for (var i = 0; i < _notes.Count; i++)
        {
            if (ReferenceEquals(_notes[i], incoming[0]))
            {
                trimCount = i;
                break;
            }
        }

        if (trimCount < 0)
        {
            RebuildNotes(incoming);
            InvalidateMeasure();
            return;
        }

        if (trimCount > 0)
        {
            _notes.RemoveRange(0, trimCount);
            _layout.Items.RemoveRange(0, trimCount);
            if (_entryStartIndex >= 0)
            {
                _entryStartIndex -= trimCount;
                if (_entryStartIndex <= 0)
                {
                    _entryStartIndex = -1;
                    _newNotesEntryOffsetX = 0d;
                }
            }
        }

        var overlap = Math.Min(_notes.Count, incoming.Count);
        for (var i = 0; i < overlap; i++)
        {
            if (!ReferenceEquals(_notes[i], incoming[i]))
            {
                RebuildNotes(incoming);
                InvalidateMeasure();
                return;
            }
        }

        if (_notes.Count > incoming.Count)
        {
            RebuildNotes(incoming);
            InvalidateMeasure();
            return;
        }

        if (_notes.Count < incoming.Count)
        {
            var oldCount = _layout.Items.Count;
            var hasExisting = oldCount > 0;
            var existingRightVisual = hasExisting
                ? _layout.Items[^1].X + _layout.Items[^1].Width + _scrollOffsetX
                : LayoutLeft;
            AppendNotes(incoming, _notes.Count);
            var appendedCount = _layout.Items.Count - oldCount;
            if (hasExisting && appendedCount > 0)
            {
                var viewportWidth = ResolveViewportWidth();
                var entryOffset = viewportWidth > 0 ? Math.Max(0d, viewportWidth - existingRightVisual) : 0d;
                if (entryOffset > 0.5d)
                {
                    _entryStartIndex = oldCount;
                    _newNotesEntryOffsetX = entryOffset;
                }
                else
                {
                    _entryStartIndex = -1;
                    _newNotesEntryOffsetX = 0d;
                }
            }

            InvalidateMeasure();
        }

        InvalidateVisual();
    }

    private void AppendNotes(IReadOnlyList<MusicGuidedNotationNote> incoming, int startIndex)
    {
        if (_layout == null || startIndex >= incoming.Count)
        {
            return;
        }

        var previousMeasure = int.MinValue;
        for (var i = _notes.Count - 1; i >= 0; i--)
        {
            if (_notes[i].MeasureIndex >= 0)
            {
                previousMeasure = _notes[i].MeasureIndex;
                break;
            }
        }

        var x = _layout.Items.Count > 0
            ? _layout.Items[^1].X + _layout.Items[^1].Width
            : LayoutLeft;

        for (var i = startIndex; i < incoming.Count; i++)
        {
            var note = incoming[i];
            var midiNotes = GetMidiNotes(note);
            var metrics = MeasureNote(note, midiNotes);
            var newMeasure = note.MeasureIndex >= 0
                             && previousMeasure != int.MinValue
                             && note.MeasureIndex != previousMeasure;
            var barGap = newMeasure ? MusicChipMetrics.MeasureBarWidth : 0d;

            var barX = 0d;
            if (newMeasure)
            {
                barX = x + barGap / 2d;
                x += barGap;
                _layout.MeasureBars[note.MeasureIndex] = barX;
            }

            _layout.Items.Add(new PlacedNote
            {
                Note = note,
                MidiNotes = midiNotes,
                X = x,
                Width = metrics.Width,
                GlyphWidth = metrics.GlyphWidth,
                VisualWidth = metrics.VisualWidth,
                DrawMeasureBar = newMeasure,
                BarX = barX
            });
            _notes.Add(note);

            x += metrics.Width;
            if (note.MeasureIndex >= 0)
            {
                previousMeasure = note.MeasureIndex;
            }
        }

        _layout.Width = x + LayoutLeft;
    }

    private double ResolveViewportWidth()
    {
        if (!double.IsNaN(Width) && Width > 0d)
        {
            return Width;
        }

        return RenderSize.Width > 0d ? RenderSize.Width : 0d;
    }

    private NoteMetrics MeasureNote(MusicGuidedNotationNote note, int[] midiNotes)
    {
        var chipWidth = 0d;
        if (!note.IsRest && note.Keys.Length > 0)
        {
            var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            chipWidth = MusicChipMetrics.MeasurePressWidth(string.Join(" + ", note.Keys), pixelsPerDip);
        }

        if (_mode == MusicNotationMode.Staff)
        {
            if (note.IsRest)
            {
                return new NoteMetrics(27d, 21d, 23d);
            }

            var intrinsicWidth = note.IsGrace ? 18d : 27d;
            var leftExtent = note.IsGrace ? 8d : 10d;
            var staffRightExtent = intrinsicWidth - leftExtent + (note.IsDotted ? 6d : 0d);
            var halfWidth = Math.Max(chipWidth / 2d, Math.Max(leftExtent, staffRightExtent));
            return new NoteMetrics(halfWidth * 2d, intrinsicWidth - 6d, intrinsicWidth - 4d);
        }

        var font = note.IsGrace ? 14d : 20d;
        var digitWidth = font * 0.62d;
        var hasAccidental = !note.IsRest && midiNotes.Any(m => PitchClassHasSharp(m));
        var glyphWidth = Math.Max(11d, digitWidth + (hasAccidental ? font * 0.64d : 0d));
        var dottedWidth = note.IsDotted ? 6d : 0d;
        var dashes = GetDashCount(note);
        var visualWidth = glyphWidth + dottedWidth + dashes * 10d;
        var glyphHalfExtent = glyphWidth / 2d;
        var rightExtent = glyphHalfExtent + dottedWidth + dashes * 10d;
        var padding = note.IsGrace ? 2d : 4d;
        var slotHalfWidth = Math.Max(chipWidth / 2d, Math.Max(glyphHalfExtent, rightExtent) + padding);
        return new NoteMetrics(slotHalfWidth * 2d, glyphWidth, visualWidth);
    }

    private NoteVisualState ResolveState(MusicGuidedNotationNote note)
    {
        if (note.IsRest)
        {
            return NoteVisualState.Rest;
        }

        if (note.PressIndex < 0)
        {
            return NoteVisualState.Preview;
        }

        if (note.PressIndex >= _errorPressStart && note.PressIndex < _errorPressEndExclusive)
        {
            return NoteVisualState.Error;
        }

        if (note.PressIndex < _firstPressIndex)
        {
            return NoteVisualState.History;
        }

        if (note.PressIndex >= _firstPressIndex && note.PressIndex < _firstPressIndex + _currentPressCount)
        {
            if (_satisfiedPressIndices.Contains(note.PressIndex))
            {
                return NoteVisualState.Satisfied;
            }

            return note.PressIndex == _activePressIndex ? NoteVisualState.Active : NoteVisualState.Pending;
        }

        return NoteVisualState.Preview;
    }

    private int[] GetMidiNotes(MusicGuidedNotationNote note)
    {
        if (note.IsRest || note.Keys.Length == 0)
        {
            return [];
        }

        var result = new int[note.Keys.Length];
        for (var i = 0; i < note.Keys.Length; i++)
        {
            result[i] = _keyMidiNotes.TryGetValue(note.Keys[i], out var midi) ? midi : 60;
        }

        return result;
    }

    private static Brush GetStateBrush(NoteVisualState state)
    {
        return state switch
        {
            NoteVisualState.Active => ActiveBrush,
            NoteVisualState.Satisfied => SatisfiedBrush,
            NoteVisualState.History => HistoryBrush,
            NoteVisualState.Error => ErrorBrush,
            NoteVisualState.Preview => PreviewBrush,
            NoteVisualState.Rest => RestBrush,
            _ => PendingBrush
        };
    }

    private void RenderStaff(DrawingContext dc, LayoutResult layout)
    {
        var canvasRight = Math.Max(RenderSize.Width - 4d, 4d);
        for (var line = 0; line < 5; line++)
        {
            var y = StaffTop + line * StaffLineSpacing;
            dc.DrawLine(StaffLinePen, new Point(4d, y), new Point(canvasRight, y));
        }

        var clipWidth = Math.Max(1d, RenderSize.Width > 0d ? RenderSize.Width : ResolveViewportWidth());
        dc.PushClip(new RectangleGeometry(new Rect(0d, 0d, clipWidth, Math.Max(1d, RenderSize.Height))));
        RenderItems(dc, layout, (context, item) =>
        {
            if (item.DrawMeasureBar)
            {
                context.DrawLine(StaffBarPen, new Point(item.BarX, StaffTop),
                    new Point(item.BarX, StaffTop + 4d * StaffLineSpacing));
            }

            DrawStaffNote(context, item);
        });
        dc.Pop();
    }

    private void RenderItems(DrawingContext dc, LayoutResult layout, Action<DrawingContext, PlacedNote> drawItem)
    {
        var hasEntry = _entryStartIndex > 0
                       && _entryStartIndex < layout.Items.Count
                       && Math.Abs(_newNotesEntryOffsetX) > 0.01d;
        if (!hasEntry)
        {
            dc.PushTransform(new TranslateTransform(_scrollOffsetX, 0d));
            DrawItemRange(dc, layout.Items, 0, layout.Items.Count, drawItem);
            dc.Pop();
            return;
        }

        dc.PushTransform(new TranslateTransform(_scrollOffsetX, 0d));
        DrawItemRange(dc, layout.Items, 0, _entryStartIndex, drawItem);
        dc.Pop();
        dc.PushTransform(new TranslateTransform(_scrollOffsetX + _newNotesEntryOffsetX, 0d));
        DrawItemRange(dc, layout.Items, _entryStartIndex, layout.Items.Count, drawItem);
        dc.Pop();
    }

    private void DrawItemRange(
        DrawingContext dc,
        IReadOnlyList<PlacedNote> items,
        int startIndex,
        int endIndex,
        Action<DrawingContext, PlacedNote> drawItem)
    {
        for (var i = startIndex; i < endIndex; i++)
        {
            drawItem(dc, items[i]);
        }

        DrawTupletBrackets(dc, items, startIndex, endIndex);
    }

    private void DrawStaffNote(DrawingContext dc, PlacedNote item)
    {
        var note = item.Note;
        var state = ResolveState(note);
        var brush = GetStateBrush(state);
        var centerX = item.X + item.Width / 2d;
        var middleY = StaffTop + 2d * StaffLineSpacing;

        if (note.IsRest)
        {
            DrawStaffRest(dc, centerX, middleY, note, brush);
            return;
        }

        if (item.MidiNotes.Length == 0)
        {
            return;
        }

        var steps = item.MidiNotes.Select(MidiToDiatonicStep).ToArray();
        var yValues = steps.Select(step => StaffY(StaffTop, step)).ToArray();
        var minY = yValues.Min();
        var maxY = yValues.Max();

        if (state is NoteVisualState.Active or NoteVisualState.Error)
        {
            var glow = state == NoteVisualState.Error ? ErrorGlowBrush : ActiveGlowBrush;
            dc.DrawRoundedRectangle(glow, null,
                new Rect(centerX - 13d, minY - 9d, 26d, Math.Max(18d, maxY - minY + 18d)), 7d, 7d);
        }

        var minStep = steps.Min();
        var maxStep = steps.Max();
        for (var lineStep = 28; lineStep >= minStep && lineStep < (int)StaffBottomLineStep; lineStep -= 2)
        {
            var y = StaffY(StaffTop, lineStep);
            dc.DrawLine(StaffBarPen, new Point(centerX - 9d, y), new Point(centerX + 9d, y));
        }

        for (var lineStep = 40; lineStep <= maxStep && lineStep > (int)StaffTopLineStep; lineStep += 2)
        {
            var y = StaffY(StaffTop, lineStep);
            dc.DrawLine(StaffBarPen, new Point(centerX - 9d, y), new Point(centerX + 9d, y));
        }

        var noteType = NormalizeNoteType(note.NoteType);
        var isHollow = !note.IsGrace && noteType <= 2.5;
        var radiusX = note.IsGrace ? 3.8d : 5.2d;
        var radiusY = note.IsGrace ? 2.8d : 3.8d;
        var headPen = new Pen(brush, note.IsGrace ? 1.2d : 1.7d);

        for (var i = 0; i < steps.Length; i++)
        {
            var y = yValues[i];
            var midi = item.MidiNotes[i];
            if (PitchClassHasSharp(midi))
            {
                var sharp = CreateSymbolText("♯", note.IsGrace ? 10d : 13d, brush);
                dc.DrawText(sharp, new Point(centerX - radiusX - sharp.WidthIncludingTrailingWhitespace - 1d,
                    y - sharp.Height / 2d));
            }

            dc.PushTransform(new RotateTransform(-20d, centerX, y));
            dc.DrawEllipse(isHollow ? HollowFillBrush : brush, isHollow ? headPen : null,
                new Point(centerX, y), radiusX, radiusY);
            dc.Pop();
        }

        if (note.IsDotted)
        {
            foreach (var y in yValues)
            {
                dc.DrawEllipse(brush, null, new Point(centerX + radiusX + 5d, y - 2d), 1.7d, 1.7d);
            }
        }

        var flagCount = GetFlagCount(note);
        if (!note.IsGrace && noteType <= 1.5)
        {
            flagCount = 0;
        }

        var averageStep = steps.Average();
        var stemUp = averageStep < 34d;
        var stemLength = note.IsGrace ? 22d : 28d;
        var stemX = centerX + (stemUp ? radiusX - 0.5d : -radiusX + 0.5d);
        var stemPen = new Pen(brush, note.IsGrace ? 1.3d : 1.7d);
        var hasStem = !(!note.IsGrace && noteType <= 1.5);
        if (hasStem)
        {
            if (stemUp)
            {
                var stemTop = minY - stemLength;
                dc.DrawLine(stemPen, new Point(stemX, maxY), new Point(stemX, stemTop));
                for (var i = 0; i < flagCount; i++)
                {
                    DrawFlag(dc, stemX, stemTop, true, i, stemPen);
                }

                if (note.IsGrace)
                {
                    dc.DrawLine(new Pen(brush, 1.2d),
                        new Point(stemX - 4d, stemTop + 13d), new Point(stemX + 4d, stemTop + 4d));
                }
            }
            else
            {
                var stemBottom = maxY + stemLength;
                dc.DrawLine(stemPen, new Point(stemX, minY), new Point(stemX, stemBottom));
                for (var i = 0; i < flagCount; i++)
                {
                    DrawFlag(dc, stemX, stemBottom, false, i, stemPen);
                }

                if (note.IsGrace)
                {
                    dc.DrawLine(new Pen(brush, 1.2d),
                        new Point(stemX - 4d, stemBottom - 4d), new Point(stemX + 4d, stemBottom - 13d));
                }
            }
        }
    }

    private static double StaffY(double staffTop, int diatonicStep)
    {
        return staffTop + 4d * StaffLineSpacing - (diatonicStep - (int)StaffBottomLineStep) * StaffHalfSpace;
    }

    private static void DrawStaffRest(DrawingContext dc, double x, double y, MusicGuidedNotationNote note, Brush brush)
    {
        var noteType = NormalizeNoteType(note.NoteType);
        if (noteType <= 1.5)
        {
            dc.DrawRectangle(brush, null, new Rect(x - 5d, y - 12d, 10d, 4d));
        }
        else if (noteType <= 2.5)
        {
            dc.DrawRectangle(brush, null, new Rect(x - 5d, y - 4d, 10d, 4d));
        }
        else if (noteType <= 4.5)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(new Point(x + 3d, y - 12d), false, false);
                context.LineTo(new Point(x - 3d, y - 3d), true, false);
                context.LineTo(new Point(x + 3d, y + 1d), true, false);
                context.LineTo(new Point(x - 3d, y + 11d), true, false);
            }

            geometry.Freeze();
            dc.DrawGeometry(null, new Pen(brush, 2.4d), geometry);
        }
        else
        {
            dc.DrawLine(new Pen(brush, 2d), new Point(x - 4d, y + 11d), new Point(x + 4d, y - 11d));
            var dotCount = Math.Clamp((int)Math.Round(Math.Log2(noteType / 8d)) + 1, 1, 4);
            for (var i = 0; i < dotCount; i++)
            {
                dc.DrawEllipse(brush, null, new Point(x - 2d + i * 3d, y - 6d - i * 6d), 1.8d, 1.8d);
            }
        }
    }

    private static void DrawFlag(DrawingContext dc, double stemX, double y, bool up, int index, Pen pen)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            if (up)
            {
                var start = new Point(stemX, y + index * 7d);
                context.BeginFigure(start, false, false);
                context.BezierTo(
                    new Point(stemX + 7d, start.Y + 4d),
                    new Point(stemX + 8d, start.Y + 10d),
                    new Point(stemX + 4d, start.Y + 15d),
                    true, true);
            }
            else
            {
                var start = new Point(stemX, y - index * 7d);
                context.BeginFigure(start, false, false);
                context.BezierTo(
                    new Point(stemX + 7d, start.Y - 4d),
                    new Point(stemX + 8d, start.Y - 10d),
                    new Point(stemX + 4d, start.Y - 15d),
                    true, true);
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private void RenderNumbered(DrawingContext dc, LayoutResult layout)
    {
        var clipWidth = Math.Max(1d, RenderSize.Width > 0d ? RenderSize.Width : ResolveViewportWidth());
        dc.PushClip(new RectangleGeometry(new Rect(0d, 0d, clipWidth, Math.Max(1d, RenderSize.Height))));
        RenderItems(dc, layout, (context, item) =>
        {
            if (item.DrawMeasureBar)
            {
                context.DrawLine(StaffBarPen, new Point(item.BarX, 14d),
                    new Point(item.BarX, NumberedHeight - 8d));
            }

            DrawNumberedNote(context, item);
        });
        dc.Pop();
    }

    private void DrawNumberedNote(DrawingContext dc, PlacedNote item)
    {
        var note = item.Note;
        var state = ResolveState(note);
        var brush = GetStateBrush(state);
        var fontSize = note.IsGrace ? 14d : 20d;
        var lineSpacing = note.IsGrace ? 14d : 18d;
        var underlineCount = GetUnderlineCount(note);
        var dashCount = GetDashCount(note);
        var pitchCount = note.IsRest ? 1 : Math.Max(1, item.MidiNotes.Length);
        var maxUp = 0;
        var maxDown = 0;
        if (!note.IsRest)
        {
            foreach (var midi in item.MidiNotes)
            {
                var offset = OctaveOffset(midi);
                if (offset > 0)
                {
                    maxUp = Math.Max(maxUp, offset);
                }
                else if (offset < 0)
                {
                    maxDown = Math.Max(maxDown, -offset);
                }
            }
        }

        var stackHeight = pitchCount * lineSpacing;
        var digitsTop = NumberedBaseCenterY - stackHeight / 2d;
        var glyphCenterX = item.X + item.Width / 2d;
        var glyphLeftX = glyphCenterX - item.GlyphWidth / 2d;

        if (state is NoteVisualState.Active or NoteVisualState.Error)
        {
            var glow = state == NoteVisualState.Error ? ErrorGlowBrush : ActiveGlowBrush;
            var top = digitsTop - maxUp * 4d - 6d;
            var bottom = digitsTop + stackHeight + maxDown * 4d + underlineCount * 3d + 6d;
            dc.DrawRoundedRectangle(glow, null,
                new Rect(glyphLeftX - 2d, top, Math.Max(item.GlyphWidth, item.VisualWidth) + 4d, bottom - top), 6d, 6d);
        }

        for (var index = 0; index < pitchCount; index++)
        {
            var centerY = digitsTop + index * lineSpacing + lineSpacing / 2d;
            string text;
            var sharp = false;
            var midi = 60;
            if (note.IsRest)
            {
                text = "0";
            }
            else
            {
                midi = item.MidiNotes.Length == 0 ? 60 : item.MidiNotes[Math.Min(index, item.MidiNotes.Length - 1)];
                var (digit, isSharp) = ToNumbered(midi);
                text = digit.ToString(CultureInfo.InvariantCulture);
                sharp = isSharp;
            }

            var digitText = CreateText(text, fontSize, brush, FontWeights.SemiBold);
            FormattedText? sharpText = sharp ? CreateSymbolText("♯", fontSize * 0.68d, brush) : null;
            var tokenWidth = digitText.WidthIncludingTrailingWhitespace
                             + (sharpText == null ? 0d : sharpText.WidthIncludingTrailingWhitespace + 1d);
            var tokenStartX = glyphCenterX - tokenWidth / 2d;
            if (sharpText != null)
            {
                dc.DrawText(sharpText, new Point(tokenStartX, centerY - sharpText.Height / 2d));
                tokenStartX += sharpText.WidthIncludingTrailingWhitespace + 1d;
            }

            var digitTop = centerY - digitText.Height / 2d;
            dc.DrawText(digitText, new Point(tokenStartX, digitTop));
            var digitBottom = digitTop + digitText.Height;

            if (!note.IsRest)
            {
                var offset = OctaveOffset(midi);
                var digitCenterX = tokenStartX + digitText.WidthIncludingTrailingWhitespace / 2d;
                if (offset > 0)
                {
                    for (var dot = 0; dot < offset; dot++)
                    {
                        dc.DrawEllipse(brush, null, new Point(digitCenterX, digitTop - 4d - dot * 4d), 1.8d, 1.8d);
                    }
                }
                else if (offset < 0)
                {
                    for (var dot = 0; dot < -offset; dot++)
                    {
                        dc.DrawEllipse(brush, null, new Point(digitCenterX, digitBottom + 4d + dot * 4d), 1.8d, 1.8d);
                    }
                }
            }
        }

        var stackBottom = digitsTop + stackHeight;
        var underlineStartY = stackBottom + maxDown * 4d + 3d;
        for (var line = 0; line < underlineCount; line++)
        {
            var y = underlineStartY + line * 3d;
            dc.DrawLine(new Pen(brush, 1.6d), new Point(glyphLeftX + 2d, y), new Point(glyphLeftX + item.GlyphWidth - 2d, y));
        }

        var bottomCenterY = digitsTop + (pitchCount - 1) * lineSpacing + lineSpacing / 2d;
        var afterGlyphX = glyphLeftX + item.GlyphWidth;
        if (note.IsDotted)
        {
            dc.DrawEllipse(brush, null, new Point(afterGlyphX + 2.5d, bottomCenterY), 1.8d, 1.8d);
            afterGlyphX += 6d;
        }

        var dashPen = new Pen(brush, 1.8d);
        for (var dash = 0; dash < dashCount; dash++)
        {
            var dashX = afterGlyphX + 2d + dash * 10d;
            dc.DrawLine(dashPen, new Point(dashX, bottomCenterY), new Point(dashX + 7d, bottomCenterY));
        }
    }

    private void DrawTupletBrackets(DrawingContext dc, IReadOnlyList<PlacedNote> items, int startIndex, int endIndex)
    {
        for (var i = startIndex; i < endIndex;)
        {
            if (!items[i].Note.IsTuplet)
            {
                i++;
                continue;
            }

            var start = i;
            var end = i;
            while (end + 1 < endIndex && items[end + 1].Note.IsTuplet && !items[end].Note.TupletEnd)
            {
                end++;
            }

            i = end + 1;
            var x1 = items[start].X + 2d;
            var x2 = items[end].X + items[end].Width - 2d;
            if (x2 <= x1)
            {
                x2 = x1 + 8d;
            }

            dc.DrawLine(TupletPen, new Point(x1, TupletLineY), new Point(x2, TupletLineY));
            dc.DrawLine(TupletPen, new Point(x1, TupletLineY), new Point(x1, TupletLineY + 4d));
            dc.DrawLine(TupletPen, new Point(x2, TupletLineY), new Point(x2, TupletLineY + 4d));
            var label = CreateText((end - start + 1).ToString(CultureInfo.InvariantCulture),
                10d, TupletBrush, FontWeights.SemiBold);
            dc.DrawText(label, new Point((x1 + x2 - label.WidthIncludingTrailingWhitespace) / 2d,
                TupletLineY - label.Height - 1d));
        }
    }

    private FormattedText CreateText(string text, double fontSize, Brush brush, FontWeight weight)
    {
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal);
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, fontSize, brush, _pixelsPerDip);
    }

    private FormattedText CreateSymbolText(string text, double fontSize, Brush brush)
    {
        var typeface = new Typeface(new FontFamily("Segoe UI Symbol"), FontStyles.Normal,
            FontWeights.Normal, FontStretches.Normal);
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, fontSize, brush, _pixelsPerDip);
    }

    private static double NormalizeNoteType(double noteType) => noteType >= 1d ? noteType : 4d;

    private static int GetFlagCount(MusicGuidedNotationNote note)
    {
        var noteType = NormalizeNoteType(note.NoteType);
        if (noteType < 8d)
        {
            return note.IsGrace ? 1 : 0;
        }

        return Math.Clamp((int)Math.Round(Math.Log2(noteType / 4d)), 1, 4);
    }

    private static int GetUnderlineCount(MusicGuidedNotationNote note)
    {
        var noteType = NormalizeNoteType(note.NoteType);
        if (noteType < 8d)
        {
            return 0;
        }

        return Math.Clamp((int)Math.Round(Math.Log2(noteType / 4d)), 1, 4);
    }

    private static int GetDashCount(MusicGuidedNotationNote note)
    {
        if (note.IsGrace)
        {
            return 0;
        }

        var noteType = NormalizeNoteType(note.NoteType);
        if (noteType > 2.001d)
        {
            return 0;
        }

        var beats = 4d / noteType * (note.IsDotted ? 1.5d : 1d);
        return Math.Clamp((int)Math.Round(beats) - 1, 0, 6);
    }

    private static (int Digit, bool Sharp) ToNumbered(int midi)
    {
        var pitchClass = ((midi % 12) + 12) % 12;
        return pitchClass switch
        {
            0 => (1, false),
            1 => (1, true),
            2 => (2, false),
            3 => (2, true),
            4 => (3, false),
            5 => (4, false),
            6 => (4, true),
            7 => (5, false),
            8 => (5, true),
            9 => (6, false),
            10 => (6, true),
            11 => (7, false),
            _ => (1, false)
        };
    }

    private static bool PitchClassHasSharp(int midi)
    {
        return ToNumbered(midi).Sharp;
    }

    private static int OctaveOffset(int midi)
    {
        return midi / 12 - 5;
    }

    private static int MidiToDiatonicStep(int midi)
    {
        var pitchClass = ((midi % 12) + 12) % 12;
        var octave = midi / 12 - 1;
        var letter = pitchClass switch
        {
            0 or 1 => 0,
            2 or 3 => 1,
            4 => 2,
            5 or 6 => 3,
            7 or 8 => 4,
            9 or 10 => 5,
            11 => 6,
            _ => 0
        };
        return octave * 7 + letter + StaffCentralDoOffset;
    }

    private static SolidColorBrush CreateBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private enum NoteVisualState
    {
        Preview,
        Pending,
        Active,
        Satisfied,
        History,
        Error,
        Rest
    }

    private readonly record struct NoteMetrics(double Width, double GlyphWidth, double VisualWidth);

    private sealed class LayoutResult
    {
        public double Width { get; set; }
        public List<PlacedNote> Items { get; } = [];
        public Dictionary<int, double> MeasureBars { get; } = new();
    }

    private sealed class PlacedNote
    {
        public MusicGuidedNotationNote Note { get; init; } = null!;
        public int[] MidiNotes { get; init; } = [];
        public double X { get; init; }
        public double Width { get; init; }
        public double GlyphWidth { get; init; }
        public double VisualWidth { get; init; }
        public bool DrawMeasureBar { get; init; }
        public double BarX { get; init; }
    }
}
