# FileStore Read Buffer Size Benchmark

This benchmark looks for the buffer size that suits the `FileStream` that `FileStore` reads files with. The benchmark code is in [ReadBufferBenchmarks.cs](ReadBufferBenchmarks.cs).

## Results

Measured on 2026-12-07 with BenchmarkDotNet 0.15.8, default job, one run per platform. `Ratio` compares a method with `Buffer4K` for the same file size.

### Windows

AMD Ryzen 9 7900X, Windows 11 (10.0.26300), .NET 10.0.15. Files in the user temp directory on an NVMe SSD.

| Method     | FileSize | Mean       | Error    | StdDev   | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|----------- |--------- |-----------:|---------:|---------:|------:|--------:|-------:|-------:|----------:|------------:|
| Unbuffered | 512      |   183.8 us |  3.29 us |  4.04 us |  1.08 |    0.02 |      - |      - |   1.06 KB |        0.20 |
| Buffer4K   | 512      |   170.4 us |  1.65 us |  1.47 us |  1.00 |    0.01 | 0.2441 |      - |   5.39 KB |        1.00 |
| Buffer64K  | 512      |   174.3 us |  3.46 us |  4.38 us |  1.02 |    0.03 | 3.9063 | 0.7324 |   65.4 KB |       12.14 |
|            |          |            |          |          |       |         |        |        |           |             |
| Unbuffered | 4096     |   187.1 us |  3.72 us |  4.70 us |  1.05 |    0.03 |      - |      - |   1.06 KB |        0.20 |
| Buffer4K   | 4096     |   178.0 us |  3.53 us |  3.78 us |  1.00 |    0.03 | 0.2441 |      - |   5.41 KB |        1.00 |
| Buffer64K  | 4096     |   178.1 us |  3.55 us |  3.15 us |  1.00 |    0.03 | 3.9063 | 0.7324 |   65.4 KB |       12.09 |
|            |          |            |          |          |       |         |        |        |           |             |
| Unbuffered | 16384    |   201.0 us |  2.76 us |  2.15 us |  0.98 |    0.02 |      - |      - |   1.06 KB |        0.20 |
| Buffer4K   | 16384    |   206.0 us |  3.89 us |  4.16 us |  1.00 |    0.03 |      - |      - |    5.4 KB |        1.00 |
| Buffer64K  | 16384    |   196.9 us |  3.93 us |  3.68 us |  0.96 |    0.03 | 3.9063 | 0.4883 |   65.4 KB |       12.10 |
|            |          |            |          |          |       |         |        |        |           |             |
| Unbuffered | 65536    |   265.7 us |  3.34 us |  3.12 us |  0.99 |    0.01 |      - |      - |   1.06 KB |        0.20 |
| Buffer4K   | 65536    |   269.4 us |  1.43 us |  1.20 us |  1.00 |    0.01 |      - |      - |   5.42 KB |        1.00 |
| Buffer64K  | 65536    |   250.9 us |  4.30 us |  3.81 us |  0.93 |    0.01 | 3.9063 |      - |   65.4 KB |       12.08 |
|            |          |            |          |          |       |         |        |        |           |             |
| Unbuffered | 262144   |   514.9 us |  3.01 us |  2.67 us |  0.98 |    0.01 |      - |      - |   1.06 KB |        0.20 |
| Buffer4K   | 262144   |   526.9 us |  7.88 us |  6.98 us |  1.00 |    0.02 |      - |      - |   5.39 KB |        1.00 |
| Buffer64K  | 262144   |   520.6 us |  6.70 us |  6.27 us |  0.99 |    0.02 | 3.9063 |      - |   65.4 KB |       12.13 |
|            |          |            |          |          |       |         |        |        |           |             |
| Unbuffered | 1048576  | 1,507.2 us | 26.90 us | 25.16 us |  1.00 |    0.02 |      - |      - |   1.06 KB |        0.20 |
| Buffer4K   | 1048576  | 1,510.6 us | 16.70 us | 13.95 us |  1.00 |    0.01 |      - |      - |    5.4 KB |        1.00 |
| Buffer64K  | 1048576  | 1,547.6 us | 11.26 us |  9.99 us |  1.02 |    0.01 | 3.9063 |      - |  65.27 KB |       12.10 |

### Linux

A VPS with 2 vCPUs, Ubuntu 24.04.5, .NET 10.0.15. Files in `/tmp` on ext4 over a QEMU virtual disk. The server has no .NET SDK, so BenchmarkDotNet ran in process (`--inProcess`).

