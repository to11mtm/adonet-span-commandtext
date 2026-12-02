```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.22631.6199/23H2/2023Update/SunValley3)
AMD Ryzen 9 7945HX with Radeon Graphics 2.50GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.400
  [Host] : .NET 10.0.11 (10.0.11, 10.0.1126.37416), X64 RyuJIT x86-64-v4

Toolchain=InProcessEmitToolchain  IterationCount=10  WarmupCount=3  

```
| Method | MaxSqlLength | Async | Mean      | Error     | StdDev    | Gen0     | Gen1     | Gen2     | Allocated |
|------- |------------- |------ |----------:|----------:|----------:|---------:|---------:|---------:|----------:|
| **Run**    | **0**            | **False** |  **38.20 ms** | **17.282 ms** | **11.431 ms** | **272.7273** | **272.7273** | **272.7273** |   **2.55 MB** |
| **Run**    | **0**            | **True**  |  **43.75 ms** |  **6.986 ms** |  **4.621 ms** | **375.0000** | **312.5000** | **312.5000** |   **2.55 MB** |
| **Run**    | **35000**        | **False** | **601.50 ms** |  **7.515 ms** |  **4.970 ms** |        **-** |        **-** |        **-** |   **1.45 MB** |
| **Run**    | **35000**        | **True**  | **602.25 ms** |  **7.429 ms** |  **4.914 ms** |        **-** |        **-** |        **-** |   **1.46 MB** |
