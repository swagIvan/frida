using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NAudio.Wave;

namespace FridayAssistant;

internal static class NaturalVoice
{
    private static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "voice-natural");
    private static string Python => Path.Combine(DirectoryPath, "runtime", "python.exe");
    public static bool IsAvailable => File.Exists(Python) && File.Exists(Path.Combine(DirectoryPath, "v5_6_ru.pt"));
    public const string Description = "Ксения · естественный, офлайн";
    private static int _workerIdleMilliseconds = 120_000;

    public static void SetIdleTime(int seconds)
    {
        lock (WorkerLock)
        {
            _workerIdleMilliseconds = Math.Clamp(seconds, 5, 600) * 1000;
            if (_workerExpiresAt.HasValue) ScheduleWorkerRelease();
        }
    }
    private const int CacheLimit = 2 * 1024 * 1024;
    private const int CacheEntryLimit = 768 * 1024;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object WorkerLock = new();
    private static readonly Timer WorkerExpiry = new(ReleaseIdleWorker);
    private static readonly Dictionary<string, byte[]> Cache = new();
    private static readonly Queue<string> CacheOrder = new();
    private static int _cacheBytes;
    private static long? _workerExpiresAt;
    private static Process? _worker;
    private static bool _workerReady;
    private static volatile bool _shutdown;
    private static volatile string _lastError = "";

    public static bool IsPrepared
    {
        get { lock (WorkerLock) return _workerReady && _worker is { HasExited: false }; }
    }

    public static async Task PrepareAsync(CancellationToken cancellation = default)
    {
        await Gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            MarkWorkerBusy();
            await EnsureWorkerAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            ScheduleWorkerRelease();
            Gate.Release();
        }
    }

    private static async Task<Process> EnsureWorkerAsync(CancellationToken cancellation)
    {
        Process worker;
        lock (WorkerLock)
        {
            ObjectDisposedException.ThrowIf(_shutdown, typeof(NaturalVoice));
            if (_workerReady && _worker is { HasExited: false } running)
                return running;

            StopWorkerLocked();
            worker = StartWorker();
            _worker = worker;
        }

        try
        {
            worker.BeginErrorReadLine();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            string? ready = await worker.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (ready is null)
                throw new InvalidOperationException("Нейроголос не загрузился. " + _lastError);

            using var document = JsonDocument.Parse(ready);
            if (!document.RootElement.TryGetProperty("ready", out var value) || !value.GetBoolean())
                throw new InvalidOperationException("Нейроголос не готов к работе.");

            lock (WorkerLock)
            {
                ObjectDisposedException.ThrowIf(_shutdown, typeof(NaturalVoice));
                _workerReady = true;
            }
            return worker;
        }
        catch
        {
            lock (WorkerLock) StopWorkerLocked();
            cancellation.ThrowIfCancellationRequested();
            throw;
        }
    }

    private static Process StartWorker()
    {
        var start = new ProcessStartInfo(Python)
        {
            WorkingDirectory = DirectoryPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-B");
        start.ArgumentList.Add("-u");
        start.ArgumentList.Add(Path.Combine(DirectoryPath, "worker.py"));
        start.Environment["OMP_NUM_THREADS"] = "2";
        _lastError = "";
        var worker = new Process { StartInfo = start };
        worker.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _lastError = e.Data; };
        try
        {
            if (!worker.Start()) throw new InvalidOperationException("Не удалось запустить нейроголос.");
            return worker;
        }
        catch
        {
            worker.Dispose();
            throw;
        }
    }

    public static string PrepareText(string text)
    {
        text = text.Replace("%", " процентов").Replace('—', ',').Replace('–', ',');
        foreach (var (name, spoken) in new[] { ("Discord", "Дискорд"), ("Telegram Desktop", "Телеграм"),
            ("Steam", "Стим"), ("YouTube", "Ютуб"), ("FLClashX", "Ви пи эн"),
            ("OpenRouter", "Опен роутер"), ("Windows", "Виндоус"), ("F.R.I.D.A.Y.", "Фрида") })
            text = text.Replace(name, spoken, StringComparison.OrdinalIgnoreCase);
        text = Regex.Replace(text, @"(?<!\d)([01]?\d|2[0-3]):([0-5]\d)(?!\d)", match =>
        {
            int hour = int.Parse(match.Groups[1].Value), minute = int.Parse(match.Groups[2].Value);
            string Form(int number, string one, string few, string many) => number % 100 is >= 11 and <= 14 ? many :
                number % 10 == 1 ? one : number % 10 is >= 2 and <= 4 ? few : many;
            string minutes = VolumeCommand.NumberWords(minute);
            if (minute % 10 == 1 && minute != 11) minutes = Regex.Replace(minutes, "один$", "одна");
            if (minute % 10 == 2 && minute != 12) minutes = Regex.Replace(minutes, "два$", "две");
            return $"{VolumeCommand.NumberWords(hour)} {Form(hour, "час", "часа", "часов")} " +
                   $"{minutes} {Form(minute, "минута", "минуты", "минут")}";
        });
        return text.Trim();
    }

    public static async Task<byte[]> GenerateAsync(string text, CancellationToken cancellation = default)
    {
        using var audio = await GenerateAudioAsync(text, cancellation).ConfigureAwait(false);
        return audio.Bytes ?? await File.ReadAllBytesAsync(audio.Path!, cancellation).ConfigureAwait(false);
    }

    private static async Task<SpeechAudio> GenerateAudioAsync(string text, CancellationToken cancellation)
    {
        text = PrepareText(text);
        await Gate.WaitAsync(cancellation).ConfigureAwait(false);
        string? output = null;
        bool usedWorker = false;
        try
        {
            ObjectDisposedException.ThrowIf(_shutdown, typeof(NaturalVoice));
            if (Cache.TryGetValue(text, out var cached)) return new SpeechAudio(cached);

            MarkWorkerBusy();
            usedWorker = true;
            var worker = await EnsureWorkerAsync(cancellation).ConfigureAwait(false);
            output = Path.Combine(Path.GetTempPath(), $"frida-natural-{Guid.NewGuid():N}.wav");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { text, output }).AsMemory(), timeout.Token).ConfigureAwait(false);
            await worker.StandardInput.FlushAsync(timeout.Token).ConfigureAwait(false);
            string? response = await worker.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (response is null) throw new IOException("Нейроголос остановился. " + _lastError);
            using var document = JsonDocument.Parse(response);
            if (!document.RootElement.GetProperty("ok").GetBoolean())
                throw new InvalidOperationException(document.RootElement.GetProperty("error").GetString());
            long size = new FileInfo(output).Length;
            if (size <= 44) throw new InvalidDataException("Нейроголос вернул пустой ответ.");
            if (size <= CacheEntryLimit)
            {
                byte[] wave = await File.ReadAllBytesAsync(output, timeout.Token).ConfigureAwait(false);
                Remember(text, wave);
                return new SpeechAudio(wave);
            }
            var audio = new SpeechAudio(output);
            output = null;
            return audio;
        }
        catch
        {
            if (usedWorker) { lock (WorkerLock) StopWorkerLocked(); }
            cancellation.ThrowIfCancellationRequested();
            throw;
        }
        finally
        {
            DeleteTempFile(output);
            if (usedWorker) ScheduleWorkerRelease();
            Gate.Release();
        }
    }

    private static void Remember(string text, byte[] wave)
    {
        while (_cacheBytes + wave.Length > CacheLimit || CacheOrder.Count >= 12)
        {
            string oldest = CacheOrder.Dequeue();
            _cacheBytes -= Cache[oldest].Length;
            Cache.Remove(oldest);
        }
        Cache[text] = wave;
        CacheOrder.Enqueue(text);
        _cacheBytes += wave.Length;
    }

    public static async Task SpeakAsync(string text, CancellationToken cancellation, Action<double>? playbackLevel = null,
        string? outputId = null)
    {
        using var audio = await GenerateAudioAsync(text, cancellation);
        cancellation.ThrowIfCancellationRequested();
        using var stream = audio.Open();
        using var reader = new WaveFileReader(stream);
        await VoiceOutput.PlayAsync(reader, outputId, cancellation, playbackLevel);
    }

    private static void MarkWorkerBusy()
    {
        lock (WorkerLock)
        {
            ObjectDisposedException.ThrowIf(_shutdown, typeof(NaturalVoice));
            _workerExpiresAt = null;
            WorkerExpiry.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private static void ScheduleWorkerRelease()
    {
        lock (WorkerLock)
        {
            if (_shutdown || _worker is null) return;
            _workerExpiresAt = Environment.TickCount64 + _workerIdleMilliseconds;
            WorkerExpiry.Change(_workerIdleMilliseconds, Timeout.Infinite);
        }
    }

    private static void ReleaseIdleWorker(object? state)
    {
        lock (WorkerLock)
        {
            if (_shutdown || _workerExpiresAt is not long deadline) return;
            long remaining = deadline - Environment.TickCount64;
            if (remaining > 0)
                WorkerExpiry.Change(remaining, Timeout.Infinite);
            else
                StopWorkerLocked();
        }
    }

    private static void StopWorkerLocked()
    {
        var worker = _worker;
        _worker = null;
        _workerExpiresAt = null;
        _workerReady = false;
        if (worker is null) return;
        try { if (!worker.HasExited) worker.Kill(); }
        // The process may exit between HasExited and Kill.
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally { worker.Dispose(); }
    }

    public static void Shutdown()
    {
        lock (WorkerLock)
        {
            _shutdown = true;
            WorkerExpiry.Dispose();
            StopWorkerLocked();
        }
    }

    private static void DeleteTempFile(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class SpeechAudio : IDisposable
    {
        public SpeechAudio(byte[] bytes) => Bytes = bytes;
        public SpeechAudio(string path) => Path = path;

        public byte[]? Bytes { get; }
        public string? Path { get; }
        public Stream Open() => Bytes is null ? File.OpenRead(Path!) : new MemoryStream(Bytes, writable: false);
        public void Dispose() => DeleteTempFile(Path);
    }
}

internal sealed class SpeechLevelMeter(IWaveProvider source, Action<double> reportLevel) : IWaveProvider
{
    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(byte[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        if (WaveFormat.Encoding != WaveFormatEncoding.Pcm || WaveFormat.BitsPerSample != 16) return read;

        double sum = 0;
        int samples = read / sizeof(short);
        for (int index = 0; index < samples; index++)
        {
            int position = offset + index * sizeof(short);
            double normalized = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(position, sizeof(short))) / 32768d;
            sum += normalized * normalized;
        }
        reportLevel(samples == 0 ? 0 : Math.Min(1, Math.Sqrt(sum / samples) * 4));
        return read;
    }
}
