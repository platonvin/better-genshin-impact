using System.Runtime.InteropServices;
using OpenCvSharp;

namespace DialogueSkipper;

/// <summary>
/// Template-only dialogue vision: talk gate, choice bubbles, priority marks.
/// Language-independent by construction: no OCR, no neural models, so the
/// EnOrNumRegex short-option drop that hurts English clients cannot occur.
/// All geometry is relative to the capture size (Min-scale), identical to
/// full-HD frames and safe on 16:10. Single-threaded: use from the loop only.
/// </summary>
internal sealed class Vision : IDisposable
{
    /// <summary>Fork default template threshold (RecognitionObject.Threshold).</summary>
    public const double MatchThreshold = 0.8;

    /// <summary>Reference width the fork templates were captured at.</summary>
    private const double ReferenceWidth = 1920.0;

    /// <summary>Reference height the fork templates were captured at.</summary>
    private const double ReferenceHeight = 1080.0;

    /// <summary>Talk-active gate template (AutoSkip DisabledUiButton icon).</summary>
    private readonly Mat _talkGateTemplate;

    /// <summary>Choice-bubble template (AutoSkip OptionIcon).</summary>
    private readonly Mat _optionTemplate;

    /// <summary>Priority-mark template, yellow "!" (AutoSkip ExclamationIcon).</summary>
    private readonly Mat _priorityTemplate;

    /// <summary>Frame width the scaled cache was built for.</summary>
    private int _cachedWidth;

    /// <summary>Frame height the scaled cache was built for.</summary>
    private int _cachedHeight;

    /// <summary>Talk gate resized to the current frame scale.</summary>
    private Mat? _talkGateScaled;

    /// <summary>Choice bubble resized to the current frame scale.</summary>
    private Mat? _optionScaled;

    /// <summary>Priority mark resized to the current frame scale.</summary>
    private Mat? _priorityScaled;

    /// <summary>Whether managed resources were released.</summary>
    private bool _disposed;

    /// <summary>Loads the three templates shipped next to the executable.</summary>
    /// <exception cref="FileNotFoundException">A template file is missing.</exception>
    /// <exception cref="InvalidDataException">A template file cannot be decoded.</exception>
    public Vision()
    {
        var assets = Path.Combine(AppContext.BaseDirectory, "Assets");
        _talkGateTemplate = LoadTemplate(assets, "disabled_ui.png");
        _optionTemplate = LoadTemplate(assets, "icon_option.png");
        _priorityTemplate = LoadTemplate(assets, "icon_exclamation.png");
    }

    /// <summary>
    /// Talk-gate search box: rect(0,0,cw/3,ch/8), the fork DisabledUiButton ROI.
    /// </summary>
    /// <param name="cw">Capture width.</param>
    /// <param name="ch">Capture height.</param>
    public static Rect TalkRoi(int cw, int ch)
    {
        return new Rect(0, 0, cw / 3, ch / 8);
    }

    /// <summary>
    /// Choice search box: rect(cw/2,ch/12,cw-cw/2-cw/6,ch-ch/12-10), the fork @option ROI.
    /// </summary>
    /// <param name="cw">Capture width.</param>
    /// <param name="ch">Capture height.</param>
    public static Rect OptionRoi(int cw, int ch)
    {
        return new Rect(cw / 2, ch / 12, cw - cw / 2 - cw / 6, ch - ch / 12 - 10);
    }

    /// <summary>
    /// Min-scale shared by template matching and the triangle crop:
    /// Min(cw/1920, ch/1080), so 1080p and taller 16:10 frames match at
    /// full template size and smaller windows scale down, like the fork.
    /// </summary>
    /// <param name="cw">Capture width.</param>
    /// <param name="ch">Capture height.</param>
    public static double FrameScale(int cw, int ch)
    {
        return Math.Min(cw / ReferenceWidth, ch / ReferenceHeight);
    }

