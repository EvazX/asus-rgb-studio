using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using Microsoft.Win32;
using System.Runtime.InteropServices;

var options = Options.Parse(args);
using var hid = new HidController(options.HidApiPath);
using var sampler = new ScreenSampler();
var resumeRequested = false;

try
{
    Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
}
catch
{
    // Priority is a comfort setting only; the sync loop still works without it.
}

if (options.Red)
{
    hid.ApplyColors(Enumerable.Repeat(new RgbColor(255, 0, 0), AppConstants.ZoneCount).ToArray());
    Console.WriteLine("Applied solid red.");
    return;
}

if (options.BenchmarkFrames > 0)
{
    BenchmarkRunner.Run(options, hid, sampler);
    return;
}

Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    options.StopRequested = true;
};

SystemEvents.PowerModeChanged += (_, e) =>
{
    if (e.Mode == PowerModes.Suspend)
    {
        hid.CloseDevice();
    }
    else if (e.Mode == PowerModes.Resume)
    {
        resumeRequested = true;
    }
};

RgbColor[]? lastColors = null;
RgbColor[]? lastSampledColors = null;
var frameDelay = TimeSpan.FromSeconds(1.0 / Math.Max(1.0, options.Fps));
var stopwatch = Stopwatch.StartNew();
var nextErrorLogUtc = DateTime.MinValue;

Console.WriteLine($"C# ambient sync active ({options.Profile} profile). Press Ctrl+C to stop.");

while (!options.StopRequested)
{
    try
    {
        if (resumeRequested)
        {
            resumeRequested = false;
            sampler.RefreshDesktopDc();
            hid.Reopen(options.ResumeReconnectWindow);
            lastColors = null;
            lastSampledColors = null;
            Thread.Sleep(options.ResumeSettlingDelay);
        }

        var liveIntensity = RuntimeState.ReadIntensity(options.IntensityBoost);
        var sampled = sampler.CaptureZones(options);
        if (lastSampledColors is not null && options.Smoothing > 0)
        {
            sampled = ColorMath.Smooth(lastSampledColors, sampled, options.Smoothing);
        }

        lastSampledColors = sampled;
        var boosted = sampled.Select(color => ColorMath.Boost(color, options.SaturationBoost, options.ValueBoost, liveIntensity)).ToArray();

        var shouldUpdate = lastColors is null;
        if (lastColors is not null)
        {
            for (var i = 0; i < boosted.Length; i++)
            {
                if (ColorMath.Distance(lastColors[i], boosted[i]) >= options.Threshold)
                {
                    shouldUpdate = true;
                    break;
                }
            }
        }

        if (shouldUpdate)
        {
            hid.ApplyColors(boosted);
            lastColors = boosted;
        }
    }
    catch (Exception ex) when (!options.Once && !options.StopRequested)
    {
        if (DateTime.UtcNow >= nextErrorLogUtc)
        {
            Console.WriteLine($"Ambient sync paused: {ex.Message}");
            nextErrorLogUtc = DateTime.UtcNow.AddSeconds(8);
        }

        lastColors = null;
        lastSampledColors = null;
        try
        {
            sampler.RefreshDesktopDc();
        }
        catch
        {
            // The desktop can be temporarily unavailable while Windows is locking or resuming.
        }
        hid.CloseDevice();
        Thread.Sleep(options.ErrorBackoff);
        hid.TryOpenDevice();
    }

    if (options.Once)
    {
        break;
    }

    var elapsed = stopwatch.Elapsed;
    if (elapsed < frameDelay)
    {
        Thread.Sleep(frameDelay - elapsed);
    }

    stopwatch.Restart();
}

internal sealed record class Options
{
    public string Profile { get; init; } = "daily";
    public double Fps { get; init; } = 20;
    public int SamplesX { get; init; } = 6;
    public int SamplesY { get; init; } = 4;
    public int Threshold { get; init; } = 4;
    public double VerticalBias { get; init; } = 0.22;
    public double SaturationBoost { get; init; } = 2.8;
    public double ValueBoost { get; init; } = 0.82;
    public double IntensityBoost { get; init; } = 1.0;
    public int NeutralThreshold { get; init; } = 28;
    public double ColorBias { get; init; } = 3.2;
    public double Smoothing { get; init; } = 0.32;
    public string ScreenMode { get; init; } = "full";
    public bool Mirror { get; init; } = true;
    public bool Once { get; init; }
    public bool Red { get; init; }
    public int BenchmarkFrames { get; init; }
    public bool StopRequested { get; set; }
    public string HidApiPath { get; init; } = AsusHid.DefaultHidApiDll();
    public TimeSpan ErrorBackoff { get; init; } = TimeSpan.FromMilliseconds(850);
    public TimeSpan ResumeSettlingDelay { get; init; } = TimeSpan.FromMilliseconds(1200);
    public TimeSpan ResumeReconnectWindow { get; init; } = TimeSpan.FromSeconds(12);

