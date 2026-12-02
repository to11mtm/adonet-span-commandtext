```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.22631.6199/23H2/2023Update/SunValley3)
AMD Ryzen 9 7945HX with Radeon Graphics 2.50GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.400
  [Host] : .NET 10.0.11 (10.0.11, 10.0.1126.37416), X64 RyuJIT x86-64-v4

Job=ShortRun  Toolchain=InProcessEmitToolchain  IterationCount=3  
LaunchCount=1  WarmupCount=3  

```
| Method | ListSize | Mean      | Error    | StdDev    | Gen0     | Gen1     | Gen2     | Allocated |
|------- |--------- |----------:|---------:|----------:|---------:|---------:|---------:|----------:|
| **Query**  | **10000**    |  **5.155 ms** | **1.330 ms** | **0.0729 ms** | **156.2500** | **148.4375** |  **78.1250** |   **1.75 MB** |
| **Query**  | **50000**    | **27.029 ms** | **6.611 ms** | **0.3624 ms** | **906.2500** | **875.0000** | **531.2500** |    **8.3 MB** |
