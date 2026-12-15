# Benchmarks

On 15 December 2026 we measured **Inkwright 0.2.0** at [release tag `v0.2.0`](https://github.com/WrightDocumentSuite/inkwright/tree/9533264f8a737a936986b4986b4670b4c4df90d7) (commit `9533264f8a737a936986b4986b4670b4c4df90d7`).

The shared machine ran Ubuntu 24.04.4 LTS (kernel 6.8.0-142-generic) on a 12th Gen Intel Core i3-12100F with 4 cores, 8 threads and 31.2 GiB RAM. We used .NET SDK 10.0.404, .NET 10.0.15 (10.0.15, 10.0.1526.53008) and BenchmarkDotNet 0.15.8. Benchmark classes ran one at a time with the original warmups and iteration counts. BenchmarkDotNet reported Concurrent Server GC. The account could not raise process priority, so measurements ran at normal priority. The Linux host had DejaVu Sans, Serif and Sans Mono installed. The snapshot lists the font file hashes.

Compare methods within the same workload. The November run used a Xeon Gold 5412U with Windows Server 2025, a different runtime and different fonts. Changes between the two runs cannot be attributed to library code alone.

## Reading the tables

The tables use pass 1 throughout. Each row gives the elapsed time and managed allocation per operation. KiB and MiB are binary units. Error is the confidence margin around the mean reported by BenchmarkDotNet. N counts retained iterations. CV is the standard deviation divided by the mean. A large margin or a high CV limits the precision of comparisons.

In the first pass, 0 of 11 rows had CV above 20%.

The [snapshot](benchmark-results/2026-12-15.json) includes the source commit, assembly hashes and every row. The [raw reports](benchmark-results/2026-12-15/) include individual iterations and GC counters.

## Measured assemblies

| Assembly | Product version |
| --- | --- |
| `BenchmarkDotNet.Annotations.dll` | `0.15.8+1e8238ef6c08e18821edae83ac8d6b0a2bb1bb98` |
| `BenchmarkDotNet.dll` | `0.15.8+1e8238ef6c08e18821edae83ac8d6b0a2bb1bb98` |
| `Inkwright.Benchmarks.dll` | `0.2.0+9533264f8a737a936986b4986b4670b4c4df90d7` |
| `Inkwright.Layout.dll` | `0.2.0+9533264f8a737a936986b4986b4670b4c4df90d7` |
| `Inkwright.dll` | `0.2.0+9533264f8a737a936986b4986b4670b4c4df90d7` |
| `PdfSharp.BarCodes.dll` | `6.2.4+362d80539100d2d5bba04d58dd13ae14e12cd780` |
| `PdfSharp.Charting.dll` | `6.2.4+362d80539100d2d5bba04d58dd13ae14e12cd780` |
| `PdfSharp.Cryptography.dll` | `6.2.4+362d80539100d2d5bba04d58dd13ae14e12cd780` |
| `PdfSharp.Quality.dll` | `6.2.4+362d80539100d2d5bba04d58dd13ae14e12cd780` |
| `PdfSharp.Shared.dll` | `6.2.4+362d80539100d2d5bba04d58dd13ae14e12cd780` |
| `PdfSharp.Snippets.dll` | `6.2.4+362d80539100d2d5bba04d58dd13ae14e12cd780` |
| `PdfSharp.System.dll` | `6.2.4+362d80539100d2d5bba04d58dd13ae14e12cd780` |
| `PdfSharp.WPFonts.dll` | `6.2.4+362d80539100d2d5bba04d58dd13ae14e12cd780` |
| `PdfSharp.dll` | `6.2.4+362d80539100d2d5bba04d58dd13ae14e12cd780` |
| `UglyToad.PdfPig.Core.dll` | `0.1.15+f131f642976936e06ee91cb19d3ed728f9dd18b6` |
| `UglyToad.PdfPig.DocumentLayoutAnalysis.dll` | `0.1.15+f131f642976936e06ee91cb19d3ed728f9dd18b6` |
| `UglyToad.PdfPig.Fonts.dll` | `0.1.15+f131f642976936e06ee91cb19d3ed728f9dd18b6` |
| `UglyToad.PdfPig.Package.dll` | `0.1.15+f131f642976936e06ee91cb19d3ed728f9dd18b6` |
| `UglyToad.PdfPig.Tokenization.dll` | `0.1.15+f131f642976936e06ee91cb19d3ed728f9dd18b6` |
| `UglyToad.PdfPig.Tokens.dll` | `0.1.15+f131f642976936e06ee91cb19d3ed728f9dd18b6` |
| `UglyToad.PdfPig.dll` | `0.1.15+f131f642976936e06ee91cb19d3ed728f9dd18b6` |

## Unavailable allocations

The exporter reported zero bytes for the rows below despite observed garbage collections. We excluded those allocation values from comparisons and retained the timings and raw counters.

| Method | Parameters | Pass | Gen 0 | Gen 1 | Gen 2 |
| --- | --- | ---: | ---: | ---: | ---: |
| GenerationBenchmarks.InkwrightCanvas | Pages=10 | 1 | 41 | 6 | 1 |
| GenerationBenchmarks.InkwrightCanvas | Pages=10 | 2 | 61 | 3 | 1 |
| GenerationBenchmarks.InkwrightCanvas | Pages=200 | 2 | 34 | 13 | 2 |

## Workloads

Generation uses 40 table rows per requested page. The layout engine measures and positions the content. The canvas and PDFsharp use precomputed coordinates. Inkwright canvas uses Helvetica. The PDFsharp resolver loads DejaVu Sans on this host. Both readers use the same PDF generated from 4,000 paragraphs. Inkwright calls `page.ExtractText()` and PdfPig uses `page.Text`.

## GenerationBenchmarks

| Method | Parameters | Mean | Error | Median | Allocated | N | CV |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Inkwright | Pages=10 | 5.024 ms | 1.790 ms | 5.194 ms | 5.375 MiB | 5 | 9.3% |
| InkwrightCanvas | Pages=10 | 773.519 µs | 111.479 µs | 766.438 µs | unavailable | 5 | 3.7% |
| PdfSharp | Pages=10 | 2.264 ms | 681.014 µs | 2.208 ms | 2.338 MiB | 5 | 7.8% |
| Inkwright | Pages=200 | 179.620 ms | 45.497 ms | 179.580 ms | 107.721 MiB | 4 | 3.9% |
| InkwrightCanvas | Pages=200 | 14.502 ms | 1.655 ms | 14.363 ms | 13.267 MiB | 5 | 3.0% |
| PdfSharp | Pages=200 | 25.266 ms | 623.349 µs | 25.290 ms | 37.680 MiB | 4 | 0.4% |

## ReadingBenchmarks

| Method | Parameters | Mean | Error | Median | Allocated | N | CV |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| InkwrightOpen |  | 125.448 µs | 1.899 µs | 125.477 µs | 198.938 KiB | 5 | 0.4% |
| PdfPigOpen |  | 280.105 µs | 56.686 µs | 285.243 µs | 509.109 KiB | 5 | 5.3% |
| InkwrightExtract |  | 99.253 ms | 30.887 ms | 100.526 ms | 175.463 MiB | 4 | 4.8% |
| PdfPigExtract |  | 62.972 ms | 13.796 ms | 62.271 ms | 124.361 MiB | 5 | 5.7% |
| InkwrightRewrite |  | 328.797 µs | 51.919 µs | 321.000 µs | 455.367 KiB | 5 | 4.1% |

## Two control repeats

Both benchmark classes were repeated twice after the first full pass on the same host. Each cell below shows the mean and its confidence margin. The last column divides the largest mean by the smallest. Pass 1 supplies the primary tables. The JSON snapshot includes allocation counters for each pass.

2 of the 22 control rows had CV above 20%.

| Method | Parameters | Pass 1 mean | Pass 2 mean | Pass 3 mean | Max/min mean |
| --- | --- | ---: | ---: | ---: | ---: |
| Inkwright | Pages=10 | 5.024 ± 1.790 ms | 4.609 ± 0.017 ms | 4.555 ± 0.017 ms | 1.10× |
| InkwrightCanvas | Pages=10 | 773.519 ± 111.479 µs | 686.864 ± 4.552 µs | 690.833 ± 17.017 µs | 1.13× |
| PdfSharp | Pages=10 | 2.264 ± 0.681 ms | 1.888 ± 0.068 ms | 2.092 ± 0.552 ms | 1.20× |
| Inkwright | Pages=200 | 179.620 ± 45.497 ms | 115.589 ± 68.073 ms | 180.667 ± 332.176 ms | 1.56× |
| InkwrightCanvas | Pages=200 | 14.502 ± 1.655 ms | 13.462 ± 0.250 ms | 13.418 ± 0.227 ms | 1.08× |
| PdfSharp | Pages=200 | 25.266 ± 0.623 ms | 28.400 ± 3.817 ms | 28.628 ± 2.089 ms | 1.13× |
| InkwrightOpen |  | 125.448 ± 1.899 µs | 147.170 ± 21.366 µs | 184.920 ± 168.627 µs | 1.47× |
| PdfPigOpen |  | 280.105 ± 56.686 µs | 252.012 ± 6.931 µs | 313.960 ± 104.935 µs | 1.25× |
| InkwrightExtract |  | 99.253 ± 30.887 ms | 79.202 ± 8.717 ms | 94.198 ± 39.352 ms | 1.25× |
| PdfPigExtract |  | 62.972 ± 13.796 ms | 56.108 ± 0.972 ms | 55.847 ± 3.368 ms | 1.13× |
| InkwrightRewrite |  | 328.797 ± 51.919 µs | 324.915 ± 9.629 µs | 372.555 ± 65.018 µs | 1.15× |

## Reproduce

Use a clean standalone public checkout at the source commit above, the pinned SDK, and the required fonts. Run each class in a separate process with a distinct artifact directory. This avoids shared generated-build cleanup between benchmark sessions.

```sh
dotnet restore benchmarks/Inkwright.Benchmarks/Inkwright.Benchmarks.csproj --locked-mode
dotnet build benchmarks/Inkwright.Benchmarks/Inkwright.Benchmarks.csproj -c Release --no-restore
dotnet run -c Release --project benchmarks/Inkwright.Benchmarks/Inkwright.Benchmarks.csproj --no-build -- --filter "Inkwright.Benchmarks.GenerationBenchmarks.*" --exporters json --artifacts "BenchmarkDotNet.Artifacts/GenerationBenchmarks"
dotnet run -c Release --project benchmarks/Inkwright.Benchmarks/Inkwright.Benchmarks.csproj --no-build -- --filter "Inkwright.Benchmarks.ReadingBenchmarks.*" --exporters json --artifacts "BenchmarkDotNet.Artifacts/ReadingBenchmarks"
```

For Inkwright, run the complete pair of classes three times using pass-specific artifact directories to reproduce the control repeats.

## Earlier measurements

The [9 November report](https://github.com/WrightDocumentSuite/inkwright/blob/9533264f8a737a936986b4986b4670b4c4df90d7/docs/benchmarks.md) and [November snapshot](benchmark-results/2026-11-09.json) preserve the earlier hardware, versions and measurements.