    public static Options Parse(string[] args)
    {
        var options = new Options();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string ReadValue()
            {
                if (i + 1 >= args.Length)
                {
                    throw new ArgumentException($"Missing value for {arg}");
                }

                i++;
                return args[i];
            }

            static double ParseDouble(string value) => double.Parse(value, CultureInfo.InvariantCulture);

            options = arg switch
            {
                "--profile" => ApplyProfile(options, ReadValue()),
                "--fps" => options with { Fps = ParseDouble(ReadValue()) },
                "--samples-x" => options with { SamplesX = int.Parse(ReadValue()) },
                "--samples-y" => options with { SamplesY = int.Parse(ReadValue()) },
                "--threshold" => options with { Threshold = int.Parse(ReadValue()) },
                "--vertical-bias" => options with { VerticalBias = ParseDouble(ReadValue()) },
                "--saturation-boost" => options with { SaturationBoost = ParseDouble(ReadValue()) },
                "--value-boost" => options with { ValueBoost = ParseDouble(ReadValue()) },
                "--intensity-boost" => options with { IntensityBoost = ParseDouble(ReadValue()) },
                "--neutral-threshold" => options with { NeutralThreshold = int.Parse(ReadValue()) },
                "--color-bias" => options with { ColorBias = ParseDouble(ReadValue()) },
                "--smoothing" => options with { Smoothing = Math.Clamp(ParseDouble(ReadValue()), 0.0, 0.92) },
                "--screen-mode" => options with { ScreenMode = ReadValue().Trim().ToLowerInvariant() },
                "--mirror" => options with { Mirror = true },
                "--no-mirror" => options with { Mirror = false },
                "--hidapi" => options with { HidApiPath = ReadValue() },
                "--benchmark" => options with { BenchmarkFrames = int.Parse(ReadValue()) },
                "--once" => options with { Once = true },
                "--red" => options with { Red = true },
                _ => options
            };
        }

        return options;
    }

    private static Options ApplyProfile(Options options, string profileName)
    {
        var profile = profileName.Trim().ToLowerInvariant();
        return profile switch
        {
            "daily" or "default" => options with
            {
                Profile = "daily",
                Fps = 20,
                SamplesX = 6,
                SamplesY = 4,
                Threshold = 4,
                ScreenMode = "full",
                Mirror = true,
                SaturationBoost = 2.8,
                ValueBoost = 0.82,
                NeutralThreshold = 28,
                ColorBias = 3.2,
                Smoothing = 0.32
            },
            "gaming" or "game" => options with
            {
                Profile = "gaming",
                Fps = 32,
                SamplesX = 7,
                SamplesY = 4,
                Threshold = 3,
                ScreenMode = "full",
                Mirror = true,
                SaturationBoost = 3.2,
                ValueBoost = 0.9,
                NeutralThreshold = 26,
                ColorBias = 3.8,
                Smoothing = 0.18
            },
            "cinema" or "movie" => options with
            {
                Profile = "cinema",
                Fps = 20,
                SamplesX = 6,
                SamplesY = 4,
                Threshold = 5,
                ScreenMode = "vibrant",
                Mirror = true,
                SaturationBoost = 2.4,
                ValueBoost = 0.72,
                NeutralThreshold = 34,
                ColorBias = 2.9,
                Smoothing = 0.44
            },
            "columns" or "vertical" or "ambilight" => options with
            {
                Profile = "columns",
                Fps = 20,
                SamplesX = 8,
                SamplesY = 6,
                Threshold = 6,
                ScreenMode = "columns",
                Mirror = false,
                SaturationBoost = 2.4,
                ValueBoost = 0.78,
                NeutralThreshold = 34,
                ColorBias = 2.6,
                Smoothing = 0.46
            },
            _ => throw new ArgumentException($"Unknown profile: {profileName}. Use daily, gaming, cinema, or columns.")
        };
    }
}

