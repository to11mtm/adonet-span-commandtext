```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.22631.6199/23H2/2023Update/SunValley3)
AMD Ryzen 9 7945HX with Radeon Graphics 2.50GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 10.0.400
  [Host] : .NET 10.0.11 (10.0.11, 10.0.1126.37416), X64 RyuJIT x86-64-v4

Toolchain=InProcessEmitToolchain  IterationCount=10  WarmupCount=3  

```
| Method | MaxSqlLength | Async | Mean      | Error     | StdDev   | Gen0     | Gen1     | Gen2     | Allocated |
|------- |------------- |------ |----------:|----------:|---------:|---------:|---------:|---------:|----------:|
| **Run**    | **0**            | **False** |  **33.74 ms** | **11.489 ms** | **7.599 ms** | **250.0000** | **250.0000** | **250.0000** |   **1.29 MB** |
| **Run**    | **0**            | **True**  |  **32.91 ms** |  **3.662 ms** | **2.179 ms** | **214.2857** | **214.2857** | **214.2857** |    **1.3 MB** |
| **Run**    | **35000**        | **False** | **599.38 ms** |  **7.227 ms** | **4.780 ms** |        **-** |        **-** |        **-** |   **1.29 MB** |
| **Run**    | **35000**        | **True**  | **603.17 ms** | **12.138 ms** | **7.223 ms** |        **-** |        **-** |        **-** |   **1.31 MB** |
