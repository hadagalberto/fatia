using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.NoEmit;
using Fatia.Benchmarks;

var config = ManualConfig.Create(DefaultConfig.Instance)
    .WithArtifactsPath(Path.Combine("artifacts", "benchmarks"))
    .WithOptions(ConfigOptions.StopOnFirstError)
    .AddJob(Job.ShortRun.WithToolchain(new InProcessNoEmitToolchain(TimeSpan.FromMinutes(2), logOutput: true)));
var summaries = BenchmarkRunner.Run([typeof(TextBenchmarks), typeof(HnswBuildBenchmarks), typeof(HnswSearchBenchmarks)], config);
return summaries.Any(summary => summary.HasCriticalValidationErrors || summary.Reports.Length == 0
    || summary.Reports.Any(report => !report.Success || report.ResultStatistics is null)) ? 1 : 0;