internal readonly record struct RgbColor(int R, int G, int B);

internal static class AppConstants
{
    public const int ZoneCount = 4;
    public const int StaticMode = 0x00;
    public const int SmXVirtualScreen = 76;
    public const int SmYVirtualScreen = 77;
    public const int SmCxVirtualScreen = 78;
    public const int SmCyVirtualScreen = 79;
    public const int SourceCopy = 0x00CC0020;
    public const int CaptureBlt = 0x40000000;
    public const int Halftone = 4;
}

internal static class RuntimeState
{
    public static double ReadIntensity(double fallback)
    {
        try
        {
            var stateFile = Environment.GetEnvironmentVariable("RGB_STATE_FILE") ?? AsusHid.DefaultStateFile;
            if (File.Exists(stateFile))
            {
                var text = File.ReadAllText(stateFile).Trim();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return Math.Clamp(double.Parse(text, System.Globalization.CultureInfo.InvariantCulture), 0.0, 1.0);
                }
            }
        }
        catch
        {
        }

        return Math.Clamp(fallback, 0.0, 1.0);
    }
}

internal static class BenchmarkRunner
{
    public static void Run(Options options, HidController hid, ScreenSampler sampler)
    {
        var captureTotal = 0.0;
        var boostTotal = 0.0;
        var sendTotal = 0.0;
        var frames = Math.Max(1, options.BenchmarkFrames);
        var timer = Stopwatch.StartNew();

        for (var i = 0; i < frames; i++)
        {
            var liveIntensity = RuntimeState.ReadIntensity(options.IntensityBoost);
            timer.Restart();
            var sampled = sampler.CaptureZones(options);
            timer.Stop();
            captureTotal += timer.Elapsed.TotalMilliseconds;

            timer.Restart();
            var boosted = sampled.Select(color => ColorMath.Boost(color, options.SaturationBoost, options.ValueBoost, liveIntensity)).ToArray();
            timer.Stop();
            boostTotal += timer.Elapsed.TotalMilliseconds;

            timer.Restart();
            hid.ApplyColors(boosted);
            timer.Stop();
            sendTotal += timer.Elapsed.TotalMilliseconds;
        }

        Console.WriteLine($"Frames: {frames}");
        Console.WriteLine($"Capture avg: {captureTotal / frames:F2} ms");
        Console.WriteLine($"Boost avg: {boostTotal / frames:F2} ms");
        Console.WriteLine($"Send avg: {sendTotal / frames:F2} ms");
        Console.WriteLine($"Software pipeline avg: {(captureTotal + boostTotal + sendTotal) / frames:F2} ms");
        Console.WriteLine("Note: this measures software time only, not the physical LED response time.");
    }
}

internal static class ColorMath
{
    public static int Distance(RgbColor left, RgbColor right) =>
        Math.Abs(left.R - right.R) + Math.Abs(left.G - right.G) + Math.Abs(left.B - right.B);

    public static RgbColor Boost(RgbColor color, double saturationBoost, double valueBoost, double intensityBoost)
    {
        RgbToHsv(color, out var hue, out var saturation, out var value);
        saturation = Math.Clamp(saturation * saturationBoost, 0.0, 1.0);
        value = Math.Clamp(value * valueBoost, 0.0, 1.0);
        var rgb = HsvToRgb(hue, saturation, value);
        return new RgbColor(
            ClampByte(rgb.R * intensityBoost),
            ClampByte(rgb.G * intensityBoost),
            ClampByte(rgb.B * intensityBoost));
    }

    public static RgbColor[] Smooth(IReadOnlyList<RgbColor> previous, IReadOnlyList<RgbColor> current, double previousWeight)
    {
        var weight = Math.Clamp(previousWeight, 0.0, 0.92);
        var count = Math.Min(previous.Count, current.Count);
        var smoothed = new RgbColor[count];

        for (var i = 0; i < count; i++)
        {
            smoothed[i] = new RgbColor(
                ClampByte(previous[i].R * weight + current[i].R * (1.0 - weight)),
                ClampByte(previous[i].G * weight + current[i].G * (1.0 - weight)),
                ClampByte(previous[i].B * weight + current[i].B * (1.0 - weight)));
        }

        return smoothed;
    }