    /// <summary>
    /// Advance-triangle search box, bottom-anchored for 16:10:
    /// rect(W/2-15s, H-100s, 30s, 80s), identical at 1080p. Ported from
    /// AutoSkipTrigger.TryHandleBottomTriangle on feat/en-plus-1610-dialogue.
    /// </summary>
    /// <param name="cw">Capture width.</param>
    /// <param name="ch">Capture height.</param>
    /// <param name="scale">Min-scale from <see cref="FrameScale"/>.</param>
    public static Rect AdvanceTriangleRoi(int cw, int ch, double scale)
    {
        var x = (int)Math.Round(cw / 2d - 15 * scale);
        var y = (int)Math.Round(ch - 100 * scale);
        var w = Math.Max(1, (int)Math.Round(30 * scale));
        var h = Math.Max(1, (int)Math.Round(80 * scale));

        // Clamp inside the frame so unusual sizes cannot throw on crop.
        x = Math.Clamp(x, 0, Math.Max(0, cw - 1));
        y = Math.Clamp(y, 0, Math.Max(0, ch - 1));
        w = Math.Min(w, Math.Max(1, cw - x));
        h = Math.Min(h, Math.Max(1, ch - y));
        return new Rect(x, y, w, h);
    }

    /// <summary>
    /// Loading-screen veto: Genshin loading screens are blank white. While one
    /// is up, dialogue signals are meaningless, so the tick must wait WITHOUT
    /// touching the idle counter (a long load between scenes is not the end of
    /// dialogue). Trick borrowed from 1hubert/genshin-dialogue-autoskip (MIT).
    /// </summary>
    /// <param name="frame">BGR capture.</param>
    public static bool IsLoadingScreen(Mat frame)
    {
        // Mean over the full frame is one cheap pass; loading white is ~255.
        var mean = Cv2.Mean(frame);
        return mean.Val0 > 235 && mean.Val1 > 235 && mean.Val2 > 235;
    }

    /// <summary>
    /// Tests whether regular dialogue is active (the talk-UI gate icon is visible).
    /// </summary>
    /// <param name="gray">Grayscale capture.</param>
    /// <param name="match">Gate rect in frame coordinates when found.</param>
    public bool TryFindTalkGate(Mat gray, out Rect match)
    {
        EnsureScale(gray.Width, gray.Height);
        using var search = new Mat(gray, TalkRoi(gray.Width, gray.Height));
        if (BestMatch(search, _talkGateScaled!, MatchThreshold, out var local))
        {
            match = Offset(local, TalkRoi(gray.Width, gray.Height));
            return true;
        }

        match = default;
        return false;
    }

    /// <summary>
    /// Finds the yellow priority mark (dailies etc.) inside the choice area.
    /// </summary>
    /// <param name="gray">Grayscale capture.</param>
    /// <param name="match">Mark rect in frame coordinates when found.</param>
    public bool TryFindPriority(Mat gray, out Rect match)
    {
        EnsureScale(gray.Width, gray.Height);
        var roi = OptionRoi(gray.Width, gray.Height);
        using var search = new Mat(gray, roi);
        if (BestMatch(search, _priorityScaled!, MatchThreshold, out var local))
        {
            match = Offset(local, roi);
            return true;
        }

        match = default;
        return false;
    }

    /// <summary>
    /// Finds all choice bubbles inside the choice area, topmost first.
    /// </summary>
    /// <param name="gray">Grayscale capture.</param>
    /// <returns>Bubble rects in frame coordinates, ordered top to bottom.</returns>
    public List<Rect> FindOptions(Mat gray)
    {
        EnsureScale(gray.Width, gray.Height);
        var roi = OptionRoi(gray.Width, gray.Height);
        using var search = new Mat(gray, roi);
        var locals = FindAll(search, _optionScaled!, MatchThreshold);
        var frames = new List<Rect>(locals.Count);
        foreach (var local in locals)
        {
            frames.Add(Offset(local, roi));
        }

        frames.Sort((a, b) => a.Y.CompareTo(b.Y));
        return frames;
    }

