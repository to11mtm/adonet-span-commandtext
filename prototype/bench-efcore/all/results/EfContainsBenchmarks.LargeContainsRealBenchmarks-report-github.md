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
| **Query**  | **10000**    |  **5.012 ms** | **1.143 ms** | **0.0627 ms** | **117.1875** | **109.3750** |  **39.0625** |   **1.56 MB** |
| **Query**  | **50000**    | **29.526 ms** | **3.913 ms** | **0.2145 ms** | **593.7500** | **562.5000** | **218.7500** |   **7.35 MB** |
