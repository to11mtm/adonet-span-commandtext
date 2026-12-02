```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.22631.6199/23H2/2023Update/SunValley3)
AMD Ryzen 9 7945HX with Radeon Graphics 2.50GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.400
  [Host] : .NET 10.0.11 (10.0.11, 10.0.1126.37416), X64 RyuJIT x86-64-v4

Job=ShortRun  Toolchain=InProcessEmitToolchain  IterationCount=3  
LaunchCount=1  WarmupCount=3  

```
| Method | MaxSqlLength | JournalMode | Mean     | Error     | StdDev    | Gen0     | Gen1     | Gen2     | Allocated |
|------- |------------- |------------ |---------:|----------:|----------:|---------:|---------:|---------:|----------:|
| **Run**    | **0**            | **DELETE**      | **5.415 ms** | **0.5655 ms** | **0.0310 ms** | **218.7500** | **195.3125** | **195.3125** |   **1.27 MB** |
| **Run**    | **0**            | **WAL**         | **3.350 ms** | **0.1534 ms** | **0.0084 ms** | **222.6563** | **195.3125** | **195.3125** |   **1.27 MB** |
| **Run**    | **35000**        | **DELETE**      | **5.050 ms** | **1.0858 ms** | **0.0595 ms** |  **78.1250** |  **15.6250** |        **-** |   **1.28 MB** |
| **Run**    | **35000**        | **WAL**         | **3.281 ms** | **0.1311 ms** | **0.0072 ms** |  **78.1250** |  **15.6250** |        **-** |   **1.28 MB** |
