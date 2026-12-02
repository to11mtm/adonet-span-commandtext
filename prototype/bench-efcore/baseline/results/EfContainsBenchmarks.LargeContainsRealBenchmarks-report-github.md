```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.22631.6199/23H2/2023Update/SunValley3)
AMD Ryzen 9 7945HX with Radeon Graphics 2.50GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.400
  [Host] : .NET 10.0.11 (10.0.11, 10.0.1126.37416), X64 RyuJIT x86-64-v4

Job=ShortRun  Toolchain=InProcessEmitToolchain  IterationCount=3  
LaunchCount=1  WarmupCount=3  

```
| Method | ListSize | Mean      | Error    | StdDev    | Gen0      | Gen1     | Gen2     | Allocated |
|------- |--------- |----------:|---------:|----------:|----------:|---------:|---------:|----------:|
| **Query**  | **10000**    |  **5.152 ms** | **1.035 ms** | **0.0567 ms** |  **156.2500** | **148.4375** |  **78.1250** |   **1.81 MB** |
| **Query**  | **50000**    | **27.352 ms** | **9.782 ms** | **0.5362 ms** | **1031.2500** | **968.7500** | **656.2500** |   **8.64 MB** |
