using System.Text;
using System.Text.Json;
using BenchmarkDotNet.Attributes;

namespace ReadBufferBenchmark;

// Chooses the FileStream buffer size for FileStore.CreateReadStream. Results: README.md.
[MemoryDiagnoser]
public class ReadBufferBenchmarks
{
    private string _directory = null!;
    private string _path = null!;

    [Params(512, 4 * 1024, 16 * 1024, 64 * 1024, 256 * 1024, 1024 * 1024)]
    public int FileSize { get; set; }

    [GlobalSetup]
    public void GlobalSetup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "read-buffer-benchmark-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _path = Path.Combine(_directory, "record.json");
        File.WriteAllBytes(_path, CreateJson(FileSize));
    }

    [GlobalCleanup]
    public void GlobalCleanup() => Directory.Delete(_directory, recursive: true);

    [Benchmark]
    public Task<long> Unbuffered() => ReadAsync(_path, bufferSize: 0);

    [Benchmark(Baseline = true)]
    public Task<long> Buffer4K() => ReadAsync(_path, bufferSize: 4096);

    [Benchmark]
    public Task<long> Buffer64K() => ReadAsync(_path, bufferSize: 64 * 1024);

    private static async Task<long> ReadAsync(string path, int bufferSize)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize, useAsync: true);
        using var document = await JsonDocument.ParseAsync(stream);
        var lastWriteUtc = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
        return lastWriteUtc.Ticks + (int)document.RootElement.ValueKind;
    }

    private static byte[] CreateJson(int targetBytes)
    {
        var json = new StringBuilder("{\"id\":\"benchmark-record\",\"fields\":[");
        for (var i = 0; json.Length < targetBytes - 64; i++)
        {
            if (i > 0)
            {
                json.Append(',');
            }

            json.Append($"{{\"name\":\"field{i:D6}\",\"value\":\"value{i:D6}abcdefgh\",\"number\":{i}}}");
        }

        json.Append("]}");
        return Encoding.UTF8.GetBytes(json.ToString());
    }
}
