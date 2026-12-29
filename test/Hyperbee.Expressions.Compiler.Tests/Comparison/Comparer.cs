using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using static System.Linq.Expressions.Expression;

namespace Hyperbee.Expressions.Compiler.Tests.Comparison;

/// <summary>
/// Runs a program with each compiler, and reports where this one gives another result than .NET's.
/// </summary>
/// <remarks>
/// The result is what the program returns or throws, and what it did on the way: see <see cref="Trace"/>.
/// Where .NET's compiler and its interpreter don't agree, either result is right.
/// </remarks>
internal sealed class Comparer
{
    private readonly ConcurrentQueue<string> _differences = new();
    private int _compared;
    private int _different;

    public int Compared => _compared;

    /// <summary>
    /// Compares one program, for each set of arguments. The function builds the program anew each time,
    /// so that no compiler sees what another did to it. One that .NET has no tree for is left out, unless
    /// it <paramref name="exists"/>. One that .NET refuses can have another form that it accepts: see
    /// <paramref name="forSystem"/>.
    /// </summary>
    public void Compare(
        string name,
        Func<LambdaExpression> build,
        IReadOnlyList<object?[]>? inputs = null,
        bool exists = false,
        Func<LambdaExpression, LambdaExpression>? forSystem = null )
    {
        forSystem ??= x => x;

        LambdaExpression lambda;

        try
        {
            lambda = build();
        }
        catch ( Exception ex ) when ( !exists && ( ex is InvalidOperationException or ArgumentException ) )
        {
            return; // there is no such tree
        }

        inputs ??= [[]];

        var system = Run( forSystem( lambda ), x => x.Compile(), inputs );

        if ( system == null )
            return; // .NET can't compile it, or makes a program that the runtime refuses

        Interlocked.Increment( ref _compared );

        var ours = Run( build(), x => HyperbeeCompiler.Compile( x ), inputs, isReference: false ) ?? ["does not compile"];

        if ( ours.SequenceEqual( system ) )
            return;

        var interpreted = Run( forSystem( build() ), x => x.Compile( preferInterpretation: true ), inputs );

        for ( var i = 0; i < system.Length; i++ )
        {
            var actual = i < ours.Length ? ours[i] : ours[0];

            if ( actual == system[i] || actual == interpreted?[i] )
                continue;

            Interlocked.Increment( ref _different );

            if ( _differences.Count < 40 )
            {
                var arguments = string.Join( ", ", inputs[i].Select( x => Describe( x ) ) );
                _differences.Enqueue( $"{name} ({arguments})\n    .NET:        {system[i]}\n    interpreter: {interpreted?[i]}\n    ours:        {actual}" );
            }

            return;
        }
    }

    public void AssertNoDifference( int atLeast )
    {
        Assert.AreEqual( 0, _different, $"{_different} of {_compared} programs differ:\n{string.Join( "\n", _differences )}" );
        Assert.IsGreaterThanOrEqualTo( atLeast, _compared, "Too few programs were compared, so the test does not test what it says." );
    }

    private static string[]? Run( LambdaExpression lambda, Func<LambdaExpression, Delegate> compile, IReadOnlyList<object?[]> inputs, bool isReference = true )
    {
        Delegate compiled;

        try
        {
            compiled = compile( lambda );
        }
        catch ( Exception ex )
        {
            return isReference ? null : [$"does not compile: {ex.GetType().Name}: {ex.Message}"];
        }

        var results = new string[inputs.Count];

        for ( var i = 0; i < results.Length; i++ )
        {
            Trace.Start();

            string result;

            try
            {
                result = Describe( compiled.DynamicInvoke( inputs[i] ) );
            }
            catch ( System.Reflection.TargetInvocationException ex )
            {
                result = $"throws {ex.InnerException!.GetType().Name}";

                if ( isReference && ex.InnerException is InvalidProgramException )
                    return null;
            }

            results[i] = $"{result} [{Trace.Read()}]";
        }

        return results;
    }

    /// <summary>
    /// Writes a value so that two that differ in any way that a program can see look different.
    /// </summary>
    public static string Describe( object? value, int depth = 0 )
    {
        return value switch
        {
            null => "null",
            string text => $"\"{text}\"",
            double number => double.IsNaN( number ) ? "Double NaN" : $"Double {BitConverter.DoubleToInt64Bits( number ):x} {number.ToString( CultureInfo.InvariantCulture )}",
            float number => float.IsNaN( number ) ? "Single NaN" : $"Single {BitConverter.SingleToInt32Bits( number ):x} {number.ToString( CultureInfo.InvariantCulture )}",
            Delegate => "delegate",
            Expression => "expression",
            IEnumerable items when depth < 4 => $"{value.GetType().Name}[{string.Join( ",", items.Cast<object>().Select( x => Describe( x, depth + 1 ) ) )}]",
            IFormattable formattable => $"{value.GetType().Name} {formattable.ToString( null, CultureInfo.InvariantCulture )}",
            _ => $"{value.GetType().Name} {value}"
        };
    }
}

/// <summary>
/// What a program did, in order. A program writes to it by <see cref="Tap{T}"/>.
/// </summary>
public static class Trace
{
    public const int Limit = 5000;

    [ThreadStatic]
    private static List<string>? _log;

    public static void Start() => ( _log ??= [] ).Clear();
    public static string Read() => string.Join( " ", _log! );

    public static T Tap<T>( T value )
    {
        if ( _log!.Count > Limit )
            throw new TimeoutException();

        _log.Add( Comparer.Describe( value ) );
        return value;
    }

    /// <summary>Makes a program write down a value when it works it out.</summary>
    public static Expression Of( Expression value ) => Call( typeof( Trace ), nameof( Tap ), [value.Type], value );
}
