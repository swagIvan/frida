using System.IO;

namespace FridayAssistant;

internal sealed class VoiceActivityCapture : IDisposable
{
    private const int BytesPerSecond = 32000;
    private const int TailBytes = 22528;
    private const int MaximumBytes = 18 * BytesPerSecond;
    private readonly byte[] _beforeSpeech = new byte[BytesPerSecond * 2 / 5];
    private readonly MemoryStream _capture = new();
    private int _beforeCount;
    private int _speechFrames;
    private int _trailingBytes;
    private double _noiseFloor = .0015;
    private bool _capturing;

    public bool Accept(byte[] buffer, int count, double rms, out byte[]? utterance)
    {
        utterance = null;
        bool voiced = rms >= Math.Clamp(_noiseFloor * 3.2, .006, .035);
        if (_capturing)
        {
            _capture.Write(buffer, 0, count);
            _trailingBytes = voiced ? 0 : _trailingBytes + count;
            if (_trailingBytes >= TailBytes || _capture.Length >= MaximumBytes)
            {
                utterance = _capture.ToArray();
                Reset();
            }
            return false;
        }

        int length = Math.Min(count, _beforeSpeech.Length);
        int kept = Math.Min(_beforeCount, _beforeSpeech.Length - length);
        Buffer.BlockCopy(_beforeSpeech, _beforeCount - kept, _beforeSpeech, 0, kept);
        Buffer.BlockCopy(buffer, count - length, _beforeSpeech, kept, length);
        _beforeCount = kept + length;
        if (!voiced)
        {
            _noiseFloor = _noiseFloor * .94 + rms * .06;
            _speechFrames = 0;
            return false;
        }
        if (++_speechFrames < 2) return false;
        _capture.Write(_beforeSpeech, 0, _beforeCount);
        _capturing = true;
        return true;
    }

    public void Reset()
    {
        _capture.SetLength(0);
        if (_capture.Capacity > BytesPerSecond * 2) _capture.Capacity = BytesPerSecond * 2;
        _beforeCount = _speechFrames = _trailingBytes = 0;
        _capturing = false;
    }

    public void Dispose() => _capture.Dispose();
}
