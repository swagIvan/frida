using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace FridaPortableSetup;

internal static class EmbeddedPackage
{
    private const int TrailerSize = 8 + 32 + 16;

    public static void Extract(string destination, Action<int>? progress = null)
    {
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        string directoryName = Path.GetFileName(target);
        string parent = Path.GetDirectoryName(target) ?? throw new IOException("Укажи новую папку для Фриды.");
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException("Эта папка уже существует. Укажи новое имя, чтобы сохранить её содержимое.");

        using var packageFile = File.OpenRead(Environment.ProcessPath ?? throw new IOException("Сборка не найдена."));
        using var payload = OpenPayload(packageFile);
        using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
        if (zip.GetEntry("FridayAssistant.exe") is null || zip.GetEntry("portable.mode") is null)
            throw new InvalidDataException("В комплекте нет файлов запуска Фриды.");
        long size = zip.Entries.Sum(entry => entry.Length);
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, $".{directoryName}.{Guid.NewGuid():N}.tmp");
        Directory.CreateDirectory(staging);
        string prefix = staging + Path.DirectorySeparatorChar;
        long written = 0;
        int last = -1;
        try
        {
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (entry.FullName.Split('/').Any(part => part.Length == 0 || part is "." or ".." ||
                    part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                    throw new InvalidDataException("В комплекте встретился неподдерживаемый путь.");
                string file = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("В комплекте встретился недопустимый путь.");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                entry.ExtractToFile(file);
                written += entry.Length;
                int percent = (int)Math.Clamp(written * 100 / Math.Max(1, size), 0, 100);
                if (percent != last) { progress?.Invoke(percent); last = percent; }
            }

            Directory.Move(staging, target);
        }
        finally
        {
            // Only this attempt's fresh staging directory can be removed.
            if (Path.GetDirectoryName(staging) == parent && Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static Stream OpenPayload(FileStream file)
    {
        if (file.Length <= TrailerSize) throw new InvalidDataException("Комплект Фриды повреждён.");
        Span<byte> trailer = stackalloc byte[TrailerSize];
        file.Position = file.Length - TrailerSize;
        file.ReadExactly(trailer);
        long size = BinaryPrimitives.ReadInt64LittleEndian(trailer);
        if (size <= 0 || size >= file.Length - TrailerSize || !trailer[40..].SequenceEqual("FRIDA-PORTABLE-1"u8))
            throw new InvalidDataException("Комплект Фриды повреждён.");
        var payload = new PayloadStream(file, file.Length - TrailerSize - size, size);
        if (!SHA256.HashData(payload).AsSpan().SequenceEqual(trailer[8..40]))
            throw new InvalidDataException("Контрольная сумма не совпала. Скачай файл заново.");
        payload.Position = 0;
        return payload;
    }

    private sealed class PayloadStream(FileStream file, long start, long size) : Stream
    {
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => size;
        public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            long remaining = size - _position;
            if (remaining <= 0 || buffer.IsEmpty) return 0;
            file.Position = start + _position;
            int read = file.Read(buffer[..(int)Math.Min(remaining, buffer.Length)]);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => checked(_position + offset),
                SeekOrigin.End => checked(size + offset),
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (position < 0) throw new IOException("Недопустимое смещение в архиве.");
            return _position = position;
        }
    }
}
