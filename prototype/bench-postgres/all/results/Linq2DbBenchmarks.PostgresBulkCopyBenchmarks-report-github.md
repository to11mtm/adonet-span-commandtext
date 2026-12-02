```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.22631.6199/23H2/2023Update/SunValley3)
AMD Ryzen 9 7945HX with Radeon Graphics 2.50GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.400
  [Host] : .NET 10.0.11 (10.0.11, 10.0.1126.37416), X64 RyuJIT x86-64-v4

Toolchain=InProcessEmitToolchain  IterationCount=10  WarmupCount=3  

```
| Method | MaxSqlLength | Async | Mean      | Error     | StdDev   | Allocated |
|------- |------------- |------ |----------:|----------:|---------:|----------:|
| **Run**    | **0**            | **False** |  **35.45 ms** | **13.610 ms** | **9.002 ms** | **466.68 KB** |
| **Run**    | **0**            | **True**  |  **36.13 ms** |  **7.244 ms** | **4.792 ms** | **469.89 KB** |
| **Run**    | **35000**        | **False** | **598.00 ms** |  **6.976 ms** | **3.648 ms** | **470.17 KB** |
| **Run**    | **35000**        | **True**  | **598.14 ms** |  **6.828 ms** | **3.571 ms** | **490.45 KB** |