    private static void RgbToHsv(RgbColor color, out double hue, out double saturation, out double value)
    {
        var r = color.R / 255.0;
        var g = color.G / 255.0;
        var b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;

        hue = 0.0;
        if (delta > 0.0)
        {
            if (max == r)
            {
                hue = 60.0 * (((g - b) / delta) % 6.0);
            }
            else if (max == g)
            {
                hue = 60.0 * (((b - r) / delta) + 2.0);
            }
            else
            {
                hue = 60.0 * (((r - g) / delta) + 4.0);
            }
        }

        if (hue < 0.0)
        {
            hue += 360.0;
        }

        saturation = max == 0.0 ? 0.0 : delta / max;
        value = max;
    }

    private static RgbColor HsvToRgb(double hue, double saturation, double value)
    {
        if (saturation <= 0.0)
        {
            var gray = ClampByte(value * 255.0);
            return new RgbColor(gray, gray, gray);
        }

        var chroma = value * saturation;
        var x = chroma * (1 - Math.Abs((hue / 60.0 % 2) - 1));
        var m = value - chroma;

        (double r, double g, double b) = hue switch
        {
            >= 0 and < 60 => ((double, double, double))(chroma, x, 0),
            >= 60 and < 120 => ((double, double, double))(x, chroma, 0),
            >= 120 and < 180 => ((double, double, double))(0, chroma, x),
            >= 180 and < 240 => ((double, double, double))(0, x, chroma),
            >= 240 and < 300 => ((double, double, double))(x, 0, chroma),
            _ => ((double, double, double))(chroma, 0, x)
        };

        return new RgbColor(
            ClampByte((r + m) * 255.0),
            ClampByte((g + m) * 255.0),
            ClampByte((b + m) * 255.0));
    }

    private static int ClampByte(double value) => (int)Math.Clamp(Math.Round(value), 0, 255);
}

internal sealed class ScreenSampler : IDisposable
{
    private IntPtr _screenDc;
    private Bitmap? _bitmap;
    private Graphics? _graphics;
    private int _captureWidth;
    private int _captureHeight;

    public ScreenSampler()
    {
        _screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (_screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Unable to access desktop DC.");
        }
    }

