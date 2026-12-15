# Inkwright benchmarks

We measured **Inkwright 0.2.0** on **15 December 2026**.

- [Results, environment, limitations and reproduction commands](../docs/benchmarks.md)
- [Snapshot with source and assembly hashes](../docs/benchmark-results/2026-12-15.json)
- [Raw BenchmarkDotNet reports](../docs/benchmark-results/2026-12-15/)
- [Website charts](https://wrightsuite.com/#benchmarks)

Use the [measured source `9533264f8a73`](https://github.com/WrightDocumentSuite/inkwright/tree/9533264f8a737a936986b4986b4670b4c4df90d7) and the [Inkwright.Benchmarks project](Inkwright.Benchmarks/). Run the classes sequentially with the commands in the report.

We ran BenchmarkDotNet 0.15.8 with .NET SDK 10.0.404 and runtime 10.0.15 on a shared 12th Gen Intel Core i3-12100F with Ubuntu 24.04.4 LTS. The November run used a Windows server with a Xeon Gold 5412U. Compare methods on the same host and workload.

Pass 1 provides all headline values. Passes 2 and 3 check repeatability.
