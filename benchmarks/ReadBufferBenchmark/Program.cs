using BenchmarkDotNet.Running;
using ReadBufferBenchmark;

BenchmarkRunner.Run<ReadBufferBenchmarks>(args: args);