    public RgbColor[] CaptureZones(Options options)
    {
        var left = NativeMethods.GetSystemMetrics(AppConstants.SmXVirtualScreen);
        var top = NativeMethods.GetSystemMetrics(AppConstants.SmYVirtualScreen);
        var width = NativeMethods.GetSystemMetrics(AppConstants.SmCxVirtualScreen);
        var height = NativeMethods.GetSystemMetrics(AppConstants.SmCyVirtualScreen);

        var mode = options.ScreenMode;
        var useColumnDominance = mode is "columns" or "vertical" or "zones";
        var useFullScreen = useColumnDominance || mode is "full" or "mirror" or "vibrant" or "dominant";
        var useDominantColor = useColumnDominance || mode is "vibrant" or "dominant";
        var useMirrorWeighting = options.Mirror && !useColumnDominance;
        var captureWidth = Math.Max(AppConstants.ZoneCount * Math.Max(1, options.SamplesX), AppConstants.ZoneCount);
        var captureHeight = Math.Max(2, options.SamplesY * (useColumnDominance ? 7 : useFullScreen ? 5 : 3));
        EnsureBuffers(captureWidth, captureHeight);

        var sampledHeight = useFullScreen
            ? height
            : Math.Max(1, (int)(height * Math.Clamp(options.VerticalBias, 0.1, 1.0)));
        var startY = useFullScreen ? top : top + height - sampledHeight;
        var zones = new RgbColor[AppConstants.ZoneCount];
        var captureZoneWidth = captureWidth / AppConstants.ZoneCount;

        var captureDc = _graphics!.GetHdc();
        try
        {
            NativeMethods.SetStretchBltMode(captureDc, AppConstants.Halftone);
            var ok = StretchCapture(captureDc, left, startY, width, sampledHeight, captureWidth, captureHeight);

            if (!ok)
            {
                RefreshDesktopDc();
                ok = StretchCapture(captureDc, left, startY, width, sampledHeight, captureWidth, captureHeight);
            }

            if (!ok)
            {
                throw new InvalidOperationException($"StretchBlt failed: {Marshal.GetLastWin32Error()}");
            }
        }
        finally
        {
            _graphics.ReleaseHdc(captureDc);
        }

        var rect = new Rectangle(0, 0, captureWidth, captureHeight);
        var bitmapData = _bitmap!.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                var basePtr = (byte*)bitmapData.Scan0.ToPointer();
                for (var zoneIndex = 0; zoneIndex < AppConstants.ZoneCount; zoneIndex++)
                {
                    var x0 = zoneIndex * captureZoneWidth;
                    var x1 = zoneIndex == AppConstants.ZoneCount - 1 ? captureWidth : x0 + captureZoneWidth;

                    double rTotal = 0;
                    double gTotal = 0;
                    double bTotal = 0;
                    double weightTotal = 0;
                    long fallbackR = 0;
                    long fallbackG = 0;
                    long fallbackB = 0;
                    long fallbackCount = 0;
                    double[]? bucketWeights = useDominantColor ? new double[512] : null;
                    double[]? bucketR = useDominantColor ? new double[512] : null;
                    double[]? bucketG = useDominantColor ? new double[512] : null;
                    double[]? bucketB = useDominantColor ? new double[512] : null;

                    for (var y = 0; y < captureHeight; y++)
                    {
                        var row = basePtr + y * bitmapData.Stride;
                        for (var x = x0; x < x1; x++)
                        {
                            var pixel = row + x * 4;
                            var blue = pixel[0];
                            var green = pixel[1];
                            var red = pixel[2];

                            fallbackR += red;
                            fallbackG += green;
                            fallbackB += blue;
                            fallbackCount++;

                            var span = Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue));
                            if (span < options.NeutralThreshold)
                            {
                                continue;
                            }

                            var weight = 1.0 + (span / 255.0) * Math.Max(0.0, options.ColorBias);
                            if (useMirrorWeighting)
                            {
                                var localX = (x - x0) / (double)Math.Max(1, x1 - x0 - 1);
                                var edgeBias = zoneIndex <= 1 ? (1.0 - localX) : localX;
                                var mirrorBoost = 1.0 + edgeBias * 1.4;
                                var verticalBoost = 1.0 + ((captureHeight - 1 - y) / (double)Math.Max(1, captureHeight - 1)) * 0.45;
                                weight *= mirrorBoost * verticalBoost;
                            }
                            else if (useColumnDominance)
                            {
                                var localX = (x - x0) / (double)Math.Max(1, x1 - x0 - 1);
                                var localY = y / (double)Math.Max(1, captureHeight - 1);
                                var dx = (localX - 0.5) * 1.15;
                                var dy = (localY - 0.5) * 1.65;
                                var distance = Math.Sqrt(dx * dx + dy * dy);
                                var centerWeight = Math.Clamp(1.0 - distance, 0.0, 1.0);
                                weight *= 0.70 + centerWeight * centerWeight * 0.75;
                            }
                            rTotal += red * weight;
                            gTotal += green * weight;
                            bTotal += blue * weight;
                            weightTotal += weight;

                            if (useDominantColor)
                            {
                                var bucket = ((red >> 5) << 6) | ((green >> 5) << 3) | (blue >> 5);
                                bucketWeights![bucket] += weight;
                                bucketR![bucket] += red * weight;
                                bucketG![bucket] += green * weight;
                                bucketB![bucket] += blue * weight;
                            }
                        }
                    }

                    if (useDominantColor && bucketWeights is not null)
                    {
                        var bestBucket = 0;
                        var bestWeight = 0.0;
                        for (var bucket = 0; bucket < bucketWeights.Length; bucket++)
                        {
                            if (bucketWeights[bucket] > bestWeight)
                            {
                                bestBucket = bucket;
                                bestWeight = bucketWeights[bucket];
                            }
                        }

                        if (bestWeight > 0)
                        {
                            zones[zoneIndex] = new RgbColor(
                                (int)(bucketR![bestBucket] / bestWeight),
                                (int)(bucketG![bestBucket] / bestWeight),
                                (int)(bucketB![bestBucket] / bestWeight));
                            continue;
                        }
                    }

