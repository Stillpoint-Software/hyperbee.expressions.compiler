using System.Globalization;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace Hyperbee.Expressions.Compiler.Benchmarks;

/// <summary>
/// Writes a table per runtime with a row per tier and a column per compiler, as the README has it.
/// </summary>
/// <remarks>
/// A benchmark's description is "tier | compiler". A compiler without a benchmark for the tier doesn't
/// support it, and gets "--".
/// </remarks>
internal sealed class TableExporter : ExporterBase
{
    private const string NotSupported = "--";

    protected override string FileExtension => "md";
    protected override string FileCaption => "table";

    public override void ExportToLog( Summary summary, ILogger logger )
    {
        foreach ( var job in summary.BenchmarksCases.GroupBy( benchmark => benchmark.Job.Id ) )
        {
            logger.WriteLine( $"**{job.Key}**" );
            logger.WriteLine();
            logger.WriteLine( "| Tier | System | FEC | Hyperbee | vs System | vs FEC | System memory | FEC memory | Hyperbee memory |" );
            logger.WriteLine( "| ---- | -----: | --: | -------: | --------: | -----: | ------------: | ---------: | --------------: |" );

            foreach ( var tier in job.GroupBy( benchmark => Part( benchmark, 0 ) ) )
            {
                var system = Find( summary, tier, "System" );
                var fec = Find( summary, tier, "FEC" );
                var hyperbee = Find( summary, tier, "Hyperbee" );

                logger.WriteLine( $"| {tier.Key} | {Time( system )} | {Time( fec )} | {Time( hyperbee )} | {Compare( hyperbee, system )} | {Compare( hyperbee, fec )} | {Memory( system )} | {Memory( fec )} | {Memory( hyperbee )} |" );
            }

            logger.WriteLine();

            foreach ( var failed in job.Where( benchmark => summary[benchmark]?.ResultStatistics == null ) )
                logger.WriteLine( $"FAILED, so not a missing feature: {Part( failed, 0 )}, {Part( failed, 1 )}" );
        }
    }

    private static string Part( BenchmarkCase benchmark, int index ) =>
        benchmark.Descriptor.WorkloadMethodDisplayInfo.Trim( '\'' ).Split( '|', StringSplitOptions.TrimEntries )[index];

    private static (double Nanoseconds, long? Bytes)? Find( Summary summary, IEnumerable<BenchmarkCase> tier, string compiler )
    {
        var benchmark = tier.FirstOrDefault( benchmark => Part( benchmark, 1 ) == compiler );

        return benchmark != null && summary[benchmark] is { ResultStatistics: { } statistics } report
            ? (statistics.Mean, report.GcStats.GetBytesAllocatedPerOperation( benchmark ))
            : null;
    }

    private static string Time( (double Nanoseconds, long? Bytes)? result ) => result switch
    {
        null => NotSupported,
        { Nanoseconds: >= 1000 } => string.Create( CultureInfo.InvariantCulture, $"{result.Value.Nanoseconds / 1000:N2} us" ),
        _ => string.Create( CultureInfo.InvariantCulture, $"{result.Value.Nanoseconds:N1} ns" )
    };

    private static string Memory( (double Nanoseconds, long? Bytes)? result ) => result is { Bytes: { } bytes }
        ? string.Create( CultureInfo.InvariantCulture, $"{bytes:N0} B" )
        : NotSupported;

    private static string Compare( (double Nanoseconds, long? Bytes)? hyperbee, (double Nanoseconds, long? Bytes)? other )
    {
        if ( hyperbee == null || other == null )
            return NotSupported;

        // "1.25x slower" can be read as more than twice the time, so a small difference is a percentage.
        // Both percentages compare speed or time with the other compiler, and one that rounds to zero is a tie.

        var speed = other.Value.Nanoseconds / hyperbee.Value.Nanoseconds;

        return speed switch
        {
            >= 2 => string.Create( CultureInfo.InvariantCulture, $"{speed:F1}x as fast" ),
            > 0.995 and < 1.005 => "same",
            >= 1 => string.Create( CultureInfo.InvariantCulture, $"{( speed - 1 ) * 100:F0}% faster" ),
            > 0.5 => string.Create( CultureInfo.InvariantCulture, $"{( 1 / speed - 1 ) * 100:F0}% slower" ),
            _ => string.Create( CultureInfo.InvariantCulture, $"takes {1 / speed:F1}x as long" )
        };
    }
}