| Method     | FileSize | Mean        | Error      | StdDev     | Median      | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
|----------- |--------- |------------:|-----------:|-----------:|------------:|------:|--------:|-------:|-------:|----------:|------------:|
| Unbuffered | 512      |    25.14 us |   0.496 us |   1.159 us |    25.15 us |  0.85 |    0.06 | 0.0610 |      - |     832 B |        0.16 |
| Buffer4K   | 512      |    29.53 us |   0.581 us |   1.499 us |    29.13 us |  1.00 |    0.07 | 0.6104 |      - |    5279 B |        1.00 |
| Buffer64K  | 512      |    32.68 us |   0.982 us |   2.720 us |    31.95 us |  1.11 |    0.11 | 7.9346 | 1.5869 |   66729 B |       12.64 |
|            |          |             |            |            |             |       |         |        |        |           |             |
| Unbuffered | 4096     |    42.68 us |   0.851 us |   2.315 us |    41.91 us |  0.91 |    0.05 | 0.0610 |      - |     835 B |        0.16 |
| Buffer4K   | 4096     |    47.07 us |   0.940 us |   1.318 us |    46.82 us |  1.00 |    0.04 | 0.6104 |      - |    5266 B |        1.00 |
| Buffer64K  | 4096     |    52.46 us |   1.045 us |   1.244 us |    52.17 us |  1.12 |    0.04 | 7.9346 | 1.5869 |   66719 B |       12.67 |
|            |          |             |            |            |             |       |         |        |        |           |             |
| Unbuffered | 16384    |   109.72 us |   2.191 us |   5.375 us |   108.88 us |  0.97 |    0.05 |      - |      - |     876 B |        0.17 |
| Buffer4K   | 16384    |   112.73 us |   2.158 us |   2.881 us |   112.24 us |  1.00 |    0.04 | 0.6104 |      - |    5278 B |        1.00 |
| Buffer64K  | 16384    |   121.29 us |   2.355 us |   2.712 us |   121.32 us |  1.08 |    0.04 | 7.8125 | 1.4648 |   66687 B |       12.63 |
|            |          |             |            |            |             |       |         |        |        |           |             |
| Unbuffered | 65536    |   330.96 us |   6.482 us |  10.649 us |   329.31 us |  0.97 |    0.04 |      - |      - |     880 B |        0.17 |
| Buffer4K   | 65536    |   341.69 us |   6.469 us |   8.181 us |   339.23 us |  1.00 |    0.03 | 0.4883 |      - |    5284 B |        1.00 |
| Buffer64K  | 65536    |   364.83 us |   7.217 us |  10.118 us |   362.32 us |  1.07 |    0.04 | 7.8125 | 1.4648 |   66713 B |       12.63 |
|            |          |             |            |            |             |       |         |        |        |           |             |
| Unbuffered | 262144   | 1,237.22 us |  24.665 us |  45.102 us | 1,235.68 us |  0.99 |    0.04 |      - |      - |     891 B |        0.17 |
| Buffer4K   | 262144   | 1,247.36 us |  23.344 us |  24.977 us | 1,252.98 us |  1.00 |    0.03 |      - |      - |    5321 B |        1.00 |
| Buffer64K  | 262144   | 1,296.43 us |  25.580 us |  40.572 us | 1,288.64 us |  1.04 |    0.04 | 7.8125 |      - |   66750 B |       12.54 |
|            |          |             |            |            |             |       |         |        |        |           |             |
| Unbuffered | 1048576  | 4,773.30 us |  95.397 us | 244.540 us | 4,752.20 us |  0.98 |    0.06 |      - |      - |     898 B |        0.17 |
| Buffer4K   | 1048576  | 4,895.54 us |  93.029 us | 133.419 us | 4,893.89 us |  1.00 |    0.04 |      - |      - |    5316 B |        1.00 |
| Buffer64K  | 1048576  | 5,264.61 us | 105.235 us | 239.673 us | 5,210.97 us |  1.08 |    0.06 | 7.8125 |      - |   66738 B |       12.55 |

## Conclusion

The differences are small. The most noticeable one is on Windows with small files, where no buffer gives the longest time. On Windows a large buffer is faster on average, but mostly within the error margin, except for 64 KB files, where it is 7% faster, and it allocates an order of magnitude more memory. So for Windows we consider a 4 KB buffer the best option.

On Linux no buffer is consistently the best in both memory and time, so there we choose a buffer of 0 bytes.