                    zones[zoneIndex] = weightTotal > 0
                        ? new RgbColor((int)(rTotal / weightTotal), (int)(gTotal / weightTotal), (int)(bTotal / weightTotal))
                        : fallbackCount > 0
                            ? new RgbColor((int)(fallbackR / fallbackCount), (int)(fallbackG / fallbackCount), (int)(fallbackB / fallbackCount))
                            : new RgbColor(0, 0, 0);
                }
            }
        }
        finally
        {
            _bitmap.UnlockBits(bitmapData);
        }

        return useMirrorWeighting ? ApplyMirrorBlending(zones) : zones;
    }

    private bool StretchCapture(
        IntPtr captureDc,
        int left,
        int startY,
        int width,
        int sampledHeight,
        int captureWidth,
        int captureHeight)
    {
        NativeMethods.SetStretchBltMode(captureDc, AppConstants.Halftone);
        return NativeMethods.StretchBlt(
            captureDc,
            0,
            0,
            captureWidth,
            captureHeight,
            _screenDc,
            left,
            startY,
            width,
            sampledHeight,
            AppConstants.SourceCopy | AppConstants.CaptureBlt);
    }

    private static RgbColor[] ApplyMirrorBlending(RgbColor[] zones)
    {
        return
        [
            Blend(zones[0], zones[1], 0.18),
            Blend(zones[1], zones[0], 0.28),
            Blend(zones[2], zones[3], 0.28),
            Blend(zones[3], zones[2], 0.18),
        ];
    }

    private static RgbColor Blend(RgbColor left, RgbColor right, double ratio)
    {
        var r = Math.Clamp(ratio, 0.0, 1.0);
        return new RgbColor(
            (int)Math.Round(left.R + (right.R - left.R) * r),
            (int)Math.Round(left.G + (right.G - left.G) * r),
            (int)Math.Round(left.B + (right.B - left.B) * r));
    }

    private void EnsureBuffers(int width, int height)
    {
        if (_bitmap is not null && width == _captureWidth && height == _captureHeight)
        {
            return;
        }

        _graphics?.Dispose();
        _bitmap?.Dispose();

        _bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        _graphics = Graphics.FromImage(_bitmap);
        _captureWidth = width;
        _captureHeight = height;
    }

    public void RefreshDesktopDc()
    {
        if (_screenDc != IntPtr.Zero)
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, _screenDc);
        }

        _screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (_screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Unable to refresh desktop DC.");
        }
    }

    public void Dispose()
    {
        _graphics?.Dispose();
        _bitmap?.Dispose();
        if (_screenDc != IntPtr.Zero)
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, _screenDc);
        }
    }
}

internal sealed class AsusBar : IDisposable
{
    private readonly IntPtr _libraryHandle;
    private readonly HidInitDelegate _hidInit;
    private readonly HidOpenPathDelegate _hidOpenPath;
    private readonly HidWriteDelegate _hidWrite;
    private readonly HidCloseDelegate _hidClose;
    private readonly HidErrorDelegate _hidError;
    private IntPtr _device;

    public AsusBar(string dllPath)
    {
        _libraryHandle = NativeMethods.LoadLibrary(dllPath);
        if (_libraryHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Unable to load hidapi from {dllPath}");
        }

        _hidInit = LoadFunction<HidInitDelegate>("hid_init");
        _hidOpenPath = LoadFunction<HidOpenPathDelegate>("hid_open_path");
        _hidWrite = LoadFunction<HidWriteDelegate>("hid_write");
        _hidClose = LoadFunction<HidCloseDelegate>("hid_close");
        _hidError = LoadFunction<HidErrorDelegate>("hid_error");

        if (_hidInit() != 0)
        {
            throw new InvalidOperationException("hid_init failed.");
        }

        OpenDevice();
    }

    public void OpenDevice()
    {
        CloseDevice();
        _device = _hidOpenPath(AsusHid.ResolveDevicePath(_libraryHandle));
        if (_device == IntPtr.Zero)
        {
            throw new InvalidOperationException("Unable to open ASUS HID device.");
        }
    }

