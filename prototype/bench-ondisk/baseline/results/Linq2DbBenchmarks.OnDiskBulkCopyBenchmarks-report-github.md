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
| **Run**    | **0**            | **DELETE**      | **5.699 ms** | **0.9274 ms** | **0.0508 ms** | **578.1250** | **539.0625** | **500.0000** |   **3.33 MB** |
| **Run**    | **0**            | **WAL**         | **3.562 ms** | **1.2039 ms** | **0.0660 ms** | **578.1250** | **535.1563** | **500.0000** |   **3.33 MB** |
| **Run**    | **35000**        | **DELETE**      | **5.100 ms** | **2.7795 ms** | **0.1524 ms** | **109.3750** |  **31.2500** |        **-** |   **1.85 MB** |
| **Run**    | **35000**        | **WAL**         | **3.320 ms** | **0.5468 ms** | **0.0300 ms** | **113.2813** |  **35.1563** |        **-** |   **1.85 MB** |