    /// <summary>
    /// Tests whether the dialogue advance triangle is visible at the bottom
    /// center of the frame. Ported from AutoSkipTrigger.TryHandleBottomTriangle:
    /// bottom-anchored crop, HSV yellow/blue masks, contour area in [10, 50]
    /// with a 3-vertex polygon approximation. Detection only: the skipper
    /// advances with SPACE and never clicks the triangle itself. The mark is
    /// present during line-by-line dialogue and vanishes the instant the
    /// dialogue UI closes, so it is the strongest end-of-dialogue proof.
    /// </summary>
    /// <param name="frame">Color (BGR) capture.</param>
    public bool TryFindAdvanceTriangle(Mat frame)
    {
        var scale = FrameScale(frame.Width, frame.Height);
        var roi = AdvanceTriangleRoi(frame.Width, frame.Height, scale);
        using var cropped = new Mat(frame, roi);
        using var hsv = new Mat();
        Cv2.CvtColor(cropped, hsv, ColorConversionCodes.BGR2HSV);

        using var yellowMask = new Mat();
        using var blueMask = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 240, 229), new Scalar(25, 255, 255), yellowMask);
        Cv2.InRange(hsv, new Scalar(90, 156, 145), new Scalar(99, 208, 253), blueMask);

        Cv2.FindContours(yellowMask, out var yellowContours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        Cv2.FindContours(blueMask, out var blueContours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);

        foreach (var contour in yellowContours.Concat(blueContours))
        {
            var area = Cv2.ContourArea(contour);
            if (area < 10 || area > 50)
            {
                continue;
            }

            var approx = Cv2.ApproxPolyDP(contour, 0.04 * Cv2.ArcLength(contour, true), true);
            if (approx.Length == 3)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Fingerprints the talk region with FNV-1a over its raw bytes.
    /// Used by the no-progress guard: many acts with an identical hash mean
    /// the dialogue is not advancing.
    /// </summary>
    /// <param name="gray">Grayscale capture.</param>
    public ulong HashTalkRegion(Mat gray)
    {
        var roi = TalkRoi(gray.Width, gray.Height);
        using var crop = new Mat(gray, roi).Clone();
        var length = (int)(crop.Total() * crop.ElemSize());
        var bytes = new byte[length];
        Marshal.Copy(crop.Data, bytes, 0, length);

        // FNV-1a 64: cheap, order-sensitive, good enough for equality checks.
        var hash = 14695981039346656037ul;
        foreach (var b in bytes)
        {
            hash ^= b;
            hash *= 1099511628211ul;
        }

        return hash;
    }

    /// <summary>Releases template images.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _talkGateTemplate.Dispose();
        _optionTemplate.Dispose();
        _priorityTemplate.Dispose();
        _talkGateScaled?.Dispose();
        _optionScaled?.Dispose();
        _priorityScaled?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Loads one template in grayscale (fork default: single channel).</summary>
    /// <param name="assets">Assets directory.</param>
    /// <param name="fileName">Template file name.</param>
    private static Mat LoadTemplate(string assets, string fileName)
    {
        var path = Path.Combine(assets, fileName);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"DialogueSkipper asset is missing: {path}");
        }

        var mat = Cv2.ImRead(path, ImreadModes.Grayscale);
        if (mat.Empty())
        {
            mat.Dispose();
            throw new InvalidDataException($"DialogueSkipper asset cannot be decoded: {path}");
        }

        return mat;
    }

    /// <summary>
    /// Rebuilds scaled templates when the frame size changes.
    /// Scale is Min(cw/1920, ch/1080), so 1080p and taller 16:10 frames
    /// match unscaled and smaller windows scale down, like the fork.
    /// </summary>
    /// <param name="cw">Capture width.</param>
    /// <param name="ch">Capture height.</param>
    private void EnsureScale(int cw, int ch)
    {
        if (cw == _cachedWidth && ch == _cachedHeight)
        {
            return;
        }

        _talkGateScaled?.Dispose();
        _priorityScaled?.Dispose();
        _optionScaled?.Dispose();

        var scale = FrameScale(cw, ch);
        _talkGateScaled = ScaleTo(_talkGateTemplate, scale);
        _priorityScaled = ScaleTo(_priorityTemplate, scale);
        _optionScaled = ScaleTo(_optionTemplate, scale);
        _cachedWidth = cw;
        _cachedHeight = ch;
    }

    /// <summary>Returns a resized copy, or a clone when no downscale is needed.</summary>
    /// <param name="src">Source template.</param>
    /// <param name="scale">Min-scale factor.</param>
    private static Mat ScaleTo(Mat src, double scale)
    {
        if (scale >= 1.0)
        {
            return src.Clone();
        }

        var size = new OpenCvSharp.Size(
            Math.Max(1, (int)Math.Round(src.Width * scale)),
            Math.Max(1, (int)Math.Round(src.Height * scale)));
        var dst = new Mat();
        Cv2.Resize(src, dst, size, 0, 0, InterpolationFlags.Area);
        return dst;
    }

    /// <summary>Shifts a ROI-local rect into frame coordinates.</summary>
    private static Rect Offset(Rect local, Rect roi)
    {
        return new Rect(local.X + roi.X, local.Y + roi.Y, local.Width, local.Height);
    }

    /// <summary>Best CCoeffNormed match above threshold, if any.</summary>
    private static bool BestMatch(Mat search, Mat template, double threshold, out Rect match)
    {
        match = default;
        if (search.Width < template.Width || search.Height < template.Height)
        {
            return false;
        }

        using var result = new Mat();
        Cv2.MatchTemplate(search, template, result, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(result, out _, out var maxVal, out _, out var maxLoc);
        if (maxVal < threshold)
        {
            return false;
        }

        match = new Rect(maxLoc.X, maxLoc.Y, template.Width, template.Height);
        return true;
    }

    /// <summary>
    /// All CCoeffNormed matches above threshold with greedy IoU 0.5
    /// suppression, so one bubble yields one rect.
    /// </summary>
    private static List<Rect> FindAll(Mat search, Mat template, double threshold)
    {
        var found = new List<Rect>();
        if (search.Width < template.Width || search.Height < template.Height)
        {
            return found;
        }

        using var result = new Mat();
        Cv2.MatchTemplate(search, template, result, TemplateMatchModes.CCoeffNormed);

        // The response matrix is continuous single-channel float: copy it out once.
        var count = (int)result.Total();
        var scores = new float[count];
        Marshal.Copy(result.Data, scores, 0, count);

        var cols = result.Width;
        var candidates = new List<(int X, int Y, float Score)>();
        for (var i = 0; i < count; i++)
        {
            if (scores[i] >= threshold)
            {
                candidates.Add((i % cols, i / cols, scores[i]));
            }
        }

        // Best first so the first overlapping claim wins.
        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
        foreach (var candidate in candidates)
        {
            var rect = new Rect(candidate.X, candidate.Y, template.Width, template.Height);
            var overlaps = false;
            foreach (var kept in found)
            {
                if (Overlaps(kept, rect))
                {
                    overlaps = true;
                    break;
                }
            }

            if (!overlaps)
            {
                found.Add(rect);
            }
        }

        return found;
    }

    /// <summary>Whether two equal-size rects overlap enough to be one target (IoU >= 0.5).</summary>
    private static bool Overlaps(Rect a, Rect b)
    {
        var overlapW = a.Width - Math.Abs(a.X - b.X);
        var overlapH = a.Height - Math.Abs(a.Y - b.Y);
        if (overlapW <= 0 || overlapH <= 0)
        {
            return false;
        }

        var intersection = (double)overlapW * overlapH;
        var union = (double)a.Width * a.Height * 2 - intersection;
        return intersection / union >= 0.5;
    }
}