    public bool TryOpenDevice()
    {
        try
        {
            OpenDevice();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Reopen(TimeSpan timeout)
    {
        CloseDevice();
        var deadline = DateTime.UtcNow + timeout;
        Exception? lastError = null;

        do
        {
            try
            {
                OpenDevice();
                return;
            }
            catch (Exception ex)
            {
                lastError = ex;
                Thread.Sleep(500);
            }
        }
        while (DateTime.UtcNow < deadline);

        throw new InvalidOperationException(lastError?.Message ?? "Unable to reopen ASUS HID device.");
    }

    public void CloseDevice()
    {
        if (_device != IntPtr.Zero)
        {
            _hidClose(_device);
            _device = IntPtr.Zero;
        }
    }

    public void ApplyColors(IReadOnlyList<RgbColor> colors)
    {
        if (_device == IntPtr.Zero)
        {
            OpenDevice();
        }

        Span<byte> packet = stackalloc byte[17];
        for (var index = 0; index < colors.Count; index++)
        {
            var color = colors[index];
            packet.Clear();
            packet[0] = 0x5D;
            packet[1] = 0xB3;
            packet[2] = (byte)(index + 1);
            packet[3] = AppConstants.StaticMode;
            packet[4] = (byte)color.R;
            packet[5] = (byte)color.G;
            packet[6] = (byte)color.B;
            WritePacket(packet);
        }

        Span<byte> applyA = stackalloc byte[17];
        applyA[0] = 0x5D;
        applyA[1] = 0xB5;
        WritePacket(applyA);

        Span<byte> applyB = stackalloc byte[17];
        applyB[0] = 0x5D;
        applyB[1] = 0xB4;
        WritePacket(applyB);
    }

    private void WritePacket(ReadOnlySpan<byte> packet)
    {
        unsafe
        {
            fixed (byte* ptr = packet)
            {
                var written = _hidWrite(_device, ptr, (nuint)packet.Length);
                if (written < 0)
                {
                    var errorPtr = _hidError(_device);
                    var message = errorPtr != IntPtr.Zero ? Marshal.PtrToStringUni(errorPtr) : "hid_write failed";
                    throw new InvalidOperationException(message);
                }
            }
        }
    }

    private T LoadFunction<T>(string name) where T : Delegate
    {
        var proc = NativeMethods.GetProcAddress(_libraryHandle, name);
        if (proc == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Missing export: {name}");
        }

        return Marshal.GetDelegateForFunctionPointer<T>(proc);
    }

    public void Dispose()
    {
        CloseDevice();

        if (_libraryHandle != IntPtr.Zero)
        {
            NativeMethods.FreeLibrary(_libraryHandle);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int HidInitDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr HidOpenPathDelegate([MarshalAs(UnmanagedType.LPStr)] string path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private unsafe delegate int HidWriteDelegate(IntPtr device, byte* data, nuint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void HidCloseDelegate(IntPtr device);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr HidErrorDelegate(IntPtr device);
}

internal static class NativeMethods
{
    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool StretchBlt(
        IntPtr hdcDest,
        int xDest,
        int yDest,
        int widthDest,
        int heightDest,
        IntPtr hdcSrc,
        int xSrc,
        int ySrc,
        int widthSrc,
        int heightSrc,
        int rop);

    [DllImport("gdi32.dll")]
    public static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr LoadLibrary(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    public static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FreeLibrary(IntPtr hModule);
}

/// <summary>Sends each frame to the ASUS light bar and to the outputs configured in outputs.json.</summary>
internal sealed class HidController : IDisposable
{
    private readonly AsusBar? _asus;
    private readonly RgbOutputs _extra;

    public HidController(string dllPath)
    {
        _extra = RgbOutputs.Open();
        if (_extra.AsusEnabled)
        {
            try
            {
                _asus = new AsusBar(dllPath);
            }
            catch (Exception ex) when (_extra.HasOutputs)
            {
                Console.Error.WriteLine($"ASUS light bar unavailable, using other outputs only: {ex.Message}");
            }
        }

        if (_asus is null && !_extra.HasOutputs)
        {
            _extra.Dispose();
            throw new InvalidOperationException("No RGB output enabled. Check outputs.json.");
        }
    }

    public void ApplyColors(IReadOnlyList<RgbColor> colors)
    {
        _asus?.ApplyColors(colors);
        _extra.Send(colors.Select(c => (c.R, c.G, c.B)).ToArray());
    }

    public void CloseDevice() => _asus?.CloseDevice();

    public bool TryOpenDevice() => _asus?.TryOpenDevice() ?? true;

    public void Reopen(TimeSpan timeout) => _asus?.Reopen(timeout);

    public void Dispose()
    {
        _asus?.Dispose();
        _extra.Dispose();
    }
}
