using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace RubiksTrans;

internal sealed class WebcamFrames : IDisposable
{
    private readonly MediaCapture _camera = new();
    private MediaFrameReader? _reader;
    private Windows.Storage.Streams.Buffer? _buffer;
    private byte[] _pixels = [];
    private TimeSpan? _lastTimestamp;

    public async Task StartAsync(MediaFrameSourceGroup group)
    {
        await _camera.InitializeAsync(new MediaCaptureInitializationSettings
        {
            SourceGroup = group,
            StreamingCaptureMode = StreamingCaptureMode.Video,
            SharingMode = MediaCaptureSharingMode.SharedReadOnly,
            MemoryPreference = MediaCaptureMemoryPreference.Cpu
        });
        var source = _camera.FrameSources.Values
            .Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
            .OrderByDescending(s => s.Info.MediaStreamType == MediaStreamType.VideoPreview)
            .First();
        _reader = await _camera.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
        if (await _reader.StartAsync() != MediaFrameReaderStartStatus.Success)
            throw new InvalidOperationException("Windows could not start the camera stream.");
    }

    public Bitmap? Read()
    {
        using var frame = _reader?.TryAcquireLatestFrame();
        if (frame?.SystemRelativeTime is { } timestamp)
        {
            if (_lastTimestamp == timestamp) return null;
            _lastTimestamp = timestamp;
        }
        using var source = frame?.VideoMediaFrame?.SoftwareBitmap;
        if (source is null) return null;
        int width = source.PixelWidth, height = source.PixelHeight;
        int size = checked(width * height * 4);
        if (_pixels.Length != size)
        {
            _pixels = new byte[size];
            _buffer = new Windows.Storage.Streams.Buffer((uint)size);
        }
        source.CopyToBuffer(_buffer);
        using var data = DataReader.FromBuffer(_buffer);
        data.ReadBytes(_pixels);
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        var bits = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try { Marshal.Copy(_pixels, 0, bits.Scan0, size); }
        finally { bitmap.UnlockBits(bits); }
        return bitmap;
    }

    public void Dispose()
    {
        _reader?.Dispose();
        _camera.Dispose();
    }
}
