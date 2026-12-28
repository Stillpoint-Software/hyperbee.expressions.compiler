using BenchmarkDotNet.Attributes;

namespace Hyperbee.Expressions.Compiler.Benchmarks;

/// <summary>
/// Measures what a compiled lambda pays to make a closure, and to call one.
/// </summary>
/// <remarks>
/// HEC binds the first closures of a lambda in a way that makes them fast to call, and the ones after
/// that in a way that makes them fast to create. So a closure is called here both as the first that its
/// lambda made, and as the last of a thousand.
/// </remarks>
[Config( typeof( BenchmarkConfig.StableConfig ) )]
[MemoryDiagnoser]
public class ClosureBenchmarks
{
    private const int Count = 1000;

    private readonly Func<int, Func<int>> _create_System = BenchmarkExpressions.Closure.Compile();
    private readonly Func<int, Func<int>> _create_Fec = Fec.Compile( BenchmarkExpressions.Closure );
    private readonly Func<int, Func<int>> _create_Hyperbee = HyperbeeCompiler.Compile( BenchmarkExpressions.Closure );

    private readonly Func<int, Func<int>[]> _shared_System = BenchmarkExpressions.SharedClosure.Compile();
    private readonly Func<int, Func<int>[]> _shared_Hyperbee = HyperbeeCompiler.Compile( BenchmarkExpressions.SharedClosure );

    private Func<int> _first_System = null!;
    private Func<int> _first_Fec = null!;
    private Func<int> _first_Hyperbee = null!;

    private Func<int> _last_System = null!;
    private Func<int> _last_Fec = null!;
    private Func<int> _last_Hyperbee = null!;

    [GlobalSetup]
    public void Setup()
    {
        (_first_System, _last_System) = (_create_System( 1 ), Create( _create_System ));
        (_first_Fec, _last_Fec) = (_create_Fec( 1 ), Create( _create_Fec ));
        (_first_Hyperbee, _last_Hyperbee) = (_create_Hyperbee( 1 ), Create( _create_Hyperbee ));
    }

    private static TResult Create<TResult>( Func<int, TResult> create )
    {
        var last = create( 0 );

        for ( var index = 1; index < Count; index++ )
            last = create( index );

        return last;
    }

    private static int Call( Func<int> closure )
    {
        var total = 0;

        for ( var index = 0; index < Count; index++ )
            total += closure();

        return total;
    }

    [Benchmark( Description = "Create x1000 | System" )]
    public object Create_System() => Create( _create_System );

    [Benchmark( Description = "Create x1000 | FEC" )]
    public object Create_Fec() => Create( _create_Fec );

    [Benchmark( Description = "Create x1000 | Hyperbee" )]
    public object Create_Hyperbee() => Create( _create_Hyperbee );

    // FEC gives each closure its own copy of the variable. See Support.

    [Benchmark( Description = "Create shared pair x1000 | System" )]
    public object CreateShared_System() => Create( _shared_System );

    [Benchmark( Description = "Create shared pair x1000 | Hyperbee" )]
    public object CreateShared_Hyperbee() => Create( _shared_Hyperbee );

    [Benchmark( Description = "Call the first x1000 | System" )]
    public int CallFirst_System() => Call( _first_System );

    [Benchmark( Description = "Call the first x1000 | FEC" )]
    public int CallFirst_Fec() => Call( _first_Fec );

    [Benchmark( Description = "Call the first x1000 | Hyperbee" )]
    public int CallFirst_Hyperbee() => Call( _first_Hyperbee );

    [Benchmark( Description = "Call the last x1000 | System" )]
    public int CallLast_System() => Call( _last_System );

    [Benchmark( Description = "Call the last x1000 | FEC" )]
    public int CallLast_Fec() => Call( _last_Fec );

    [Benchmark( Description = "Call the last x1000 | Hyperbee" )]
    public int CallLast_Hyperbee() => Call( _last_Hyperbee );
}
