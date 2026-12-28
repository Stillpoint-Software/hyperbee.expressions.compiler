using BenchmarkDotNet.Attributes;

namespace Hyperbee.Expressions.Compiler.Benchmarks;

/// <summary>
/// Measures how long it takes from a LambdaExpression to the first result.
/// </summary>
/// <remarks>
/// The runtime compiles the IL when the delegate is first called, so this is what a caller waits for.
/// It also shows the cost of IL that is slow to compile, which <see cref="CompilationBenchmarks"/> can't.
/// </remarks>
[Config( typeof( BenchmarkConfig.StableConfig ) )]
[MemoryDiagnoser]
public class FirstResultBenchmarks
{
    [Benchmark( Description = "Simple | System" )]
    public object Simple_System() => BenchmarkExpressions.Simple.Compile()( 3, 4 );

    [Benchmark( Description = "Simple | FEC" )]
    public object Simple_Fec() => Fec.Compile( BenchmarkExpressions.Simple )( 3, 4 );

    [Benchmark( Description = "Simple | Hyperbee" )]
    public object Simple_Hyperbee() => HyperbeeCompiler.Compile( BenchmarkExpressions.Simple )( 3, 4 );

    [Benchmark( Description = "Invoked | System" )]
    public object Invoked_System() => BenchmarkExpressions.Invoked.Compile()( 5 );

    [Benchmark( Description = "Invoked | FEC" )]
    public object Invoked_Fec() => Fec.Compile( BenchmarkExpressions.Invoked )( 5 );

    [Benchmark( Description = "Invoked | Hyperbee" )]
    public object Invoked_Hyperbee() => HyperbeeCompiler.Compile( BenchmarkExpressions.Invoked )( 5 );

    [Benchmark( Description = "Closure | System" )]
    public object Closure_System() => BenchmarkExpressions.Closure.Compile()( 5 )();

    [Benchmark( Description = "Closure | FEC" )]
    public object Closure_Fec() => Fec.Compile( BenchmarkExpressions.Closure )( 5 )();

    [Benchmark( Description = "Closure | Hyperbee" )]
    public object Closure_Hyperbee() => HyperbeeCompiler.Compile( BenchmarkExpressions.Closure )( 5 )();

    [Benchmark( Description = "TryCatch | System" )]
    public object TryCatch_System() => BenchmarkExpressions.TryCatch.Compile()();

    [Benchmark( Description = "TryCatch | FEC" )]
    public object TryCatch_Fec() => Fec.Compile( BenchmarkExpressions.TryCatch )();

    [Benchmark( Description = "TryCatch | Hyperbee" )]
    public object TryCatch_Hyperbee() => HyperbeeCompiler.Compile( BenchmarkExpressions.TryCatch )();

    [Benchmark( Description = "Complex | System" )]
    public object Complex_System() => BenchmarkExpressions.Complex.Compile()( "a" );

    [Benchmark( Description = "Complex | FEC" )]
    public object Complex_Fec() => Fec.Compile( BenchmarkExpressions.Complex )( "a" );

    [Benchmark( Description = "Complex | Hyperbee" )]
    public object Complex_Hyperbee() => HyperbeeCompiler.Compile( BenchmarkExpressions.Complex )( "a" );

    [Benchmark( Description = "Loop | System" )]
    public object Loop_System() => BenchmarkExpressions.Loop.Compile()( 4 );

    [Benchmark( Description = "Loop | FEC" )]
    public object Loop_Fec() => Fec.Compile( BenchmarkExpressions.Loop )( 4 );

    [Benchmark( Description = "Loop | Hyperbee" )]
    public object Loop_Hyperbee() => HyperbeeCompiler.Compile( BenchmarkExpressions.Loop )( 4 );

    [Benchmark( Description = "Switch | System" )]
    public object Switch_System() => BenchmarkExpressions.Switch.Compile()( 2 );

    [Benchmark( Description = "Switch | FEC" )]
    public object Switch_Fec() => Fec.Compile( BenchmarkExpressions.Switch )( 2 );

    [Benchmark( Description = "Switch | Hyperbee" )]
    public object Switch_Hyperbee() => HyperbeeCompiler.Compile( BenchmarkExpressions.Switch )( 2 );

    [Benchmark( Description = "Large | System" )]
    public object Large_System() => BenchmarkExpressions.Large.Compile()( 200 );

    [Benchmark( Description = "Large | FEC" )]
    public object Large_Fec() => Fec.Compile( BenchmarkExpressions.Large )( 200 );

    [Benchmark( Description = "Large | Hyperbee" )]
    public object Large_Hyperbee() => HyperbeeCompiler.Compile( BenchmarkExpressions.Large )( 200 );
}
