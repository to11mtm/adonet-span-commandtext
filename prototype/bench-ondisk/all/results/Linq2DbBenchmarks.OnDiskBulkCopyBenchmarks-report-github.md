```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.22631.6199/23H2/2023Update/SunValley3)
AMD Ryzen 9 7945HX with Radeon Graphics 2.50GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.400
  [Host] : .NET 10.0.11 (10.0.11, 10.0.1126.37416), X64 RyuJIT x86-64-v4

Job=ShortRun  Toolchain=InProcessEmitToolchain  IterationCount=3  
LaunchCount=1  WarmupCount=3  

```
| Method | MaxSqlLength | JournalMode | Mean     | Error     | StdDev    | Gen0    | Allocated |
|------- |------------- |------------ |---------:|----------:|----------:|--------:|----------:|
| **Run**    | **0**            | **DELETE**      | **4.897 ms** | **0.7213 ms** | **0.0395 ms** | **15.6250** | **465.07 KB** |
| **Run**    | **0**            | **WAL**         | **3.293 ms** | **0.3952 ms** | **0.0217 ms** | **27.3438** | **465.08 KB** |
| **Run**    | **35000**        | **DELETE**      | **4.948 ms** | **0.5877 ms** | **0.0322 ms** | **23.4375** | **474.47 KB** |
| **Run**    | **35000**        | **WAL**         | **3.228 ms** | **0.4967 ms** | **0.0272 ms** | **27.3438** | **474.46 KB** |
